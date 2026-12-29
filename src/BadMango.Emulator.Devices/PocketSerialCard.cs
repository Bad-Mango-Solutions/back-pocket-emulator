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
/// <para>
/// The card occupies slots 1–7 and drives every offset <c>$C0n0</c>–<c>$C0nF</c> so a
/// present card never returns a floating-bus byte. DIP reads, jumper and cable mapping,
/// and firmware modes follow the serial-port specification §6. Transmit and receive
/// shifters pace in emulated cycles per §8. Modem-side line-state policies follow §9.3.
/// When SW2-6 is ON and status bit 7 is set, the card asserts <see cref="SignalLine.IRQ"/>
/// with its machine device-registry id (§6.2, §7.1). This card binds
/// <see cref="ISerialTransport"/> for the built-in <c>null</c>, <c>local-ready</c>,
/// <c>loopback</c>, <c>tcp-listener</c>, <c>tcp-client</c>, <c>hayes</c>, and <c>host-serial</c> kinds.
/// </para>
/// <para>
/// Modem-side lines enter through the line-state policy, <see cref="SetModemLines"/>, or
/// <see cref="ISerialTransportHost.PostLines"/>, pass through the cable and jumper, and
/// then drive the 6551. Each instance owns its ACIA, configuration, line policy, firmware,
/// receive FIFO, and transport.
/// </para>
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
    private const string TransmitTimerTag = "pocketserial-tx";
    private const string ReceiveTimerTag = "pocketserial-rx";

    private readonly Lock gate = new();
    private readonly Lock backpressureGate = new();
    private readonly Lock receiveClockGate = new();
    private readonly Queue<byte> pendingEchoes = new();
    private readonly SlotIOHandlers handlers = new();
    private readonly PocketSerialConfig config;
    private readonly Acia6551 acia;
    private readonly PocketSerialDip dip;
    private readonly PocketSerialFirmware firmware;
    private readonly ILogger? logger;
    private readonly ISerialTransportFactory? injectedFactory;
    private readonly List<byte> transmittedBytes = [];
    private readonly Queue<PocketSerialHostWork> pendingHostWork = new();
    private readonly Queue<SerialReceivedByte> receiveFifo = new();
    private readonly Queue<byte> pendingTransmit = new();
    private readonly PocketSerialTraceEntry[] traceRing = new PocketSerialTraceEntry[DefaultTraceCapacity];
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
    private int? irqDeviceId;
    private bool irqSourceAsserted;
    private EventHandle? transmitTimer;
    private EventHandle? receiveTimer;
    private SerialReceivedByte receiveShifterByte;
    private double cpuClockHz;
    private int overrunCount;
    private PocketSerialModemLines modemLines = PocketSerialModemLines.Ready;
    private PocketSerialCardLines cardLines;
    private int slotNumber;
    private bool ctsAsserted = true;
    private bool dsrAsserted = true;
    private bool dcdAsserted = true;
    private bool riAsserted;
    private bool irqPending;
    private bool drainPosted;
    private bool transmitRetryPosted;
    private bool applyingPostedWork;
    private bool drainAgain;
    private bool transmitWorkActive;
    private int transmitWorkThreadId;
    private int transmitWorkDepth;
    private bool transmitWorkPending;
    private bool clockingReceive;
    private bool receiveClockPending;
    private bool receiveShifterBusy;
    private bool deliveringTransmit;
    private bool receiveBackpressure;
    private bool notifyingBackpressure;
    private bool backpressureNotifyPending;
    private bool inlineDrainEnabled;
    private bool transportStarted;
    private bool commandModeProtection;
    private bool applyingPolicyLines;
    private bool disposed;
    private bool traceEnabled;
    private int traceCount;
    private int traceStart;
    private SerialLineState? postedTransportLines;
    private bool lineTracePrimed;
    private bool tracedModemDsr;
    private bool tracedModemDcd;
    private bool tracedModemCts;
    private bool tracedModemRi;
    private bool tracedCardDsr;
    private bool tracedCardDcd;
    private bool tracedCardCts;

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
    /// <param name="factory">
    /// Optional transport factory. <see langword="null"/> uses
    /// <see cref="SerialTransportFactory.BuiltIn"/> until <see cref="Initialize"/> finds a
    /// factory on the machine.
    /// </param>
    public PocketSerialCard(PocketSerialConfig config, ILogger? logger, ISerialTransportFactory? factory)
        : this(config, logger, factory, DefaultCpuClockHz)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="PocketSerialCard"/> class.
    /// </summary>
    /// <param name="config">The PocketSerial configuration.</param>
    /// <param name="logger">Optional logger for configuration diagnostics.</param>
    /// <param name="factory">
    /// Optional transport factory. <see langword="null"/> uses
    /// <see cref="SerialTransportFactory.BuiltIn"/> until <see cref="Initialize"/> finds a
    /// factory on the machine.
    /// </param>
    /// <param name="cpuClockHz">
    /// Profile CPU clock in hertz used for §8.1 frame times. Values that are not positive
    /// use <see cref="DefaultCpuClockHz"/>.
    /// </param>
    public PocketSerialCard(
        PocketSerialConfig config,
        ILogger? logger,
        ISerialTransportFactory? factory,
        double cpuClockHz)
    {
        ArgumentNullException.ThrowIfNull(config);
        this.logger = logger?.ForContext<PocketSerialCard>();
        this.config = Normalize(config.Clone(), this.logger);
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
        acia.IrqStateChanged += OnAciaIrqStateChanged;
        acia.ByteTransmitted += OnByteTransmitted;
        acia.OutputsChanged += OnAciaOutputsChanged;
        acia.TransmitShifterStarted += OnTransmitShifterStarted;
        acia.EchoRequested += OnEchoRequested;
        acia.TimingChanged += OnAciaTimingChanged;
        linePolicy = new PocketSerialLinePolicy(
            this.config.LinePolicy,
            this.config.Transport.Kind,
            this.config.RingPulseMs,
            this.cpuClockHz,
            ApplyPolicyLines);
        ApplyMappedLines();
        RegisterHandlers();
        transport = CreateTransport();
        StartTransport();
        inlineDrainEnabled = true;
        ApplyPostedWork();
        ApplyPolicyLines();
        RestorePostedHostSerialLines();
    }

    /// <summary>
    /// Raised when the ACIA IRQ flag changes. The card also drives <see cref="SignalLine.IRQ"/> from this state.
    /// </summary>
    public event Action<bool>? IrqStateChanged;

    /// <inheritdoc />
    public event Action<bool>? ReceiveBackpressureChanged;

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

            ReleaseBusIrqSource();
            slotNumber = value;
            firmware.SetSlot(value);
            irqDeviceId = null;
            SyncBusIrqOutput();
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
    /// <remarks>
    /// <c>null</c> and <c>local-ready</c> discard transmitted bytes toward a peer. Received
    /// bytes on those kinds arrive through <see cref="InjectReceivedByte"/> or
    /// <see cref="ISerialTransportHost.PostReceive(byte)"/>.
    /// </remarks>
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
    public int ReceiveFifoCount
    {
        get
        {
            lock (gate)
            {
                return receiveFifo.Count + PendingReceiveCount();
            }
        }
    }

    /// <inheritdoc />
    public bool ReceiveCanAccept
    {
        get
        {
            lock (gate)
            {
                return OccupiedReceiveBytes() < config.ReceiveBufferBytes;
            }
        }
    }

    /// <summary>
    /// Gets a value indicating whether the receive FIFO is at <c>config.receiveBufferBytes</c>.
    /// </summary>
    public bool ReceiveFifoFull => !ReceiveCanAccept;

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
    public bool ReceiveShifterBusy => receiveShifterBusy;

    /// <summary>
    /// Gets the number of receive overruns observed by this card.
    /// </summary>
    public int OverrunCount => overrunCount;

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
    public bool TraceEnabled => traceEnabled;

    /// <summary>
    /// Gets or sets a value indicating whether the disconnected path retains transmitted bytes.
    /// </summary>
    /// <remarks>
    /// Capture is off by default so sustained guest output is discarded instead of growing host memory.
    /// Tests enable it to observe the transmit seam.
    /// </remarks>
    public bool CaptureTransmittedBytes { get; set; }

    /// <summary>
    /// Gets the bytes retained while <see cref="CaptureTransmittedBytes"/> is enabled.
    /// </summary>
    public IReadOnlyList<byte> TransmittedBytes
    {
        get
        {
            lock (gate)
            {
                return [.. transmittedBytes];
            }
        }
    }

    /// <summary>
    /// Creates a PocketSerial card from a profile card <c>config</c> object.
    /// </summary>
    /// <param name="cardConfig">
    /// The <c>devices.slots.cards[].config</c> object, or <see langword="null"/> when the profile omits it.
    /// </param>
    /// <param name="logger">
    /// Optional logger for a config object that cannot be read. Null and non-object values are not logged.
    /// </param>
    /// <returns>
    /// A card configured from <paramref name="cardConfig"/>. A null, non-object, or unreadable value keeps the defaults.
    /// Schema-valid §11 keys are applied. Invalid values log a warning and fall back to the §11 defaults.
    /// </returns>
    public static PocketSerialCard FromProfileConfig(JsonElement? cardConfig, ILogger? logger = null)
        => FromProfileConfig(cardConfig, logger, factory: null);

    /// <summary>
    /// Creates a PocketSerial card from a profile card <c>config</c> object.
    /// </summary>
    /// <param name="cardConfig">
    /// The <c>devices.slots.cards[].config</c> object, or <see langword="null"/> when the profile omits it.
    /// </param>
    /// <param name="logger">
    /// Optional logger for a config object that cannot be read. Null and non-object values are not logged.
    /// </param>
    /// <param name="factory">Optional transport factory. Tests inject a factory here.</param>
    /// <returns>
    /// A card configured from <paramref name="cardConfig"/>. A null, non-object, or unreadable value keeps the defaults.
    /// </returns>
    public static PocketSerialCard FromProfileConfig(
        JsonElement? cardConfig,
        ILogger? logger,
        ISerialTransportFactory? factory)
    {
        if (cardConfig is not { ValueKind: JsonValueKind.Object } element)
        {
            return new(new PocketSerialConfig(), logger, factory);
        }

        PocketSerialConfig parsed;
        try
        {
            parsed = element.Deserialize<PocketSerialConfig>() ?? new();
            if (!element.TryGetProperty("cable", out _))
            {
                parsed.Cable = string.Empty;
            }
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            logger?.Warning(
                ex,
                "PocketSerial card config could not be read. Using the default serial settings.");
            return new(new PocketSerialConfig(), logger, factory);
        }

        return new(parsed, logger, factory);
    }

    /// <summary>
    /// Creates a PocketSerial card from a profile card <c>config</c> object and a profile CPU clock.
    /// </summary>
    /// <param name="cardConfig">
    /// The <c>devices.slots.cards[].config</c> object, or <see langword="null"/> when the profile omits it.
    /// </param>
    /// <param name="logger">
    /// Optional logger for a config object that cannot be read. Null and non-object values are not logged.
    /// </param>
    /// <param name="factory">Optional transport factory. Tests inject a factory here.</param>
    /// <param name="cpuClockHz">Profile CPU clock in hertz used for §8.1 frame times.</param>
    /// <returns>
    /// A card configured from <paramref name="cardConfig"/>. A null, non-object, or unreadable value keeps the defaults.
    /// </returns>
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
    /// <param name="farEndDtr">Far-end DTR stand-in for <c>null-modem</c> and TERMINAL. Null keeps the previous value.</param>
    /// <param name="farEndRts">Far-end RTS stand-in for <c>null-modem</c> and TERMINAL. Null keeps the previous value.</param>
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
        ctsAsserted = cts;
        dsrAsserted = dsr;
        dcdAsserted = dcd;
        acia.SetLineInputs(ctsAsserted, dsrAsserted, dcdAsserted);
        TryStartReceiveFrame();
        TryScheduleTransmit();
    }

    /// <inheritdoc />
    public bool PostReceive(byte value) => PostReceive(value, parityError: false, framingError: false);

    /// <inheritdoc />
    public bool PostReceive(byte value, bool parityError, bool framingError, bool breakCondition = false)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        bool accepted;
        lock (gate)
        {
            accepted = OccupiedReceiveBytes() < config.ReceiveBufferBytes;
            if (accepted)
            {
                pendingHostWork.Enqueue(new PocketSerialHostWork(
                    PocketSerialHostWorkKind.Receive,
                    Received: new SerialReceivedByte(value, parityError, framingError, breakCondition)));
            }
        }

        UpdateReceiveBackpressure();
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
        lock (gate)
        {
            pendingHostWork.Enqueue(new PocketSerialHostWork(PocketSerialHostWorkKind.Lines, Lines: lines));
        }

        RequestDrain();
    }

    /// <inheritdoc />
    public void PostFarEndLines(bool farEndDtr, bool farEndRts)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        lock (gate)
        {
            pendingHostWork.Enqueue(new PocketSerialHostWork(
                PocketSerialHostWorkKind.FarEnd,
                FarEndDtr: farEndDtr,
                FarEndRts: farEndRts));
        }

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
        lock (gate)
        {
            pendingHostWork.Enqueue(new PocketSerialHostWork(
                PocketSerialHostWorkKind.CommandModeProtection,
                ProtectionEnabled: enabled));
        }

        RequestDrain();
    }

    /// <inheritdoc />
    public void ScheduleEmulatedDelay(int milliseconds, Action callback)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(callback);
        int delay = milliseconds < 1 ? 1 : milliseconds;
        if (scheduler is null)
        {
            ThreadPool.UnsafeQueueUserWorkItem(
                _ =>
                {
                    Thread.Sleep(delay);
                    if (!disposed)
                    {
                        callback();
                    }
                },
                null);
            return;
        }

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

        if (dispatcher is null || dispatcher.IsOnMachineThread)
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
    /// <remarks>
    /// Unlike <see cref="InjectReceivedByte"/>, this path matches transport
    /// <see cref="ISerialTransportHost.PostReceive(byte)"/>: the byte waits in the FIFO and
    /// reaches the 6551 only after the receive frame clock. Debug bytes join the same
    /// pending-work queue so they cannot overtake earlier transport posts.
    /// </remarks>
    public bool EnqueueReceivedByte(byte value, bool parityError = false, bool framingError = false)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        bool accepted;
        lock (gate)
        {
            accepted = OccupiedReceiveBytes() < config.ReceiveBufferBytes;
            if (accepted)
            {
                pendingHostWork.Enqueue(new PocketSerialHostWork(
                    PocketSerialHostWorkKind.Receive,
                    Received: new SerialReceivedByte(value, parityError, framingError)));
            }
        }

        UpdateReceiveBackpressure();
        if (accepted)
        {
            if (dispatcher is null || dispatcher.IsOnMachineThread)
            {
                ApplyPostedWork();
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
    public byte[] SnapshotReceiveFifo()
    {
        lock (gate)
        {
            int pending = PendingReceiveCount();
            byte[] snapshot = new byte[receiveFifo.Count + pending];
            int index = 0;
            foreach (SerialReceivedByte item in receiveFifo)
            {
                snapshot[index++] = item.Value;
            }

            foreach (PocketSerialHostWork work in pendingHostWork)
            {
                if (work.Kind == PocketSerialHostWorkKind.Receive)
                {
                    snapshot[index++] = work.Received.Value;
                }
            }

            return snapshot;
        }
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
        traceEnabled = enabled;
        if (enabled)
        {
            PrimeLineTrace();
        }
    }

    /// <summary>
    /// Copies the debug trace ring in chronological order.
    /// </summary>
    /// <returns>The recorded samples. The copy is independent of later recording.</returns>
    public PocketSerialTraceEntry[] SnapshotTrace()
    {
        var snapshot = new PocketSerialTraceEntry[traceCount];
        for (int i = 0; i < traceCount; i++)
        {
            snapshot[i] = traceRing[(traceStart + i) % traceRing.Length];
        }

        return snapshot;
    }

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
    public void ClearTransmittedBytes()
    {
        lock (gate)
        {
            transmittedBytes.Clear();
        }
    }

    /// <inheritdoc />
    public void Initialize(IEventContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        firmware.Attach(context);
        scheduler = context.Scheduler;
        dispatcher = context as IMachineDispatcher;
        eventContext = context;
        machine = context as IMachine;
        signals = context.Signals;
        linePolicy.Attach(scheduler, cpuClockHz);
        inlineDrainEnabled = false;
        if (injectedFactory is null && context.GetComponent<ISerialTransportFactory>() is { } machineFactory)
        {
            RebindTransport(machineFactory);
        }

        RearmDrain();
        TryStartReceiveFrame();
        TryScheduleTransmit();
        SyncBusIrqOutput();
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
    public void PowerOnReset()
    {
        lock (gate)
        {
            pendingHostWork.Clear();
            receiveFifo.Clear();
            pendingTransmit.Clear();
            drainPosted = false;
            transmitRetryPosted = false;
        }

        CancelPacingTimers();
        linePolicy.ResetToIdle(clearOverrides: true);
        receiveShifterBusy = false;
        lock (gate)
        {
            pendingEchoes.Clear();
        }

        overrunCount = 0;
        commandModeProtection = false;
        postedTransportLines = null;
        UpdateReceiveBackpressure();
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
        firmware.Detach();
        acia.IrqStateChanged -= OnAciaIrqStateChanged;
        acia.ByteTransmitted -= OnByteTransmitted;
        acia.OutputsChanged -= OnAciaOutputsChanged;
        acia.TransmitShifterStarted -= OnTransmitShifterStarted;
        acia.EchoRequested -= OnEchoRequested;
        acia.TimingChanged -= OnAciaTimingChanged;
        CancelPacingTimers();
        linePolicy.CancelTimers();
        StopTransport();
        transport.Dispose();
        transmittedBytes.Clear();
        PowerOnReset();
        irqPending = false;
        ReleaseBusIrqSource();
        signals = null;
        machine = null;
        eventContext = null;
        irqDeviceId = null;
    }

    private static bool IsSideEffectFree(in BusAccess context)
        => context.IsSideEffectFree || context.IsDebugAccess;

    private static PocketSerialConfig Normalize(PocketSerialConfig source, ILogger? logger)
    {
        source.Dip ??= new PocketSerialConfig.PocketSerialDipConfig();
        source.Dip.Sw1 ??= new PocketSerialConfig.PocketSerialDipSw1Config();
        source.Dip.Sw2 ??= new PocketSerialConfig.PocketSerialDipSw2Config();
        source.Transport ??= new PocketSerialConfig.PocketSerialTransportConfig();
        source.Loopback ??= new PocketSerialConfig.PocketSerialLoopbackConfig();
        if (source.ExternalBaud < 1)
        {
            WarnFallback(logger, "externalBaud", source.ExternalBaud, PocketSerialConfig.DefaultExternalBaud);
            source.ExternalBaud = PocketSerialConfig.DefaultExternalBaud;
        }

        if (source.ReceiveBufferBytes < 1)
        {
            WarnFallback(logger, "receiveBufferBytes", source.ReceiveBufferBytes, PocketSerialConfig.DefaultReceiveBufferBytes);
            source.ReceiveBufferBytes = PocketSerialConfig.DefaultReceiveBufferBytes;
        }

        if (source.RingPulseMs < 1)
        {
            WarnFallback(logger, "ringPulseMs", source.RingPulseMs, PocketSerialConfig.DefaultRingPulseMs);
            source.RingPulseMs = PocketSerialConfig.DefaultRingPulseMs;
        }

        source.Firmware = NormalizeChoice(
            logger,
            "firmware",
            source.Firmware,
            "stub",
            "stub",
            "user-rom",
            "traps");
        if (string.Equals(source.Firmware, "user-rom", StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrWhiteSpace(source.Rom))
        {
            logger?.Warning(
                "PocketSerial firmware user-rom requires rom. Using the generated stub.");
            source.Firmware = "stub";
        }

        source.Jumper = NormalizeChoice(logger, "jumper", source.Jumper, "modem", "modem", "terminal");
        if (!string.IsNullOrWhiteSpace(source.Cable) && !PocketSerialCable.IsKnown(source.Cable))
        {
            logger?.Warning(
                "PocketSerial cable {Cable} is unknown. Using the transport default cable.",
                source.Cable);
            source.Cable = string.Empty;
        }

        source.Cable = PocketSerialCable.Resolve(source);
        source.LinePolicy = NormalizeChoice(
            logger,
            "linePolicy",
            source.LinePolicy,
            "transport-default",
            "transport-default",
            "hold-carrier",
            "follow-session",
            "pulse-carrier");
        source.Dip.Sw1.Mode = NormalizeChoice(
            logger,
            "dip.sw1.mode",
            source.Dip.Sw1.Mode,
            "communications",
            "communications",
            "printer",
            "sic-p8",
            "sic-p8a",
            "p8",
            "p8a");
        source.Dip.Sw1.DcdSource = NormalizeChoice(
            logger,
            "dip.sw1.dcdSource",
            source.Dip.Sw1.DcdSource,
            "dcd",
            "dcd",
            "scts");
        if (!IsSupportedDipBaud(source.Dip.Sw1.Baud))
        {
            WarnFallback(logger, "dip.sw1.baud", source.Dip.Sw1.Baud, PocketSerialConfig.DefaultExternalBaud);
            source.Dip.Sw1.Baud = PocketSerialConfig.DefaultExternalBaud;
        }

        if (source.Dip.Sw2.StopBits is not 1 and not 2)
        {
            WarnFallback(logger, "dip.sw2.stopBits", source.Dip.Sw2.StopBits, 1);
            source.Dip.Sw2.StopBits = 1;
        }

        if (source.Dip.Sw2.LineWidth is not 40 and not 72 and not 80 and not 132)
        {
            WarnFallback(logger, "dip.sw2.lineWidth", source.Dip.Sw2.LineWidth, 80);
            source.Dip.Sw2.LineWidth = 80;
        }

        if (source.Transport.HostBaud is int hostBaud && hostBaud < 1)
        {
            WarnFallback(logger, "transport.hostBaud", hostBaud, 0);
            source.Transport.HostBaud = null;
        }

        if (string.IsNullOrWhiteSpace(source.Transport.Kind))
        {
            source.Transport.Kind = "local-ready";
        }

        ApplyTransportDefaults(source.Transport, logger);
        return source;
    }

    private static void ApplyTransportDefaults(
        PocketSerialConfig.PocketSerialTransportConfig transport,
        ILogger? logger)
    {
        if (!string.IsNullOrWhiteSpace(transport.Mode)
            && !IsChoice(transport.Mode, "raw", "telnet"))
        {
            logger?.Warning(
                "PocketSerial transport mode {Mode} is unknown. Using the transport default.",
                transport.Mode);
            transport.Mode = null;
        }

        if (transport.Port is int port && (port < 0 || port > 65535))
        {
            WarnFallback(logger, "transport.port", port, PocketSerialConfig.DefaultTcpPort);
            transport.Port = PocketSerialConfig.DefaultTcpPort;
        }

        if (transport.ListenPort is int listenPort && (listenPort < 0 || listenPort > 65535))
        {
            WarnFallback(logger, "transport.listenPort", listenPort, PocketSerialConfig.DefaultTcpPort);
            transport.ListenPort = PocketSerialConfig.DefaultTcpPort;
        }

        if (transport.MaxClients is int maxClients && maxClients < 1)
        {
            WarnFallback(logger, "transport.maxClients", maxClients, PocketSerialConfig.DefaultMaxClients);
            transport.MaxClients = PocketSerialConfig.DefaultMaxClients;
        }

        bool listener = string.Equals(transport.Kind, "tcp-listener", StringComparison.OrdinalIgnoreCase);
        bool client = string.Equals(transport.Kind, "tcp-client", StringComparison.OrdinalIgnoreCase);
        bool hayes = string.Equals(transport.Kind, "hayes", StringComparison.OrdinalIgnoreCase);
        if (listener && string.IsNullOrWhiteSpace(transport.Bind))
        {
            transport.Bind = PocketSerialConfig.DefaultBind;
        }

        if ((listener || client) && transport.Port is null)
        {
            transport.Port = PocketSerialConfig.DefaultTcpPort;
        }

        if (listener || client || hayes)
        {
            bool rawMode = string.Equals(transport.Mode, "raw", StringComparison.OrdinalIgnoreCase);
            transport.StripNullAfterCr ??= !rawMode;
            transport.StripLfAfterCr ??= false;
        }

        if (listener)
        {
            transport.MaxClients ??= PocketSerialConfig.DefaultMaxClients;
        }

        if (listener || client || hayes)
        {
            transport.DtrHangup ??= true;
            transport.HonorRts ??= true;
        }

        if (string.Equals(transport.Kind, "host-serial", StringComparison.OrdinalIgnoreCase))
        {
            transport.HonorRts ??= true;
        }

        if (hayes && transport.ListenPort is null)
        {
            transport.ListenPort = PocketSerialConfig.DefaultTcpPort;
        }
    }

    private static string NormalizeChoice(
        ILogger? logger,
        string key,
        string? value,
        string fallback,
        params string[] allowed)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        if (IsChoice(value, allowed))
        {
            return value;
        }

        logger?.Warning(
            "PocketSerial {Key} {Value} is unknown. Using {Fallback}.",
            key,
            value,
            fallback);
        return fallback;
    }

    private static bool IsChoice(string value, params string[] allowed)
    {
        foreach (string choice in allowed)
        {
            if (string.Equals(value, choice, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsSupportedDipBaud(int baud)
        => baud is 50 or 75 or 109 or 110 or 134 or 135 or 150 or 300 or 600
            or 1200 or 1800 or 2400 or 3600 or 4800 or 7200 or 9600 or 19200;

    private static void WarnFallback(ILogger? logger, string key, object value, object fallback)
        => logger?.Warning(
            "PocketSerial {Key} {Value} is invalid. Using {Fallback}.",
            key,
            value,
            fallback);

    private static byte ReadUnused(byte offset, in BusAccess context) => 0x00;

    private static void WriteIgnored(byte offset, byte value, in BusAccess context)
    {
    }

    private void RegisterHandlers()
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
        RecordGuestAccess(in context, offset, "read", value);
        return value;
    }

    private byte ReadDipSw2(byte offset, in BusAccess context)
    {
        byte value = PeekSw2();
        RecordGuestAccess(in context, offset, "read", value);
        return value;
    }

    private byte ReadData(byte offset, in BusAccess context)
    {
        bool sideEffectFree = IsSideEffectFree(in context);
        byte value = acia.ReadData(sideEffectFree);
        if (!sideEffectFree)
        {
            TryStartReceiveFrame();
        }

        RecordGuestAccess(in context, offset, "read", value);
        return value;
    }

    private void WriteData(byte offset, byte value, in BusAccess context)
    {
        bool sideEffectFree = IsSideEffectFree(in context);
        acia.WriteData(value, sideEffectFree);
        if (!sideEffectFree)
        {
            RecordGuestAccess(in context, offset, "write", value);
        }
    }

    private byte ReadStatus(byte offset, in BusAccess context)
    {
        byte value = acia.ReadStatus(IsSideEffectFree(in context));
        RecordGuestAccess(in context, offset, "read", value);
        return value;
    }

    private void WriteProgrammedReset(byte offset, byte value, in BusAccess context)
    {
        bool sideEffectFree = IsSideEffectFree(in context);
        acia.ProgrammedReset(sideEffectFree);
        if (!sideEffectFree)
        {
            RecordGuestAccess(in context, offset, "write", value);
        }
    }

    private byte ReadCommand(byte offset, in BusAccess context)
    {
        byte value = acia.Command;
        RecordGuestAccess(in context, offset, "read", value);
        return value;
    }

    private void WriteCommand(byte offset, byte value, in BusAccess context)
    {
        if (IsSideEffectFree(in context))
        {
            return;
        }

        double previousFrameBits = acia.FrameBits;
        acia.WriteCommand(value, sideEffectFree: false);
        RecordGuestAccess(in context, offset, "write", value);
        if (acia.FrameBits != previousFrameBits)
        {
            RescheduleUnfinishedTransfers();
        }

        NotifyGuestFraming();
        TryStartReceiveFrame();
    }

    private byte ReadControl(byte offset, in BusAccess context)
    {
        byte value = acia.Control;
        RecordGuestAccess(in context, offset, "read", value);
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
        acia.WriteControl(value, sideEffectFree: false);
        RecordGuestAccess(in context, offset, "write", value);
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

    private void HardwareReset()
    {
        acia.HardwareReset();
        lock (gate)
        {
            transmittedBytes.Clear();
            pendingEchoes.Clear();
        }

        ReleaseBusIrqSource();
        CancelPacingTimers();
        receiveShifterBusy = false;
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
        NotifyGuestFraming();
        TryStartReceiveFrame();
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
        acia.SetLineInputs(ctsAsserted, dsrAsserted, dcdAsserted);
        RecordLineTransitions();
        TryStartReceiveFrame();
        TryScheduleTransmit();
    }

    private void OnAciaIrqStateChanged(bool pending)
    {
        irqPending = pending;
        SyncBusIrqOutput();
        IrqStateChanged?.Invoke(pending);
    }

    private void SyncBusIrqOutput()
    {
        bool shouldAssert = !disposed && InterruptsEnabled && acia.IrqPending;
        if (shouldAssert)
        {
            AssertBusIrqSource();
            return;
        }

        ReleaseBusIrqSource();
    }

    private void AssertBusIrqSource()
    {
        if (irqSourceAsserted || !TryResolveIrqDeviceId(out int deviceId) || signals is null)
        {
            return;
        }

        // Bookkeeping is updated before Assert so a synchronous SignalChanged
        // subscriber that clears status bit 7 can deassert this source.
        irqSourceAsserted = true;
        signals.Assert(SignalLine.IRQ, deviceId, CurrentCycle());
        SyncBusIrqOutput();
    }

    private void ReleaseBusIrqSource()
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
        SyncBusIrqOutput();
    }

    private bool TryResolveIrqDeviceId(out int deviceId)
    {
        if (irqDeviceId is int cached)
        {
            deviceId = cached;
            return true;
        }

        IDeviceRegistry? registry = machine?.Devices;
        if (registry is null || SlotNumber is < 1 or > 7)
        {
            deviceId = 0;
            return false;
        }

        string wiringPath = $"Slot/{SlotNumber}/{DeviceType}";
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

    private Cycle CurrentCycle()
        => scheduler?.Now ?? eventContext?.Now ?? Cycle.Zero;

    private void RecordGuestAccess(in BusAccess context, byte offset, string direction, byte value)
    {
        if (!traceEnabled || IsSideEffectFree(in context))
        {
            return;
        }

        uint address = context.Address != 0
            ? context.Address
            : 0xC000u + (uint)(0x80 + (SlotNumber << 4) + offset);
        AppendTrace(new PocketSerialTraceEntry(
            context.Cycle != 0 ? context.Cycle : CurrentCycle(),
            $"${address:X4}",
            direction,
            value));
    }

    private void PrimeLineTrace()
    {
        tracedModemDsr = modemLines.Dsr;
        tracedModemDcd = modemLines.Dcd;
        tracedModemCts = modemLines.Cts;
        tracedModemRi = modemLines.Ri;
        tracedCardDsr = cardLines.Dsr;
        tracedCardDcd = cardLines.Dcd;
        tracedCardCts = cardLines.Cts;
        lineTracePrimed = true;
    }

    private void RecordLineTransitions()
    {
        if (!traceEnabled)
        {
            PrimeLineTrace();
            return;
        }

        if (!lineTracePrimed)
        {
            PrimeLineTrace();
            return;
        }

        RecordLineChange("modem-dsr", ref tracedModemDsr, modemLines.Dsr);
        RecordLineChange("modem-dcd", ref tracedModemDcd, modemLines.Dcd);
        RecordLineChange("modem-cts", ref tracedModemCts, modemLines.Cts);
        RecordLineChange("modem-ri", ref tracedModemRi, modemLines.Ri);
        RecordLineChange("card-dsr", ref tracedCardDsr, cardLines.Dsr);
        RecordLineChange("card-dcd", ref tracedCardDcd, cardLines.Dcd);
        RecordLineChange("card-cts", ref tracedCardCts, cardLines.Cts);
    }

    private void RecordLineChange(string name, ref bool previous, bool current)
    {
        if (previous == current)
        {
            return;
        }

        previous = current;
        AppendTrace(new PocketSerialTraceEntry(
            CurrentCycle(),
            name,
            "line",
            current ? (byte)1 : (byte)0));
    }

    private void AppendTrace(PocketSerialTraceEntry entry)
    {
        if (traceCount < traceRing.Length)
        {
            traceRing[(traceStart + traceCount) % traceRing.Length] = entry;
            traceCount++;
            return;
        }

        traceRing[traceStart] = entry;
        traceStart = (traceStart + 1) % traceRing.Length;
    }

    private void OnByteTransmitted(byte value)
    {
        if (!CaptureTransmittedBytes)
        {
            return;
        }

        lock (gate)
        {
            transmittedBytes.Add(value);
        }
    }

    private void OnAciaOutputsChanged()
    {
        if (!transportStarted)
        {
            return;
        }

        transport.SetDtr(acia.DtrAsserted);
        transport.SetRts(acia.RtsAsserted);
        transport.SetBreak(acia.BreakAsserted);
        NotifyGuestFraming();
        TryScheduleTransmit();
        TryStartReceiveFrame();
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
        transport.Start(this);
        transportStarted = true;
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

    private void RebindTransport(ISerialTransportFactory factory)
    {
        if (ReferenceEquals(transportFactory, factory))
        {
            return;
        }

        StopTransport();
        transport.Dispose();
        transportFactory = factory;
        transport = CreateTransport();
        StartTransport();
    }

    private void RequestDrain()
    {
        if (scheduler is null)
        {
            if (inlineDrainEnabled)
            {
                ApplyPostedWork();
            }

            return;
        }

        lock (gate)
        {
            if (drainPosted)
            {
                return;
            }

            drainPosted = true;
        }

        if (dispatcher is null)
        {
            Drain();
            return;
        }

        dispatcher.Post(Drain);
    }

    private void Drain()
    {
        if (scheduler is null)
        {
            ApplyPostedWork();
            return;
        }

        scheduler.ScheduleAfter(0, ScheduledEventKind.DeferredWork, 0, _ => ApplyPostedWork(), DeferredWorkTag);
    }

    private void RearmDrain()
    {
        bool pending;
        lock (gate)
        {
            drainPosted = false;
            pending = pendingHostWork.Count > 0;
        }

        if (pending)
        {
            RequestDrain();
        }

        TryScheduleTransmit();
    }

    private void ApplyPostedWork()
    {
        lock (gate)
        {
            if (applyingPostedWork)
            {
                drainAgain = true;
                return;
            }

            applyingPostedWork = true;
        }

        try
        {
            while (true)
            {
                List<PocketSerialHostWork> work;
                lock (gate)
                {
                    drainPosted = false;
                    drainAgain = false;
                    work = [.. pendingHostWork];
                    pendingHostWork.Clear();
                }

                foreach (PocketSerialHostWork item in work)
                {
                    ApplyHostWork(item);
                }

                TryStartReceiveFrame();
                UpdateReceiveBackpressure();

                lock (gate)
                {
                    if (!drainAgain && pendingHostWork.Count == 0)
                    {
                        applyingPostedWork = false;
                        return;
                    }
                }
            }
        }
        catch
        {
            lock (gate)
            {
                applyingPostedWork = false;
            }

            throw;
        }
    }

    private void OnTransmitShifterStarted() => TryScheduleTransmit();

    private void OnAciaTimingChanged()
    {
        RescheduleUnfinishedTransfers();
        NotifyGuestFraming();
    }

    private void OnEchoRequested(byte value)
    {
        if (!TryEnterTransmitWork())
        {
            lock (gate)
            {
                pendingEchoes.Enqueue(value);
                transmitWorkPending = true;
            }

            return;
        }

        try
        {
            if (!acia.TryStartEchoTransmit(value))
            {
                lock (gate)
                {
                    pendingEchoes.Enqueue(value);
                }
            }
        }
        finally
        {
            ExitTransmitWork();
        }
    }

    private void TryScheduleTransmit()
    {
        if (!TryEnterTransmitWork())
        {
            return;
        }

        try
        {
            do
            {
                lock (gate)
                {
                    transmitWorkPending = false;
                }

                TryScheduleTransmitOwned();
            }
            while (HasPendingTransmitWork());
        }
        finally
        {
            ExitTransmitWork();
        }
    }

    private void TryScheduleTransmitOwned()
    {
        if (!acia.TransmitShifterBusy)
        {
            byte echo = 0;
            bool hasEcho;
            lock (gate)
            {
                hasEcho = pendingEchoes.Count > 0;
                if (hasEcho)
                {
                    echo = pendingEchoes.Peek();
                }
            }

            if (hasEcho && acia.TryStartEchoTransmit(echo))
            {
                lock (gate)
                {
                    if (pendingEchoes.Count > 0)
                    {
                        pendingEchoes.Dequeue();
                    }
                }
            }

            if (!acia.TransmitShifterBusy)
            {
                return;
            }
        }

        if (scheduler is null)
        {
            DeliverTransmitFrameOwned();
            return;
        }

        if (transmitTimer is not null)
        {
            return;
        }

        transmitTimer = scheduler.ScheduleAfter(
            (ulong)TransmitCyclesPerFrame,
            ScheduledEventKind.DeviceTimer,
            0,
            _ => OnTransmitTimer(),
            TransmitTimerTag);
    }

    private void OnTransmitTimer()
    {
        transmitTimer = null;
        DeliverTransmitFrame();
    }

    private void DeliverTransmitFrame()
    {
        if (!TryEnterTransmitWork())
        {
            return;
        }

        try
        {
            DeliverTransmitFrameOwned();
        }
        finally
        {
            ExitTransmitWork();
        }
    }

    private void DeliverTransmitFrameOwned()
    {
        if (deliveringTransmit || !acia.TransmitShifterBusy)
        {
            return;
        }

        deliveringTransmit = true;
        try
        {
            if (!transport.TryEnqueueTransmit(acia.TransmitShifterByte))
            {
                ScheduleTransmitRetry();
                return;
            }

            transmitRetryPosted = false;
            acia.CompleteTransmit();
        }
        finally
        {
            deliveringTransmit = false;
        }

        TryScheduleTransmitOwned();
    }

    private bool TryEnterTransmitWork()
    {
        int threadId = Environment.CurrentManagedThreadId;
        lock (gate)
        {
            if (transmitWorkActive && transmitWorkThreadId != threadId)
            {
                transmitWorkPending = true;
                return false;
            }

            transmitWorkActive = true;
            transmitWorkThreadId = threadId;
            transmitWorkDepth++;
            return true;
        }
    }

    private void ExitTransmitWork()
    {
        bool rerun = false;
        lock (gate)
        {
            transmitWorkDepth--;
            if (transmitWorkDepth > 0)
            {
                return;
            }

            if (transmitWorkPending)
            {
                transmitWorkPending = false;
                rerun = true;
            }
            else
            {
                transmitWorkActive = false;
                transmitWorkThreadId = 0;
            }
        }

        if (rerun)
        {
            TryScheduleTransmit();
        }
    }

    private bool HasPendingTransmitWork()
    {
        lock (gate)
        {
            return transmitWorkPending;
        }
    }

    private void ScheduleTransmitRetry()
    {
        if (scheduler is null || transmitRetryPosted)
        {
            return;
        }

        transmitRetryPosted = true;
        transmitTimer = scheduler.ScheduleAfter(
            (ulong)TransmitCyclesPerFrame,
            ScheduledEventKind.DeviceTimer,
            0,
            _ =>
            {
                transmitTimer = null;
                transmitRetryPosted = false;
                DeliverTransmitFrame();
            },
            TransmitTimerTag);
    }

    private void ApplyModemSideLines(SerialLineState lines)
    {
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
    }

    private void NotifyGuestFraming()
    {
        if (!transportStarted)
        {
            return;
        }

        transport.SetGuestFraming(new PocketSerialGuestFraming(
            acia.TransmitBaud,
            acia.DataBits,
            acia.ParityMode,
            acia.StopBits));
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
        }
        finally
        {
            applyingPolicyLines = false;
        }
    }

    private void ApplyHostWork(PocketSerialHostWork work)
    {
        switch (work.Kind)
        {
            case PocketSerialHostWorkKind.Receive:
                lock (gate)
                {
                    if (receiveFifo.Count < config.ReceiveBufferBytes)
                    {
                        receiveFifo.Enqueue(work.Received);
                    }
                }

                break;
            case PocketSerialHostWorkKind.Lines:
                postedTransportLines = work.Lines;
                ApplyModemSideLines(work.Lines);
                break;
            case PocketSerialHostWorkKind.FarEnd:
                modemLines = modemLines with { FarEndDtr = work.FarEndDtr, FarEndRts = work.FarEndRts };
                ApplyMappedLines();
                break;
            case PocketSerialHostWorkKind.Session:
                ApplySessionEvent(work.SessionEvent);
                break;
            default:
                commandModeProtection = work.ProtectionEnabled;
                break;
        }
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

        lock (gate)
        {
            receiveFifo.Clear();
        }

        UpdateReceiveBackpressure();
    }

    private void QueueSessionEvent(PocketSerialSessionEvent sessionEvent)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        lock (gate)
        {
            pendingHostWork.Enqueue(new PocketSerialHostWork(
                PocketSerialHostWorkKind.Session,
                SessionEvent: sessionEvent));
        }

        RequestDrain();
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

    private void TryStartReceiveFrame()
    {
        lock (receiveClockGate)
        {
            if (clockingReceive)
            {
                receiveClockPending = true;
                return;
            }

            clockingReceive = true;
        }

        try
        {
            TryStartReceiveFrameUnlocked();
        }
        finally
        {
            bool again;
            lock (receiveClockGate)
            {
                clockingReceive = false;
                again = receiveClockPending;
                receiveClockPending = false;
            }

            if (again)
            {
                TryStartReceiveFrame();
            }
        }
    }

    private void TryStartReceiveFrameUnlocked()
    {
        if (!CanStartReceiveFrame())
        {
            return;
        }

        SerialReceivedByte next;
        lock (gate)
        {
            if (receiveFifo.Count == 0)
            {
                return;
            }

            next = receiveFifo.Dequeue();
        }

        UpdateReceiveBackpressure();
        receiveShifterByte = next;
        receiveShifterBusy = true;
        if (scheduler is null)
        {
            CompleteReceiveFrame();
            return;
        }

        receiveTimer = scheduler.ScheduleAfter(
            (ulong)ReceiveCyclesPerFrame,
            ScheduledEventKind.DeviceTimer,
            0,
            _ => OnReceiveTimer(),
            ReceiveTimerTag);
    }

    private bool CanStartReceiveFrame()
    {
        if (receiveShifterBusy || !acia.DtrAsserted || !dcdAsserted)
        {
            return false;
        }

        // Cards that have not yet received a scheduler still clock one holding-register
        // byte at a time so construction-time tests keep the pre-pacing contract.
        if (scheduler is null && acia.ReceiveHoldingFull)
        {
            return false;
        }

        if ((config.Transport.HonorRts ?? true) && !acia.RtsAsserted)
        {
            return false;
        }

        lock (gate)
        {
            return receiveFifo.Count > 0;
        }
    }

    private void OnReceiveTimer()
    {
        receiveTimer = null;
        CompleteReceiveFrame();
    }

    private void CompleteReceiveFrame()
    {
        if (!receiveShifterBusy)
        {
            return;
        }

        SerialReceivedByte next = receiveShifterByte;
        receiveShifterBusy = false;
        if (next.Break)
        {
            acia.ReportIncomingBreak();
        }

        bool holdingWasFull = acia.ReceiveHoldingFull;
        if (!acia.ReceiveByte(next.Value, next.ParityError, next.FramingError))
        {
            RequeueReceiveFront(next);
            return;
        }

        if (holdingWasFull)
        {
            overrunCount++;
        }

        TryStartReceiveFrame();
    }

    private void RequeueReceiveFront(SerialReceivedByte value)
    {
        lock (gate)
        {
            SerialReceivedByte[] rest = receiveFifo.ToArray();
            receiveFifo.Clear();
            receiveFifo.Enqueue(value);
            foreach (SerialReceivedByte item in rest)
            {
                receiveFifo.Enqueue(item);
            }
        }

        UpdateReceiveBackpressure();
    }

    private void RescheduleUnfinishedTransfers()
    {
        if (scheduler is null)
        {
            return;
        }

        if (acia.TransmitShifterBusy)
        {
            CancelTimer(ref transmitTimer);
            transmitRetryPosted = false;
            TryScheduleTransmit();
        }

        if (receiveShifterBusy)
        {
            CancelTimer(ref receiveTimer);
            receiveTimer = scheduler.ScheduleAfter(
                (ulong)ReceiveCyclesPerFrame,
                ScheduledEventKind.DeviceTimer,
                0,
                _ => OnReceiveTimer(),
                ReceiveTimerTag);
        }
    }

    private void CancelPacingTimers()
    {
        CancelTimer(ref transmitTimer);
        CancelTimer(ref receiveTimer);
        transmitRetryPosted = false;
        linePolicy.CancelTimers();
    }

    private void CancelTimer(ref EventHandle? handle)
    {
        if (handle is not { } pending)
        {
            return;
        }

        scheduler?.Cancel(pending);
        handle = null;
    }

    private int OccupiedReceiveBytes()
        => receiveFifo.Count + PendingReceiveCount();

    private int PendingReceiveCount()
        => pendingHostWork.Count(work => work.Kind == PocketSerialHostWorkKind.Receive);

    private void UpdateReceiveBackpressure()
    {
        lock (backpressureGate)
        {
            if (notifyingBackpressure)
            {
                backpressureNotifyPending = true;
                return;
            }

            notifyingBackpressure = true;
        }

        try
        {
            while (true)
            {
                PublishBackpressureIfChanged();
                lock (backpressureGate)
                {
                    if (!backpressureNotifyPending)
                    {
                        notifyingBackpressure = false;
                        return;
                    }

                    backpressureNotifyPending = false;
                }
            }
        }
        catch
        {
            lock (backpressureGate)
            {
                notifyingBackpressure = false;
            }

            throw;
        }
    }

    private void PublishBackpressureIfChanged()
    {
        bool canAccept;
        lock (gate)
        {
            canAccept = OccupiedReceiveBytes() < config.ReceiveBufferBytes;
        }

        bool full = !canAccept;
        if (receiveBackpressure == full)
        {
            return;
        }

        receiveBackpressure = full;
        ReceiveBackpressureChanged?.Invoke(canAccept);
    }
}