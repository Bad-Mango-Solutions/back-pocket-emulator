// <copyright file="ScannerAddress.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Computes the Apple IIe scanner fetch address for a frame position.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Compute"/> uses a display-relative line. Vertical 0 is the top displayed
/// line (vertical counter <c>$100</c>), 191 is the last displayed line (<c>$1BF</c>),
/// and 192 is the first vertical-blanking line (<c>$1C0</c>). Lines 256–261 are the
/// last six blanking lines, counters <c>$FA</c>–<c>$FF</c>. Step 5 reuses this origin
/// with display-relative lines. The floating bus does not: its frame opens at vertical
/// blanking, <see cref="DisplayLines"/> before the top displayed line.
/// </para>
/// <para>
/// Horizontal cycles 0–24 are horizontal blanking and 25–64 are the forty displayed
/// bytes. Sather, <i>Understanding the Apple IIe</i>, chapter 5: the IIe IOU does not
/// add <c>$1000</c> to text-mode addresses during horizontal blanking. That offset is
/// Apple II/II+ behavior (AppleWin notes the same split) and is not applied here.
/// </para>
/// <para>
/// Text addresses are built from V3–VB. V0–V2 select the character-generator row, so
/// eight scanlines share one text address. Hi-res addresses do use V0–V2, as the 1K
/// block select.
/// </para>
/// </remarks>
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

    /// <summary>
    /// Displayed scanlines. Vertical 0 through this count minus one are the picture.
    /// </summary>
    public const int DisplayLines = 192;

    /// <summary>
    /// Vertical-blanking scanlines. The blanking region begins at <see cref="DisplayLines"/>.
    /// </summary>
    public const int VBlankLines = LinesPerFrame - DisplayLines;

    private static readonly byte[] VerticalCounterByLine = BuildVerticalCounterTable();
    private static readonly byte[] HorizontalCounterByCycle = BuildHorizontalCounterTable();
    private static readonly ushort[] RowOffsetByVerticalCounter = BuildRowOffsetTable();
    private static readonly ushort[] HiResBlockOffsetByVerticalCounter = BuildHiResBlockOffsetTable();
    private static readonly ushort[,] ColumnOffsetByGroupAndHorizontalCounter = BuildColumnOffsetTable();

    /// <summary>
    /// Computes the scanner address for a display-relative line and cycle.
    /// </summary>
    /// <param name="vertical">
    /// Display-relative scanline. Zero is the top displayed line, not the first blanking line.
    /// </param>
    /// <param name="horizontal">Cycle within the scanline, 0–24 blanking and 25–64 displayed.</param>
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
        return (ushort)(textBase + rowOffset + columnOffset);
    }

    private static int Normalize(int value, int modulus)
    {
        int reduced = value % modulus;
        return reduced < 0 ? reduced + modulus : reduced;
    }

    /// <summary>
    /// Maps a display-relative line onto the low eight bits of the vertical counter.
    /// Line 0 is counter <c>$100</c> (low byte 0). Lines 256–261 are <c>$FA</c>–<c>$FF</c>.
    /// </summary>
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