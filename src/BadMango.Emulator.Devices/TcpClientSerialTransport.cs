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
public sealed class TcpClientSerialTransport : ISerialTransport, ITcpSerialSessionOwner
{
    private const string TcpJoinWarning = "PocketSerial TCP thread {Name} did not exit promptly.";

    private readonly Lock gate = new();
    private readonly ILogger logger;
    private readonly string remoteHost;
    private readonly int remotePort;
    private readonly bool dtrHangup;
    private readonly bool notifySession;
    private readonly bool autoConnect;
    private readonly TcpSerialSessionManager sessions;
    private string? dialHost;
    private int dialPort;
    private int connectGeneration;
    private CancellationTokenSource? connectCancellation;
    private TcpClient? pendingConnectClient;
    private ISerialTransportHost? host;
    private Thread? connectThread;
    private CancellationTokenSource? lifetime;
    private bool dtrAsserted;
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
        bool telnetMode = PocketSerialTcpSettings.ResolveTelnetMode(transport.Mode, this.logger);
        bool stripNullAfterCr = PocketSerialTcpSettings.ResolveStripNullAfterCr(transport, telnetMode);
        bool stripLfAfterCr = PocketSerialTcpSettings.ResolveStripLfAfterCr(transport, telnetMode);
        dtrHangup = transport.DtrHangup ?? true;
        bool honorRts = transport.HonorRts ?? true;
        this.notifySession = notifySession;
        this.autoConnect = autoConnect;
        sessions = new TcpSerialSessionManager(
            gate,
            this,
            this.logger,
            telnetMode,
            honorRts,
            observeIncomingBreak,
            stripNullAfterCr,
            stripLfAfterCr,
            "pocketserial-tcp-client-read",
            "pocketserial-tcp-client-write",
            notifySession);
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
        sessions.SignalResume();
        if (autoConnect && (!dtrHangup || dtrAsserted))
        {
            RequestConnect();
        }
    }

    /// <inheritdoc />
    public void Stop()
    {
        TcpSerialSession? currentSession;
        lock (gate)
        {
            if (!started && sessions.Session is null)
            {
                host = null;
                sessions.Host = null;
                return;
            }

            started = false;
            connectRequested = false;
            connectGeneration++;
            host = null;
            sessions.Host = null;
            currentSession = sessions.Session;
        }

        sessions.Detach();

        lifetime?.Cancel();
        CancelConnectAttempt();
        if (currentSession is not null)
        {
            sessions.CloseSession(currentSession, notifyDisconnect: false, reason: "stop");
        }

        TcpSerialSessionHelpers.JoinThread(connectThread, logger, TcpJoinWarning);
        connectThread = null;
        sessions.RetireSessionWorkers();
        lifetime?.Dispose();
        lifetime = null;
        sessions.Lifetime = null;
        logger.Information("PocketSerial TCP client stopped.");
    }

    /// <inheritdoc />
    public void ApplyIdleLines()
    {
        sessions.ResetRtsGate();
        TcpSerialSession? current;
        lock (gate)
        {
            current = sessions.Session;
            connectRequested = false;
        }

        CancelConnectAttempt();
        if (current is not null)
        {
            sessions.CloseSession(current, notifyDisconnect: notifySession, reason: "idle");
        }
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
        bool shouldConnect;
        lock (gate)
        {
            bool rose = asserted && !dtrAsserted;
            dtrAsserted = asserted;
            current = sessions.Session;
            shouldConnect = autoConnect && started && asserted && (rose || !dtrHangup) && current is null;
        }

        if (!asserted && dtrHangup && current is not null)
        {
            sessions.CloseSession(current, notifyDisconnect: notifySession, reason: "dtr-hangup");
            return;
        }

        if (shouldConnect)
        {
            RequestConnect();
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
        => started && !(dtrHangup && !dtrAsserted && notifySession);

    /// <inheritdoc />
    void ITcpSerialSessionOwner.OnSessionBeginning() => connectRequested = false;

    /// <inheritdoc />
    void ITcpSerialSessionOwner.OnSessionBegan()
    {
    }

    /// <inheritdoc />
    void ITcpSerialSessionOwner.OnSessionClosed()
    {
    }

    /// <inheritdoc />
    void ITcpSerialSessionOwner.AnnounceSessionUp() => NotifyHostSessionUp();

    /// <inheritdoc />
    void ITcpSerialSessionOwner.AnnounceDisconnect() => NotifyHostDisconnect();

    /// <inheritdoc />
    bool ITcpSerialSessionOwner.ShouldAnnounceDisconnect(bool notifyDisconnect)
        => notifyDisconnect || !notifySession;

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
        sessions.BeginSession(accepted);
    }

    /// <summary>
    /// Closes the current data connection without stopping the transport.
    /// </summary>
    /// <param name="reason">The close reason logged for diagnostics.</param>
    internal void Hangup(string reason)
    {
        TcpSerialSession? current;
        lock (gate)
        {
            current = sessions.Session;
            connectRequested = false;
        }

        CancelConnectAttempt();
        if (current is not null)
        {
            sessions.CloseSession(current, notifyDisconnect: notifySession, reason: reason);
        }
    }

    /// <summary>
    /// Joins the connect thread for up to <paramref name="timeout"/>.
    /// </summary>
    /// <param name="timeout">The join ceiling.</param>
    /// <returns><see langword="true"/> when the connect thread has ended.</returns>
    internal bool JoinConnectThread(TimeSpan timeout)
    {
        Thread? current = connectThread;
        return current is null || current.Join(timeout);
    }

    /// <summary>
    /// Gets how many times the receive worker has recorded a read pause.
    /// </summary>
    /// <returns>The read-pause count.</returns>
    internal int GetReadPauseCount() => sessions.ReadPauseCount;

    /// <summary>
    /// Gets the signal raised when the receive worker records a read pause.
    /// </summary>
    /// <returns>The read-pause signal.</returns>
    internal ManualResetEventSlim GetReadPauseSignal() => sessions.ReadPauseSignal;

    private void RequestConnect()
    {
        lock (gate)
        {
            if (!started || sessions.Session is not null || connectRequested)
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
            TcpSerialSessionHelpers.CloseSocket(client);
            CompleteConnectAttempt(generation, failed: false);
            return;
        }
        catch (SocketException ex)
        {
            TcpSerialSessionHelpers.CloseSocket(client);
            LogConnectFailed(ex, hostName, port, token);
            CompleteConnectAttempt(generation, failed: true);
            return;
        }
        catch (ObjectDisposedException ex)
        {
            TcpSerialSessionHelpers.CloseSocket(client);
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
            TcpSerialSessionHelpers.CloseSocket(client);
            CompleteConnectAttempt(generation, failed: false);
            return;
        }

        sessions.BeginSession(client);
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

        TcpSerialSessionHelpers.CloseSocket(pending);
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
}