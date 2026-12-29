// <copyright file="HayesSerialTransport.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using System.Net;
using System.Net.Sockets;
using System.Text;

using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Devices.Interfaces;

using Serilog;
using Serilog.Core;

/// <summary>
/// Virtual Hayes-compatible PocketSerial modem on the transport boundary.
/// </summary>
/// <remarks>
/// The modem consumes AT commands while on-hook, emits result codes, and switches to data
/// mode after connect. Outbound data uses <see cref="TcpClientSerialTransport"/> as the byte
/// pipe. Inbound calls listen on <c>config.transport.listenPort</c>. RING cadence is 2 seconds
/// of emulated time. Modem state is per instance.
/// </remarks>
public sealed class HayesSerialTransport : ISerialTransport
{
    /// <summary>
    /// RING cadence in milliseconds of emulated time.
    /// </summary>
    public const int RingCadenceMs = 2000;

    private const int CommandLimit = 80;

    private readonly Lock gate = new();
    private readonly ILogger logger;
    private readonly IPAddress bindAddress;
    private readonly int listenPort;
    private readonly bool dtrHangup;
    private readonly Dictionary<string, string> dialTargets;
    private readonly TcpClientSerialTransport pipe;
    private readonly PipeHost pipeHost;
    private readonly StringBuilder command = new();
    private readonly Queue<byte> pendingGuestBytes = new();
    private bool flushingGuest;
    private bool flushGuestAgain;
    private ISerialTransportHost? host;
    private Action<bool>? backpressureHandler;
    private TcpListener? listener;
    private Thread? acceptThread;
    private CancellationTokenSource? lifetime;
    private TcpClient? ringingClient;
    private int boundPort;
    private bool started;
    private bool disposed;
    private bool dtrAsserted;
    private bool echo = true;
    private bool verbose = true;
    private bool quiet;
    private int s0;
    private bool online;
    private bool ringing;
    private int ringCount;
    private int ringGeneration;
    private bool sawA;

    /// <summary>
    /// Initializes a new instance of the <see cref="HayesSerialTransport"/> class.
    /// </summary>
    /// <param name="config">The card configuration. Hayes keys are copied.</param>
    /// <param name="logger">Logger for listen, dial, and teardown diagnostics.</param>
    public HayesSerialTransport(PocketSerialConfig config, ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        this.logger = (logger ?? Logger.None).ForContext<HayesSerialTransport>();
        PocketSerialConfig owned = config.Clone();
        PocketSerialConfig.PocketSerialTransportConfig transport = owned.Transport
            ?? new PocketSerialConfig.PocketSerialTransportConfig();
        bindAddress = PocketSerialTcpSettings.ParseAddress(transport.Bind, this.logger);
        listenPort = PocketSerialTcpSettings.ResolvePort(transport.ListenPort, this.logger);
        dtrHangup = transport.DtrHangup ?? true;
        dialTargets = transport.DialTargets is null
            ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, string>(transport.DialTargets, StringComparer.OrdinalIgnoreCase);
        PocketSerialConfig pipeConfig = owned.Clone();
        pipeConfig.Transport.DtrHangup = false;
        pipe = new TcpClientSerialTransport(
            pipeConfig,
            this.logger,
            observeIncomingBreak: false,
            notifySession: false,
            autoConnect: false);
        pipeHost = new PipeHost(this);
        pipe.SessionChanged += OnPipeSessionChanged;
        pipe.ConnectFailed += OnPipeConnectFailed;
    }

    /// <inheritdoc />
    public string Kind => "hayes";

    /// <summary>
    /// Gets the bound inbound listen port after <see cref="Start"/>, or <c>0</c> when down.
    /// </summary>
    public int BoundListenPort => boundPort;

    /// <summary>
    /// Gets a value indicating whether the modem is in data mode.
    /// </summary>
    public bool IsOnline
    {
        get
        {
            lock (gate)
            {
                return online;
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

        lifetime = new CancellationTokenSource();
        backpressureHandler = OnReceiveBackpressureChanged;
        host.ReceiveBackpressureChanged += backpressureHandler;
        pipe.Start(pipeHost);
        try
        {
            var tcpListener = new TcpListener(bindAddress, listenPort);
            tcpListener.Start();
            listener = tcpListener;
            boundPort = ((IPEndPoint)tcpListener.LocalEndpoint).Port;
            logger.Information(
                "PocketSerial Hayes modem listening on {Bind}:{Port}.",
                bindAddress,
                boundPort);
        }
        catch (SocketException ex)
        {
            logger.Error(
                ex,
                "PocketSerial Hayes modem failed to bind {Bind}:{Port}.",
                bindAddress,
                listenPort);
            boundPort = 0;
        }

        if (listener is not null)
        {
            acceptThread = new Thread(AcceptLoop)
            {
                IsBackground = true,
                Name = "pocketserial-hayes-accept",
            };
            acceptThread.Start();
        }

        ApplyCommandModeLines();
        SetProtection(true);
    }

    /// <inheritdoc />
    public void Stop()
    {
        ISerialTransportHost? currentHost;
        Action<bool>? handler;
        lock (gate)
        {
            started = false;
            currentHost = host;
            handler = backpressureHandler;
            backpressureHandler = null;
            host = null;
            pendingGuestBytes.Clear();
        }

        if (currentHost is not null && handler is not null)
        {
            currentHost.ReceiveBackpressureChanged -= handler;
        }

        lifetime?.Cancel();
        CloseListener();
        CloseRingingClient();
        pipe.Stop();
        JoinThread(ref acceptThread);
        lifetime?.Dispose();
        lifetime = null;
        boundPort = 0;
        logger.Information("PocketSerial Hayes modem stopped.");
    }

    /// <inheritdoc />
    public void ApplyIdleLines()
    {
        ResetModemState(hangup: true);
        ApplyCommandModeLines();
        SetProtection(true);
    }

    /// <inheritdoc />
    public bool TryEnqueueTransmit(byte value)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        bool isOnline;
        bool dtr;
        lock (gate)
        {
            isOnline = online;
            dtr = dtrAsserted;
        }

        if (!dtr)
        {
            return true;
        }

        if (isOnline)
        {
            return pipe.TryEnqueueTransmit(value);
        }

        AcceptCommandByte(value);
        return true;
    }

    /// <inheritdoc />
    public void SetDtr(bool asserted)
    {
        bool drop;
        lock (gate)
        {
            drop = dtrHangup && dtrAsserted && !asserted;
            dtrAsserted = asserted;
        }

        pipe.SetDtr(asserted);
        if (drop)
        {
            Hangup(emitNoCarrier: true, reason: "dtr-hangup");
        }
    }

    /// <inheritdoc />
    public void SetRts(bool asserted) => pipe.SetRts(asserted);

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
        pipe.SessionChanged -= OnPipeSessionChanged;
        pipe.ConnectFailed -= OnPipeConnectFailed;
        Stop();
        pipe.Dispose();
    }

    private static bool PeerClosed(TcpClient client)
    {
        try
        {
            Socket socket = client.Client;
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
                || online
                || ringing
                || ringingClient is not null
                || (dtrHangup && !dtrAsserted);
        }

        if (reject)
        {
            logger.Information("PocketSerial Hayes modem closed an extra inbound connection.");
            CloseSocket(accepted);
            return;
        }

        lock (gate)
        {
            ringingClient = accepted;
            ringing = true;
            ringCount = 0;
        }

        PostLines(dsr: false, dcd: false, ri: true);
        EmitRing();
    }

    private void EmitRing()
    {
        int generation;
        int autoAnswer;
        lock (gate)
        {
            if (!ringing)
            {
                return;
            }

            ringCount++;
            generation = ringGeneration;
            autoAnswer = s0;
        }

        EmitResult("RING", 2);
        if (autoAnswer > 0 && ringCount >= autoAnswer)
        {
            Answer();
            return;
        }

        ScheduleRingDelay(RingCadenceMs, () => OnRingCadence(generation));
        ScheduleRingDelay(50, () => OnRingWatch(generation));
    }

    private void OnRingCadence(int generation)
    {
        if (RetireRingingCallerIfClosed())
        {
            return;
        }

        lock (gate)
        {
            if (!ringing || generation != ringGeneration)
            {
                return;
            }
        }

        EmitRing();
    }

    private void OnRingWatch(int generation)
    {
        if (RetireRingingCallerIfClosed())
        {
            return;
        }

        lock (gate)
        {
            if (!ringing || generation != ringGeneration)
            {
                return;
            }
        }

        ScheduleRingDelay(50, () => OnRingWatch(generation));
    }

    private void ScheduleRingDelay(int milliseconds, Action callback)
    {
        try
        {
            host?.ScheduleEmulatedDelay(milliseconds, callback);
        }
        catch (ObjectDisposedException)
        {
            // Teardown raced with ring cadence scheduling.
        }
    }

    private bool RetireRingingCallerIfClosed()
    {
        TcpClient? current;
        lock (gate)
        {
            current = ringingClient;
        }

        if (current is null || !PeerClosed(current))
        {
            return false;
        }

        lock (gate)
        {
            ringGeneration++;
            ringing = false;
        }

        CloseRingingClient();
        ApplyCommandModeLines();
        NotifyHostDisconnect();
        return true;
    }

    private void AcceptCommandByte(byte value)
    {
        if (echo)
        {
            PostGuest(value);
        }

        if (value == 0x0A)
        {
            return;
        }

        if (value == 0x0D)
        {
            ExecuteCommandLine();
            return;
        }

        lock (gate)
        {
            if (command.Length >= CommandLimit)
            {
                command.Clear();
                sawA = false;
                return;
            }

            char ch = char.ToUpperInvariant((char)value);
            if (!sawA)
            {
                sawA = ch == 'A';
                return;
            }

            if (command.Length == 0 && ch == 'T')
            {
                command.Append(ch);
                return;
            }

            if (command.Length == 0)
            {
                sawA = ch == 'A';
                return;
            }

            command.Append(ch);
        }
    }

    private void ExecuteCommandLine()
    {
        string line;
        lock (gate)
        {
            line = command.ToString();
            command.Clear();
            sawA = false;
        }

        if (line.Length == 0 || line[0] != 'T')
        {
            return;
        }

        string body = line.Length == 1 ? string.Empty : line[1..];
        if (body.Length == 0)
        {
            EmitResult("OK", 0);
            return;
        }

        int index = 0;
        bool emitOk = true;
        while (index < body.Length)
        {
            if (body[index] == ' ')
            {
                index++;
                continue;
            }

            if (!TryExecuteOne(body, ref index, ref emitOk))
            {
                EmitResult("ERROR", 4);
                return;
            }
        }

        if (emitOk)
        {
            EmitResult("OK", 0);
        }
    }

    private bool TryExecuteOne(string body, ref int index, ref bool emitOk)
    {
        char op = body[index];
        switch (op)
        {
            case 'E':
                return TrySetFlag(body, ref index, on => echo = on);
            case 'V':
                return TrySetFlag(body, ref index, on => verbose = on);
            case 'Q':
                return TrySetFlag(body, ref index, on => quiet = on);
            case 'H':
                index++;
                if (index < body.Length && body[index] == '0')
                {
                    index++;
                }

                Hangup(emitNoCarrier: false, reason: "ath");
                return true;
            case 'A':
                index++;
                emitOk = false;
                Answer();
                return true;
            case 'D':
                emitOk = false;
                return TryDial(body, ref index);
            case 'S':
                return TrySetS0(body, ref index);
            case 'Z':
                index++;
                ResetModemState(hangup: true);
                ApplyCommandModeLines();
                NotifyHostDisconnect();
                return true;
            default:
                return false;
        }
    }

    private bool TrySetFlag(string body, ref int index, Action<bool> assign)
    {
        index++;
        if (index >= body.Length || (body[index] != '0' && body[index] != '1'))
        {
            return false;
        }

        assign(body[index] == '1');
        index++;
        return true;
    }

    private bool TryDial(string body, ref int index)
    {
        index++;
        if (index < body.Length && (body[index] == 'T' || body[index] == 'P'))
        {
            index++;
        }

        string target = body[index..].Trim();
        index = body.Length;
        if (!TryResolveDialTarget(target, out string hostName, out int port))
        {
            EmitResult("NO CARRIER", 3);
            return true;
        }

        lock (gate)
        {
            online = false;
        }

        pipe.Dial(hostName, port);
        return true;
    }

    private bool TrySetS0(string body, ref int index)
    {
        if (index + 3 >= body.Length
            || body[index] != 'S'
            || body[index + 1] != '0'
            || body[index + 2] != '=')
        {
            return false;
        }

        index += 3;
        int start = index;
        while (index < body.Length && char.IsDigit(body[index]))
        {
            index++;
        }

        if (start == index || !int.TryParse(body[start..index], out int value) || value < 0)
        {
            return false;
        }

        s0 = value;
        return true;
    }

    private bool TryResolveDialTarget(string target, out string hostName, out int port)
    {
        hostName = string.Empty;
        port = 0;
        if (string.IsNullOrWhiteSpace(target))
        {
            return false;
        }

        if (dialTargets.TryGetValue(target, out string? mapped)
            && PocketSerialTcpSettings.TryParseHostPort(mapped, out hostName, out port))
        {
            return true;
        }

        return PocketSerialTcpSettings.TryParseHostPort(target, out hostName, out port);
    }

    private void Answer()
    {
        TcpClient? accepted;
        lock (gate)
        {
            if (!ringing || ringingClient is null)
            {
                accepted = null;
            }
            else
            {
                accepted = ringingClient;
                ringingClient = null;
                ringing = false;
                ringGeneration++;
            }
        }

        if (accepted is null)
        {
            EmitResult("NO CARRIER", 3);
            return;
        }

        pipe.AttachAcceptedClient(accepted);
    }

    private void Hangup(bool emitNoCarrier, string reason)
    {
        bool wasOnline;
        bool wasRinging;
        lock (gate)
        {
            wasOnline = online;
            wasRinging = ringing;
            online = false;
            ringing = false;
            ringGeneration++;
        }

        CloseRingingClient();
        pipe.Hangup(reason);
        ApplyCommandModeLines();
        NotifyHostDisconnect();
        SetProtection(true);
        if (emitNoCarrier && (wasOnline || wasRinging))
        {
            EmitResult("NO CARRIER", 3);
        }
    }

    private void OnPipeSessionChanged(bool connected)
    {
        if (connected)
        {
            lock (gate)
            {
                online = true;
                ringing = false;
                ringGeneration++;
            }

            CloseRingingClient();
            PostLines(dsr: true, dcd: true, ri: false);
            NotifyHostSessionUp();
            SetProtection(false);
            EmitResult("CONNECT", 1);
            return;
        }

        bool wasOnline;
        lock (gate)
        {
            wasOnline = online;
            online = false;
        }

        if (!wasOnline)
        {
            return;
        }

        ApplyCommandModeLines();
        NotifyHostDisconnect();
        SetProtection(true);
        EmitResult("NO CARRIER", 3);
    }

    private void OnPipeConnectFailed()
    {
        ApplyCommandModeLines();
        NotifyHostDisconnect();
        EmitResult("NO CARRIER", 3);
    }

    private void ResetModemState(bool hangup)
    {
        echo = true;
        verbose = true;
        quiet = false;
        s0 = 0;
        command.Clear();
        sawA = false;
        if (hangup)
        {
            Hangup(emitNoCarrier: false, reason: "reset");
        }
    }

    private void ApplyCommandModeLines()
        => PostLines(dsr: false, dcd: false, ri: false);

    private void PostLines(bool dsr, bool dcd, bool ri)
    {
        try
        {
            host?.PostLines(new SerialLineState(dsr, dcd, Cts: true, Ri: ri));
        }
        catch (ObjectDisposedException)
        {
            // Teardown raced with a line update.
        }
    }

    private void SetProtection(bool enabled)
    {
        try
        {
            host?.SetCommandModeProtection(enabled);
        }
        catch (ObjectDisposedException)
        {
            // Teardown raced with a protection update.
        }
    }

    private void EmitResult(string verbal, int numeric)
    {
        if (quiet)
        {
            return;
        }

        string text = verbose ? $"\r\n{verbal}\r\n" : $"\r\n{numeric}\r";
        foreach (char ch in text)
        {
            PostGuest((byte)ch);
        }
    }

    private void PostGuest(byte value)
    {
        lock (gate)
        {
            pendingGuestBytes.Enqueue(value);
        }

        FlushGuestBytes();
    }

    private void FlushGuestBytes()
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

                while (TryPostNextGuestByte(currentHost))
                {
                    // TryPostNextGuestByte posts one accepted byte per iteration.
                }
            }
            while (ShouldRetryGuestFlush(currentHost));
        }
        finally
        {
            lock (gate)
            {
                flushingGuest = false;
            }
        }
    }

    private bool TryPostNextGuestByte(ISerialTransportHost currentHost)
    {
        byte value;
        lock (gate)
        {
            if (pendingGuestBytes.Count == 0 || !currentHost.ReceiveCanAccept)
            {
                return false;
            }

            value = pendingGuestBytes.Peek();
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
            if (pendingGuestBytes.Count > 0)
            {
                pendingGuestBytes.Dequeue();
            }
        }

        return true;
    }

    private bool ShouldRetryGuestFlush(ISerialTransportHost currentHost)
    {
        lock (gate)
        {
            return flushGuestAgain && pendingGuestBytes.Count > 0 && currentHost.ReceiveCanAccept;
        }
    }

    private void OnReceiveBackpressureChanged(bool canAccept)
    {
        if (canAccept)
        {
            FlushGuestBytes();
        }
    }

    private void NotifyHostSessionUp()
    {
        try
        {
            host?.NotifySessionUp();
        }
        catch (ObjectDisposedException)
        {
            // Teardown raced with session-up.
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
            logger.Debug(ex, "PocketSerial Hayes listener stop failed.");
        }
        catch (ObjectDisposedException ex)
        {
            logger.Debug(ex, "PocketSerial Hayes listener stop failed.");
        }
    }

    private void CloseRingingClient()
    {
        TcpClient? current;
        lock (gate)
        {
            current = ringingClient;
            ringingClient = null;
            ringing = false;
        }

        CloseSocket(current);
    }

    private void LogAcceptLoopEnded(Exception ex, CancellationToken token)
    {
        if (!token.IsCancellationRequested)
        {
            logger.Debug(ex, "PocketSerial Hayes accept loop ended.");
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
            logger.Warning("PocketSerial Hayes thread {Name} did not exit promptly.", current.Name);
        }
    }

    private sealed class PipeHost : ISerialTransportHost
    {
        private readonly HayesSerialTransport owner;
        private ISerialTransportHost? subscribedHost;

        public PipeHost(HayesSerialTransport owner)
        {
            this.owner = owner;
        }

        public event Action<bool>? ReceiveBackpressureChanged
        {
            add
            {
                subscribedHost = owner.host;
                subscribedHost?.ReceiveBackpressureChanged += value;
            }

            remove
            {
                subscribedHost?.ReceiveBackpressureChanged -= value;
                subscribedHost = null;
            }
        }

        public bool ReceiveCanAccept => owner.host?.ReceiveCanAccept ?? false;

        public bool PostReceive(byte value)
        {
            if (!owner.IsOnline)
            {
                return true;
            }

            return owner.host?.PostReceive(value) ?? false;
        }

        public bool PostReceive(byte value, bool parityError, bool framingError, bool breakCondition = false)
        {
            if (!owner.IsOnline)
            {
                return true;
            }

            return owner.host?.PostReceive(value, parityError, framingError, breakCondition) ?? false;
        }

        public void PostLines(SerialLineState lines)
        {
            // Hayes owns modem-side lines.
        }

        public void PostFarEndLines(bool farEndDtr, bool farEndRts)
        {
            // Hayes owns modem-side lines.
        }

        public void NotifyInboundArrival()
        {
            // Hayes owns arrival.
        }

        public void NotifySessionUp()
        {
            // Hayes owns session lines.
        }

        public void NotifyRemoteDisconnect()
        {
            // Hayes owns disconnect.
        }

        public void SetCommandModeProtection(bool enabled)
            => owner.SetProtection(enabled);

        public void ScheduleEmulatedDelay(int milliseconds, Action callback)
            => owner.host?.ScheduleEmulatedDelay(milliseconds, callback);
    }
}