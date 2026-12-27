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
/// present card never returns a floating-bus byte. DIP and cable mapping, baud pacing,
/// concrete transports, and <c>SignalLine.IRQ</c> delivery are later stories; this card
/// exposes the register model, line hooks, IRQ-state notification, and a disconnected
/// byte seam those stories bind to.
/// </para>
/// <para>
/// Card-side CTS, DSR, and <c>/DCD</c> default to asserted until the DIP and cable story
/// maps modem-side lines. Each instance owns its ACIA, configuration, line state, and
/// byte seam.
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
    private readonly ILogger? logger;
    private readonly List<byte> transmittedBytes = [];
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
        acia = new Acia6551(this.config.ExternalBaud);
        acia.IrqStateChanged += OnAciaIrqStateChanged;
        acia.ByteTransmitted += OnByteTransmitted;
        ApplyLineInputs();
        RegisterHandlers();
        WarnIfUnknownTransport();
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
        set => slotNumber = value;
    }

    /// <inheritdoc />
    public SlotIOHandlers? IOHandlers => handlers;

    /// <inheritdoc />
    public IBusTarget? ROMRegion => null;

    /// <inheritdoc />
    public IBusTarget? ExpansionROMRegion => null;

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
    /// Gets a value indicating whether card-side CTS is asserted.
    /// </summary>
    public bool CtsAsserted => ctsAsserted;

    /// <summary>
    /// Gets a value indicating whether card-side DSR is asserted.
    /// </summary>
    public bool DsrAsserted => dsrAsserted;

    /// <summary>
    /// Gets a value indicating whether card-side <c>/DCD</c> is asserted.
    /// </summary>
    public bool DcdAsserted => dcdAsserted;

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

        try
        {
            PocketSerialConfig parsed = element.Deserialize<PocketSerialConfig>() ?? new();
            return new(parsed, logger);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            logger?.Warning(
                ex,
                "PocketSerial card config could not be read. Using the default serial settings.");
            return new(new PocketSerialConfig(), logger);
        }
    }

    /// <summary>
    /// Sets the card-side 6551 CTS, DSR, and <c>/DCD</c> inputs.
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
        ApplyLineInputs();
    }

    /// <summary>
    /// Injects one received byte through the disconnected receive seam.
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
    /// Clears the disconnected-path transmit capture list.
    /// </summary>
    public void ClearTransmittedBytes() => transmittedBytes.Clear();

    /// <inheritdoc />
    public void Initialize(IEventContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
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

        if (string.IsNullOrWhiteSpace(source.Cable))
        {
            source.Cable = "straight-modem";
        }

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

    private byte ReadDipSw1(byte offset, in BusAccess context) => EncodeSw1();

    private byte ReadDipSw2(byte offset, in BusAccess context)
    {
        byte value = EncodeSw2();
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
        ApplyLineInputs();
    }

    private void ApplyLineInputs() => acia.SetLineInputs(ctsAsserted, dsrAsserted, dcdAsserted);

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

    /// <summary>
    /// Encodes the default SW1 read until the DIP story fills the switches in.
    /// Closed (ON) reads as 0. Default is 9600 baud and Communications mode.
    /// </summary>
    private byte EncodeSw1()
    {
        int baud = config.Dip.Sw1.Baud;
        byte baudBits = baud switch
        {
            50 => 0b0001,
            75 => 0b0010,
            110 or 109 => 0b0011,
            135 or 134 => 0b0100,
            150 => 0b0101,
            300 => 0b0110,
            600 => 0b0111,
            1200 => 0b1000,
            1800 => 0b1001,
            2400 => 0b1010,
            3600 => 0b1011,
            4800 => 0b1100,
            7200 => 0b1101,
            9600 => 0b1110,
            19200 => 0b1111,
            _ => 0b1110,
        };

        // SSC SW1-1..SW1-4: ON reads 0. The table above uses OFF=1 for 9600 (1110).
        byte sw1 = (byte)(baudBits << 4);
        string mode = config.Dip.Sw1.Mode;
        if (string.Equals(mode, "printer", StringComparison.OrdinalIgnoreCase))
        {
            sw1 |= 0x02;
        }
        else if (string.Equals(mode, "sic-p8", StringComparison.OrdinalIgnoreCase)
            || string.Equals(mode, "p8", StringComparison.OrdinalIgnoreCase))
        {
            sw1 |= 0x01;
        }
        else if (string.Equals(mode, "sic-p8a", StringComparison.OrdinalIgnoreCase)
            || string.Equals(mode, "p8a", StringComparison.OrdinalIgnoreCase))
        {
            sw1 |= 0x03;
        }

        return sw1;
    }

    private byte EncodeSw2()
    {
        byte value = 0;
        if (config.Dip.Sw2.StopBits != 1)
        {
            value |= 0x80;
        }

        if (!config.Dip.Sw2.DelayAfterCr)
        {
            value |= 0x20;
        }

        value |= config.Dip.Sw2.LineWidth switch
        {
            40 => 0x00,
            72 => 0x04,
            132 => 0x0C,
            _ => 0x08,
        };

        if (!config.Dip.Sw2.LfAfterCr)
        {
            value |= 0x02;
        }

        return value;
    }
}