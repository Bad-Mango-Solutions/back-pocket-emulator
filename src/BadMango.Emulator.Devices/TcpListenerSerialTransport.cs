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
    public const string DefaultBind = "127.0.0.1";

    /// <summary>
    /// Default listen port when the profile omits <c>transport.port</c>.
    /// </summary>
    public const int DefaultPort = 6502;

    private const int DefaultMaxClients = 1;
    private const int TransmitQueueLimit = 4096;
    private const int ReadBufferBytes = 512;
    private const byte TelnetSe = 240;
    private const byte TelnetNop = 241;
    private const byte TelnetBreak = 243;
    private const byte TelnetIp = 244;
    private const byte TelnetAo = 245;
    private const byte TelnetAyt = 246;
    private const byte TelnetEc = 247;
    private const byte TelnetEl = 248;
    private const byte TelnetGa = 249;
    private const byte TelnetSb = 250;
    private const byte TelnetWill = 251;
    private const byte TelnetWont = 252;
    private const byte TelnetDo = 253;
    private const byte TelnetDont = 254;
    private const byte TelnetIac = 255;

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
    private ISerialTransportHost? host;
    private TcpListener? listener;
    private ClientSession? session;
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
        bindAddress = ParseBind(transport.Bind, this.logger);
        requestedPort = ResolvePort(transport.Port, this.logger);
        telnetMode = ResolveTelnetMode(transport.Mode, this.logger);
        stripNullAfterCr = transport.StripNullAfterCr ?? telnetMode;
        stripLfAfterCr = transport.StripLfAfterCr ?? false;
        maxClients = transport.MaxClients is > 0 ? transport.MaxClients.Value : DefaultMaxClients;
        dtrHangup = transport.DtrHangup ?? true;
        honorRts = transport.HonorRts ?? true;
        this.observeIncomingBreak = observeIncomingBreak;
    }

    private enum TelnetParseState
    {
        Data,
        Iac,
        Negotiate,
        Subnegotiation,
        SubnegotiationIac,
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

            int needed = telnetMode && value == TelnetIac ? 2 : 1;
            if (current.TransmitQueue.Count + needed > TransmitQueueLimit)
            {
                return false;
            }

            if (telnetMode && value == TelnetIac)
            {
                current.TransmitQueue.Enqueue(TelnetIac);
                current.TransmitQueue.Enqueue(TelnetIac);
            }
            else
            {
                current.TransmitQueue.Enqueue(value);
            }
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
    }

    private static IPAddress ParseBind(string? bind, ILogger logger)
    {
        string value = string.IsNullOrWhiteSpace(bind) ? DefaultBind : bind.Trim();
        if (IPAddress.TryParse(value, out IPAddress? address))
        {
            return address;
        }

        logger.Warning(
            "PocketSerial TCP bind address {Bind} is invalid. Using {DefaultBind}.",
            value,
            DefaultBind);
        return IPAddress.Parse(DefaultBind);
    }

    private static int ResolvePort(int? port, ILogger logger)
    {
        if (port is null)
        {
            return DefaultPort;
        }

        if (port is >= 0 and <= 65535)
        {
            return port.Value;
        }

        logger.Warning(
            "PocketSerial TCP port {Port} is out of range. Using {DefaultPort}.",
            port,
            DefaultPort);
        return DefaultPort;
    }

    private static bool ResolveTelnetMode(string? mode, ILogger logger)
    {
        if (string.IsNullOrWhiteSpace(mode) || string.Equals(mode, "telnet", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.Equals(mode, "raw", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        logger.Warning("PocketSerial TCP mode {Mode} is unknown. Using telnet.", mode);
        return true;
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
            created = new ClientSession(accepted, cancellation);
            session = created;
            connectedClients++;
        }

        NotifyHostArrival();
        logger.Information("PocketSerial TCP client connected.");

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
                        && current.TransmitQueue.Peek() == TelnetIac)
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
            if (telnetMode)
            {
                DecodeTelnet(current, value, guest, replies, ref incomingBreak);
            }
            else
            {
                guest.Add(value);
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

        foreach (byte value in guest)
        {
            FilterAndQueue(current, value);
        }

        FlushPendingGuestBytes(current);
    }

    private void DecodeTelnet(
        ClientSession current,
        byte value,
        List<byte> guest,
        List<byte> replies,
        ref bool incomingBreak)
    {
        switch (current.TelnetState)
        {
            case TelnetParseState.Data:
                if (value == TelnetIac)
                {
                    current.TelnetState = TelnetParseState.Iac;
                    return;
                }

                guest.Add(value);
                return;
            case TelnetParseState.Iac:
                DecodeTelnetCommand(current, value, guest, replies, ref incomingBreak);
                return;
            case TelnetParseState.Negotiate:
                if (current.TelnetCommand == TelnetDo)
                {
                    replies.Add(TelnetIac);
                    replies.Add(TelnetWont);
                    replies.Add(value);
                }
                else if (current.TelnetCommand == TelnetWill)
                {
                    replies.Add(TelnetIac);
                    replies.Add(TelnetDont);
                    replies.Add(value);
                }

                current.TelnetState = TelnetParseState.Data;
                return;
            case TelnetParseState.Subnegotiation:
                if (value == TelnetIac)
                {
                    current.TelnetState = TelnetParseState.SubnegotiationIac;
                }

                return;
            default:
                current.TelnetState = value == TelnetSe
                    ? TelnetParseState.Data
                    : TelnetParseState.Subnegotiation;
                return;
        }
    }

    private void DecodeTelnetCommand(
        ClientSession current,
        byte value,
        List<byte> guest,
        List<byte> replies,
        ref bool incomingBreak)
    {
        switch (value)
        {
            case TelnetIac:
                guest.Add(TelnetIac);
                current.TelnetState = TelnetParseState.Data;
                return;
            case TelnetWill:
            case TelnetWont:
            case TelnetDo:
            case TelnetDont:
                current.TelnetCommand = value;
                current.TelnetState = TelnetParseState.Negotiate;
                return;
            case TelnetSb:
                current.TelnetState = TelnetParseState.Subnegotiation;
                return;
            case TelnetBreak:
                incomingBreak = observeIncomingBreak;
                current.TelnetState = TelnetParseState.Data;
                return;
            case TelnetSe:
            case TelnetNop:
            case TelnetIp:
            case TelnetAo:
            case TelnetAyt:
            case TelnetEc:
            case TelnetEl:
            case TelnetGa:
                current.TelnetState = TelnetParseState.Data;
                return;
            default:
                current.TelnetState = TelnetParseState.Data;
                return;
        }
    }

    private void FilterAndQueue(ClientSession current, byte value)
    {
        lock (gate)
        {
            if (!ReferenceEquals(session, current))
            {
                return;
            }

            if (current.PendingCr)
            {
                current.PendingCr = false;
                if ((stripNullAfterCr && value == 0x00) || (stripLfAfterCr && value == 0x0A))
                {
                    return;
                }
            }

            current.PendingGuestBytes.Enqueue(value);
            current.PendingCr = value == 0x0D;
        }
    }

    private void FlushPendingGuestBytes(ClientSession current)
    {
        ISerialTransportHost? currentHost = host;
        if (currentHost is null)
        {
            return;
        }

        while (true)
        {
            if (honorRts && !IsRtsAsserted())
            {
                return;
            }

            byte value;
            lock (gate)
            {
                if (!ReferenceEquals(session, current) || current.PendingGuestBytes.Count == 0)
                {
                    return;
                }

                if (!currentHost.ReceiveCanAccept)
                {
                    return;
                }

                value = current.PendingGuestBytes.Dequeue();
            }

            try
            {
                currentHost.PostReceive(value);
            }
            catch (ObjectDisposedException)
            {
                return;
            }
        }
    }

    private void EnqueueReplies(ClientSession current, List<byte> replies)
    {
        lock (gate)
        {
            if (!ReferenceEquals(session, current))
            {
                return;
            }

            foreach (byte value in replies)
            {
                current.TransmitQueue.Enqueue(value);
            }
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
        lock (gate)
        {
            closed = ReferenceEquals(session, current);
            if (closed)
            {
                session = null;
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
        if (notifyDisconnect)
        {
            NotifyHostDisconnect();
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
        public ClientSession(TcpClient client, CancellationTokenSource cancellation)
        {
            Client = client;
            Stream = client.GetStream();
            Cancellation = cancellation;
            Token = cancellation.Token;
        }

        public TcpClient Client { get; }

        public NetworkStream Stream { get; }

        public CancellationTokenSource Cancellation { get; }

        public CancellationToken Token { get; }

        public Queue<byte> PendingGuestBytes { get; } = new();

        public Queue<byte> TransmitQueue { get; } = new();

        public Thread? ReadThread { get; set; }

        public Thread? WriteThread { get; set; }

        public TelnetParseState TelnetState { get; set; }

        public byte TelnetCommand { get; set; }

        public bool PendingCr { get; set; }
    }
}