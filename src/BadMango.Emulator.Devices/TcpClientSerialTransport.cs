// <copyright file="TcpClientSerialTransport.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using System.Net.Sockets;

using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Devices.Interfaces;

using Serilog;
using Serilog.Core;

/// <summary>
/// Outbound TCP PocketSerial transport with raw and telnet modes.
/// </summary>
/// <remarks>
/// Connect and socket I/O run off the machine thread and post through
/// <see cref="ISerialTransportHost"/>. Defaults follow the serial-port specification
/// §9.4, §9.5, and §10. The same type is the byte pipe under the Hayes modem.
/// </remarks>
public sealed class TcpClientSerialTransport : ISerialTransport
{
    private const int TransmitQueueLimit = 4096;
    private const int ReadBufferBytes = 512;

    private readonly Lock gate = new();
    private readonly Lock writeGate = new();
    private readonly ILogger logger;
    private readonly string remoteHost;
    private readonly int remotePort;
    private readonly bool telnetMode;
    private readonly bool stripNullAfterCr;
    private readonly bool stripLfAfterCr;
    private readonly bool dtrHangup;
    private readonly bool honorRts;
    private readonly bool observeIncomingBreak;
    private readonly bool notifySession;
    private readonly bool autoConnect;
    private readonly ManualResetEventSlim resumeEvent = new(false);
    private readonly ManualResetEventSlim sessionAnnounceDone = new(true);
    private string? dialHost;
    private int dialPort;
    private int connectGeneration;
    private CancellationTokenSource? connectCancellation;
    private TcpClient? pendingConnectClient;
    private ISerialTransportHost? host;
    private ClientSession? session;
    private bool sessionUpPosted;
    private bool deferredSessionDisconnect;
    private bool flushingGuest;
    private bool flushGuestAgain;
    private Thread? connectThread;
    private Thread? retiredReadThread;
    private Thread? retiredWriteThread;
    private ClientSession? retiredSession;
    private CancellationTokenSource? lifetime;
    private Action<bool>? backpressureHandler;
    private bool dtrAsserted;
    private bool rtsAsserted;
    private bool started;
    private bool disposed;
    private bool connectRequested;

    /// <summary>
    /// Initializes a new instance of the <see cref="TcpClientSerialTransport"/> class.
    /// </summary>
    /// <param name="config">The card configuration. Client keys are copied.</param>
    /// <param name="logger">Logger for connect and teardown diagnostics.</param>
    /// <param name="observeIncomingBreak">
    /// Whether IAC BRK posts an incoming break. The default ignores BRK.
    /// </param>
    /// <param name="notifySession">
    /// Whether connect and disconnect notify the host line-state policy. Hayes owns those
    /// notifications itself and passes <see langword="false"/>.
    /// </param>
    /// <param name="autoConnect">
    /// Whether DTR assertion opens the configured host and port. Hayes passes
    /// <see langword="false"/> and dials explicitly.
    /// </param>
    public TcpClientSerialTransport(
        PocketSerialConfig config,
        ILogger? logger = null,
        bool observeIncomingBreak = false,
        bool notifySession = true,
        bool autoConnect = true)
    {
        ArgumentNullException.ThrowIfNull(config);
        this.logger = (logger ?? Logger.None).ForContext<TcpClientSerialTransport>();
        PocketSerialConfig.PocketSerialTransportConfig transport = config.Transport
            ?? new PocketSerialConfig.PocketSerialTransportConfig();
        remoteHost = string.IsNullOrWhiteSpace(transport.Host)
            ? PocketSerialTcpSettings.DefaultBind
            : transport.Host.Trim();
        remotePort = PocketSerialTcpSettings.ResolvePort(transport.Port, this.logger);
        telnetMode = PocketSerialTcpSettings.ResolveTelnetMode(transport.Mode, this.logger);
        stripNullAfterCr = PocketSerialTcpSettings.ResolveStripNullAfterCr(transport, telnetMode);
        stripLfAfterCr = transport.StripLfAfterCr ?? false;
        dtrHangup = transport.DtrHangup ?? true;
        honorRts = transport.HonorRts ?? true;
        this.observeIncomingBreak = observeIncomingBreak;
        this.notifySession = notifySession;
        this.autoConnect = autoConnect;
    }

    /// <summary>
    /// Raised when a Hayes-owned pipe connects or disconnects.
    /// </summary>
    internal event Action<bool>? SessionChanged;

    /// <summary>
    /// Raised when a Hayes-owned dial attempt fails.
    /// </summary>
    internal event Action? ConnectFailed;

    /// <inheritdoc />
    public string Kind => "tcp-client";

    /// <summary>
    /// Gets a value indicating whether the outbound session is currently connected.
    /// </summary>
    public bool IsConnected
    {
        get
        {
            lock (gate)
            {
                return session is not null;
            }
        }
    }

    /// <inheritdoc />
    public void Start(ISerialTransportHost host)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(host);
        lock (gate)
        {
            if (started)
            {
                return;
            }

            this.host = host;
            started = true;
        }

        backpressureHandler = OnReceiveBackpressureChanged;
        host.ReceiveBackpressureChanged += backpressureHandler;
        lifetime = new CancellationTokenSource();
        SignalResume();
        if (autoConnect && (!dtrHangup || dtrAsserted))
        {
            RequestConnect();
        }
    }

    /// <inheritdoc />
    public void Stop()
    {
        ISerialTransportHost? currentHost;
        Action<bool>? handler;
        ClientSession? currentSession;
        lock (gate)
        {
            if (!started && session is null)
            {
                host = null;
                return;
            }

            started = false;
            connectRequested = false;
            connectGeneration++;
            currentHost = host;
            handler = backpressureHandler;
            backpressureHandler = null;
            host = null;
            currentSession = session;
        }

        if (currentHost is not null && handler is not null)
        {
            currentHost.ReceiveBackpressureChanged -= handler;
        }

        lifetime?.Cancel();
        CancelConnectAttempt();
        if (currentSession is not null)
        {
            CloseSession(currentSession, notifyDisconnect: false, reason: "stop");
        }

        JoinThread(ref connectThread);
        RetireSessionWorkers();
        lifetime?.Dispose();
        lifetime = null;
        logger.Information("PocketSerial TCP client stopped.");
    }

    /// <inheritdoc />
    public void ApplyIdleLines()
    {
        ClientSession? current;
        lock (gate)
        {
            current = session;
            connectRequested = false;
        }

        CancelConnectAttempt();
        if (current is not null)
        {
            CloseSession(current, notifyDisconnect: notifySession, reason: "idle");
        }
    }

    /// <inheritdoc />
    public bool TryEnqueueTransmit(byte value)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        lock (gate)
        {
            if (session is not { } current)
            {
                return true;
            }

            int needed = PocketSerialTelnetCodec.EncodedTransmitLength(value, telnetMode);
            if (current.TransmitQueue.Count + needed > TransmitQueueLimit)
            {
                return false;
            }

            PocketSerialTelnetCodec.EnqueueTransmit(current.TransmitQueue, value, telnetMode);
        }

        SignalResume();
        return true;
    }

    /// <inheritdoc />
    public void SetDtr(bool asserted)
    {
        ClientSession? current;
        bool shouldConnect;
        lock (gate)
        {
            bool rose = asserted && !dtrAsserted;
            dtrAsserted = asserted;
            current = session;
            shouldConnect = autoConnect && started && asserted && (rose || !dtrHangup) && current is null;
        }

        if (!asserted && dtrHangup && current is not null)
        {
            CloseSession(current, notifyDisconnect: notifySession, reason: "dtr-hangup");
            return;
        }

        if (shouldConnect)
        {
            RequestConnect();
        }
    }

    /// <inheritdoc />
    public void SetRts(bool asserted)
    {
        lock (gate)
        {
            rtsAsserted = asserted;
        }

        SignalResume();
    }

    /// <inheritdoc />
    public void SetBreak(bool asserted)
    {
        // TCP transports ignore outbound break.
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        Stop();
        resumeEvent.Dispose();
        sessionAnnounceDone.Dispose();
    }

    /// <summary>
    /// Starts an outbound connection to <paramref name="hostName"/> and <paramref name="port"/>.
    /// </summary>
    /// <param name="hostName">The remote host.</param>
    /// <param name="port">The remote port.</param>
    /// <remarks>
    /// Hayes dial uses this entry so the same byte pipe serves <c>ATD</c> without constructing
    /// a second transport type.
    /// </remarks>
    internal void Dial(string hostName, int port)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(hostName);
        lock (gate)
        {
            dialHost = hostName.Trim();
            dialPort = port;
        }

        RequestConnect();
    }

    /// <summary>
    /// Attaches an already accepted inbound socket as the data connection.
    /// </summary>
    /// <param name="accepted">The accepted peer.</param>
    internal void AttachAcceptedClient(TcpClient accepted)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(accepted);
        accepted.NoDelay = true;
        BeginSession(accepted);
    }

    /// <summary>
    /// Closes the current data connection without stopping the transport.
    /// </summary>
    /// <param name="reason">The close reason logged for diagnostics.</param>
    internal void Hangup(string reason)
    {
        ClientSession? current;
        lock (gate)
        {
            current = session;
            connectRequested = false;
        }

        CancelConnectAttempt();
        if (current is not null)
        {
            CloseSession(current, notifyDisconnect: notifySession, reason: reason);
        }
    }

    private static void CloseSocket(TcpClient? tcpClient)
    {
        if (tcpClient is null)
        {
            return;
        }

        try
        {
            tcpClient.Close();
        }
        catch (SocketException)
        {
            // Teardown continues after a close failure.
        }
        catch (ObjectDisposedException)
        {
            // Teardown continues after a close failure.
        }
        catch (IOException)
        {
            // Teardown continues after a close failure.
        }
    }

    private static bool PeerClosed(ClientSession current)
    {
        try
        {
            Socket socket = current.Client.Client;
            return socket.Poll(0, SelectMode.SelectRead) && socket.Available == 0;
        }
        catch (SocketException)
        {
            return true;
        }
        catch (ObjectDisposedException)
        {
            return true;
        }
    }

    private static void DisposeSessionCancellation(ClientSession? current)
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

    private void RequestConnect()
    {
        lock (gate)
        {
            if (!started || session is not null || connectRequested)
            {
                return;
            }

            connectRequested = true;
        }

        int generation;
        CancellationTokenSource attempt;
        lock (gate)
        {
            connectGeneration++;
            generation = connectGeneration;
            connectCancellation?.Dispose();
            connectCancellation = lifetime is null
                ? new CancellationTokenSource()
                : CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            attempt = connectCancellation;
        }

        connectThread = new Thread(() => ConnectLoop(generation, attempt.Token))
        {
            IsBackground = true,
            Name = "pocketserial-tcp-connect",
        };
        connectThread.Start();
    }

    private void ConnectLoop(int generation, CancellationToken token)
    {
        string hostName;
        int port;
        lock (gate)
        {
            hostName = string.IsNullOrWhiteSpace(dialHost) ? remoteHost : dialHost;
            port = dialPort > 0 ? dialPort : remotePort;
        }

        if (port is < 1 or > 65535)
        {
            logger.Warning("PocketSerial TCP client port {Port} is invalid.", port);
            CompleteConnectAttempt(generation, failed: true);
            return;
        }

        var client = new TcpClient { NoDelay = true };
        lock (gate)
        {
            pendingConnectClient = client;
        }

        try
        {
            client.ConnectAsync(hostName, port, token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            CloseSocket(client);
            CompleteConnectAttempt(generation, failed: false);
            return;
        }
        catch (SocketException ex)
        {
            CloseSocket(client);
            LogConnectFailed(ex, hostName, port, token);
            CompleteConnectAttempt(generation, failed: true);
            return;
        }
        catch (ObjectDisposedException ex)
        {
            CloseSocket(client);
            LogConnectFailed(ex, hostName, port, token);
            CompleteConnectAttempt(generation, failed: false);
            return;
        }

        lock (gate)
        {
            if (pendingConnectClient == client)
            {
                pendingConnectClient = null;
            }
        }

        if (token.IsCancellationRequested || !IsCurrentConnectAttempt(generation))
        {
            CloseSocket(client);
            CompleteConnectAttempt(generation, failed: false);
            return;
        }

        BeginSession(client);
    }

    private void CompleteConnectAttempt(int generation, bool failed)
    {
        bool current;
        lock (gate)
        {
            current = generation == connectGeneration;
            if (current)
            {
                connectRequested = false;
                pendingConnectClient = null;
            }
        }

        if (current && failed)
        {
            NotifyConnectFailed();
        }
    }

    private bool IsCurrentConnectAttempt(int generation)
    {
        lock (gate)
        {
            return generation == connectGeneration && started;
        }
    }

    private void CancelConnectAttempt()
    {
        TcpClient? pending;
        CancellationTokenSource? cancellation;
        lock (gate)
        {
            connectGeneration++;
            connectRequested = false;
            pending = pendingConnectClient;
            pendingConnectClient = null;
            cancellation = connectCancellation;
        }

        try
        {
            cancellation?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Hangup raced with attempt disposal.
        }

        CloseSocket(pending);
    }

    private void BeginSession(TcpClient accepted)
    {
        RetireSessionWorkers();

        ClientSession created;
        lock (gate)
        {
            connectRequested = false;
            if (!started || session is not null || (dtrHangup && !dtrAsserted && notifySession))
            {
                CloseSocket(accepted);
                return;
            }

            CancellationTokenSource cancellation = lifetime is null
                ? new CancellationTokenSource()
                : CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            created = new ClientSession(
                accepted,
                cancellation,
                observeIncomingBreak,
                stripNullAfterCr,
                stripLfAfterCr);
            session = created;
            sessionUpPosted = false;
            deferredSessionDisconnect = false;
            sessionAnnounceDone.Reset();
        }

        try
        {
            NotifyHostSessionUp();
            bool closedBeforeAnnounce;
            lock (gate)
            {
                sessionUpPosted = true;
                closedBeforeAnnounce = deferredSessionDisconnect;
                deferredSessionDisconnect = false;
            }

            if (closedBeforeAnnounce)
            {
                NotifyHostDisconnect();
            }
        }
        finally
        {
            sessionAnnounceDone.Set();
        }

        logger.Information("PocketSerial TCP client connected.");
        OfferTelnetBinary(created);

        created.ReadThread = new Thread(() => ReadLoop(created))
        {
            IsBackground = true,
            Name = "pocketserial-tcp-client-read",
        };
        created.WriteThread = new Thread(() => WriteLoop(created))
        {
            IsBackground = true,
            Name = "pocketserial-tcp-client-write",
        };
        created.ReadThread.Start();
        created.WriteThread.Start();
        SignalResume();
    }

    private void ReadLoop(ClientSession current)
    {
        byte[] buffer = new byte[ReadBufferBytes];
        CancellationToken token = current.Token;
        while (!token.IsCancellationRequested)
        {
            if (!WaitUntilReadable(current, token))
            {
                return;
            }

            if (!IsCurrentSession(current))
            {
                return;
            }

            int read;
            try
            {
                read = current.Stream.Read(buffer, 0, buffer.Length);
            }
            catch (IOException)
            {
                CloseSession(current, notifyDisconnect: notifySession, reason: "read-failed");
                return;
            }
            catch (ObjectDisposedException)
            {
                CloseSession(current, notifyDisconnect: notifySession, reason: "read-failed");
                return;
            }
            catch (SocketException)
            {
                CloseSession(current, notifyDisconnect: notifySession, reason: "read-failed");
                return;
            }

            if (read <= 0)
            {
                CloseSession(current, notifyDisconnect: notifySession, reason: "peer-closed");
                return;
            }

            ProcessInbound(current, buffer.AsSpan(0, read));
        }
    }

    private void WriteLoop(ClientSession current)
    {
        CancellationToken token = current.Token;
        byte[] chunk = new byte[ReadBufferBytes];
        while (!token.IsCancellationRequested)
        {
            int count = 0;
            lock (gate)
            {
                if (!ReferenceEquals(session, current))
                {
                    return;
                }

                while (count < chunk.Length && current.TransmitQueue.Count > 0)
                {
                    if (telnetMode
                        && count == chunk.Length - 1
                        && current.TransmitQueue.Peek() == PocketSerialTelnetCodec.Iac)
                    {
                        break;
                    }

                    chunk[count++] = current.TransmitQueue.Dequeue();
                }
            }

            if (count == 0)
            {
                WaitForSignal(token);
                continue;
            }

            try
            {
                lock (writeGate)
                {
                    current.Stream.Write(chunk, 0, count);
                }
            }
            catch (IOException)
            {
                CloseSession(current, notifyDisconnect: notifySession, reason: "write-failed");
                return;
            }
            catch (ObjectDisposedException)
            {
                CloseSession(current, notifyDisconnect: notifySession, reason: "write-failed");
                return;
            }
            catch (SocketException)
            {
                CloseSession(current, notifyDisconnect: notifySession, reason: "write-failed");
                return;
            }
        }
    }

    private void ProcessInbound(ClientSession current, ReadOnlySpan<byte> buffer)
    {
        if (!IsCurrentSession(current))
        {
            return;
        }

        List<byte> replies = [];
        List<byte> guest = [];
        bool incomingBreak = false;
        foreach (byte value in buffer)
        {
            guest.Clear();
            if (telnetMode)
            {
                current.Telnet.Decode(value, guest, replies, ref incomingBreak);
                current.CrFilter.SetInboundBinary(current.Telnet.InboundBinaryActive);
            }
            else
            {
                guest.Add(value);
            }

            foreach (byte guestByte in guest)
            {
                FilterAndQueue(current, guestByte);
            }
        }

        if (replies.Count > 0)
        {
            EnqueueReplies(current, replies);
        }

        if (incomingBreak)
        {
            PostBreakToHost();
        }

        FlushPendingGuestBytes(current);
    }

    private void FilterAndQueue(ClientSession current, byte value)
    {
        lock (gate)
        {
            if (!ReferenceEquals(session, current) || !current.CrFilter.Accept(value))
            {
                return;
            }

            current.PendingGuestBytes.Enqueue(value);
        }
    }

    private void FlushPendingGuestBytes(ClientSession current)
    {
        ISerialTransportHost? currentHost = host;
        if (currentHost is null)
        {
            return;
        }

        lock (gate)
        {
            if (flushingGuest)
            {
                flushGuestAgain = true;
                return;
            }

            flushingGuest = true;
        }

        try
        {
            do
            {
                lock (gate)
                {
                    flushGuestAgain = false;
                }

                while (TryPostNextGuestByte(current, currentHost))
                {
                    // TryPostNextGuestByte posts one accepted byte per iteration.
                }
            }
            while (ShouldRetryGuestFlush(current, currentHost));
        }
        finally
        {
            lock (gate)
            {
                flushingGuest = false;
            }
        }
    }

    private bool TryPostNextGuestByte(ClientSession current, ISerialTransportHost currentHost)
    {
        if (honorRts && !IsRtsAsserted())
        {
            return false;
        }

        byte value;
        lock (gate)
        {
            if (!ReferenceEquals(session, current) || current.PendingGuestBytes.Count == 0)
            {
                return false;
            }

            if (!currentHost.ReceiveCanAccept)
            {
                return false;
            }

            value = current.PendingGuestBytes.Peek();
        }

        bool accepted;
        try
        {
            accepted = currentHost.PostReceive(value);
        }
        catch (ObjectDisposedException)
        {
            return false;
        }

        if (!accepted)
        {
            return false;
        }

        lock (gate)
        {
            if (ReferenceEquals(session, current) && current.PendingGuestBytes.Count > 0)
            {
                current.PendingGuestBytes.Dequeue();
            }
        }

        return true;
    }

    private bool ShouldRetryGuestFlush(ClientSession current, ISerialTransportHost currentHost)
    {
        lock (gate)
        {
            return flushGuestAgain
                && ReferenceEquals(session, current)
                && current.PendingGuestBytes.Count > 0
                && currentHost.ReceiveCanAccept;
        }
    }

    private void OfferTelnetBinary(ClientSession current)
    {
        if (!telnetMode)
        {
            return;
        }

        List<byte> offer = [];
        current.Telnet.OfferBinary(offer);
        EnqueueReplies(current, offer);
    }

    private void EnqueueReplies(ClientSession current, List<byte> replies)
    {
        bool overflow = false;
        lock (gate)
        {
            if (!ReferenceEquals(session, current))
            {
                return;
            }

            if (current.TransmitQueue.Count + replies.Count > TransmitQueueLimit)
            {
                overflow = true;
            }
            else
            {
                foreach (byte value in replies)
                {
                    current.TransmitQueue.Enqueue(value);
                }
            }
        }

        if (overflow)
        {
            CloseSession(current, notifyDisconnect: notifySession, reason: "reply-queue-full");
            return;
        }

        SignalResume();
    }

    private bool WaitUntilReadable(ClientSession current, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            if (!IsCurrentSession(current))
            {
                return false;
            }

            if (PeerClosed(current))
            {
                CloseSession(current, notifyDisconnect: notifySession, reason: "peer-closed");
                return false;
            }

            FlushPendingGuestBytes(current);
            if (CanReadSocket(current))
            {
                return true;
            }

            WaitForSignal(token);
        }

        return false;
    }

    private bool CanReadSocket(ClientSession current)
    {
        ISerialTransportHost? currentHost = host;
        if (currentHost is null || !IsCurrentSession(current))
        {
            return false;
        }

        if (honorRts && !IsRtsAsserted())
        {
            return false;
        }

        lock (gate)
        {
            if (!ReferenceEquals(session, current) || current.PendingGuestBytes.Count > 0)
            {
                return false;
            }
        }

        return currentHost.ReceiveCanAccept;
    }

    private void WaitForSignal(CancellationToken token)
    {
        try
        {
            resumeEvent.Wait(TimeSpan.FromMilliseconds(50), token);
            resumeEvent.Reset();
        }
        catch (OperationCanceledException)
        {
            // Stop unblocks the wait.
        }
        catch (ObjectDisposedException)
        {
            // Stop unblocks the wait.
        }
    }

    private void SignalResume()
    {
        try
        {
            resumeEvent.Set();
        }
        catch (ObjectDisposedException)
        {
            // Dispose raced with a late signal.
        }
    }

    private void OnReceiveBackpressureChanged(bool canAccept)
    {
        if (canAccept)
        {
            SignalResume();
        }
    }

    private void CloseSession(ClientSession current, bool notifyDisconnect, string reason)
    {
        bool closed;
        bool announceDisconnect;
        bool waitForAnnounce;
        lock (gate)
        {
            closed = ReferenceEquals(session, current);
            announceDisconnect = closed && sessionUpPosted && (notifyDisconnect || !notifySession);
            waitForAnnounce = closed && !sessionUpPosted && (notifyDisconnect || !notifySession);
            if (closed)
            {
                session = null;
                if (waitForAnnounce)
                {
                    deferredSessionDisconnect = true;
                }

                retiredReadThread = current.ReadThread;
                retiredWriteThread = current.WriteThread;
                retiredSession = current;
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

        CloseSocket(current.Client);
        SignalResume();
        logger.Information("PocketSerial TCP client closed ({Reason}).", reason);
        if (announceDisconnect)
        {
            NotifyHostDisconnect();
        }
        else if (waitForAnnounce)
        {
            sessionAnnounceDone.Wait();
        }
    }

    private void RetireSessionWorkers()
    {
        JoinThread(ref retiredReadThread);
        JoinThread(ref retiredWriteThread);
        ClientSession? retired;
        ClientSession? current;
        lock (gate)
        {
            retired = retiredSession;
            retiredSession = null;
            current = session;
        }

        DisposeSessionCancellation(retired);
        if (current is null)
        {
            return;
        }

        Thread? read = current.ReadThread;
        Thread? write = current.WriteThread;
        JoinThread(ref read);
        JoinThread(ref write);
        DisposeSessionCancellation(current);
    }

    private bool IsCurrentSession(ClientSession current)
    {
        lock (gate)
        {
            return ReferenceEquals(session, current);
        }
    }

    private void NotifyHostSessionUp()
    {
        if (!notifySession)
        {
            SessionChanged?.Invoke(true);
            return;
        }

        ISerialTransportHost? currentHost = host;
        if (currentHost is null)
        {
            return;
        }

        try
        {
            currentHost.NotifySessionUp();
        }
        catch (ObjectDisposedException)
        {
            // Teardown raced with connect.
        }
    }

    private void NotifyHostDisconnect()
    {
        if (!notifySession)
        {
            SessionChanged?.Invoke(false);
            return;
        }

        try
        {
            host?.NotifyRemoteDisconnect();
        }
        catch (ObjectDisposedException)
        {
            // Teardown raced with disconnect.
        }
    }

    private void NotifyConnectFailed()
    {
        if (!notifySession)
        {
            ConnectFailed?.Invoke();
        }
    }

    private void PostBreakToHost()
    {
        try
        {
            host?.PostReceive(0x00, parityError: false, framingError: false, breakCondition: true);
        }
        catch (ObjectDisposedException)
        {
            // Teardown raced with inbound break.
        }
    }

    private bool IsRtsAsserted()
    {
        lock (gate)
        {
            return rtsAsserted;
        }
    }

    private void LogConnectFailed(Exception ex, string hostName, int port, CancellationToken token)
    {
        if (!token.IsCancellationRequested)
        {
            logger.Information(
                ex,
                "PocketSerial TCP client failed to connect to {Host}:{Port}.",
                hostName,
                port);
        }
    }

    private void JoinThread(ref Thread? thread)
    {
        Thread? current = thread;
        thread = null;
        if (current is null || current == Thread.CurrentThread)
        {
            return;
        }

        if (!current.Join(TimeSpan.FromSeconds(2)))
        {
            logger.Warning("PocketSerial TCP thread {Name} did not exit promptly.", current.Name);
        }
    }

    private sealed class ClientSession
    {
        public ClientSession(
            TcpClient client,
            CancellationTokenSource cancellation,
            bool observeIncomingBreak,
            bool stripNullAfterCr,
            bool stripLfAfterCr)
        {
            Client = client;
            Stream = client.GetStream();
            Cancellation = cancellation;
            Token = cancellation.Token;
            Telnet = new PocketSerialTelnetCodec(observeIncomingBreak);
            CrFilter = new PocketSerialCrFilter(stripNullAfterCr, stripLfAfterCr);
        }

        public TcpClient Client { get; }

        public NetworkStream Stream { get; }

        public CancellationTokenSource Cancellation { get; }

        public CancellationToken Token { get; }

        public Queue<byte> PendingGuestBytes { get; } = new();

        public Queue<byte> TransmitQueue { get; } = new();

        public Thread? ReadThread { get; set; }

        public Thread? WriteThread { get; set; }

        public PocketSerialTelnetCodec Telnet { get; }

        public PocketSerialCrFilter CrFilter { get; }
    }
}