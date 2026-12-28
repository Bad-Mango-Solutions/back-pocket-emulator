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
    private readonly Queue<byte> pendingGuestBytes = new();
    private readonly Queue<byte> transmitQueue = new();
    private readonly ManualResetEventSlim resumeEvent = new(false);
    private ISerialTransportHost? host;
    private TcpListener? listener;
    private TcpClient? client;
    private NetworkStream? stream;
    private Thread? acceptThread;
    private Thread? readThread;
    private Thread? writeThread;
    private CancellationTokenSource? lifetime;
    private Action<bool>? backpressureHandler;
    private TelnetParseState telnetState;
    private byte telnetCommand;
    private bool pendingCr;
    private bool dtrAsserted;
    private bool rtsAsserted;
    private bool sessionActive;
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
                return sessionActive;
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
        lock (gate)
        {
            if (!started && listener is null && client is null)
            {
                host = null;
                return;
            }

            started = false;
            currentHost = host;
            handler = backpressureHandler;
            backpressureHandler = null;
            host = null;
        }

        if (currentHost is not null && handler is not null)
        {
            currentHost.ReceiveBackpressureChanged -= handler;
        }

        lifetime?.Cancel();
        CloseListener();
        CloseClient(notifyDisconnect: false, reason: "stop");
        JoinThread(ref acceptThread);
        JoinThread(ref readThread);
        JoinThread(ref writeThread);
        lifetime?.Dispose();
        lifetime = null;
        boundPort = 0;
        lock (gate)
        {
            pendingGuestBytes.Clear();
            transmitQueue.Clear();
            pendingCr = false;
            telnetState = TelnetParseState.Data;
            sessionActive = false;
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
            if (!sessionActive || stream is null)
            {
                return true;
            }

            int needed = telnetMode && value == TelnetIac ? 2 : 1;
            if (transmitQueue.Count + needed > TransmitQueueLimit)
            {
                return false;
            }

            if (telnetMode && value == TelnetIac)
            {
                transmitQueue.Enqueue(TelnetIac);
                transmitQueue.Enqueue(TelnetIac);
            }
            else
            {
                transmitQueue.Enqueue(value);
            }
        }

        SignalResume();
        return true;
    }

    /// <inheritdoc />
    public void SetDtr(bool asserted)
    {
        lock (gate)
        {
            dtrAsserted = asserted;
        }

        if (!asserted && dtrHangup)
        {
            CloseClient(notifyDisconnect: true, reason: "dtr-hangup");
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
                || sessionActive
                || (dtrHangup && !dtrAsserted);
            if (!reject)
            {
                connectedClients++;
                sessionActive = true;
                client = accepted;
                stream = accepted.GetStream();
                pendingCr = false;
                telnetState = TelnetParseState.Data;
                pendingGuestBytes.Clear();
                transmitQueue.Clear();
            }
        }

        if (reject)
        {
            logger.Information("PocketSerial TCP listener closed an extra inbound connection.");
            CloseSocket(accepted);
            return;
        }

        NotifyHostArrival();
        logger.Information("PocketSerial TCP client connected.");

        JoinThread(ref readThread);
        JoinThread(ref writeThread);
        readThread = new Thread(ReadLoop)
        {
            IsBackground = true,
            Name = "pocketserial-tcp-read",
        };
        writeThread = new Thread(WriteLoop)
        {
            IsBackground = true,
            Name = "pocketserial-tcp-write",
        };
        readThread.Start();
        writeThread.Start();
        SignalResume();
    }

    private void ReadLoop()
    {
        byte[] buffer = new byte[ReadBufferBytes];
        CancellationToken token = lifetime?.Token ?? CancellationToken.None;
        while (!token.IsCancellationRequested)
        {
            if (!WaitUntilReadable(token))
            {
                return;
            }

            NetworkStream? currentStream;
            lock (gate)
            {
                currentStream = stream;
            }

            if (currentStream is null)
            {
                return;
            }

            int read;
            try
            {
                read = currentStream.Read(buffer, 0, buffer.Length);
            }
            catch (IOException)
            {
                CloseClient(notifyDisconnect: true, reason: "read-failed");
                return;
            }
            catch (ObjectDisposedException)
            {
                CloseClient(notifyDisconnect: true, reason: "read-failed");
                return;
            }
            catch (SocketException)
            {
                CloseClient(notifyDisconnect: true, reason: "read-failed");
                return;
            }

            if (read <= 0)
            {
                CloseClient(notifyDisconnect: true, reason: "peer-closed");
                return;
            }

            ProcessInbound(buffer.AsSpan(0, read));
        }
    }

    private void WriteLoop()
    {
        CancellationToken token = lifetime?.Token ?? CancellationToken.None;
        byte[] chunk = new byte[ReadBufferBytes];
        while (!token.IsCancellationRequested)
        {
            int count = 0;
            NetworkStream? currentStream;
            lock (gate)
            {
                currentStream = stream;
                while (count < chunk.Length && transmitQueue.Count > 0)
                {
                    chunk[count++] = transmitQueue.Dequeue();
                }
            }

            if (currentStream is null)
            {
                return;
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
                    currentStream.Write(chunk, 0, count);
                }
            }
            catch (IOException)
            {
                CloseClient(notifyDisconnect: true, reason: "write-failed");
                return;
            }
            catch (ObjectDisposedException)
            {
                CloseClient(notifyDisconnect: true, reason: "write-failed");
                return;
            }
            catch (SocketException)
            {
                CloseClient(notifyDisconnect: true, reason: "write-failed");
                return;
            }
        }
    }

    private void ProcessInbound(ReadOnlySpan<byte> buffer)
    {
        List<byte> replies = [];
        List<byte> guest = [];
        bool incomingBreak = false;
        foreach (byte value in buffer)
        {
            if (telnetMode)
            {
                DecodeTelnet(value, guest, replies, ref incomingBreak);
            }
            else
            {
                guest.Add(value);
            }
        }

        if (replies.Count > 0)
        {
            WriteReplies(replies);
        }

        if (incomingBreak)
        {
            PostBreakToHost();
        }

        foreach (byte value in guest)
        {
            FilterAndQueue(value);
        }

        FlushPendingGuestBytes();
    }

    private void DecodeTelnet(byte value, List<byte> guest, List<byte> replies, ref bool incomingBreak)
    {
        switch (telnetState)
        {
            case TelnetParseState.Data:
                if (value == TelnetIac)
                {
                    telnetState = TelnetParseState.Iac;
                    return;
                }

                guest.Add(value);
                return;
            case TelnetParseState.Iac:
                DecodeTelnetCommand(value, guest, replies, ref incomingBreak);
                return;
            case TelnetParseState.Negotiate:
                if (telnetCommand == TelnetDo)
                {
                    replies.Add(TelnetIac);
                    replies.Add(TelnetWont);
                    replies.Add(value);
                }
                else if (telnetCommand == TelnetWill)
                {
                    replies.Add(TelnetIac);
                    replies.Add(TelnetDont);
                    replies.Add(value);
                }

                telnetState = TelnetParseState.Data;
                return;
            case TelnetParseState.Subnegotiation:
                if (value == TelnetIac)
                {
                    telnetState = TelnetParseState.SubnegotiationIac;
                }

                return;
            default:
                telnetState = value == TelnetSe
                    ? TelnetParseState.Data
                    : value == TelnetIac
                        ? TelnetParseState.Subnegotiation
                        : TelnetParseState.Subnegotiation;
                return;
        }
    }

    private void DecodeTelnetCommand(byte value, List<byte> guest, List<byte> replies, ref bool incomingBreak)
    {
        switch (value)
        {
            case TelnetIac:
                guest.Add(TelnetIac);
                telnetState = TelnetParseState.Data;
                return;
            case TelnetWill:
            case TelnetWont:
            case TelnetDo:
            case TelnetDont:
                telnetCommand = value;
                telnetState = TelnetParseState.Negotiate;
                return;
            case TelnetSb:
                telnetState = TelnetParseState.Subnegotiation;
                return;
            case TelnetBreak:
                incomingBreak = observeIncomingBreak;
                telnetState = TelnetParseState.Data;
                return;
            case TelnetSe:
            case TelnetNop:
            case TelnetIp:
            case TelnetAo:
            case TelnetAyt:
            case TelnetEc:
            case TelnetEl:
            case TelnetGa:
                telnetState = TelnetParseState.Data;
                return;
            default:
                telnetState = TelnetParseState.Data;
                return;
        }
    }

    private void FilterAndQueue(byte value)
    {
        lock (gate)
        {
            if (pendingCr)
            {
                pendingCr = false;
                if ((stripNullAfterCr && value == 0x00) || (stripLfAfterCr && value == 0x0A))
                {
                    return;
                }
            }

            pendingGuestBytes.Enqueue(value);
            pendingCr = value == 0x0D;
        }
    }

    private void FlushPendingGuestBytes()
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
                if (pendingGuestBytes.Count == 0)
                {
                    return;
                }

                if (!currentHost.ReceiveCanAccept)
                {
                    return;
                }

                value = pendingGuestBytes.Dequeue();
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

    private void WriteReplies(List<byte> replies)
    {
        NetworkStream? currentStream;
        lock (gate)
        {
            currentStream = stream;
        }

        if (currentStream is null)
        {
            return;
        }

        try
        {
            lock (writeGate)
            {
                currentStream.Write(replies.ToArray(), 0, replies.Count);
            }
        }
        catch (IOException ex)
        {
            logger.Debug(ex, "PocketSerial TCP telnet reply write failed.");
            CloseClient(notifyDisconnect: true, reason: "reply-failed");
        }
        catch (ObjectDisposedException ex)
        {
            logger.Debug(ex, "PocketSerial TCP telnet reply write failed.");
            CloseClient(notifyDisconnect: true, reason: "reply-failed");
        }
        catch (SocketException ex)
        {
            logger.Debug(ex, "PocketSerial TCP telnet reply write failed.");
            CloseClient(notifyDisconnect: true, reason: "reply-failed");
        }
    }

    private bool WaitUntilReadable(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            FlushPendingGuestBytes();
            if (CanReadSocket())
            {
                return true;
            }

            WaitForSignal(token);
        }

        return false;
    }

    private bool CanReadSocket()
    {
        ISerialTransportHost? currentHost = host;
        if (currentHost is null || !sessionActive)
        {
            return false;
        }

        if (honorRts && !IsRtsAsserted())
        {
            return false;
        }

        lock (gate)
        {
            if (pendingGuestBytes.Count > 0)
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

    private void CloseClient(bool notifyDisconnect, string reason)
    {
        TcpClient? closing;
        bool wasActive;
        lock (gate)
        {
            wasActive = sessionActive;
            sessionActive = false;
            closing = client;
            client = null;
            stream = null;
            if (wasActive && connectedClients > 0)
            {
                connectedClients--;
            }

            pendingGuestBytes.Clear();
            transmitQueue.Clear();
            pendingCr = false;
            telnetState = TelnetParseState.Data;
        }

        CloseSocket(closing);
        SignalResume();
        if (wasActive)
        {
            logger.Information("PocketSerial TCP client closed ({Reason}).", reason);
            if (notifyDisconnect)
            {
                NotifyHostDisconnect();
            }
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
}