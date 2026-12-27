// <copyright file="PocketSerialCard.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using System.Text.Json;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Configuration;

using Serilog;

/// <summary>
/// PocketSerial slot card with a Synertek SY6551 ACIA at <c>$C0n8</c>–<c>$C0nB</c>.
/// </summary>
/// <remarks>
/// <para>
/// The card occupies slots 1–7 and drives every offset <c>$C0n0</c>–<c>$C0nF</c> so a
/// present card never returns a floating-bus byte. DIP reads, jumper and cable mapping,
/// and firmware modes follow the serial-port specification §6. Baud pacing, concrete
/// transports, and <c>SignalLine.IRQ</c> delivery are later stories; this card exposes
/// SW2-6 through <see cref="InterruptsEnabled"/> for interrupt delivery.
/// </para>
/// <para>
/// Modem-side lines enter through <see cref="SetModemLines"/>, pass through the cable
/// and jumper, and then drive the 6551. Each instance owns its ACIA, configuration,
/// line state, firmware, and byte seam.
/// </para>
/// </remarks>
[DeviceType("pocketserial")]
public sealed class PocketSerialCard : ISlotCard, IResetReceiver, IDisposable
{
    private static readonly HashSet<string> KnownTransportKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        "null",
        "local-ready",
        "loopback",
        "tcp-listener",
        "tcp-client",
        "hayes",
        "host-serial",
        "printer-sink",
    };

    private readonly SlotIOHandlers handlers = new();
    private readonly PocketSerialConfig config;
    private readonly Acia6551 acia;
    private readonly PocketSerialDip dip;
    private readonly PocketSerialFirmware firmware;
    private readonly ILogger? logger;
    private readonly List<byte> transmittedBytes = [];
    private readonly string jumper;
    private readonly string cable;
    private PocketSerialModemLines modemLines = PocketSerialModemLines.Ready;
    private PocketSerialCardLines cardLines;
    private int slotNumber;
    private bool ctsAsserted = true;
    private bool dsrAsserted = true;
    private bool dcdAsserted = true;
    private bool irqPending;
    private bool disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="PocketSerialCard"/> class with default configuration.
    /// </summary>
    public PocketSerialCard()
        : this(new PocketSerialConfig(), null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="PocketSerialCard"/> class.
    /// </summary>
    /// <param name="config">The PocketSerial configuration.</param>
    public PocketSerialCard(PocketSerialConfig config)
        : this(config, null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="PocketSerialCard"/> class.
    /// </summary>
    /// <param name="config">The PocketSerial configuration.</param>
    /// <param name="logger">Optional logger for configuration diagnostics.</param>
    public PocketSerialCard(PocketSerialConfig config, ILogger? logger)
    {
        ArgumentNullException.ThrowIfNull(config);
        this.config = Normalize(config.Clone());
        this.logger = logger?.ForContext<PocketSerialCard>();
        dip = new PocketSerialDip(this.config);
        firmware = new PocketSerialFirmware(this, this.config, dip, this.logger);
        jumper = PocketSerialJumper.Resolve(this.config.Jumper);
        cable = this.config.Cable;
        acia = new Acia6551(this.config.ExternalBaud);
        acia.IrqStateChanged += OnAciaIrqStateChanged;
        acia.ByteTransmitted += OnByteTransmitted;
        ApplyMappedLines();
        RegisterHandlers();
        WarnIfUnknownTransport();
        WarnIfUnknownWiring();
    }

    /// <summary>
    /// Raised when the ACIA IRQ flag changes. Interrupt delivery connects this to <c>SignalLine.IRQ</c>.
    /// </summary>
    public event Action<bool>? IrqStateChanged;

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
            slotNumber = value;
            firmware.SetSlot(value);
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
    /// Gets a value indicating whether the card is using the built-in disconnected byte path.
    /// </summary>
    /// <remarks>
    /// Until the transport host-service story binds <c>ISerialTransport</c>, every card uses
    /// this path: transmitted bytes are retained for tests and discarded from a guest peer,
    /// and received bytes arrive only by <see cref="InjectReceivedByte"/>.
    /// </remarks>
    public bool UsesDisconnectedPath { get; private init; } = true;

    /// <summary>
    /// Gets a value indicating whether the ACIA IRQ flag is set.
    /// </summary>
    public bool IrqPending => irqPending;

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
    public IReadOnlyList<byte> TransmittedBytes => transmittedBytes;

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
    /// </returns>
    public static PocketSerialCard FromProfileConfig(JsonElement? cardConfig, ILogger? logger = null)
    {
        if (cardConfig is not { ValueKind: JsonValueKind.Object } element)
        {
            return new(new PocketSerialConfig(), logger);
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
            return new(new PocketSerialConfig(), logger);
        }

        return new(parsed, logger);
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
        modemLines = new PocketSerialModemLines(
            Dsr: dsr,
            Dcd: dcd,
            Cts: cts,
            Ri: ri,
            Scts: scts ?? modemLines.Scts,
            FarEndDtr: farEndDtr ?? modemLines.FarEndDtr,
            FarEndRts: farEndRts ?? modemLines.FarEndRts);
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
    }

    /// <summary>
    /// Injects one received byte through the disconnected receive seam at the 6551.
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
    public void ClearTransmittedBytes() => transmittedBytes.Clear();

    /// <inheritdoc />
    public void Initialize(IEventContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        firmware.Attach(context);
    }

    /// <inheritdoc />
    public void Reset() => HardwareReset();

    /// <inheritdoc />
    public void OnResetAsserted(Cycle cycle) => HardwareReset();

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
        transmittedBytes.Clear();
        irqPending = false;
    }

    private static bool IsSideEffectFree(in BusAccess context)
        => context.IsSideEffectFree || context.IsDebugAccess;

    private static PocketSerialConfig Normalize(PocketSerialConfig source)
    {
        source.Dip ??= new PocketSerialConfig.PocketSerialDipConfig();
        source.Dip.Sw1 ??= new PocketSerialConfig.PocketSerialDipSw1Config();
        source.Dip.Sw2 ??= new PocketSerialConfig.PocketSerialDipSw2Config();
        source.Transport ??= new PocketSerialConfig.PocketSerialTransportConfig();
        source.Loopback ??= new PocketSerialConfig.PocketSerialLoopbackConfig();
        if (source.ExternalBaud < 1)
        {
            source.ExternalBaud = PocketSerialConfig.DefaultExternalBaud;
        }

        if (source.ReceiveBufferBytes < 1)
        {
            source.ReceiveBufferBytes = PocketSerialConfig.DefaultReceiveBufferBytes;
        }

        if (string.IsNullOrWhiteSpace(source.Firmware))
        {
            source.Firmware = "stub";
        }

        if (string.IsNullOrWhiteSpace(source.Jumper))
        {
            source.Jumper = "modem";
        }

        source.Cable = PocketSerialCable.Resolve(source);

        if (string.IsNullOrWhiteSpace(source.LinePolicy))
        {
            source.LinePolicy = "transport-default";
        }

        if (string.IsNullOrWhiteSpace(source.Transport.Kind))
        {
            source.Transport.Kind = "local-ready";
        }

        return source;
    }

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

    private byte ReadDipSw1(byte offset, in BusAccess context) => dip.EncodeSw1();

    private byte ReadDipSw2(byte offset, in BusAccess context)
    {
        byte value = dip.EncodeSw2();
        return ctsAsserted ? (byte)(value & 0xFE) : (byte)(value | 0x01);
    }

    private byte ReadData(byte offset, in BusAccess context)
        => acia.ReadData(IsSideEffectFree(in context));

    private void WriteData(byte offset, byte value, in BusAccess context)
        => acia.WriteData(value, IsSideEffectFree(in context));

    private byte ReadStatus(byte offset, in BusAccess context)
        => acia.ReadStatus(IsSideEffectFree(in context));

    private void WriteProgrammedReset(byte offset, byte value, in BusAccess context)
        => acia.ProgrammedReset(IsSideEffectFree(in context));

    private byte ReadCommand(byte offset, in BusAccess context) => acia.Command;

    private void WriteCommand(byte offset, byte value, in BusAccess context)
        => acia.WriteCommand(value, IsSideEffectFree(in context));

    private byte ReadControl(byte offset, in BusAccess context) => acia.Control;

    private void WriteControl(byte offset, byte value, in BusAccess context)
        => acia.WriteControl(value, IsSideEffectFree(in context));

    private void HardwareReset()
    {
        acia.HardwareReset();
        transmittedBytes.Clear();
        ApplyMappedLines();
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
        acia.SetLineInputs(ctsAsserted, dsrAsserted, dcdAsserted);
    }

    private void OnAciaIrqStateChanged(bool pending)
    {
        irqPending = pending;
        IrqStateChanged?.Invoke(pending);
    }

    private void OnByteTransmitted(byte value)
    {
        if (CaptureTransmittedBytes)
        {
            transmittedBytes.Add(value);
        }
    }

    private void WarnIfUnknownTransport()
    {
        if (KnownTransportKinds.Contains(config.Transport.Kind))
        {
            return;
        }

        logger?.Warning(
            "PocketSerial transport kind {Kind} is unknown. Using the disconnected byte path.",
            config.Transport.Kind);
    }

    private void WarnIfUnknownWiring()
    {
        if (!string.Equals(config.Jumper, PocketSerialJumper.Modem, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(config.Jumper, PocketSerialJumper.Terminal, StringComparison.OrdinalIgnoreCase))
        {
            logger?.Warning(
                "PocketSerial jumper {Jumper} is unknown. Using the modem jumper.",
                config.Jumper);
        }
    }
}