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
public sealed class TcpListenerSerialTransport : ISerialTransport, ITcpSerialSessionOwner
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
    private const string TcpJoinWarning = "PocketSerial TCP thread {Name} did not exit promptly.";

    private readonly Lock gate = new();
    private readonly ILogger logger;
    private readonly IPAddress bindAddress;
    private readonly int requestedPort;
    private readonly bool telnetMode;
    private readonly int maxClients;
    private readonly bool dtrHangup;
    private readonly TcpSerialSessionManager sessions;
    private ISerialTransportHost? host;
    private TcpListener? listener;
    private Thread? acceptThread;
    private CancellationTokenSource? lifetime;
    private bool dtrAsserted;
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
        bool stripNullAfterCr = PocketSerialTcpSettings.ResolveStripNullAfterCr(transport, telnetMode);
        bool stripLfAfterCr = transport.StripLfAfterCr ?? false;
        maxClients = transport.MaxClients is > 0 ? transport.MaxClients.Value : DefaultMaxClients;
        dtrHangup = transport.DtrHangup ?? true;
        bool honorRts = transport.HonorRts ?? true;
        sessions = new TcpSerialSessionManager(
            gate,
            this,
            this.logger,
            telnetMode,
            honorRts,
            observeIncomingBreak,
            stripNullAfterCr,
            stripLfAfterCr,
            "pocketserial-tcp-read",
            "pocketserial-tcp-write",
            sessionInitiatedNotifyDisconnect: true);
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
                return sessions.Session is not null;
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
            sessions.Host = host;
            started = true;
        }

        sessions.Attach(host);
        lifetime = new CancellationTokenSource();
        sessions.Lifetime = lifetime;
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
        sessions.SignalResume();
    }

    /// <inheritdoc />
    public void Stop()
    {
        TcpSerialSession? currentSession;
        lock (gate)
        {
            if (!started && listener is null && sessions.Session is null)
            {
                host = null;
                sessions.Host = null;
                return;
            }

            started = false;
            host = null;
            sessions.Host = null;
            currentSession = sessions.Session;
        }

        sessions.Detach();

        lifetime?.Cancel();
        CloseListener();
        if (currentSession is not null)
        {
            sessions.CloseSession(currentSession, notifyDisconnect: false, reason: "stop");
        }

        TcpSerialSessionHelpers.JoinThread(acceptThread, logger, TcpJoinWarning);
        acceptThread = null;
        sessions.RetireSessionWorkers();
        lifetime?.Dispose();
        lifetime = null;
        sessions.Lifetime = null;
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
        return sessions.TryEnqueueTransmit(value);
    }

    /// <inheritdoc />
    public void SetDtr(bool asserted)
    {
        TcpSerialSession? current;
        lock (gate)
        {
            dtrAsserted = asserted;
            current = sessions.Session;
        }

        if (!asserted && dtrHangup && current is not null)
        {
            sessions.CloseSession(current, notifyDisconnect: true, reason: "dtr-hangup");
        }
    }

    /// <inheritdoc />
    public void SetRts(bool asserted) => sessions.SetRts(asserted);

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
        sessions.Dispose();
    }

    /// <inheritdoc />
    bool ITcpSerialSessionOwner.CanBeginSession()
        => started && connectedClients < maxClients && !(dtrHangup && !dtrAsserted);

    /// <inheritdoc />
    void ITcpSerialSessionOwner.OnSessionBeginning()
    {
    }

    /// <inheritdoc />
    void ITcpSerialSessionOwner.OnSessionBegan() => connectedClients++;

    /// <inheritdoc />
    void ITcpSerialSessionOwner.OnSessionClosed()
    {
        if (connectedClients > 0)
        {
            connectedClients--;
        }
    }

    /// <inheritdoc />
    void ITcpSerialSessionOwner.AnnounceSessionUp() => NotifyHostArrival();

    /// <inheritdoc />
    void ITcpSerialSessionOwner.AnnounceDisconnect() => NotifyHostDisconnect();

    /// <inheritdoc />
    bool ITcpSerialSessionOwner.ShouldAnnounceDisconnect(bool notifyDisconnect) => notifyDisconnect;

    /// <summary>
    /// Gets how many times the receive worker has entered its backpressure wait.
    /// </summary>
    /// <returns>The wait-entry count.</returns>
    internal int GetReceiveWaitCount() => sessions.ReceiveWaitCount;

    /// <summary>
    /// Gets the signal raised when the receive worker enters its backpressure wait.
    /// </summary>
    /// <returns>The wait-entered signal.</returns>
    internal ManualResetEventSlim GetReceiveWaitSignal() => sessions.ReceiveWaitSignal;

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
                || sessions.Session is not null
                || (dtrHangup && !dtrAsserted);
        }

        if (reject)
        {
            logger.Information("PocketSerial TCP listener closed an extra inbound connection.");
            TcpSerialSessionHelpers.CloseSocket(accepted);
            return;
        }

        sessions.BeginSession(accepted);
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

    private void LogAcceptLoopEnded(Exception ex, CancellationToken token)
    {
        if (!token.IsCancellationRequested)
        {
            logger.Debug(ex, "PocketSerial TCP accept loop ended.");
        }
    }
}