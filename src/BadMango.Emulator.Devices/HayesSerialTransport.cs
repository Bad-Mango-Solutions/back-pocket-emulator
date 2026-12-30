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
/// of emulated time. The <c>+++</c> escape uses S12 guard time on emulated time. Modem state
/// is per instance.
/// </remarks>
public sealed class HayesSerialTransport : ISerialTransport
{
    /// <summary>
    /// RING cadence in milliseconds of emulated time.
    /// </summary>
    public const int RingCadenceMs = 2000;

    private const int CommandLimit = 80;
    private const int DefaultGuestBaud = 9600;
    private const int DefaultS2 = 43;
    private const int DefaultS12 = 50;
    private const int EscapeGuardUnitMs = 20;
    private const int MinimumEscapeGuardMs = 20;
    private const string HayesJoinWarning = "PocketSerial Hayes thread {Name} did not exit promptly.";

    private readonly Lock gate = new();
    private readonly SerialReceiveBackpressure receiveBackpressure;
    private readonly ILogger logger;
    private readonly IPAddress bindAddress;
    private readonly int listenPort;
    private readonly bool dtrHangup;
    private readonly Dictionary<string, string> dialTargets;
    private readonly TcpClientSerialTransport pipe;
    private readonly PipeHost pipeHost;
    private readonly StringBuilder command = new();
    private readonly Queue<byte> pendingGuestBytes = new();
    private readonly Queue<byte> heldPeerBytes = new();
    private readonly int receiveBufferBytes;
    private ISerialTransportHost? host;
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
    private int resultLevel;
    private int s0;
    private int s2 = DefaultS2;
    private int s12 = DefaultS12;
    private int guestBaud = DefaultGuestBaud;
    private bool online;
    private bool onlineCommandMode;
    private bool offHook;
    private bool ringing;
    private int ringCount;
    private int ringGeneration;
    private int escapeCount;
    private int escapeGeneration;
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
        receiveBackpressure = new SerialReceiveBackpressure(gate);
        PocketSerialConfig owned = config.Clone();
        PocketSerialConfig.PocketSerialTransportConfig transport = owned.Transport
            ?? new PocketSerialConfig.PocketSerialTransportConfig();
        receiveBufferBytes = owned.ReceiveBufferBytes;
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
        receiveBackpressure.Attach(host, FlushGuestBytes);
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
        lock (gate)
        {
            started = false;
            host = null;
            pendingGuestBytes.Clear();
            heldPeerBytes.Clear();
            ClearOnlineCommandLocked();
        }

        receiveBackpressure.Detach();

        lifetime?.Cancel();
        CloseListener();
        CloseRingingClient();
        pipe.Stop();
        TcpSerialSessionHelpers.JoinThread(acceptThread, logger, HayesJoinWarning);
        acceptThread = null;
        lifetime?.Dispose();
        lifetime = null;
        boundPort = 0;
        logger.Information("PocketSerial Hayes modem stopped.");
    }

    /// <inheritdoc />
    public void ApplyIdleLines()
    {
        ResetModemState(hangup: true);
        pipe.ApplyIdleLines();
        ApplyCommandModeLines();
        SetProtection(true);
    }

    /// <inheritdoc />
    public bool TryEnqueueTransmit(byte value)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        bool isOnline;
        bool commandMode;
        bool dtr;
        lock (gate)
        {
            isOnline = online;
            commandMode = onlineCommandMode;
            dtr = dtrAsserted;
        }

        if (!dtr)
        {
            return true;
        }

        if (isOnline && !commandMode)
        {
            bool accepted = pipe.TryEnqueueTransmit(value);
            if (accepted)
            {
                ObserveEscapeByte(value);
            }

            return accepted;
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
    public void SetGuestFraming(PocketSerialGuestFraming framing)
    {
        if (framing.BaudRate <= 0)
        {
            return;
        }

        int baud = (int)Math.Round(framing.BaudRate, MidpointRounding.AwayFromZero);
        lock (gate)
        {
            guestBaud = baud;
        }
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
        receiveBackpressure.Dispose();
    }

    /// <summary>
    /// Joins the outbound connect thread for up to <paramref name="timeout"/>.
    /// </summary>
    /// <param name="timeout">The join ceiling.</param>
    /// <returns><see langword="true"/> when the connect thread has ended.</returns>
    internal bool JoinDialThread(TimeSpan timeout) => pipe.JoinConnectThread(timeout);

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
                || offHook
                || (dtrHangup && !dtrAsserted);
            if (!reject)
            {
                ringingClient = accepted;
                ringing = true;
                ringCount = 0;
            }
        }

        if (reject)
        {
            logger.Information("PocketSerial Hayes modem closed an extra inbound connection.");
            TcpSerialSessionHelpers.CloseSocket(accepted);
            return;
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

        ScheduleDelay(RingCadenceMs, () => OnRingCadence(generation));
        ScheduleDelay(50, () => OnRingWatch(generation));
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

        ScheduleDelay(50, () => OnRingWatch(generation));
    }

    private void ScheduleDelay(int milliseconds, Action callback)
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

        if (current is null || !TcpSerialSessionHelpers.PeerClosed(current))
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
                return TryHook(body, ref index);
            case 'A':
                index++;
                if (IsOnlineCommandMode())
                {
                    return false;
                }

                emitOk = false;
                Answer();
                return true;
            case 'D':
                if (IsOnlineCommandMode())
                {
                    return false;
                }

                emitOk = false;
                return TryDial(body, ref index);
            case 'S':
                return TrySetSRegister(body, ref index);
            case 'Z':
                return TryReset(body, ref index);
            case 'X':
                return TrySetResultLevel(body, ref index);
            case 'M':
                return TryIgnoreSpeaker(body, ref index);
            case 'O':
                return TryReturnOnline(body, ref index, ref emitOk);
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

    private bool TryHook(string body, ref int index)
    {
        if (!TryReadOptionalDigit(body, ref index, maximum: 1, out int digit))
        {
            return false;
        }

        if (digit == 1)
        {
            lock (gate)
            {
                if (onlineCommandMode)
                {
                    return false;
                }

                offHook = true;
            }

            return true;
        }

        lock (gate)
        {
            offHook = false;
        }

        Hangup(emitNoCarrier: false, reason: "ath");
        return true;
    }

    private bool TryReset(string body, ref int index)
    {
        if (!TryReadOptionalDigit(body, ref index, maximum: 0, out _))
        {
            return false;
        }

        ResetModemState(hangup: true);
        ApplyCommandModeLines();
        NotifyHostDisconnect();
        return true;
    }

    private bool TrySetResultLevel(string body, ref int index)
    {
        if (!TryReadOptionalDigit(body, ref index, maximum: 4, out int digit))
        {
            return false;
        }

        lock (gate)
        {
            resultLevel = digit;
        }

        return true;
    }

    private bool TryIgnoreSpeaker(string body, ref int index)
        => TryReadOptionalDigit(body, ref index, maximum: 3, out _);

    private bool TryReturnOnline(string body, ref int index, ref bool emitOk)
    {
        if (!TryReadOptionalDigit(body, ref index, maximum: 0, out _))
        {
            return false;
        }

        bool commandMode;
        bool isOnline;
        lock (gate)
        {
            commandMode = onlineCommandMode;
            isOnline = online;
        }

        emitOk = false;
        if (commandMode)
        {
            LeaveOnlineCommandMode();
            return true;
        }

        if (!isOnline)
        {
            EmitResult("NO CARRIER", 3);
            return true;
        }

        return false;
    }

    private bool TrySetSRegister(string body, ref int index)
    {
        if (body[index] != 'S')
        {
            return false;
        }

        index++;
        int registerStart = index;
        while (index < body.Length && char.IsDigit(body[index]))
        {
            index++;
        }

        if (registerStart == index
            || !int.TryParse(body[registerStart..index], out int register)
            || index >= body.Length
            || body[index] != '=')
        {
            return false;
        }

        index++;
        int valueStart = index;
        while (index < body.Length && char.IsDigit(body[index]))
        {
            index++;
        }

        if (valueStart == index
            || !int.TryParse(body[valueStart..index], out int value)
            || value > 255)
        {
            return false;
        }

        switch (register)
        {
            case 0:
                s0 = value;
                return true;
            case 2:
                lock (gate)
                {
                    s2 = value;
                }

                return true;
            case 3:
            case 7:
            case 9:
                return true;
            case 12:
                lock (gate)
                {
                    s12 = value;
                }

                return true;
            default:
                return false;
        }
    }

    private bool TryReadOptionalDigit(string body, ref int index, int maximum, out int digit)
    {
        index++;
        digit = 0;
        if (index >= body.Length || !char.IsDigit(body[index]))
        {
            return true;
        }

        digit = body[index] - '0';
        index++;
        return digit <= maximum;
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
            heldPeerBytes.Clear();
            ClearOnlineCommandLocked();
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
            EmitConnectResult();
            return;
        }

        bool wasOnline;
        lock (gate)
        {
            wasOnline = online;
            online = false;
            heldPeerBytes.Clear();
            ClearOnlineCommandLocked();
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
        lock (gate)
        {
            resultLevel = 0;
            s2 = DefaultS2;
            s12 = DefaultS12;
            offHook = false;
            heldPeerBytes.Clear();
            ClearOnlineCommandLocked();
        }

        if (hangup)
        {
            Hangup(emitNoCarrier: false, reason: "reset");
        }
    }

    private void ObserveEscapeByte(byte value)
    {
        int delayMs;
        int generation;
        lock (gate)
        {
            if (!online || onlineCommandMode || s2 > 127)
            {
                return;
            }

            if (value != (byte)s2)
            {
                if (escapeCount > 0)
                {
                    escapeGeneration++;
                }

                escapeCount = 0;
                return;
            }

            if (escapeCount < 3)
            {
                escapeCount++;
                if (escapeCount < 3)
                {
                    return;
                }
            }
            else
            {
                escapeGeneration++;
            }

            generation = escapeGeneration;
            delayMs = Math.Max(MinimumEscapeGuardMs, s12 * EscapeGuardUnitMs);
        }

        ScheduleDelay(delayMs, () => OnEscapeGuard(generation));
    }

    private void OnEscapeGuard(int generation)
    {
        lock (gate)
        {
            if (generation != escapeGeneration
                || !online
                || !started
                || onlineCommandMode)
            {
                return;
            }

            onlineCommandMode = true;
            escapeCount = 0;
            command.Clear();
            sawA = false;
        }

        SetProtection(true);
        EmitResult("OK", 0);
    }

    private void LeaveOnlineCommandMode()
    {
        lock (gate)
        {
            ClearOnlineCommandLocked();
            EnqueueConnectResultLocked();
            while (heldPeerBytes.Count > 0)
            {
                pendingGuestBytes.Enqueue(heldPeerBytes.Dequeue());
            }
        }

        SetProtection(false);
        FlushGuestBytes();
        NotifyPipeReceiveReady();
    }

    private void NotifyPipeReceiveReady()
    {
        Action<bool>? subscriber = pipeHost.ReceiveBackpressureSubscriber;
        subscriber?.Invoke(pipeHost.ReceiveCanAccept);
    }

    private void ClearOnlineCommandLocked()
    {
        onlineCommandMode = false;
        escapeCount = 0;
        escapeGeneration++;
    }

    private void EnqueueConnectResultLocked()
    {
        if (quiet)
        {
            return;
        }

        string verbal = resultLevel >= 1 && guestBaud > 300 ? $"CONNECT {guestBaud}" : "CONNECT";
        string text = verbose ? $"\r\n{verbal}\r\n" : "\r\n1\r";
        foreach (char ch in text)
        {
            pendingGuestBytes.Enqueue((byte)ch);
        }
    }

    private void EmitConnectResult()
    {
        int level;
        int baud;
        lock (gate)
        {
            level = resultLevel;
            baud = guestBaud;
        }

        string verbal = level >= 1 && baud > 300 ? $"CONNECT {baud}" : "CONNECT";
        EmitResult(verbal, 1);
    }

    private bool IsOnlineCommandMode()
    {
        lock (gate)
        {
            return onlineCommandMode;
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
        lock (gate)
        {
            foreach (char ch in text)
            {
                pendingGuestBytes.Enqueue((byte)ch);
            }
        }

        FlushGuestBytes();
    }

    private bool PostPipeReceive(
        byte value,
        bool parityError,
        bool framingError,
        bool breakCondition,
        bool withFlags)
    {
        bool queued;
        bool isOnline;
        ISerialTransportHost? currentHost;
        lock (gate)
        {
            if (onlineCommandMode)
            {
                if (heldPeerBytes.Count >= receiveBufferBytes)
                {
                    return false;
                }

                heldPeerBytes.Enqueue(value);
                return true;
            }

            isOnline = online;
            currentHost = host;
            queued = pendingGuestBytes.Count > 0;
            if (isOnline && queued)
            {
                pendingGuestBytes.Enqueue(value);
            }
        }

        if (!isOnline)
        {
            return true;
        }

        if (queued)
        {
            FlushGuestBytes();
            return true;
        }

        if (currentHost is null)
        {
            return false;
        }

        return withFlags
            ? currentHost.PostReceive(value, parityError, framingError, breakCondition)
            : currentHost.PostReceive(value);
    }

    private bool PipeReceiveCanAccept()
    {
        bool commandMode;
        int pending;
        int held;
        ISerialTransportHost? currentHost;
        lock (gate)
        {
            commandMode = onlineCommandMode;
            pending = pendingGuestBytes.Count;
            held = heldPeerBytes.Count;
            currentHost = host;
        }

        if (commandMode)
        {
            return held < receiveBufferBytes;
        }

        if (pending > 0)
        {
            return pending < receiveBufferBytes;
        }

        return currentHost?.ReceiveCanAccept ?? false;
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

        receiveBackpressure.Flush(
            () => TryPostNextGuestByte(currentHost),
            () => ShouldRetryGuestFlush(currentHost));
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
            return pendingGuestBytes.Count > 0 && currentHost.ReceiveCanAccept;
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

        TcpSerialSessionHelpers.CloseSocket(current);
    }

    private void LogAcceptLoopEnded(Exception ex, CancellationToken token)
    {
        if (!token.IsCancellationRequested)
        {
            logger.Debug(ex, "PocketSerial Hayes accept loop ended.");
        }
    }

    private sealed class PipeHost : ISerialTransportHost
    {
        private readonly HayesSerialTransport owner;
        private ISerialTransportHost? subscribedHost;
        private Action<bool>? receiveBackpressureSubscriber;

        public PipeHost(HayesSerialTransport owner)
        {
            this.owner = owner;
        }

        public event Action<bool>? ReceiveBackpressureChanged
        {
            add
            {
                receiveBackpressureSubscriber = value;
                subscribedHost = owner.host;
                subscribedHost?.ReceiveBackpressureChanged += value;
            }

            remove
            {
                subscribedHost?.ReceiveBackpressureChanged -= value;
                subscribedHost = null;
                receiveBackpressureSubscriber = null;
            }
        }

        public Action<bool>? ReceiveBackpressureSubscriber => receiveBackpressureSubscriber;

        public bool ReceiveCanAccept => owner.PipeReceiveCanAccept();

        public bool PostReceive(byte value)
            => owner.PostPipeReceive(value, parityError: false, framingError: false, breakCondition: false, withFlags: false);

        public bool PostReceive(byte value, bool parityError, bool framingError, bool breakCondition = false)
            => owner.PostPipeReceive(value, parityError, framingError, breakCondition, withFlags: true);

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