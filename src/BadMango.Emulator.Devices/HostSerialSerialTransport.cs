// <copyright file="HostSerialSerialTransport.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Devices.Interfaces;

using Serilog;
using Serilog.Core;

/// <summary>
/// Optional PocketSerial transport that bridges a card to a host serial device or PTY.
/// </summary>
/// <remarks>
/// Bytes pass unchanged. Host reads run off the machine thread and post through
/// <see cref="ISerialTransportHost"/>. Opening failures leave the card disconnected.
/// </remarks>
public sealed class HostSerialSerialTransport : ISerialTransport, ISerialHostStatus
{
    private const int TransmitQueueLimit = 4096;
    private const int ReadBufferBytes = 512;
    private const int ReadTimeoutMs = 50;

    private readonly Lock gate = new();
    private readonly ILogger logger;
    private readonly IHostSerialBackend backend;
    private readonly string configuredPath;
    private readonly int? hostBaud;
    private readonly bool honorRts;
    private readonly Queue<byte> transmitQueue = new();
    private readonly Queue<PendingReceive> pendingReceive = new();
    private readonly ManualResetEventSlim resumeEvent = new(false);
    private ISerialTransportHost? host;
    private IHostSerialConnection? connection;
    private Thread? readThread;
    private Thread? writeThread;
    private CancellationTokenSource? lifetime;
    private Action<bool>? backpressureHandler;
    private PocketSerialGuestFraming guestFraming = new(9600, 8, AciaParityMode.Disabled, 1);
    private HostSerialFraming lastAcceptedFraming;
    private bool hasAcceptedFraming;
    private bool dtrAsserted;
    private bool rtsAsserted;
    private bool breakAsserted;
    private bool started;
    private bool disposed;
    private bool hardwareLines;
    private bool flushingReceive;
    private bool flushReceiveAgain;
    private HostSerialModemLines lastHardwareLines;

    /// <summary>
    /// Initializes a new instance of the <see cref="HostSerialSerialTransport"/> class.
    /// </summary>
    /// <param name="config">The card configuration. Host-serial keys are copied.</param>
    /// <param name="logger">Logger for open, framing, and teardown diagnostics.</param>
    /// <param name="backend">
    /// Host access. <see langword="null"/> uses <see cref="SystemHostSerialBackend.Shared"/>.
    /// </param>
    public HostSerialSerialTransport(
        PocketSerialConfig config,
        ILogger? logger = null,
        IHostSerialBackend? backend = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        this.logger = (logger ?? Logger.None).ForContext<HostSerialSerialTransport>();
        this.backend = backend ?? SystemHostSerialBackend.Shared;
        PocketSerialConfig.PocketSerialTransportConfig transport = config.Transport
            ?? new PocketSerialConfig.PocketSerialTransportConfig();
        configuredPath = string.IsNullOrWhiteSpace(transport.Path) ? string.Empty : transport.Path.Trim();
        hostBaud = transport.HostBaud is int pinned && pinned > 0 ? pinned : null;
        honorRts = transport.HonorRts ?? true;
    }

    /// <inheritdoc />
    public string Kind => "host-serial";

    /// <inheritdoc />
    public string? HostPath
    {
        get
        {
            lock (gate)
            {
                return connection?.Path ?? (string.IsNullOrWhiteSpace(configuredPath) ? null : configuredPath);
            }
        }
    }

    /// <inheritdoc />
    public bool HostConnected
    {
        get
        {
            lock (gate)
            {
                return connection is { IsOpen: true };
            }
        }
    }

    /// <summary>
    /// Gets a value indicating whether the open connection reports modem-control lines.
    /// </summary>
    public bool ReportsHardwareLines
    {
        get
        {
            lock (gate)
            {
                return hardwareLines;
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
        OpenConnection();
        ApplyIdleLines();
    }

    /// <inheritdoc />
    public void Stop()
    {
        ISerialTransportHost? currentHost;
        Action<bool>? handler;
        lock (gate)
        {
            if (!started && connection is null)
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

        CloseConnection(logDisconnect: false);
        lifetime?.Dispose();
        lifetime = null;
        logger.Information("PocketSerial host-serial stopped.");
    }

    /// <inheritdoc />
    public void ApplyIdleLines()
    {
        IHostSerialConnection? current;
        bool hardware;
        HostSerialModemLines lines;
        lock (gate)
        {
            current = connection;
            hardware = hardwareLines;
            lines = lastHardwareLines;
        }

        if (current is not { IsOpen: true })
        {
            PostDisconnectedLines(hardware);
            return;
        }

        if (hardware)
        {
            if (current.TryReadLines(out HostSerialModemLines fresh))
            {
                lines = fresh;
                lock (gate)
                {
                    lastHardwareLines = fresh;
                }
            }

            PostHardwareLines(lines);
            return;
        }

        NotifySession(up: true);
    }

    /// <inheritdoc />
    public bool TryEnqueueTransmit(byte value)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        lock (gate)
        {
            if (connection is not { IsOpen: true })
            {
                return true;
            }

            if (transmitQueue.Count >= TransmitQueueLimit)
            {
                return false;
            }

            transmitQueue.Enqueue(value);
        }

        SignalResume();
        return true;
    }

    /// <inheritdoc />
    public void SetDtr(bool asserted)
    {
        IHostSerialConnection? current;
        lock (gate)
        {
            dtrAsserted = asserted;
            current = connection;
        }

        TryDrive(() => current?.SetDtr(asserted), "DTR");
    }

    /// <inheritdoc />
    public void SetRts(bool asserted)
    {
        IHostSerialConnection? current;
        lock (gate)
        {
            rtsAsserted = asserted;
            current = connection;
        }

        TryDrive(() => current?.SetRts(asserted), "RTS");
        SignalResume();
    }

    /// <inheritdoc />
    public void SetBreak(bool asserted)
    {
        IHostSerialConnection? current;
        lock (gate)
        {
            breakAsserted = asserted;
            current = connection;
        }

        TryDrive(() => current?.SetBreak(asserted), "break");
    }

    /// <inheritdoc />
    public void SetGuestFraming(PocketSerialGuestFraming framing)
    {
        lock (gate)
        {
            guestFraming = framing;
        }

        ApplyFraming();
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

    private static int ResolveBaud(double baudRate)
        => (int)Math.Max(1, Math.Round(baudRate, MidpointRounding.AwayFromZero));

    private void OpenConnection()
    {
        if (string.IsNullOrWhiteSpace(configuredPath))
        {
            logger.Error("PocketSerial host-serial path is missing. The card stays disconnected.");
            return;
        }

        bool auto = string.Equals(configuredPath, HostSerialSupport.AutoPath, StringComparison.OrdinalIgnoreCase);
        if (auto && !backend.Capabilities.SupportsCreatedPty)
        {
            logger.Error(
                "PocketSerial host-serial path 'auto' is not supported on {Platform}. The card stays disconnected.",
                backend.PlatformName);
            return;
        }

        if (!auto && !backend.Capabilities.SupportsExistingPath)
        {
            logger.Error(
                "PocketSerial host-serial cannot open an existing path on {Platform}. The card stays disconnected.",
                backend.PlatformName);
            return;
        }

        IHostSerialConnection opened;
        try
        {
            opened = auto ? backend.CreatePty() : backend.OpenExisting(configuredPath);
        }
        catch (Exception ex) when (ex is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or InvalidOperationException
            or PlatformNotSupportedException
            or NotSupportedException)
        {
            logger.Error(
                ex,
                "PocketSerial host-serial failed to open {Path}. The card stays disconnected.",
                configuredPath);
            return;
        }

        lock (gate)
        {
            connection = opened;
            hardwareLines = !opened.CreatedPty && opened.ReportsModemLines;
            transmitQueue.Clear();
        }

        ApplyFraming();
        TryDrive(() => opened.SetDtr(dtrAsserted), "DTR");
        TryDrive(() => opened.SetRts(rtsAsserted), "RTS");
        TryDrive(() => opened.SetBreak(breakAsserted), "break");
        if (hardwareLines && opened.TryReadLines(out HostSerialModemLines lines))
        {
            lock (gate)
            {
                lastHardwareLines = lines;
            }
        }

        StartWorkers();
        if (opened.CreatedPty)
        {
            logger.Information(
                "PocketSerial host-serial created PTY slave {Path}.",
                opened.Path);
        }
        else
        {
            logger.Information("PocketSerial host-serial opened {Path}.", opened.Path);
        }
    }

    private void StartWorkers()
    {
        CancellationToken token = lifetime?.Token ?? CancellationToken.None;
        readThread = new Thread(() => ReadLoop(token))
        {
            IsBackground = true,
            Name = "pocketserial-host-serial-read",
        };
        writeThread = new Thread(() => WriteLoop(token))
        {
            IsBackground = true,
            Name = "pocketserial-host-serial-write",
        };
        readThread.Start();
        writeThread.Start();
    }

    private void ReadLoop(CancellationToken token)
    {
        byte[] buffer = new byte[ReadBufferBytes];
        while (!token.IsCancellationRequested)
        {
            IHostSerialConnection? current;
            bool hardware;
            lock (gate)
            {
                current = connection;
                hardware = hardwareLines;
            }

            if (current is null || !current.IsOpen)
            {
                if (!token.IsCancellationRequested)
                {
                    LoseDevice(reason: "device-removed");
                }

                return;
            }

            if (hardware)
            {
                PublishHardwareLines(current);
            }

            if (!FlushPendingReceive(token) || HasPendingReceive())
            {
                WaitForSignal(token);
                continue;
            }

            if (!CanRead())
            {
                WaitForSignal(token);
                continue;
            }

            int read;
            try
            {
                read = current.Read(buffer, ReadTimeoutMs);
            }
            catch (IOException ex)
            {
                LoseDevice(ex);
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (InvalidOperationException ex)
            {
                LoseDevice(ex);
                return;
            }

            if (read < 0)
            {
                if (!token.IsCancellationRequested)
                {
                    LoseDevice(reason: "device-removed");
                }

                return;
            }

            if (read == 0)
            {
                PostPendingBreak(current);
                continue;
            }

            QueueReceivedBytes(current, buffer.AsSpan(0, read));
            FlushPendingReceive(token);
        }
    }

    private void WriteLoop(CancellationToken token)
    {
        byte[] chunk = new byte[ReadBufferBytes];
        while (!token.IsCancellationRequested)
        {
            IHostSerialConnection? current;
            int count = 0;
            lock (gate)
            {
                current = connection;
                if (current is not { IsOpen: true })
                {
                    if (!token.IsCancellationRequested)
                    {
                        LoseDevice(reason: "device-removed");
                    }

                    return;
                }

                while (count < chunk.Length && transmitQueue.Count > 0)
                {
                    chunk[count++] = transmitQueue.Dequeue();
                }
            }

            if (count == 0)
            {
                WaitForSignal(token);
                continue;
            }

            try
            {
                current.Write(chunk.AsSpan(0, count));
            }
            catch (IOException ex)
            {
                LoseDevice(ex);
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (InvalidOperationException ex)
            {
                LoseDevice(ex);
                return;
            }
            catch (TimeoutException ex)
            {
                LoseDevice(ex);
                return;
            }
        }
    }

    private void QueueReceivedBytes(IHostSerialConnection current, ReadOnlySpan<byte> buffer)
    {
        lock (gate)
        {
            foreach (byte value in buffer)
            {
                pendingReceive.Enqueue(new PendingReceive(value, current.TakeReceiveError()));
            }
        }
    }

    private bool HasPendingReceive()
    {
        lock (gate)
        {
            return pendingReceive.Count > 0;
        }
    }

    private bool FlushPendingReceive(CancellationToken token)
    {
        ISerialTransportHost? currentHost = host;
        if (currentHost is null)
        {
            return false;
        }

        lock (gate)
        {
            if (flushingReceive)
            {
                flushReceiveAgain = true;
                return true;
            }

            flushingReceive = true;
        }

        try
        {
            do
            {
                lock (gate)
                {
                    flushReceiveAgain = false;
                }

                while (!token.IsCancellationRequested && TryPostNextReceive(currentHost))
                {
                    // TryPostNextReceive posts one accepted byte per iteration.
                }
            }
            while (!token.IsCancellationRequested && ShouldRetryReceiveFlush(currentHost));
        }
        finally
        {
            lock (gate)
            {
                flushingReceive = false;
            }
        }

        return !token.IsCancellationRequested;
    }

    private bool TryPostNextReceive(ISerialTransportHost currentHost)
    {
        PendingReceive next;
        lock (gate)
        {
            if (pendingReceive.Count == 0 || !CanReadUnlocked(currentHost))
            {
                return false;
            }

            next = pendingReceive.Peek();
        }

        bool accepted;
        try
        {
            accepted = currentHost.PostReceive(
                next.Value,
                next.Error.ParityError,
                next.Error.FramingError,
                next.Error.BreakCondition);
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
            if (pendingReceive.Count > 0)
            {
                pendingReceive.Dequeue();
            }
        }

        return true;
    }

    private bool ShouldRetryReceiveFlush(ISerialTransportHost currentHost)
    {
        lock (gate)
        {
            return flushReceiveAgain && pendingReceive.Count > 0 && CanReadUnlocked(currentHost);
        }
    }

    private void PostPendingBreak(IHostSerialConnection current)
    {
        HostSerialReceiveError error = current.TakeReceiveError();
        if (!error.BreakCondition)
        {
            return;
        }

        lock (gate)
        {
            pendingReceive.Enqueue(new PendingReceive(0, error));
        }
    }

    private void PublishHardwareLines(IHostSerialConnection current)
    {
        if (!current.TryReadLines(out HostSerialModemLines lines))
        {
            return;
        }

        bool changed;
        lock (gate)
        {
            changed = lastHardwareLines != lines;
            lastHardwareLines = lines;
        }

        if (changed)
        {
            PostHardwareLines(lines);
        }
    }

    private void PostHardwareLines(HostSerialModemLines lines)
    {
        bool ri = lines.RingAvailable && lines.Ri;
        try
        {
            host?.PostLines(new SerialLineState(
                lines.Dsr,
                lines.Dcd,
                lines.Cts,
                ri,
                FarEndDtr: lines.Dsr,
                FarEndRts: lines.Cts));
            host?.PostFarEndLines(lines.Dsr, lines.Cts);
        }
        catch (ObjectDisposedException)
        {
            // Teardown raced with a line update.
        }
    }

    private void PostDisconnectedLines(bool hardware)
    {
        if (hardware)
        {
            PostHardwareLines(new HostSerialModemLines(false, false, false, false, RingAvailable: false));
            return;
        }

        NotifySession(up: false);
    }

    private void NotifySession(bool up)
    {
        try
        {
            if (up)
            {
                host?.NotifySessionUp();
            }
            else
            {
                host?.NotifyRemoteDisconnect();
            }
        }
        catch (ObjectDisposedException)
        {
            // Teardown raced with a session notification.
        }
    }

    private void ApplyFraming()
    {
        IHostSerialConnection? current;
        PocketSerialGuestFraming framing;
        lock (gate)
        {
            current = connection;
            framing = guestFraming;
        }

        if (current is null || current.CreatedPty || !current.IsOpen)
        {
            return;
        }

        var requested = new HostSerialFraming(
            hostBaud ?? ResolveBaud(framing.BaudRate),
            framing.DataBits,
            framing.Parity,
            framing.StopBits);
        lock (gate)
        {
            if (hasAcceptedFraming && lastAcceptedFraming == requested)
            {
                return;
            }
        }

        if (current.TryApplyFraming(requested, out string? error))
        {
            lock (gate)
            {
                lastAcceptedFraming = requested;
                hasAcceptedFraming = true;
            }

            return;
        }

        logger.Warning(
            "PocketSerial host-serial rejected baud or framing on {Path}: {Error}. Keeping the last accepted settings.",
            current.Path,
            error ?? "unknown error");
        if (hasAcceptedFraming)
        {
            _ = current.TryApplyFraming(lastAcceptedFraming, out _);
        }
    }

    private bool CanRead()
    {
        ISerialTransportHost? currentHost = host;
        if (currentHost is null)
        {
            return false;
        }

        lock (gate)
        {
            return CanReadUnlocked(currentHost);
        }
    }

    private bool CanReadUnlocked(ISerialTransportHost currentHost)
    {
        if (!currentHost.ReceiveCanAccept)
        {
            return false;
        }

        return hardwareLines || !honorRts || rtsAsserted;
    }

    private void LoseDevice(Exception? error = null, string reason = "io-failed")
    {
        if (error is null)
        {
            logger.Error(
                "PocketSerial host-serial lost {Path} ({Reason}). The card stays disconnected.",
                HostPath,
                reason);
        }
        else
        {
            logger.Error(
                error,
                "PocketSerial host-serial lost {Path} ({Reason}). The card stays disconnected.",
                HostPath,
                reason);
        }

        bool hardware;
        lock (gate)
        {
            hardware = hardwareLines;
        }

        CloseConnection(logDisconnect: false);
        PostDisconnectedLines(hardware);
    }

    private void CloseConnection(bool logDisconnect)
    {
        IHostSerialConnection? current;
        Thread? read;
        Thread? write;
        lock (gate)
        {
            current = connection;
            connection = null;
            hardwareLines = false;
            transmitQueue.Clear();
            pendingReceive.Clear();
            read = readThread;
            write = writeThread;
            readThread = null;
            writeThread = null;
        }

        try
        {
            lifetime?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Stop raced with lifetime disposal.
        }

        try
        {
            current?.RequestStop();
        }
        catch (ObjectDisposedException)
        {
            // Stop raced with connection disposal.
        }

        SignalResume();
        JoinThread(read);
        JoinThread(write);
        try
        {
            current?.Dispose();
        }
        catch (IOException ex)
        {
            logger.Warning(ex, "PocketSerial host-serial close failed for {Path}.", current?.Path);
        }
        catch (InvalidOperationException ex)
        {
            logger.Warning(ex, "PocketSerial host-serial close failed for {Path}.", current?.Path);
        }

        if (logDisconnect && current is not null)
        {
            logger.Information("PocketSerial host-serial closed {Path}.", current.Path);
        }
    }

    private void TryDrive(Action action, string line)
    {
        try
        {
            action();
        }
        catch (IOException ex)
        {
            logger.Warning(ex, "PocketSerial host-serial failed to drive {Line}.", line);
        }
        catch (InvalidOperationException ex)
        {
            logger.Warning(ex, "PocketSerial host-serial failed to drive {Line}.", line);
        }
    }

    private void OnReceiveBackpressureChanged(bool canAccept)
    {
        if (canAccept)
        {
            SignalResume();
        }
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

    private void JoinThread(Thread? thread)
    {
        if (thread is null || thread == Thread.CurrentThread)
        {
            return;
        }

        if (!thread.Join(TimeSpan.FromSeconds(2)))
        {
            logger.Warning("PocketSerial host-serial thread {Name} did not exit promptly.", thread.Name);
        }
    }

    private readonly record struct PendingReceive(byte Value, HostSerialReceiveError Error);
}