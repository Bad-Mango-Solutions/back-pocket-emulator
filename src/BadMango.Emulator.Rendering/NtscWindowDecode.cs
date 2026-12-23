// <copyright file="NtscWindowDecode.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

using System.Runtime.CompilerServices;

using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Four-dot NTSC decode for <see cref="NtscFrameProvider"/>.
/// </summary>
/// <remarks>
/// <para>
/// The color of dot <c>x</c> is a lookup of the packed window and the phase
/// <c>(x + 1) mod 4</c>. The window's oldest dot is bit 0. The hot path reads a
/// precomputed table of four aligned dots, so a pixel is a load and a store with
/// no per-dot branch. Dots before <c>x = 0</c> are off, which is a zero history.
/// </para>
/// <para>
/// <see cref="Palette"/> is this provider's copy of the 16 lo-res colors.
/// <see cref="DisplayColors"/> is not modified. Lines without
/// <see cref="ScanlineFlags.ColorBurst"/> expand through the white monochrome table.
/// </para>
/// </remarks>
internal static class NtscWindowDecode
{
    /// <summary>
    /// Dots in the sliding window, and the bit count of one lo-res color.
    /// </summary>
    private const int WindowBits = 4;

    /// <summary>
    /// Color phases. One phase per dot of the window.
    /// </summary>
    private const int PhaseCount = WindowBits;

    /// <summary>
    /// Mask for a packed window. Also the mask for one quartet of dots.
    /// </summary>
    private const int NibbleMask = (1 << WindowBits) - 1;

    /// <summary>
    /// Bits of history carried into a quartet: the three dots before it.
    /// </summary>
    private const int HistoryBits = WindowBits - 1;

    /// <summary>
    /// Mask for <see cref="HistoryBits"/>. A clear history means the dots before the line are off.
    /// </summary>
    private const int HistoryMask = (1 << HistoryBits) - 1;

    /// <summary>
    /// Bit position, inside the history, of the most recently emitted dot.
    /// </summary>
    private const int NewestHistoryBit = WindowBits - 2;

    /// <summary>
    /// Dots in one lo-res or double lo-res cell.
    /// </summary>
    private const int LoResCellDots = 7;

    /// <summary>
    /// First dot inside a cell whose 4-dot window sits inside that cell.
    /// </summary>
    private const int LoResCellSample = 3;

    /// <summary>
    /// The 16 Apple II colors, index 0 through 15. Copied from <see cref="DisplayColors"/>.
    /// </summary>
    private static readonly uint[] Palette = CreatePalette();

    /// <summary>
    /// Color for each packed window and phase. Index is <c>(window * PhaseCount) + phase</c>.
    /// </summary>
    private static readonly uint[] WindowPhase = CreateWindowPhase(Palette);

    /// <summary>
    /// Four output pixels for one aligned quartet. Index is
    /// <c>((nibble &lt;&lt; HistoryBits) | history) * WindowBits</c>. Quartets start at a
    /// multiple of four dots, so their phases are 1, 2, 3, 0.
    /// </summary>
    private static readonly uint[] Quartets = CreateQuartets(WindowPhase);

    /// <summary>
    /// White-monochrome expansion for burst-off lines.
    /// </summary>
    private static readonly uint[] MonochromeDots = MonochromeExpansion.CreateTable(
        GreyscaleFrameProvider.Phosphor,
        GreyscaleFrameProvider.Background);

    /// <summary>
    /// Writes the doubled NTSC frame. Signal spans are taken once.
    /// </summary>
    /// <param name="signal">The composite signal. Burst is read once per line.</param>
    /// <param name="bgraOutput">The destination pixels.</param>
    /// <param name="monochromeTextLines">
    /// When <see langword="true"/>, a burst-on line flagged <see cref="ScanlineFlags.Text"/> is white monochrome.
    /// </param>
    /// <param name="crispLoRes">
    /// When <see langword="true"/>, a burst-on line flagged <see cref="ScanlineFlags.LoRes"/> fills each
    /// 7-dot cell from the 4-dot color inside that cell.
    /// </param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="signal"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="bgraOutput"/> is shorter than stride times height.
    /// </exception>
    internal static void Provide(
        ICompositeSignal signal,
        Span<uint> bgraOutput,
        bool monochromeTextLines,
        bool crispLoRes)
    {
        ArgumentNullException.ThrowIfNull(signal);
        VideoFrameGeometry geometry = FrameOutput.CompositeGeometry(signal);
        FrameOutput.RequireDestination(bgraOutput, geometry);
        ReadOnlySpan<ulong> dots = signal.Dots.Span;
        ReadOnlySpan<ScanlineFlags> flags = signal.LineFlags.Span;
        ReadOnlySpan<uint> quartets = Quartets;
        ReadOnlySpan<uint> windowPhase = WindowPhase;
        ReadOnlySpan<uint> monochrome = MonochromeDots;
        int strideWords = signal.StrideWords;
        int lines = signal.Lines;
        for (int line = 0; line < lines; line++)
        {
            int firstRow = line * FrameOutput.CompositeScanlineRepeat;
            Span<uint> top = FrameOutput.Row(bgraOutput, geometry, firstRow);
            ReadOnlySpan<ulong> lineWords = dots.Slice(line * strideWords, strideWords);
            ScanlineFlags lineFlags = flags[line];
            bool drawMonochrome = (lineFlags & ScanlineFlags.ColorBurst) == 0
                || (monochromeTextLines && (lineFlags & ScanlineFlags.Text) != 0);
            if (drawMonochrome)
            {
                MonochromeExpansion.ExpandLine(lineWords, top, monochrome);
            }
            else
            {
                DecodeColorLine(lineWords, top, quartets, windowPhase);
                if (crispLoRes && (lineFlags & ScanlineFlags.LoRes) != 0)
                {
                    ApplyCrispLoRes(top);
                }
            }

            for (int repeat = 1; repeat < FrameOutput.CompositeScanlineRepeat; repeat++)
            {
                top.CopyTo(FrameOutput.Row(bgraOutput, geometry, firstRow + repeat));
            }
        }
    }

    /// <summary>
    /// Writes the 4-dot color of every active dot. Dots before 0 are off.
    /// </summary>
    /// <param name="words">The packed dots of one line.</param>
    /// <param name="row">The destination row. Its length is the active width.</param>
    internal static void DecodeFourDotLine(ReadOnlySpan<ulong> words, Span<uint> row) =>
        DecodeColorLine(words, row, Quartets, WindowPhase);

    /// <summary>
    /// Writes the 4-dot color of every active dot through caller-supplied tables.
    /// </summary>
    /// <param name="words">The packed dots of one line.</param>
    /// <param name="row">The destination row. Its length is the active width.</param>
    /// <param name="quartets">Four-pixel quartet table.</param>
    /// <param name="windowPhase">Per-window, per-phase color table.</param>
    internal static void DecodeFourDotLine(
        ReadOnlySpan<ulong> words,
        Span<uint> row,
        ReadOnlySpan<uint> quartets,
        ReadOnlySpan<uint> windowPhase) =>
        DecodeColorLine(words, row, quartets, windowPhase);

    /// <summary>
    /// Builds shaded copies of the 4-dot quartet and window tables.
    /// </summary>
    /// <param name="phosphor">The phosphor color at full luminance.</param>
    /// <param name="background">The background color at zero luminance.</param>
    /// <returns>The shaded quartet table and the shaded window-phase table.</returns>
    internal static (uint[] Quartets, uint[] WindowPhase) CreateShadedFourDotTables(
        uint phosphor,
        uint background) =>
        (ShadeTable(Quartets, phosphor, background), ShadeTable(WindowPhase, phosphor, background));

    /// <summary>
    /// Fills each 7-dot cell from the 4-dot color of dots 3 through 6 of that cell.
    /// </summary>
    /// <param name="row">A row already holding the plain 4-dot colors.</param>
    internal static void ApplyCrispLoRes(Span<uint> row)
    {
        int width = row.Length;
        for (int x = 0; x < width; x++)
        {
            int remainder = x % LoResCellDots;
            if (remainder < LoResCellSample)
            {
                int sample = x - remainder + LoResCellSample;
                row[x] = sample < width ? row[sample] : row[x];
            }
        }
    }

    private static void DecodeColorLine(
        ReadOnlySpan<ulong> words,
        Span<uint> row,
        ReadOnlySpan<uint> quartets,
        ReadOnlySpan<uint> windowPhase)
    {
        int width = row.Length;
        uint history = 0;
        int x = 0;
        for (int wordIndex = 0; wordIndex < words.Length && x < width; wordIndex++)
        {
            ulong word = words[wordIndex];
            int bits = width - x;
            bits = bits > Composite560Signal.BitsPerWord ? Composite560Signal.BitsPerWord : bits;
            int quartetCount = bits >> 2;
            for (int quartet = 0; quartet < quartetCount; quartet++)
            {
                int nibble = (int)word & NibbleMask;
                WriteQuartet(quartets, (nibble << HistoryBits) | (int)history, row, x);
                history = (uint)(nibble >> 1) & HistoryMask;
                word >>= WindowBits;
                x += WindowBits;
            }

            int remainder = bits & (WindowBits - 1);
            for (int dot = 0; dot < remainder; dot++)
            {
                uint bit = (uint)word & 1u;
                word >>= 1;
                int window = (int)((history & HistoryMask) | (bit << HistoryBits));
                int phase = (x + 1) & (PhaseCount - 1);
                row[x] = windowPhase[(window * PhaseCount) + phase];
                history = (history >> 1) | (bit << NewestHistoryBit);
                x++;
            }
        }
    }

    /// <summary>
    /// Writes one four-pixel table entry. The four stores match <see cref="WindowBits"/>.
    /// </summary>
    /// <param name="table">The quartet table.</param>
    /// <param name="index">The nibble-and-history key.</param>
    /// <param name="row">The destination row.</param>
    /// <param name="x">The first pixel index in <paramref name="row"/>.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteQuartet(ReadOnlySpan<uint> table, int index, Span<uint> row, int x)
    {
        int offset = index * WindowBits;
        row[x] = table[offset];
        row[x + 1] = table[offset + 1];
        row[x + 2] = table[offset + 2];
        row[x + 3] = table[offset + 3];
    }

    private static uint[] ShadeTable(uint[] source, uint phosphor, uint background)
    {
        var shaded = new uint[source.Length];
        for (int index = 0; index < source.Length; index++)
        {
            shaded[index] = ShadedMonochrome.ShadePixel(source[index], phosphor, background);
        }

        return shaded;
    }

    private static uint[] CreatePalette() =>
    [
        DisplayColors.LoResBlack,
        DisplayColors.LoResMagenta,
        DisplayColors.LoResDarkBlue,
        DisplayColors.LoResPurple,
        DisplayColors.LoResDarkGreen,
        DisplayColors.LoResGray1,
        DisplayColors.LoResMediumBlue,
        DisplayColors.LoResLightBlue,
        DisplayColors.LoResBrown,
        DisplayColors.LoResOrange,
        DisplayColors.LoResGray2,
        DisplayColors.LoResPink,
        DisplayColors.LoResLightGreen,
        DisplayColors.LoResYellow,
        DisplayColors.LoResAqua,
        DisplayColors.LoResWhite,
    ];

    private static uint[] CreateWindowPhase(ReadOnlySpan<uint> palette)
    {
        var table = new uint[(NibbleMask + 1) * PhaseCount];
        for (int window = 0; window <= NibbleMask; window++)
        {
            for (int phase = 0; phase < PhaseCount; phase++)
            {
                table[(window * PhaseCount) + phase] = palette[RotateLeft(window, phase)];
            }
        }

        return table;
    }

    private static uint[] CreateQuartets(ReadOnlySpan<uint> windowPhase)
    {
        var table = new uint[(NibbleMask + 1) * (HistoryMask + 1) * WindowBits];
        for (int nibble = 0; nibble <= NibbleMask; nibble++)
        {
            for (int history = 0; history <= HistoryMask; history++)
            {
                int oldest = history & 1;
                int middle = (history >> 1) & 1;
                int newest = (history >> NewestHistoryBit) & 1;
                int dot0 = nibble & 1;
                int dot1 = (nibble >> 1) & 1;
                int dot2 = (nibble >> 2) & 1;
                int dot3 = (nibble >> 3) & 1;
                int window0 = oldest | (middle << 1) | (newest << 2) | (dot0 << 3);
                int window1 = middle | (newest << 1) | (dot0 << 2) | (dot1 << 3);
                int window2 = newest | (dot0 << 1) | (dot1 << 2) | (dot2 << 3);
                int window3 = dot0 | (dot1 << 1) | (dot2 << 2) | (dot3 << 3);
                int offset = ((nibble << HistoryBits) | history) * WindowBits;

                // x is a multiple of four, so (x + 1) mod 4 walks 1, 2, 3, 0.
                table[offset] = windowPhase[(window0 * PhaseCount) + 1];
                table[offset + 1] = windowPhase[(window1 * PhaseCount) + 2];
                table[offset + 2] = windowPhase[(window2 * PhaseCount) + 3];
                table[offset + 3] = windowPhase[(window3 * PhaseCount) + 0];
            }
        }

        return table;
    }

    /// <summary>
    /// Rotates a 4-bit window left by <paramref name="phase"/> bits.
    /// </summary>
    /// <param name="window">The packed window, oldest dot in bit 0.</param>
    /// <param name="phase">The rotation count, already reduced mod 4 by the caller when it is a phase.</param>
    /// <returns>The lo-res color index.</returns>
    private static int RotateLeft(int window, int phase)
    {
        int shift = phase & (PhaseCount - 1);
        return shift == 0
            ? window
            : ((window << shift) | (window >> (WindowBits - shift))) & NibbleMask;
    }
}