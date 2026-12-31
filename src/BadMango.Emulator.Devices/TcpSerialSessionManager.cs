// <copyright file="TcpSerialSessionManager.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using System.Net.Sockets;

using BadMango.Emulator.Devices.Interfaces;

using Serilog;

/// <summary>
/// Owns the current TCP session, retired workers, and shared session lifecycle for one transport.
/// </summary>
internal sealed class TcpSerialSessionManager
{
    /// <summary>
    /// Maximum encoded bytes queued toward the peer.
    /// </summary>
    public const int TransmitQueueLimit = 4096;

    private const string TcpJoinWarning = "PocketSerial TCP thread {Name} did not exit promptly.";

    private readonly Lock gate;
    private readonly ITcpSerialSessionOwner owner;
    private readonly ILogger logger;
    private readonly bool observeIncomingBreak;
    private readonly bool stripNullAfterCr;
    private readonly bool stripLfAfterCr;
    private readonly string readThreadName;
    private readonly string writeThreadName;
    private readonly SerialReceiveBackpressure receiveBackpressure;
    private readonly RtsFlowGate rtsGate;
    private readonly ManualResetEventSlim sessionAnnounceDone = new(true);
    private readonly List<TcpSerialSession> retiredSessions = [];
    private TcpSerialSession? session;
    private bool sessionUpPosted;
    private bool deferredSessionDisconnect;
    private int announceThreadId;

    /// <summary>
    /// Initializes a new instance of the <see cref="TcpSerialSessionManager"/> class.
    /// </summary>
    /// <param name="gate">The transport session lock.</param>
    /// <param name="owner">The transport that admits sessions and announces them.</param>
    /// <param name="logger">Logger for session diagnostics.</param>
    /// <param name="telnetMode">Whether the transport encodes telnet.</param>
    /// <param name="honorRts">Whether socket reads wait for guest RTS.</param>
    /// <param name="observeIncomingBreak">Whether IAC BRK posts an incoming break.</param>
    /// <param name="stripNullAfterCr">Whether a NUL after CR is stripped.</param>
    /// <param name="stripLfAfterCr">Whether an LF after CR is stripped.</param>
    /// <param name="readThreadName">The read worker name.</param>
    /// <param name="writeThreadName">The write worker name.</param>
    /// <param name="sessionInitiatedNotifyDisconnect">
    /// The <c>notifyDisconnect</c> value used by session-initiated closes.
    /// </param>
    public TcpSerialSessionManager(
        Lock gate,
        ITcpSerialSessionOwner owner,
        ILogger logger,
        bool telnetMode,
        bool honorRts,
        bool observeIncomingBreak,
        bool stripNullAfterCr,
        bool stripLfAfterCr,
        string readThreadName,
        string writeThreadName,
        bool sessionInitiatedNotifyDisconnect)
    {
        this.gate = gate;
        this.owner = owner;
        this.logger = logger;
        receiveBackpressure = new SerialReceiveBackpressure(gate);
        rtsGate = new RtsFlowGate(honorRts);
        TelnetMode = telnetMode;
        this.observeIncomingBreak = observeIncomingBreak;
        this.stripNullAfterCr = stripNullAfterCr;
        this.stripLfAfterCr = stripLfAfterCr;
        this.readThreadName = readThreadName;
        this.writeThreadName = writeThreadName;
        SessionInitiatedNotifyDisconnect = sessionInitiatedNotifyDisconnect;
    }

    /// <summary>
    /// Gets the transport session lock.
    /// </summary>
    public Lock Gate => gate;

    /// <summary>
    /// Gets a value indicating whether the transport encodes telnet.
    /// </summary>
    public bool TelnetMode { get; }

    /// <summary>
    /// Gets the <c>notifyDisconnect</c> value used by session-initiated closes.
    /// </summary>
    public bool SessionInitiatedNotifyDisconnect { get; }

    /// <summary>
    /// Gets or sets the card host. The transport sets this on start and clears it on stop.
    /// </summary>
    public ISerialTransportHost? Host { get; set; }

    /// <summary>
    /// Gets or sets the transport lifetime cancellation source.
    /// </summary>
    public CancellationTokenSource? Lifetime { get; set; }

    /// <summary>
    /// Gets the current session. Callers that need a stable snapshot take <see cref="Gate"/>.
    /// </summary>
    public TcpSerialSession? Session => session;

    /// <summary>
    /// Gets how many times the receive worker has recorded a read pause.
    /// </summary>
    public int ReadPauseCount => receiveBackpressure.ReadPauseCount;

    /// <summary>
    /// Gets the signal raised when the receive worker records a read pause.
    /// </summary>
    public ManualResetEventSlim ReadPauseSignal => receiveBackpressure.ReadPauseSignal;

    /// <summary>
    /// Gets or sets the test signal raised when a reader is about to call <c>PeerClosed</c>.
    /// </summary>
    internal ManualResetEventSlim? TestReachedBeforePeerClosed { get; set; }

    /// <summary>
    /// Gets or sets the test hold released after a reader has reached the <c>PeerClosed</c> seam.
    /// </summary>
    internal ManualResetEventSlim? TestHoldBeforePeerClosed { get; set; }

    /// <summary>
    /// Subscribes to card receive backpressure and wakes session workers when space opens.
    /// </summary>
    /// <param name="host">The card host.</param>
    public void Attach(ISerialTransportHost host)
        => receiveBackpressure.Attach(host, SignalResume);

    /// <summary>
    /// Unsubscribes from card receive backpressure.
    /// </summary>
    public void Detach() => receiveBackpressure.Detach();

    /// <summary>
    /// Starts a session on <paramref name="accepted"/> using the current announce sequence.
    /// </summary>
    /// <param name="accepted">The connected TCP client.</param>
    public void BeginSession(TcpClient accepted)
    {
        RetireSessionWorkers();

        TcpSerialSession created;
        lock (gate)
        {
            owner.OnSessionBeginning();
            if (!owner.CanBeginSession() || session is not null)
            {
                TcpSerialSessionHelpers.CloseSocket(accepted);
                return;
            }

            CancellationTokenSource cancellation = Lifetime is null
                ? new CancellationTokenSource()
                : CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
            created = new TcpSerialSession(
                this,
                accepted,
                cancellation,
                observeIncomingBreak,
                stripNullAfterCr,
                stripLfAfterCr)
            {
                TestReachedBeforePeerClosed = TestReachedBeforePeerClosed,
                TestHoldBeforePeerClosed = TestHoldBeforePeerClosed,
            };
            session = created;
            sessionUpPosted = false;
            deferredSessionDisconnect = false;
            owner.OnSessionBegan();
            sessionAnnounceDone.Reset();
            announceThreadId = Environment.CurrentManagedThreadId;
        }

        try
        {
            owner.AnnounceSessionUp();
            bool closedBeforeAnnounce;
            lock (gate)
            {
                sessionUpPosted = true;
                closedBeforeAnnounce = deferredSessionDisconnect;
                deferredSessionDisconnect = false;
            }

            if (closedBeforeAnnounce)
            {
                owner.AnnounceDisconnect();
            }
        }
        finally
        {
            lock (gate)
            {
                announceThreadId = 0;
            }

            sessionAnnounceDone.Set();
        }

        logger.Information("PocketSerial TCP client connected.");
        created.OfferTelnetBinary();

        var readThread = new Thread(created.ReadLoop)
        {
            IsBackground = true,
            Name = readThreadName,
        };
        var writeThread = new Thread(created.WriteLoop)
        {
            IsBackground = true,
            Name = writeThreadName,
        };
        lock (gate)
        {
            if (!IsCurrentSessionUnlocked(created))
            {
                return;
            }

            created.ReadThread = readThread;
            created.WriteThread = writeThread;
            readThread.Start();
            writeThread.Start();
        }

        SignalResume();
    }

    /// <summary>
    /// Closes <paramref name="current"/> when it is still the live session.
    /// </summary>
    /// <param name="current">The session to close.</param>
    /// <param name="notifyDisconnect">Whether the close requested a disconnect announcement.</param>
    /// <param name="reason">The close reason logged for diagnostics.</param>
    public void CloseSession(TcpSerialSession current, bool notifyDisconnect, string reason)
    {
        bool closed;
        bool announceDisconnect;
        bool waitForAnnounce;
        bool announceOnThisThread;
        lock (gate)
        {
            closed = ReferenceEquals(session, current);
            bool shouldAnnounce = owner.ShouldAnnounceDisconnect(notifyDisconnect);
            announceDisconnect = closed && sessionUpPosted && shouldAnnounce;
            waitForAnnounce = closed && !sessionUpPosted && shouldAnnounce;
            announceOnThisThread = announceThreadId == Environment.CurrentManagedThreadId;
            if (closed)
            {
                session = null;
                if (waitForAnnounce)
                {
                    deferredSessionDisconnect = true;
                }

                owner.OnSessionClosed();
                retiredSessions.Add(current);
            }
        }

        if (!closed)
        {
            return;
        }

        try
        {
            current.Cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Session cancellation raced with dispose.
        }

        TcpSerialSessionHelpers.CloseSocket(current.Client);
        SignalResume();
        logger.Information("PocketSerial TCP client closed ({Reason}).", reason);
        if (announceDisconnect)
        {
            owner.AnnounceDisconnect();
        }
        else if (waitForAnnounce && !announceOnThisThread)
        {
            sessionAnnounceDone.Wait();
        }
    }

    /// <summary>
    /// Joins retired workers and disposes their cancellation sources.
    /// </summary>
    public void RetireSessionWorkers()
    {
        List<TcpSerialSession> retired;
        TcpSerialSession? current;
        lock (gate)
        {
            retired = [.. retiredSessions];
            retiredSessions.Clear();
            current = session;
        }

        foreach (TcpSerialSession item in retired)
        {
            TcpSerialSessionHelpers.JoinThread(item.ReadThread, logger, TcpJoinWarning);
            TcpSerialSessionHelpers.JoinThread(item.WriteThread, logger, TcpJoinWarning);
            DisposeSessionCancellation(item);
        }

        if (current is null)
        {
            return;
        }

        Thread? read = current.ReadThread;
        Thread? write = current.WriteThread;
        TcpSerialSessionHelpers.JoinThread(read, logger, TcpJoinWarning);
        TcpSerialSessionHelpers.JoinThread(write, logger, TcpJoinWarning);
        DisposeSessionCancellation(current);
    }

    /// <summary>
    /// Returns whether <paramref name="current"/> is still the live session.
    /// </summary>
    /// <param name="current">The session to test.</param>
    /// <returns><see langword="true"/> when <paramref name="current"/> is current.</returns>
    public bool IsCurrentSession(TcpSerialSession current)
    {
        lock (gate)
        {
            return IsCurrentSessionUnlocked(current);
        }
    }

    /// <summary>
    /// Returns whether <paramref name="current"/> is still the live session. Callers hold <see cref="Gate"/>.
    /// </summary>
    /// <param name="current">The session to test.</param>
    /// <returns><see langword="true"/> when <paramref name="current"/> is current.</returns>
    public bool IsCurrentSessionUnlocked(TcpSerialSession current)
        => ReferenceEquals(session, current);

    /// <summary>
    /// Enqueues one guest transmit byte on the current session.
    /// </summary>
    /// <param name="value">The guest byte.</param>
    /// <returns>
    /// <see langword="false"/> when the transmit queue cannot accept the encoded bytes;
    /// otherwise <see langword="true"/>.
    /// </returns>
    public bool TryEnqueueTransmit(byte value)
    {
        lock (gate)
        {
            if (session is not { } current)
            {
                return true;
            }

            int needed = PocketSerialTelnetCodec.EncodedTransmitLength(value, TelnetMode);
            if (current.TransmitQueue.Count + needed > TransmitQueueLimit)
            {
                return false;
            }

            PocketSerialTelnetCodec.EnqueueTransmit(current.TransmitQueue, value, TelnetMode);
        }

        SignalResume();
        return true;
    }

    /// <summary>
    /// Records guest RTS and wakes workers that wait on it.
    /// </summary>
    /// <param name="asserted">Whether RTS is asserted.</param>
    public void SetRts(bool asserted)
    {
        lock (gate)
        {
            rtsGate.Update(asserted);
        }

        SignalResume();
    }

    /// <summary>
    /// Returns whether inbound data may proceed under the RTS flow-control gate.
    /// </summary>
    /// <returns><see langword="true"/> when the gate allows receive.</returns>
    public bool AllowsReceive()
    {
        lock (gate)
        {
            return rtsGate.AllowsReceive;
        }
    }

    /// <summary>
    /// Disarms the RTS flow-control gate and wakes workers that wait on it.
    /// </summary>
    public void ResetRtsGate()
    {
        lock (gate)
        {
            rtsGate.Reset();
        }

        SignalResume();
    }

    /// <summary>
    /// Flushes queued guest bytes while the card accepts them.
    /// </summary>
    /// <param name="current">The session whose pending bytes are posted.</param>
    public void FlushPendingGuestBytes(TcpSerialSession current)
    {
        ArgumentNullException.ThrowIfNull(current);
        ISerialTransportHost? currentHost = Host;
        if (currentHost is null)
        {
            return;
        }

        receiveBackpressure.Flush(
            () => CurrentSession() is { } active && active.TryPostNextGuestByte(currentHost),
            () => CurrentSession() is { } active && active.ShouldRetryGuestFlush(currentHost));
    }

    /// <summary>
    /// Wakes workers waiting for socket, queue, or backpressure progress.
    /// </summary>
    public void SignalResume() => receiveBackpressure.Signal();

    /// <summary>
    /// Waits up to 50 ms for a resume signal.
    /// </summary>
    /// <param name="token">The wait cancellation token.</param>
    public void WaitForSignal(CancellationToken token) => receiveBackpressure.Wait(token);

    /// <summary>
    /// Records that the read loop is about to wait because it cannot read.
    /// </summary>
    public void RecordReadPause() => receiveBackpressure.RecordReadPause();

    /// <summary>
    /// Disposes the resume and announce wait handles.
    /// </summary>
    public void Dispose()
    {
        receiveBackpressure.Dispose();
        sessionAnnounceDone.Dispose();
    }

    private static void DisposeSessionCancellation(TcpSerialSession? current)
    {
        if (current is null)
        {
            return;
        }

        try
        {
            current.Cancellation.Dispose();
        }
        catch (ObjectDisposedException)
        {
            // Workers already observed cancellation.
        }
    }

    private TcpSerialSession? CurrentSession()
    {
        lock (gate)
        {
            return session;
        }
    }
}