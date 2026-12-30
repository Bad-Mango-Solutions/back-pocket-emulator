// <copyright file="PocketSerialCard.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using System.Text.Json;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Interfaces.Signaling;
using BadMango.Emulator.Core.Signaling;
using BadMango.Emulator.Devices.Interfaces;

using Serilog;

/// <summary>
/// PocketSerial slot card with a Synertek SY6551 ACIA at <c>$C0n8</c>–<c>$C0nB</c>.
/// </summary>
/// <remarks>
/// The card occupies slots 1–7 and drives every offset <c>$C0n0</c>–<c>$C0nF</c>.
/// Construction leaves the transport stopped. <see cref="Initialize"/> requires an
/// <see cref="IMachineDispatcher"/>, starts the transport once, and thereafter every
/// transport callback reaches card state only through the ingress mailbox.
/// </remarks>
[DeviceType("pocketserial")]
public sealed class PocketSerialCard : ISlotCard, ISerialTransportHost, IResetReceiver, IPowerOnReset, IDisposable
{
    /// <summary>
    /// Pocket2e default CPU clock used when a card is constructed without a profile clock.
    /// </summary>
    public const double DefaultCpuClockHz = 1_020_484;

    /// <summary>
    /// Default per-card debug trace ring capacity.
    /// </summary>
    public const int DefaultTraceCapacity = 256;

    private const string DeferredWorkTag = "pocketserial-transport";

    private readonly SlotIOHandlers handlers = new();
    private readonly PocketSerialConfig config;
    private readonly Acia6551 acia;
    private readonly PocketSerialDip dip;
    private readonly PocketSerialFirmware firmware;
    private readonly ILogger? logger;
    private readonly ISerialTransportFactory? injectedFactory;
    private readonly List<byte> transmittedBytes = [];
    private readonly PocketSerialHostMailbox mailbox;
    private readonly PocketSerialTraceLog traceLog = new();
    private readonly PocketSerialReceivePath receivePath;
    private readonly PocketSerialTransmitPath transmitPath;
    private readonly string jumper;
    private readonly string cable;
    private readonly PocketSerialLinePolicy linePolicy;
    private ISerialTransportFactory transportFactory;
    private ISerialTransport transport;
    private IScheduler? scheduler;
    private IMachineDispatcher? dispatcher;
    private IEventContext? eventContext;
    private ISignalBus? signals;
    private IMachine? machine;
    private double cpuClockHz;
    private int slotNumber;
    private PocketSerialModemLines modemLines = PocketSerialModemLines.Ready;
    private PocketSerialCardLines cardLines;
    private SerialLineState? postedTransportLines;
    private int? irqDeviceId;
    private bool irqPending;
    private bool irqSourceAsserted;
    private bool ctsAsserted = true;
    private bool dsrAsserted = true;
    private bool dcdAsserted = true;
    private bool riAsserted;
    private bool commandModeProtection;
    private bool applyingPolicyLines;
    private bool draining;
    private bool transportStarted;
    private bool disposed;
    private int lifecycleEpoch;

    /// <summary>
    /// Initializes a new instance of the <see cref="PocketSerialCard"/> class with default configuration.
    /// </summary>
    public PocketSerialCard()
        : this(new PocketSerialConfig(), null, null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="PocketSerialCard"/> class.
    /// </summary>
    /// <param name="config">The PocketSerial configuration.</param>
    public PocketSerialCard(PocketSerialConfig config)
        : this(config, null, null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="PocketSerialCard"/> class.
    /// </summary>
    /// <param name="config">The PocketSerial configuration.</param>
    /// <param name="logger">Optional logger for configuration diagnostics.</param>
    public PocketSerialCard(PocketSerialConfig config, ILogger? logger)
        : this(config, logger, null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="PocketSerialCard"/> class.
    /// </summary>
    /// <param name="config">The PocketSerial configuration.</param>
    /// <param name="logger">Optional logger for configuration diagnostics.</param>
    /// <param name="factory">Optional transport factory.</param>
    public PocketSerialCard(PocketSerialConfig config, ILogger? logger, ISerialTransportFactory? factory)
        : this(config, logger, factory, DefaultCpuClockHz)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="PocketSerialCard"/> class.
    /// </summary>
    /// <param name="config">The PocketSerial configuration.</param>
    /// <param name="logger">Optional logger for configuration diagnostics.</param>
    /// <param name="factory">Optional transport factory.</param>
    /// <param name="cpuClockHz">Profile CPU clock in hertz used for §8.1 frame times.</param>
    public PocketSerialCard(
        PocketSerialConfig config,
        ILogger? logger,
        ISerialTransportFactory? factory,
        double cpuClockHz)
    {
        ArgumentNullException.ThrowIfNull(config);
        this.logger = logger?.ForContext<PocketSerialCard>();
        this.config = PocketSerialConfigNormalizer.Normalize(config.Clone(), this.logger);
        injectedFactory = factory;
        transportFactory = factory ?? (logger is null
            ? SerialTransportFactory.BuiltIn
            : new SerialTransportFactory(logger));
        this.cpuClockHz = cpuClockHz > 0 && double.IsFinite(cpuClockHz) ? cpuClockHz : DefaultCpuClockHz;
        dip = new PocketSerialDip(this.config);
        firmware = new PocketSerialFirmware(this, this.config, dip, this.logger);
        jumper = PocketSerialJumper.Resolve(this.config.Jumper);
        cable = this.config.Cable;
        acia = new Acia6551(this.config.ExternalBaud);
        mailbox = new PocketSerialHostMailbox(this.config.ReceiveBufferBytes);
        receivePath = new PocketSerialReceivePath(
            mailbox,
            this.config,
            acia,
            () => scheduler,
            () => dcdAsserted,
            () => ReceiveCyclesPerFrame);
        transmitPath = new PocketSerialTransmitPath(
            acia,
            () => scheduler,
            () => transport!,
            () => TransmitCyclesPerFrame);
        acia.IrqStateChanged += OnAciaIrqStateChanged;
        acia.ByteTransmitted += OnByteTransmitted;
        acia.OutputsChanged += OnAciaOutputsChanged;
        acia.TransmitShifterStarted += OnTransmitShifterStarted;
        acia.EchoRequested += transmitPath.OnEchoRequested;
        acia.TimingChanged += OnAciaTimingChanged;
        linePolicy = new PocketSerialLinePolicy(
            this.config.LinePolicy,
            this.config.Transport.Kind,
            this.config.RingPulseMs,
            this.cpuClockHz,
            ApplyPolicyLines);
        RegisterIoHandlers();
        ApplyMappedLines();
        transport = CreateTransport();
        ApplyPolicyLines();
        RestorePostedHostSerialLines();
    }

    /// <summary>
    /// Raised when the ACIA IRQ flag changes. The card also drives <see cref="SignalLine.IRQ"/> from this state.
    /// </summary>
    public event Action<bool>? IrqStateChanged;

    /// <inheritdoc />
    public event Action<bool>? ReceiveBackpressureChanged
    {
        add => mailbox.ReceiveBackpressureChanged += value;
        remove => mailbox.ReceiveBackpressureChanged -= value;
    }

    /// <inheritdoc />
    public string Name => "PocketSerial";

    /// <inheritdoc />
    public string DeviceType => "PocketSerial";

    /// <inheritdoc />
    public PeripheralKind Kind => PeripheralKind.SlotCard;

    /// <inheritdoc />
    public int SlotNumber
    {
        get => slotNumber;
        set
        {
            if (slotNumber == value)
            {
                return;
            }

            ReleaseIrqSource();
            slotNumber = value;
            firmware.SetSlot(value);
            irqDeviceId = null;
            SyncIrqSource();
        }
    }

    /// <inheritdoc />
    public SlotIOHandlers? IOHandlers => handlers;

    /// <inheritdoc />
    public IBusTarget? ROMRegion => firmware.RomRegion;

    /// <inheritdoc />
    public IBusTarget? ExpansionROMRegion => firmware.ExpansionRomRegion;

    /// <summary>
    /// Gets the parsed card configuration.
    /// </summary>
    public PocketSerialConfig Config => config;

    /// <summary>
    /// Gets the ACIA owned by this card.
    /// </summary>
    public Acia6551 Acia => acia;

    /// <summary>
    /// Gets the transport owned by this card.
    /// </summary>
    public ISerialTransport Transport => transport;

    /// <summary>
    /// Gets a value indicating whether the card has no live peer.
    /// </summary>
    public bool UsesDisconnectedPath
        => string.Equals(transport.Kind, "null", StringComparison.OrdinalIgnoreCase)
            || string.Equals(transport.Kind, "local-ready", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Gets a value indicating whether the ACIA IRQ flag is set.
    /// </summary>
    public bool IrqPending => irqPending;

    /// <summary>
    /// Gets a value indicating whether this card's <see cref="SignalLine.IRQ"/> source is asserted.
    /// </summary>
    public bool IrqSourceAsserted => irqSourceAsserted;

    /// <summary>
    /// Gets a value indicating whether SW2-6 connects ACIA IRQ to the bus.
    /// </summary>
    public bool InterruptsEnabled => dip.InterruptsEnabled;

    /// <summary>
    /// Gets a value indicating whether SW1-7 / SW2-7 feed secondary CTS onto 6551 <c>/DCD</c>.
    /// </summary>
    public bool UsesSecondaryCtsForDcd => dip.UsesSecondaryCtsForDcd;

    /// <summary>
    /// Gets the resolved firmware mode.
    /// </summary>
    public string FirmwareMode => firmware.Mode;

    /// <summary>
    /// Gets the resolved cable wiring.
    /// </summary>
    public string Cable => cable;

    /// <summary>
    /// Gets the resolved jumper position.
    /// </summary>
    public string Jumper => jumper;

    /// <summary>
    /// Gets the resolved modem-side line policy after applying the transport default.
    /// </summary>
    public string ResolvedLinePolicy => linePolicy.ResolvedPolicy;

    /// <summary>
    /// Gets a value indicating whether Hayes command-mode protection is keeping FIFO bytes
    /// while modem-side DCD is down.
    /// </summary>
    public bool CommandModeProtection => commandModeProtection;

    /// <summary>
    /// Gets the card DB-25 pin that currently carries 6551 transmit data.
    /// </summary>
    public int TransmitPin => PocketSerialJumper.TransmitPin(jumper);

    /// <summary>
    /// Gets the card DB-25 pin that currently feeds 6551 receive data.
    /// </summary>
    public int ReceivePin => PocketSerialJumper.ReceivePin(jumper);

    /// <summary>
    /// Gets a value indicating whether guest DTR is asserted.
    /// </summary>
    public bool DtrAsserted => acia.DtrAsserted;

    /// <summary>
    /// Gets a value indicating whether guest RTS is asserted.
    /// </summary>
    public bool RtsAsserted => acia.RtsAsserted;

    /// <summary>
    /// Gets a value indicating whether the transmitter is sending break.
    /// </summary>
    public bool BreakAsserted => acia.BreakAsserted;

    /// <summary>
    /// Gets a value indicating whether 6551 CTS is asserted after the jumper mapping.
    /// </summary>
    public bool CtsAsserted => ctsAsserted;

    /// <summary>
    /// Gets a value indicating whether 6551 DSR is asserted after the jumper mapping.
    /// </summary>
    public bool DsrAsserted => dsrAsserted;

    /// <summary>
    /// Gets a value indicating whether 6551 <c>/DCD</c> is asserted after the jumper mapping.
    /// </summary>
    public bool DcdAsserted => dcdAsserted;

    /// <summary>
    /// Gets a value indicating whether modem-side RI is asserted.
    /// </summary>
    public bool RiAsserted => riAsserted;

    /// <summary>
    /// Gets the number of received bytes waiting in the card FIFO.
    /// </summary>
    /// <remarks>Machine-thread only. The count includes receive posts still awaiting drain.</remarks>
    public int ReceiveFifoCount => mailbox.Occupancy;

    /// <inheritdoc />
    public bool ReceiveCanAccept => mailbox.ReceiveCanAccept();

    /// <summary>
    /// Gets a value indicating whether the receive FIFO is at <c>config.receiveBufferBytes</c>.
    /// </summary>
    public bool ReceiveFifoFull => mailbox.ReceiveFifoFull();

    /// <summary>
    /// Gets a value indicating whether the transmit shifter currently holds a byte.
    /// </summary>
    public bool TransmitShifterBusy => acia.TransmitShifterBusy;

    /// <summary>
    /// Gets a value indicating whether the transmit holding register is occupied.
    /// </summary>
    public bool TransmitHoldingFull => acia.TransmitHoldingFull;

    /// <summary>
    /// Gets the byte currently in the transmit holding register.
    /// </summary>
    public byte TransmitHoldingByte => acia.TransmitHoldingByte;

    /// <summary>
    /// Gets the byte currently in the transmit shifter.
    /// </summary>
    public byte TransmitShifterByte => acia.TransmitShifterByte;

    /// <summary>
    /// Gets a value indicating whether the receive shifter currently holds a byte.
    /// </summary>
    public bool ReceiveShifterBusy => receivePath.ShifterBusy;

    /// <summary>
    /// Gets the number of receive overruns observed by this card.
    /// </summary>
    public int OverrunCount => receivePath.OverrunCount;

    /// <summary>
    /// Gets the independent transmitter baud rate.
    /// </summary>
    public double TransmitBaud => acia.TransmitBaud;

    /// <summary>
    /// Gets the independent receiver baud rate.
    /// </summary>
    public double ReceiveBaud => acia.ReceiveBaud;

    /// <summary>
    /// Gets the transmit frame time in CPU cycles.
    /// </summary>
    public int TransmitCyclesPerFrame => acia.TransmitCyclesPerFrame(cpuClockHz);

    /// <summary>
    /// Gets the receive frame time in CPU cycles.
    /// </summary>
    public int ReceiveCyclesPerFrame => acia.ReceiveCyclesPerFrame(cpuClockHz);

    /// <summary>
    /// Gets the CPU clock in hertz used for baud pacing.
    /// </summary>
    public double CpuClockHz => cpuClockHz;

    /// <summary>
    /// Gets a value indicating whether card DB-25 CTS is asserted after cable wiring.
    /// </summary>
    public bool CardCtsAsserted => cardLines.Cts;

    /// <summary>
    /// Gets a value indicating whether card DB-25 DSR is asserted after cable wiring.
    /// </summary>
    public bool CardDsrAsserted => cardLines.Dsr;

    /// <summary>
    /// Gets a value indicating whether card DB-25 DCD is asserted after cable wiring.
    /// </summary>
    public bool CardDcdAsserted => cardLines.Dcd;

    /// <summary>
    /// Gets a value indicating whether modem-side DSR is asserted.
    /// </summary>
    public bool ModemDsrAsserted => modemLines.Dsr;

    /// <summary>
    /// Gets a value indicating whether modem-side DCD is asserted.
    /// </summary>
    public bool ModemDcdAsserted => modemLines.Dcd;

    /// <summary>
    /// Gets a value indicating whether modem-side CTS is asserted.
    /// </summary>
    public bool ModemCtsAsserted => modemLines.Cts;

    /// <summary>
    /// Gets a value indicating whether this card records guest register accesses and line transitions.
    /// </summary>
    public bool TraceEnabled => traceLog.Enabled;

    /// <summary>
    /// Gets or sets a value indicating whether the disconnected path retains transmitted bytes.
    /// </summary>
    public bool CaptureTransmittedBytes { get; set; }

    /// <summary>
    /// Gets the bytes retained while <see cref="CaptureTransmittedBytes"/> is enabled.
    /// </summary>
    /// <remarks>Machine-thread only.</remarks>
    public IReadOnlyList<byte> TransmittedBytes => [.. transmittedBytes];

    /// <summary>
    /// Creates a PocketSerial card from a profile card <c>config</c> object.
    /// </summary>
    /// <param name="cardConfig">The profile card config object, or <see langword="null"/>.</param>
    /// <param name="logger">Optional logger for a config object that cannot be read.</param>
    /// <returns>A card configured from <paramref name="cardConfig"/>.</returns>
    public static PocketSerialCard FromProfileConfig(JsonElement? cardConfig, ILogger? logger = null)
        => FromProfileConfig(cardConfig, logger, factory: null);

    /// <summary>
    /// Creates a PocketSerial card from a profile card <c>config</c> object.
    /// </summary>
    /// <param name="cardConfig">The profile card config object, or <see langword="null"/>.</param>
    /// <param name="logger">Optional logger for a config object that cannot be read.</param>
    /// <param name="factory">Optional transport factory. Tests inject a factory here.</param>
    /// <returns>A card configured from <paramref name="cardConfig"/>.</returns>
    public static PocketSerialCard FromProfileConfig(
        JsonElement? cardConfig,
        ILogger? logger,
        ISerialTransportFactory? factory)
        => new(PocketSerialConfigNormalizer.FromProfileConfig(cardConfig, logger), logger, factory);

    /// <summary>
    /// Creates a PocketSerial card from a profile card <c>config</c> object and a profile CPU clock.
    /// </summary>
    /// <param name="cardConfig">The profile card config object, or <see langword="null"/>.</param>
    /// <param name="logger">Optional logger for a config object that cannot be read.</param>
    /// <param name="factory">Optional transport factory. Tests inject a factory here.</param>
    /// <param name="cpuClockHz">Profile CPU clock in hertz used for §8.1 frame times.</param>
    /// <returns>A card configured from <paramref name="cardConfig"/>.</returns>
    public static PocketSerialCard FromProfileConfig(
        JsonElement? cardConfig,
        ILogger? logger,
        ISerialTransportFactory? factory,
        double cpuClockHz)
    {
        PocketSerialCard card = FromProfileConfig(cardConfig, logger, factory);
        card.SetCpuClockHz(cpuClockHz);
        return card;
    }

    /// <summary>
    /// Sets the CPU clock used for §8.1 frame times.
    /// </summary>
    /// <param name="clockHz">Profile CPU clock in hertz. Non-positive values restore the Pocket2e default.</param>
    public void SetCpuClockHz(double clockHz)
    {
        cpuClockHz = clockHz > 0 && double.IsFinite(clockHz) ? clockHz : DefaultCpuClockHz;
        linePolicy.SetCpuClockHz(cpuClockHz);
        RescheduleUnfinishedTransfers();
    }

    /// <summary>
    /// Sets modem-side DSR, DCD, CTS, and RI. The cable and jumper map those lines onto the 6551.
    /// </summary>
    /// <param name="dsr">Whether modem-side DSR is asserted.</param>
    /// <param name="dcd">Whether modem-side DCD is asserted.</param>
    /// <param name="cts">Whether modem-side CTS is asserted.</param>
    /// <param name="ri">Whether modem-side RI is asserted.</param>
    /// <param name="scts">Whether secondary CTS is asserted. Null keeps the previous value.</param>
    /// <param name="farEndDtr">Far-end DTR stand-in. Null keeps the previous value.</param>
    /// <param name="farEndRts">Far-end RTS stand-in. Null keeps the previous value.</param>
    public void SetModemLines(
        bool dsr,
        bool dcd,
        bool cts,
        bool ri = false,
        bool? scts = null,
        bool? farEndDtr = null,
        bool? farEndRts = null)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        SetModemLinesCore(dsr, dcd, cts, ri, scts, farEndDtr, farEndRts);
    }

    /// <summary>
    /// Sets the 6551 CTS, DSR, and <c>/DCD</c> inputs directly, bypassing cable and jumper mapping.
    /// </summary>
    /// <param name="cts">Whether CTS is asserted.</param>
    /// <param name="dsr">Whether DSR is asserted.</param>
    /// <param name="dcd">Whether <c>/DCD</c> is asserted.</param>
    public void SetLineInputs(bool cts, bool dsr, bool dcd)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        SetLineInputsCore(cts, dsr, dcd);
    }

    /// <inheritdoc />
    public bool PostReceive(byte value) => PostReceive(value, parityError: false, framingError: false);

    /// <inheritdoc />
    public bool PostReceive(byte value, bool parityError, bool framingError, bool breakCondition = false)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        bool accepted = mailbox.TryAcceptReceive(new SerialReceivedByte(value, parityError, framingError, breakCondition));
        if (accepted)
        {
            RequestDrain();
        }

        return accepted;
    }

    /// <inheritdoc />
    public void PostLines(SerialLineState lines)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        mailbox.Enqueue(new PocketSerialHostWork(PocketSerialHostWorkKind.Lines, Lines: lines));
        RequestDrain();
    }

    /// <inheritdoc />
    public void PostFarEndLines(bool farEndDtr, bool farEndRts)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        mailbox.Enqueue(new PocketSerialHostWork(
            PocketSerialHostWorkKind.FarEnd,
            FarEndDtr: farEndDtr,
            FarEndRts: farEndRts));
        RequestDrain();
    }

    /// <inheritdoc />
    public void NotifyInboundArrival()
        => QueueSessionEvent(PocketSerialSessionEvent.Arrival);

    /// <inheritdoc />
    public void NotifySessionUp()
        => QueueSessionEvent(PocketSerialSessionEvent.SessionUp);

    /// <inheritdoc />
    public void NotifyRemoteDisconnect()
        => QueueSessionEvent(PocketSerialSessionEvent.Disconnect);

    /// <inheritdoc />
    public void SetCommandModeProtection(bool enabled)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        mailbox.Enqueue(new PocketSerialHostWork(
            PocketSerialHostWorkKind.CommandModeProtection,
            ProtectionEnabled: enabled));
        RequestDrain();
    }

    /// <inheritdoc />
    public void ScheduleEmulatedDelay(int milliseconds, Action callback)
    {
        if (disposed)
        {
            return;
        }

        ArgumentNullException.ThrowIfNull(callback);
        if (scheduler is null || dispatcher is null)
        {
            throw new InvalidOperationException(
                "PocketSerial emulated delays require Initialize with a machine dispatcher.");
        }

        int delay = milliseconds < 1 ? 1 : milliseconds;
        ulong cycles = (ulong)Math.Max(
            1,
            Math.Round(cpuClockHz * delay / 1000.0, MidpointRounding.AwayFromZero));
        void Arm()
        {
            if (disposed || scheduler is null)
            {
                return;
            }

            scheduler.ScheduleAfter(
                cycles,
                ScheduledEventKind.DeviceTimer,
                0,
                _ => callback(),
                "pocketserial-transport-delay");
        }

        if (dispatcher.IsOnMachineThread)
        {
            Arm();
            return;
        }

        dispatcher.Post(Arm);
    }

    /// <summary>
    /// Forces a modem-side line until <see cref="ReleaseLineOverrides"/>.
    /// </summary>
    /// <param name="line">The modem-side line to force.</param>
    /// <param name="asserted">Whether the line is asserted.</param>
    public void OverrideModemLine(PocketSerialModemLine line, bool asserted)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        linePolicy.OverrideLine(line, asserted);
    }

    /// <summary>
    /// Pulses a modem-side line for <paramref name="milliseconds"/> of emulated time.
    /// </summary>
    /// <param name="line">The modem-side line to pulse.</param>
    /// <param name="milliseconds">
    /// Pulse length in emulated milliseconds. Non-positive values use <c>config.ringPulseMs</c>.
    /// </param>
    public void PulseModemLine(PocketSerialModemLine line, int milliseconds = 0)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        linePolicy.RestoreActiveDebugPulse();
        bool asserted = line switch
        {
            PocketSerialModemLine.Dsr => modemLines.Dsr,
            PocketSerialModemLine.Dcd => modemLines.Dcd,
            PocketSerialModemLine.Cts => modemLines.Cts,
            _ => modemLines.Ri,
        };
        linePolicy.PulseLine(line, milliseconds, asserted);
    }

    /// <summary>
    /// Drops debug line overrides and returns modem-side lines to the active policy.
    /// </summary>
    public void ReleaseLineOverrides()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        linePolicy.ReleaseOverrides();
        RestorePostedHostSerialLines();
    }

    /// <summary>
    /// Enqueues one received byte into the card FIFO so it flows through baud pacing and overrun.
    /// </summary>
    /// <param name="value">The received data byte.</param>
    /// <param name="parityError">Whether to report a parity error on this byte.</param>
    /// <param name="framingError">Whether to report a framing error on this byte.</param>
    /// <returns>
    /// <see langword="true"/> when the FIFO accepted the byte;
    /// <see langword="false"/> when the receive buffer is full.
    /// </returns>
    public bool EnqueueReceivedByte(byte value, bool parityError = false, bool framingError = false)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        bool accepted = mailbox.TryAcceptReceive(new SerialReceivedByte(value, parityError, framingError));
        if (accepted)
        {
            if (dispatcher is null || dispatcher.IsOnMachineThread)
            {
                DrainOnMachineThread();
            }
            else
            {
                RequestDrain();
            }
        }

        return accepted;
    }

    /// <summary>
    /// Copies waiting receive bytes without dequeuing them or touching the 6551.
    /// </summary>
    /// <returns>
    /// FIFO bytes followed by receive posts still awaiting drain, in arrival order.
    /// </returns>
    /// <remarks>Machine-thread only.</remarks>
    public byte[] SnapshotReceiveFifo()
    {
        byte[] fifo = receivePath.SnapshotFifo();
        byte[] pending = mailbox.SnapshotPendingReceives();
        byte[] snapshot = new byte[fifo.Length + pending.Length];
        fifo.CopyTo(snapshot, 0);
        pending.CopyTo(snapshot, fifo.Length);
        return snapshot;
    }

    /// <summary>
    /// Returns the receive data register without clearing RDRF or IRQ.
    /// </summary>
    /// <returns>The holding byte, the last received byte, or <c>$00</c>.</returns>
    public byte PeekData() => acia.ReadData(sideEffectFree: true);

    /// <summary>
    /// Returns the composed status byte without clearing IRQ.
    /// </summary>
    /// <returns>The status register value.</returns>
    public byte PeekStatus() => acia.PeekStatus();

    /// <summary>
    /// Returns the guest-visible SW1 byte.
    /// </summary>
    /// <returns>The encoded SW1 value.</returns>
    public byte PeekSw1() => dip.EncodeSw1();

    /// <summary>
    /// Returns the guest-visible SW2 byte, including the live CTS bit.
    /// </summary>
    /// <returns>The encoded SW2 value.</returns>
    public byte PeekSw2()
    {
        byte value = dip.EncodeSw2();
        return ctsAsserted ? (byte)(value & 0xFE) : (byte)(value | 0x01);
    }

    /// <summary>
    /// Enables or disables this card's debug trace ring.
    /// </summary>
    /// <param name="enabled"><see langword="true"/> to record guest accesses and line transitions.</param>
    public void SetTraceEnabled(bool enabled)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        traceLog.SetEnabled(enabled, modemLines, cardLines);
    }

    /// <summary>
    /// Copies the debug trace ring in chronological order.
    /// </summary>
    /// <returns>The recorded samples. The copy is independent of later recording.</returns>
    public PocketSerialTraceEntry[] SnapshotTrace() => traceLog.Snapshot();

    /// <summary>
    /// Injects one received byte through the debug receive seam at the 6551.
    /// </summary>
    /// <param name="value">The received data byte.</param>
    /// <param name="parityError">Whether to report a parity error on this byte.</param>
    /// <param name="framingError">Whether to report a framing error on this byte.</param>
    /// <returns>
    /// <see langword="true"/> when the receiver accepted the byte;
    /// <see langword="false"/> when DTR is low or <c>/DCD</c> is not asserted.
    /// </returns>
    public bool InjectReceivedByte(byte value, bool parityError = false, bool framingError = false)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        return acia.ReceiveByte(value, parityError, framingError);
    }

    /// <summary>
    /// Injects one modem-side received byte through the cable and jumper data path.
    /// </summary>
    /// <param name="value">The received data byte.</param>
    /// <returns>
    /// <see langword="true"/> when the byte reached the 6551 and the receiver accepted it;
    /// <see langword="false"/> when the jumper does not listen on card RXD, DTR is low, or <c>/DCD</c> is not asserted.
    /// </returns>
    public bool InjectModemByte(byte value)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        return PocketSerialCable.InboundDataOnCardRxd(cable)
            && PocketSerialJumper.ReceivesFromCardRxd(jumper)
            && acia.ReceiveByte(value);
    }

    /// <summary>
    /// Loads a user-supplied 256-byte slot ROM. MachineBuilder calls this for <c>config.rom</c>.
    /// </summary>
    /// <param name="bootRomBytes">The 256-byte slot ROM image.</param>
    public void LoadBootRom(byte[] bootRomBytes)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        firmware.LoadBootRom(bootRomBytes);
    }

    /// <summary>
    /// Loads a user-supplied 2048-byte expansion ROM. MachineBuilder calls this for <c>config.expansionRom</c>.
    /// </summary>
    /// <param name="expansionRomBytes">The 2048-byte expansion ROM image.</param>
    public void LoadExpansionRom(byte[] expansionRomBytes)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        firmware.LoadExpansionRom(expansionRomBytes);
    }

    /// <summary>
    /// Clears the disconnected-path transmit capture list.
    /// </summary>
    /// <remarks>Machine-thread only.</remarks>
    public void ClearTransmittedBytes()
        => transmittedBytes.Clear();

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="context"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="context"/> does not implement <see cref="IMachineDispatcher"/>.
    /// </exception>
    /// <remarks>Machine-thread only.</remarks>
    public void Initialize(IEventContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context is not IMachineDispatcher machineDispatcher)
        {
            throw new ArgumentException(
                "PocketSerial Initialize requires a context that implements IMachineDispatcher.",
                nameof(context));
        }

        firmware.Attach(context);
        scheduler = context.Scheduler;
        dispatcher = machineDispatcher;
        eventContext = context;
        machine = context as IMachine;
        signals = context.Signals;
        linePolicy.Attach(scheduler, cpuClockHz);
        if (!transportStarted
            && injectedFactory is null
            && context.GetComponent<ISerialTransportFactory>() is { } machineFactory
            && !ReferenceEquals(transportFactory, machineFactory))
        {
            transport.Dispose();
            transportFactory = machineFactory;
            transport = CreateTransport();
        }

        if (!transportStarted)
        {
            StartTransport();
        }

        RearmDrain();
        receivePath.TryStartFrame();
        transmitPath.TrySchedule();
        SyncIrqSource();
    }

    /// <inheritdoc />
    public void Reset()
    {
        PowerOnReset();
        HardwareReset();
        RearmDrain();
    }

    /// <inheritdoc />
    public void OnResetAsserted(Cycle cycle)
    {
        HardwareReset();
        RearmDrain();
    }

    /// <inheritdoc />
    /// <remarks>Machine-thread only.</remarks>
    public void PowerOnReset()
    {
        lifecycleEpoch++;
        mailbox.Reset();
        transmitPath.Reset();
        CancelPacingTimers();
        linePolicy.ResetToIdle(clearOverrides: true);
        receivePath.Reset();
        commandModeProtection = false;
        postedTransportLines = null;
        mailbox.PublishIfChanged();
    }

    /// <inheritdoc />
    public void OnResetReleased(Cycle cycle)
    {
    }

    /// <inheritdoc />
    public void OnExpansionROMSelected()
    {
    }

    /// <inheritdoc />
    public void OnExpansionROMDeselected()
    {
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        lifecycleEpoch++;
        firmware.Detach();
        acia.IrqStateChanged -= OnAciaIrqStateChanged;
        acia.ByteTransmitted -= OnByteTransmitted;
        acia.OutputsChanged -= OnAciaOutputsChanged;
        acia.TransmitShifterStarted -= OnTransmitShifterStarted;
        acia.EchoRequested -= transmitPath.OnEchoRequested;
        acia.TimingChanged -= OnAciaTimingChanged;
        CancelPacingTimers();
        linePolicy.CancelTimers();
        StopTransport();
        transport.Dispose();
        transmittedBytes.Clear();
        PowerOnReset();
        irqPending = false;
        ReleaseIrqSource();
        irqDeviceId = null;
        signals = null;
        machine = null;
        eventContext = null;
    }

    private static bool IsSideEffectFree(in BusAccess context)
        => context.IsSideEffectFree || context.IsDebugAccess;

    private static byte ReadUnused(byte offset, in BusAccess context) => 0x00;

    private static void WriteIgnored(byte offset, byte value, in BusAccess context)
    {
    }

    private void HardwareReset()
    {
        lifecycleEpoch++;
        transmitPath.Reset();
        acia.HardwareReset();
        transmittedBytes.Clear();

        ReleaseIrqSource();
        CancelPacingTimers();
        receivePath.ClearShifter();
        HardwareResetLines();
        NotifyGuestFraming();
        receivePath.TryStartFrame();
    }

    private void OnAciaIrqStateChanged(bool pending)
    {
        irqPending = pending;
        SyncIrqSource();
        IrqStateChanged?.Invoke(pending);
    }

    private Cycle CurrentCycle()
        => scheduler?.Now ?? eventContext?.Now ?? Cycle.Zero;

    private void RecordGuestAccess(BusAccess context, byte offset, string direction, byte value)
        => traceLog.RecordGuestAccess(in context, offset, direction, value, SlotNumber, CurrentCycle());

    private void OnByteTransmitted(byte value)
    {
        if (!CaptureTransmittedBytes)
        {
            return;
        }

        transmittedBytes.Add(value);
    }

    private void OnAciaOutputsChanged()
    {
        receivePath.UpdateRts(acia.RtsAsserted);
        if (!transportStarted)
        {
            return;
        }

        transport.SetDtr(acia.DtrAsserted);
        transport.SetRts(acia.RtsAsserted);
        transport.SetBreak(acia.BreakAsserted);
        NotifyGuestFraming();
        transmitPath.TrySchedule();
        receivePath.TryStartFrame();
    }

    private void NotifyGuestFraming()
    {
        if (transportStarted)
        {
            transport.SetGuestFraming(new PocketSerialGuestFraming(
                acia.TransmitBaud,
                acia.DataBits,
                acia.ParityMode,
                acia.StopBits));
        }
    }

    private ISerialTransport CreateTransport()
    {
        if (transportFactory.CanCreate(config.Transport.Kind))
        {
            return transportFactory.Create(config);
        }

        logger?.Warning(
            "PocketSerial transport kind {Kind} is unknown. Using the local-ready transport.",
            config.Transport.Kind);
        PocketSerialConfig fallback = config.Clone();
        fallback.Transport.Kind = "local-ready";
        return transportFactory.CanCreate("local-ready")
            ? transportFactory.Create(fallback)
            : SerialTransportFactory.BuiltIn.Create(fallback);
    }

    private void StartTransport()
    {
        transportStarted = true;
        transport.Start(this);
        NotifyGuestFraming();
        OnAciaOutputsChanged();
    }

    private void StopTransport()
    {
        if (!transportStarted)
        {
            return;
        }

        transportStarted = false;
        transport.Stop();
    }

    private void RequestDrain()
    {
        if (disposed)
        {
            return;
        }

        if (dispatcher is null)
        {
            DrainOnMachineThread();
            return;
        }

        if (!mailbox.TryMarkDrainPosted())
        {
            return;
        }

        dispatcher.Post(Drain);
    }

    private void Drain()
    {
        if (disposed || scheduler is null)
        {
            return;
        }

        scheduler.ScheduleAfter(0, ScheduledEventKind.DeferredWork, 0, _ => DrainOnMachineThread(), DeferredWorkTag);
    }

    private void RearmDrain()
    {
        mailbox.ClearDrainPosted();
        if (mailbox.HasPendingWork)
        {
            RequestDrain();
        }

        transmitPath.TrySchedule();
    }

    private void DrainOnMachineThread()
    {
        if (disposed || draining)
        {
            return;
        }

        draining = true;
        try
        {
            List<PocketSerialHostWork> pendingWork = mailbox.TakePendingWork();
            int capturedEpoch = lifecycleEpoch;
            mailbox.PublishIfChanged();
            if (lifecycleEpoch == capturedEpoch && !disposed)
            {
                foreach (PocketSerialHostWork item in pendingWork)
                {
                    ApplyHostWork(item);
                }
            }

            mailbox.PublishIfChanged();
            receivePath.TryStartFrame();
            transmitPath.TrySchedule();
            mailbox.PublishIfChanged();
        }
        finally
        {
            draining = false;
        }

        if (mailbox.HasPendingWork)
        {
            RequestDrain();
        }
    }

    private void OnTransmitShifterStarted() => transmitPath.TrySchedule();

    private void OnAciaTimingChanged()
    {
        RescheduleUnfinishedTransfers();
        NotifyGuestFraming();
    }

    private void ApplyHostWork(PocketSerialHostWork work)
    {
        switch (work.Kind)
        {
            case PocketSerialHostWorkKind.Receive:
                receivePath.ApplyReceivedByte(work.Received);
                break;
            case PocketSerialHostWorkKind.Lines:
                ApplyModemSideLines(work.Lines);
                break;
            case PocketSerialHostWorkKind.FarEnd:
                ApplyFarEnd(work.FarEndDtr, work.FarEndRts);
                break;
            case PocketSerialHostWorkKind.Session:
                ApplySessionEvent(work.SessionEvent);
                break;
            default:
                commandModeProtection = work.ProtectionEnabled;
                break;
        }
    }

    private void QueueSessionEvent(PocketSerialSessionEvent sessionEvent)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        mailbox.Enqueue(new PocketSerialHostWork(
            PocketSerialHostWorkKind.Session,
            SessionEvent: sessionEvent));
        RequestDrain();
    }

    private void RescheduleUnfinishedTransfers()
    {
        if (scheduler is null)
        {
            return;
        }

        transmitPath.RescheduleUnfinished();
        receivePath.RescheduleUnfinished();
    }

    private void CancelPacingTimers()
    {
        transmitPath.CancelTimer();
        receivePath.CancelTimer();
        linePolicy.CancelTimers();
    }

    private void RegisterIoHandlers()
    {
        for (byte offset = 0; offset < 0x10; offset++)
        {
            handlers.Set(offset, ReadUnused, WriteIgnored);
        }

        handlers.Set(0x01, ReadDipSw1, WriteIgnored);
        handlers.Set(0x02, ReadDipSw2, WriteIgnored);
        handlers.Set(0x08, ReadData, WriteData);
        handlers.Set(0x09, ReadStatus, WriteProgrammedReset);
        handlers.Set(0x0A, ReadCommand, WriteCommand);
        handlers.Set(0x0B, ReadControl, WriteControl);
    }

    private byte ReadDipSw1(byte offset, in BusAccess context)
    {
        byte value = dip.EncodeSw1();
        RecordGuestAccess(context, offset, "read", value);
        return value;
    }

    private byte ReadDipSw2(byte offset, in BusAccess context)
    {
        byte value = PeekSw2();
        RecordGuestAccess(context, offset, "read", value);
        return value;
    }

    private byte ReadData(byte offset, in BusAccess context)
    {
        bool sideEffectFree = IsSideEffectFree(in context);
        byte value = acia.ReadData(sideEffectFree);
        if (!sideEffectFree)
        {
            receivePath.TryStartFrame();
        }

        RecordGuestAccess(context, offset, "read", value);
        return value;
    }

    private void WriteData(byte offset, byte value, in BusAccess context)
    {
        bool sideEffectFree = IsSideEffectFree(in context);
        acia.WriteData(value, sideEffectFree);
        if (!sideEffectFree)
        {
            RecordGuestAccess(context, offset, "write", value);
        }
    }

    private byte ReadStatus(byte offset, in BusAccess context)
    {
        byte value = acia.ReadStatus(IsSideEffectFree(in context));
        RecordGuestAccess(context, offset, "read", value);
        return value;
    }

    private void WriteProgrammedReset(byte offset, byte value, in BusAccess context)
    {
        bool sideEffectFree = IsSideEffectFree(in context);
        acia.ProgrammedReset(sideEffectFree);
        if (!sideEffectFree)
        {
            RecordGuestAccess(context, offset, "write", value);
        }
    }

    private byte ReadCommand(byte offset, in BusAccess context)
    {
        byte value = acia.Command;
        RecordGuestAccess(context, offset, "read", value);
        return value;
    }

    private void WriteCommand(byte offset, byte value, in BusAccess context)
    {
        if (IsSideEffectFree(in context))
        {
            return;
        }

        double previousFrameBits = acia.FrameBits;
        RecordGuestAccess(context, offset, "write", value);
        acia.WriteCommand(value, sideEffectFree: false);
        if (acia.FrameBits != previousFrameBits)
        {
            RescheduleUnfinishedTransfers();
        }

        NotifyGuestFraming();
        receivePath.TryStartFrame();
    }

    private byte ReadControl(byte offset, in BusAccess context)
    {
        byte value = acia.Control;
        RecordGuestAccess(context, offset, "read", value);
        return value;
    }

    private void WriteControl(byte offset, byte value, in BusAccess context)
    {
        if (IsSideEffectFree(in context))
        {
            return;
        }

        byte previous = acia.Control;
        double previousFrameBits = acia.FrameBits;
        double previousTxBaud = acia.TransmitBaud;
        double previousRxBaud = acia.ReceiveBaud;
        RecordGuestAccess(context, offset, "write", value);
        acia.WriteControl(value, sideEffectFree: false);
        if (acia.Control != previous
            && (acia.FrameBits != previousFrameBits
                || acia.TransmitBaud != previousTxBaud
                || acia.ReceiveBaud != previousRxBaud
                || ((previous ^ acia.Control) & 0x1F) != 0))
        {
            RescheduleUnfinishedTransfers();
        }

        NotifyGuestFraming();
    }

    private void SyncIrqSource()
    {
        bool shouldAssert = !disposed && InterruptsEnabled && acia.IrqPending;
        if (shouldAssert)
        {
            AssertIrqSource();
            return;
        }

        ReleaseIrqSource();
    }

    private void AssertIrqSource()
    {
        if (irqSourceAsserted || !TryResolveIrqDeviceId(out int deviceId) || signals is null)
        {
            return;
        }

        // Bookkeeping is updated before Assert so a synchronous SignalChanged
        // subscriber that clears status bit 7 can deassert this source.
        irqSourceAsserted = true;
        signals.Assert(SignalLine.IRQ, deviceId, CurrentCycle());
        SyncIrqSource();
    }

    private void ReleaseIrqSource()
    {
        if (!irqSourceAsserted || signals is null || irqDeviceId is not int deviceId)
        {
            irqSourceAsserted = false;
            return;
        }

        // Bookkeeping is updated before Deassert so a nested interrupt raised
        // during SignalChanged can assert this source again.
        irqSourceAsserted = false;
        signals.Deassert(SignalLine.IRQ, deviceId, CurrentCycle());
        SyncIrqSource();
    }

    private bool TryResolveIrqDeviceId(out int deviceId)
    {
        if (irqDeviceId is int cached)
        {
            deviceId = cached;
            return true;
        }

        IDeviceRegistry? registry = machine?.Devices;
        if (registry is null || slotNumber is < 1 or > 7)
        {
            deviceId = 0;
            return false;
        }

        string wiringPath = $"Slot/{slotNumber}/{DeviceType}";
        foreach (DeviceInfo info in registry.GetAll())
        {
            if (string.Equals(info.WiringPath, wiringPath, StringComparison.Ordinal))
            {
                irqDeviceId = info.Id;
                deviceId = info.Id;
                return true;
            }
        }

        deviceId = 0;
        return false;
    }

    private void ApplyMappedLines()
    {
        cardLines = PocketSerialCable.MapToCard(cable, in modemLines);
        PocketSerialAciaLines aciaLines = PocketSerialJumper.MapToAcia(
            jumper,
            in cardLines,
            dip.UsesSecondaryCtsForDcd);
        ctsAsserted = aciaLines.Cts;
        dsrAsserted = aciaLines.Dsr;
        dcdAsserted = aciaLines.Dcd;
        riAsserted = modemLines.Ri;
        traceLog.RecordLineTransitions(modemLines, cardLines, CurrentCycle());
        acia.SetLineInputs(ctsAsserted, dsrAsserted, dcdAsserted);
        receivePath.TryStartFrame();
        transmitPath.TrySchedule();
    }

    private void SetModemLinesCore(
        bool dsr,
        bool dcd,
        bool cts,
        bool ri,
        bool? scts,
        bool? farEndDtr,
        bool? farEndRts)
    {
        bool previousDcd = modemLines.Dcd;
        modemLines = new PocketSerialModemLines(
            Dsr: dsr,
            Dcd: dcd,
            Cts: cts,
            Ri: ri,
            Scts: scts ?? modemLines.Scts,
            FarEndDtr: farEndDtr ?? modemLines.FarEndDtr,
            FarEndRts: farEndRts ?? modemLines.FarEndRts);
        DiscardFifoOnCarrierLoss(previousDcd, modemLines.Dcd);
        ApplyMappedLines();
        mailbox.PublishIfChanged();
    }

    private void SetLineInputsCore(bool cts, bool dsr, bool dcd)
    {
        ctsAsserted = cts;
        dsrAsserted = dsr;
        dcdAsserted = dcd;
        acia.SetLineInputs(ctsAsserted, dsrAsserted, dcdAsserted);
        receivePath.TryStartFrame();
        transmitPath.TrySchedule();
    }

    private void ApplyModemSideLines(SerialLineState lines)
    {
        postedTransportLines = lines;
        bool previousDcd = modemLines.Dcd;
        PocketSerialPolicyLines merged = linePolicy.MergeOverrides(
            new PocketSerialPolicyLines(lines.Dsr, lines.Dcd, lines.Cts, lines.Ri));
        modemLines = new PocketSerialModemLines(
            Dsr: merged.Dsr,
            Dcd: merged.Dcd,
            Cts: merged.Cts,
            Ri: merged.Ri,
            Scts: modemLines.Scts,
            FarEndDtr: lines.FarEndDtr,
            FarEndRts: lines.FarEndRts);
        DiscardFifoOnCarrierLoss(previousDcd, modemLines.Dcd);
        ApplyMappedLines();
        mailbox.PublishIfChanged();
    }

    private void ApplyFarEnd(bool farEndDtr, bool farEndRts)
    {
        modemLines = modemLines with { FarEndDtr = farEndDtr, FarEndRts = farEndRts };
        ApplyMappedLines();
    }

    private void ApplyPolicyLines()
    {
        if (disposed || applyingPolicyLines)
        {
            return;
        }

        applyingPolicyLines = true;
        try
        {
            if (string.Equals(transport.Kind, "host-serial", StringComparison.OrdinalIgnoreCase)
                && postedTransportLines is { } hardwareLines)
            {
                ApplyModemSideLines(hardwareLines);
                return;
            }

            PocketSerialPolicyLines policyLines = linePolicy.EffectiveLines;
            bool previousDcd = modemLines.Dcd;
            modemLines = modemLines with
            {
                Dsr = policyLines.Dsr,
                Dcd = policyLines.Dcd,
                Cts = policyLines.Cts,
                Ri = policyLines.Ri,
            };
            DiscardFifoOnCarrierLoss(previousDcd, modemLines.Dcd);
            ApplyMappedLines();
            RestorePostedHostSerialLines();
            mailbox.PublishIfChanged();
        }
        finally
        {
            applyingPolicyLines = false;
        }
    }

    private void RestorePostedHostSerialLines()
    {
        if (!string.Equals(transport.Kind, "host-serial", StringComparison.OrdinalIgnoreCase)
            || postedTransportLines is not { } lines)
        {
            return;
        }

        ApplyModemSideLines(lines);
    }

    private void ApplySessionEvent(PocketSerialSessionEvent sessionEvent)
    {
        switch (sessionEvent)
        {
            case PocketSerialSessionEvent.Arrival:
                linePolicy.NotifyInboundArrival();
                break;
            case PocketSerialSessionEvent.SessionUp:
                linePolicy.NotifySessionUp();
                break;
            default:
                linePolicy.NotifyRemoteDisconnect();
                break;
        }
    }

    private void HardwareResetLines()
    {
        ApplyMappedLines();
        if (string.Equals(transport.Kind, "host-serial", StringComparison.OrdinalIgnoreCase))
        {
            linePolicy.ResetToIdle(clearOverrides: false);
            transport.ApplyIdleLines();
        }
        else
        {
            transport.ApplyIdleLines();
            linePolicy.ResetToIdle(clearOverrides: false);
        }

        RestorePostedHostSerialLines();
    }

    private void DiscardFifoOnCarrierLoss(bool previousDcd, bool currentDcd)
    {
        if (!previousDcd
            || currentDcd
            || commandModeProtection
            || !linePolicy.DiscardsFifoOnCarrierLoss)
        {
            return;
        }

        receivePath.DiscardFifo();
    }
}