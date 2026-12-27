// <copyright file="PocketSerialDip.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using BadMango.Emulator.Core.Configuration;

/// <summary>
/// Encodes PocketSerial SW1 and SW2 DIP reads and the unread SW1-7 / SW2-6 / SW2-7 straps.
/// </summary>
/// <remarks>
/// Closed (ON) reads as 0 and open (OFF) reads as 1, matching the serial-port specification §6.1 and §6.2.
/// SW2-6 is not guest-readable; interrupt delivery reads <see cref="InterruptsEnabled"/>.
/// </remarks>
internal sealed class PocketSerialDip
{
    private readonly PocketSerialConfig.PocketSerialDipSw1Config sw1;
    private readonly PocketSerialConfig.PocketSerialDipSw2Config sw2;

    /// <summary>
    /// Initializes a new instance of the <see cref="PocketSerialDip"/> class.
    /// </summary>
    /// <param name="config">The card configuration that owns the DIP settings.</param>
    public PocketSerialDip(PocketSerialConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        sw1 = config.Dip.Sw1;
        sw2 = config.Dip.Sw2;
    }

    /// <summary>
    /// Gets a value indicating whether SW2-6 connects ACIA IRQ to the bus.
    /// </summary>
    public bool InterruptsEnabled => sw2.Interrupts;

    /// <summary>
    /// Gets a value indicating whether SW1-7 OFF / SW2-7 ON feeds secondary CTS onto 6551 <c>/DCD</c>.
    /// </summary>
    public bool UsesSecondaryCtsForDcd
        => sw2.SctsForDcd
            || string.Equals(sw1.DcdSource, "scts", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Gets the firmware default baud selected by SW1-1 through SW1-4.
    /// </summary>
    public int Baud => sw1.Baud;

    /// <summary>
    /// Gets the firmware stop-bit default selected by SW2-1.
    /// </summary>
    public int StopBits => sw2.StopBits == 2 ? 2 : 1;

    /// <summary>
    /// Maps a firmware baud to the SW1-1–SW1-4 nibble. OFF reads as 1.
    /// </summary>
    /// <param name="baud">The configured baud.</param>
    /// <returns>The four-bit baud code.</returns>
    public static byte BaudBits(int baud)
        => baud switch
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

    /// <summary>
    /// Encodes the SW1 read at <c>$C0n1</c>.
    /// </summary>
    /// <returns>The guest-visible SW1 byte.</returns>
    public byte EncodeSw1()
    {
        byte sw1Value = (byte)(BaudBits(sw1.Baud) << 4);
        string mode = sw1.Mode;
        if (string.Equals(mode, "printer", StringComparison.OrdinalIgnoreCase))
        {
            sw1Value |= 0x02;
        }
        else if (string.Equals(mode, "sic-p8", StringComparison.OrdinalIgnoreCase)
            || string.Equals(mode, "p8", StringComparison.OrdinalIgnoreCase))
        {
            sw1Value |= 0x01;
        }
        else if (string.Equals(mode, "sic-p8a", StringComparison.OrdinalIgnoreCase)
            || string.Equals(mode, "p8a", StringComparison.OrdinalIgnoreCase))
        {
            sw1Value |= 0x03;
        }

        return sw1Value;
    }

    /// <summary>
    /// Encodes the SW2 read at <c>$C0n2</c> without the live CTS bit.
    /// </summary>
    /// <returns>The SW2 byte with bit 0 clear.</returns>
    public byte EncodeSw2()
    {
        byte value = 0;
        if (sw2.StopBits != 1)
        {
            value |= 0x80;
        }

        if (!sw2.DelayAfterCr)
        {
            value |= 0x20;
        }

        value |= sw2.LineWidth switch
        {
            40 => 0x00,
            72 => 0x04,
            132 => 0x0C,
            _ => 0x08,
        };

        if (!sw2.LfAfterCr)
        {
            value |= 0x02;
        }

        return value;
    }
}