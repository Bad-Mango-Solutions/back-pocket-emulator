// <copyright file="TcpListenerSerialTransport.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using System.Net;
using System.Net.Sockets;

using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Devices.Interfaces;

using Serilog;
using Serilog.Core;

/// <summary>
/// Inbound TCP PocketSerial transport with raw and telnet modes.
/// </summary>
/// <remarks>
/// Listen, accept, and socket I/O run off the machine thread and post through
/// <see cref="ISerialTransportHost"/>. Defaults follow the serial-port specification
/// §9.4, §9.5, and §10. Port <c>0</c> binds an ephemeral loopback port for tests.
/// </remarks>
public sealed class TcpListenerSerialTransport : ISerialTransport
{
    /// <summary>
    /// Default bind address when the profile omits <c>transport.bind</c>.
    /// </summary>
    public const string DefaultBind = PocketSerialTcpSettings.DefaultBind;

    /// <summary>
    /// Default listen port when the profile omits <c>transport.port</c>.
    /// </summary>
    public const int DefaultPort = PocketSerialTcpSettings.DefaultPort;

    private const int DefaultMaxClients = 1;
    private const int TransmitQueueLimit = 4096;
    private const int ReadBufferBytes = 512;

    private readonly Lock gate = new();
    private readonly Lock writeGate = new();
    private readonly ILogger logger;
    private readonly IPAddress bindAddress;
    private readonly int requestedPort;
    private readonly bool telnetMode;
    private readonly bool stripNullAfterCr;
    private readonly bool stripLfAfterCr;
    private readonly int maxClients;
    private readonly bool dtrHangup;
    private readonly bool honorRts;
    private readonly bool observeIncomingBreak;
    private readonly ManualResetEventSlim resumeEvent = new(false);
    private readonly ManualResetEventSlim sessionAnnounceDone = new(true);
    private bool flushingGuest;
    private bool flushGuestAgain;
    private ISerialTransportHost? host;
    private TcpListener? listener;
    private ClientSession? session;
    private bool sessionUpPosted;
    private bool deferredSessionDisconnect;
    private Thread? acceptThread;
    private Thread? retiredReadThread;
    private Thread? retiredWriteThread;
    private ClientSession? retiredSession;
    private CancellationTokenSource? lifetime;
    private Action<bool>? backpressureHandler;
    private bool dtrAsserted;
    private bool rtsAsserted;
    private int connectedClients;
    private int boundPort;
    private bool started;
    private bool disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="TcpListenerSerialTransport"/> class.
    /// </summary>
    /// <param name="config">The card configuration. Listener keys are copied.</param>
    /// <param name="logger">Logger for bind, accept, and teardown diagnostics.</param>
    /// <param name="observeIncomingBreak">
    /// Whether IAC BRK posts an incoming break. The default ignores BRK.
    /// </param>
    public TcpListenerSerialTransport(
        PocketSerialConfig config,
        ILogger? logger = null,
        bool observeIncomingBreak = false)
    {
        ArgumentNullException.ThrowIfNull(config);
        this.logger = (logger ?? Logger.None).ForContext<TcpListenerSerialTransport>();
        PocketSerialConfig.PocketSerialTransportConfig transport = config.Transport
            ?? new PocketSerialConfig.PocketSerialTransportConfig();
        bindAddress = PocketSerialTcpSettings.ParseAddress(transport.Bind, this.logger);
        requestedPort = PocketSerialTcpSettings.ResolvePort(transport.Port, this.logger);
        telnetMode = PocketSerialTcpSettings.ResolveTelnetMode(transport.Mode, this.logger);
        stripNullAfterCr = PocketSerialTcpSettings.ResolveStripNullAfterCr(transport, telnetMode);
        stripLfAfterCr = transport.StripLfAfterCr ?? false;
        maxClients = transport.MaxClients is > 0 ? transport.MaxClients.Value : DefaultMaxClients;
        dtrHangup = transport.DtrHangup ?? true;
        honorRts = transport.HonorRts ?? true;
        this.observeIncomingBreak = observeIncomingBreak;
    }

    /// <inheritdoc />
    public string Kind => "tcp-listener";

    /// <summary>
    /// Gets the bound listen port after <see cref="Start"/>, or <c>0</c> when the listener is down.
    /// </summary>
    public int BoundPort => boundPort;

    /// <summary>
    /// Gets a value indicating whether a client session is currently attached.
    /// </summary>
    public bool HasClient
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
        try
        {
            var tcpListener = new TcpListener(bindAddress, requestedPort);
            tcpListener.Start();
            listener = tcpListener;
            boundPort = ((IPEndPoint)tcpListener.LocalEndpoint).Port;
            logger.Information(
                "PocketSerial TCP listener bound to {Bind}:{Port} in {Mode} mode.",
                bindAddress,
                boundPort,
                telnetMode ? "telnet" : "raw");
        }
        catch (SocketException ex)
        {
            logger.Error(
                ex,
                "PocketSerial TCP listener failed to bind {Bind}:{Port}.",
                bindAddress,
                requestedPort);
            boundPort = 0;
            return;
        }

        acceptThread = new Thread(AcceptLoop)
        {
            IsBackground = true,
            Name = "pocketserial-tcp-accept",
        };
        acceptThread.Start();
        SignalResume();
    }

    /// <inheritdoc />
    public void Stop()
    {
        ISerialTransportHost? currentHost;
        Action<bool>? handler;
        ClientSession? currentSession;
        lock (gate)
        {
            if (!started && listener is null && session is null)
            {
                host = null;
                return;
            }

            started = false;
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
        CloseListener();
        if (currentSession is not null)
        {
            CloseSession(currentSession, notifyDisconnect: false, reason: "stop");
        }

        JoinThread(ref acceptThread);
        RetireSessionWorkers();
        lifetime?.Dispose();
        lifetime = null;
        boundPort = 0;
        lock (gate)
        {
            connectedClients = 0;
        }

        logger.Information("PocketSerial TCP listener stopped.");
    }

    /// <inheritdoc />
    public void ApplyIdleLines()
    {
        // The card line-state policy owns modem-side idle lines for this transport.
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
        lock (gate)
        {
            dtrAsserted = asserted;
            current = session;
        }

        if (!asserted && dtrHangup && current is not null)
        {
            CloseSession(current, notifyDisconnect: true, reason: "dtr-hangup");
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

    private void AcceptLoop()
    {
        CancellationToken token = lifetime?.Token ?? CancellationToken.None;
        while (!token.IsCancellationRequested)
        {
            TcpListener? current = listener;
            if (current is null)
            {
                return;
            }

            TcpClient accepted;
            try
            {
                accepted = current.AcceptTcpClient();
            }
            catch (SocketException ex)
            {
                LogAcceptLoopEnded(ex, token);
                return;
            }
            catch (ObjectDisposedException ex)
            {
                LogAcceptLoopEnded(ex, token);
                return;
            }
            catch (InvalidOperationException ex)
            {
                LogAcceptLoopEnded(ex, token);
                return;
            }

            HandleAcceptedClient(accepted);
        }
    }

    private void HandleAcceptedClient(TcpClient accepted)
    {
        accepted.NoDelay = true;
        bool reject;
        lock (gate)
        {
            reject = !started
                || connectedClients >= maxClients
                || session is not null
                || (dtrHangup && !dtrAsserted);
        }

        if (reject)
        {
            logger.Information("PocketSerial TCP listener closed an extra inbound connection.");
            CloseSocket(accepted);
            return;
        }

        RetireSessionWorkers();

        ClientSession created;
        lock (gate)
        {
            if (!started || session is not null || connectedClients >= maxClients || (dtrHangup && !dtrAsserted))
            {
                CloseSocket(accepted);
                return;
            }

            CancellationTokenSource cancellation = lifetime is null
                ? new CancellationTokenSource()
                : CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            created = new ClientSession(accepted, cancellation, observeIncomingBreak, stripNullAfterCr, stripLfAfterCr);
            session = created;
            sessionUpPosted = false;
            deferredSessionDisconnect = false;
            connectedClients++;
            sessionAnnounceDone.Reset();
        }

        try
        {
            NotifyHostArrival();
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
            Name = "pocketserial-tcp-read",
        };
        created.WriteThread = new Thread(() => WriteLoop(created))
        {
            IsBackground = true,
            Name = "pocketserial-tcp-write",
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
                CloseSession(current, notifyDisconnect: true, reason: "read-failed");
                return;
            }
            catch (ObjectDisposedException)
            {
                CloseSession(current, notifyDisconnect: true, reason: "read-failed");
                return;
            }
            catch (SocketException)
            {
                CloseSession(current, notifyDisconnect: true, reason: "read-failed");
                return;
            }

            if (read <= 0)
            {
                CloseSession(current, notifyDisconnect: true, reason: "peer-closed");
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
                CloseSession(current, notifyDisconnect: true, reason: "write-failed");
                return;
            }
            catch (ObjectDisposedException)
            {
                CloseSession(current, notifyDisconnect: true, reason: "write-failed");
                return;
            }
            catch (SocketException)
            {
                CloseSession(current, notifyDisconnect: true, reason: "write-failed");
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
            CloseSession(current, notifyDisconnect: true, reason: "reply-queue-full");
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
                CloseSession(current, notifyDisconnect: true, reason: "peer-closed");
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

    private void CloseListener()
    {
        TcpListener? current = listener;
        listener = null;
        if (current is null)
        {
            return;
        }

        try
        {
            current.Stop();
        }
        catch (SocketException ex)
        {
            logger.Debug(ex, "PocketSerial TCP listener stop failed.");
        }
        catch (ObjectDisposedException ex)
        {
            logger.Debug(ex, "PocketSerial TCP listener stop failed.");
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
            announceDisconnect = closed && sessionUpPosted && notifyDisconnect;
            waitForAnnounce = closed && !sessionUpPosted && notifyDisconnect;
            if (closed)
            {
                session = null;
                if (waitForAnnounce)
                {
                    deferredSessionDisconnect = true;
                }

                if (connectedClients > 0)
                {
                    connectedClients--;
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

    private void NotifyHostArrival()
    {
        ISerialTransportHost? currentHost = host;
        if (currentHost is null)
        {
            return;
        }

        try
        {
            currentHost.NotifyInboundArrival();
            currentHost.NotifySessionUp();
        }
        catch (ObjectDisposedException)
        {
            // Teardown raced with accept.
        }
    }

    private void NotifyHostDisconnect()
    {
        try
        {
            host?.NotifyRemoteDisconnect();
        }
        catch (ObjectDisposedException)
        {
            // Teardown raced with disconnect.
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

    private void LogAcceptLoopEnded(Exception ex, CancellationToken token)
    {
        if (!token.IsCancellationRequested)
        {
            logger.Debug(ex, "PocketSerial TCP accept loop ended.");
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