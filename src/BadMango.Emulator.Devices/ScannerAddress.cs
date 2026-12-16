// <copyright file="ScannerAddress.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Computes the Apple IIe scanner fetch address for a frame position.
/// </summary>
public static class ScannerAddress
{
    /// <summary>
    /// Cycles in one scanline.
    /// </summary>
    public const int CyclesPerLine = 65;

    /// <summary>
    /// Scanlines in one NTSC frame.
    /// </summary>
    public const int LinesPerFrame = 262;

    private static readonly byte[] VerticalCounterByLine = BuildVerticalCounterTable();
    private static readonly byte[] HorizontalCounterByCycle = BuildHorizontalCounterTable();
    private static readonly ushort[] RowOffsetByVerticalCounter = BuildRowOffsetTable();
    private static readonly ushort[] HiResBlockOffsetByVerticalCounter = BuildHiResBlockOffsetTable();
    private static readonly ushort[] HBlankOffsetByCycle = BuildHBlankOffsetTable();
    private static readonly ushort[,] ColumnOffsetByGroupAndHorizontalCounter = BuildColumnOffsetTable();

    /// <summary>
    /// Computes the scanner address for a line/cycle and display-switch state.
    /// </summary>
    /// <param name="vertical">Vertical line counter.</param>
    /// <param name="horizontal">Horizontal cycle within the line.</param>
    /// <param name="switches">The live display-switch state.</param>
    /// <returns>The physical video fetch address.</returns>
    public static ushort Compute(int vertical, int horizontal, DisplaySwitchState switches)
    {
        int normalizedVertical = Normalize(vertical, LinesPerFrame);
        int normalizedHorizontal = Normalize(horizontal, CyclesPerLine);
        int verticalCounter = VerticalCounterByLine[normalizedVertical];
        int horizontalCounter = HorizontalCounterByCycle[normalizedHorizontal];
        int rowGroup = (verticalCounter >> 6) & 0x03;
        ushort rowOffset = RowOffsetByVerticalCounter[verticalCounter];
        ushort columnOffset = ColumnOffsetByGroupAndHorizontalCounter[rowGroup, horizontalCounter];

        bool page2 = switches[DisplaySwitch.Page2] && !switches[DisplaySwitch.Store80];
        bool mixedTextWindow = switches[DisplaySwitch.Mixed] && (verticalCounter & 0xA0) == 0xA0;
        bool hires = !switches[DisplaySwitch.Text] && switches[DisplaySwitch.HiRes] && !mixedTextWindow;

        if (hires)
        {
            ushort baseAddress = page2 ? (ushort)0x4000 : (ushort)0x2000;
            return (ushort)(baseAddress + HiResBlockOffsetByVerticalCounter[verticalCounter] + rowOffset + columnOffset);
        }

        ushort textBase = page2 ? (ushort)0x0800 : (ushort)0x0400;
        return (ushort)(textBase + HBlankOffsetByCycle[normalizedHorizontal] + rowOffset + columnOffset);
    }

    private static int Normalize(int value, int modulus)
    {
        int reduced = value % modulus;
        return reduced < 0 ? reduced + modulus : reduced;
    }

    private static byte[] BuildVerticalCounterTable()
    {
        var table = new byte[LinesPerFrame];
        for (int line = 0; line < table.Length; line++)
        {
            table[line] = (byte)(line >= 256 ? line - 6 : line + 256);
        }

        return table;
    }

    private static byte[] BuildHorizontalCounterTable()
    {
        var table = new byte[CyclesPerLine];
        for (int cycle = 0; cycle < table.Length; cycle++)
        {
            int adjusted = (cycle + 40) % CyclesPerLine;
            table[cycle] = (byte)((24 + adjusted - (adjusted >= 41 ? 1 : 0)) % 64);
        }

        return table;
    }

    private static ushort[] BuildRowOffsetTable()
    {
        var table = new ushort[512];
        for (int verticalCounter = 0; verticalCounter < table.Length; verticalCounter++)
        {
            table[verticalCounter] = (ushort)(((verticalCounter >> 3) & 0x07) * 128);
        }

        return table;
    }

    private static ushort[] BuildHiResBlockOffsetTable()
    {
        var table = new ushort[512];
        for (int verticalCounter = 0; verticalCounter < table.Length; verticalCounter++)
        {
            table[verticalCounter] = (ushort)((verticalCounter & 0x07) * 1024);
        }

        return table;
    }

    private static ushort[] BuildHBlankOffsetTable()
    {
        var table = new ushort[CyclesPerLine];
        for (int cycle = 0; cycle < table.Length; cycle++)
        {
            table[cycle] = cycle < 25 ? (ushort)0x1000 : (ushort)0x0000;
        }

        return table;
    }

    private static ushort[,] BuildColumnOffsetTable()
    {
        var table = new ushort[4, 64];
        for (int rowGroup = 0; rowGroup < 4; rowGroup++)
        {
            for (int horizontalCounter = 0; horizontalCounter < 64; horizontalCounter++)
            {
                int lowBits = horizontalCounter & 0x07;
                int nibble = (13 + (horizontalCounter >> 3) + (5 * rowGroup)) & 0x0F;
                table[rowGroup, horizontalCounter] = (ushort)(lowBits + (nibble << 3));
            }
        }

        return table;
    }
}