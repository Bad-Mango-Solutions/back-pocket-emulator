// <copyright file="NtscYiqDecode.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

using System.Runtime.CompilerServices;

using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Nine-dot adaptive YIQ decode for <see cref="NtscDecoder.FilteredYiq"/>.
/// </summary>
/// <remarks>
/// <para>
/// The color of dot <c>x</c> is a lookup of the packed window and the phase <c>x mod 4</c>.
/// The window is dots <c>x−4</c> through <c>x+4</c>. The oldest dot is bit 0. Dots before
/// 0 and at or past the active width are off, including unused bits in the last word.
/// The hot path slides a 64-bit register and writes four aligned dots per iteration.
/// </para>
/// <para>
/// A 4-dot periodic pattern has no mismatch, so its luma is the flat notch and the color
/// is the same at every phase. A narrow stroke mismatches and blends toward the sharp luma.
/// Lines without <see cref="ScanlineFlags.ColorBurst"/> expand through the white monochrome table.
/// </para>
/// </remarks>
internal static class NtscYiqDecode
{
    /// <summary>
    /// Dots in the centered window.
    /// </summary>
    private const int WindowDots = 9;

    /// <summary>
    /// Dots on each side of the center. Also the number of off dots before the line.
    /// </summary>
    private const int Radius = (WindowDots - 1) / 2;

    /// <summary>
    /// Color phases. One phase per dot of the subcarrier.
    /// </summary>
    private const int PhaseCount = 4;

    /// <summary>
    /// Mask for a packed window.
    /// </summary>
    private const ulong WindowMask = (1UL << WindowDots) - 1UL;

    /// <summary>
    /// Entries in one phase table.
    /// </summary>
    private const int TableLength = (int)WindowMask + 1;

    /// <summary>
    /// Bits the shift register must hold to color four aligned dots.
    /// </summary>
    private const int QuartetBits = WindowDots + PhaseCount - 1;

    /// <summary>
    /// Symmetric quadrature weights. Each phase sums to 6.
    /// </summary>
    private static readonly int[] QuadratureWeights = [1, 2, 3, 4, 4, 4, 3, 2, 1];

    /// <summary>
    /// BGRA8888 for phase 0. Index is the packed 9-dot window.
    /// </summary>
    private static readonly uint[] Phase0 = CreatePhaseTable(0);

    /// <summary>
    /// BGRA8888 for phase 1. Index is the packed 9-dot window.
    /// </summary>
    private static readonly uint[] Phase1 = CreatePhaseTable(1);

    /// <summary>
    /// BGRA8888 for phase 2. Index is the packed 9-dot window.
    /// </summary>
    private static readonly uint[] Phase2 = CreatePhaseTable(2);

    /// <summary>
    /// BGRA8888 for phase 3. Index is the packed 9-dot window.
    /// </summary>
    private static readonly uint[] Phase3 = CreatePhaseTable(3);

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
        ReadOnlySpan<uint> table0 = Phase0;
        ReadOnlySpan<uint> table1 = Phase1;
        ReadOnlySpan<uint> table2 = Phase2;
        ReadOnlySpan<uint> table3 = Phase3;
        ReadOnlySpan<uint> monochrome = MonochromeDots;
        int strideWords = signal.StrideWords;
        int lines = signal.Lines;
        int width = geometry.Width;
        Span<uint> filteredScratch = width == 0 ? Span<uint>.Empty : stackalloc uint[width];
        Span<uint> fourScratch = width == 0 ? Span<uint>.Empty : stackalloc uint[width];
        Span<byte> whiteScratch = width == 0 ? Span<byte>.Empty : stackalloc byte[width];
        Span<byte> solidScratch = width == 0 ? Span<byte>.Empty : stackalloc byte[width];
        int segmentCapacity = width == 0 ? 0 : (width / 2) + 1;
        Span<int> segmentStarts = segmentCapacity == 0 ? Span<int>.Empty : stackalloc int[segmentCapacity];
        Span<int> segmentEnds = segmentCapacity == 0 ? Span<int>.Empty : stackalloc int[segmentCapacity];
        Span<int> aboveStarts = segmentCapacity == 0 ? Span<int>.Empty : stackalloc int[segmentCapacity];
        Span<int> aboveEnds = segmentCapacity == 0 ? Span<int>.Empty : stackalloc int[segmentCapacity];
        Span<int> belowStarts = segmentCapacity == 0 ? Span<int>.Empty : stackalloc int[segmentCapacity];
        Span<int> belowEnds = segmentCapacity == 0 ? Span<int>.Empty : stackalloc int[segmentCapacity];
        Span<int> cacheStarts = segmentCapacity == 0 ? Span<int>.Empty : stackalloc int[segmentCapacity];
        Span<int> cacheEnds = segmentCapacity == 0 ? Span<int>.Empty : stackalloc int[segmentCapacity];
        int cacheLine = -1;
        int cacheCount = 0;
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
            else if ((lineFlags & ScanlineFlags.Text) != 0)
            {
                DecodeColorLine(lineWords, top, table0, table1, table2, table3);
            }
            else if ((lineFlags & ScanlineFlags.LoRes) != 0)
            {
                NtscWindowDecode.DecodeFourDotLine(lineWords, top);
                if (crispLoRes)
                {
                    NtscWindowDecode.ApplyCrispLoRes(top);
                }
            }
            else
            {
                NtscHiResDecode.DecodeLine(
                    dots,
                    flags,
                    strideWords,
                    line,
                    lines,
                    lineWords,
                    top,
                    filteredScratch,
                    fourScratch,
                    whiteScratch,
                    solidScratch,
                    segmentStarts,
                    segmentEnds,
                    aboveStarts,
                    aboveEnds,
                    belowStarts,
                    belowEnds,
                    cacheStarts,
                    cacheEnds,
                    ref cacheLine,
                    ref cacheCount);
            }

            for (int repeat = 1; repeat < FrameOutput.CompositeScanlineRepeat; repeat++)
            {
                top.CopyTo(FrameOutput.Row(bgraOutput, geometry, firstRow + repeat));
            }
        }
    }

    /// <summary>
    /// Writes the current 9-dot filtered color of every active dot.
    /// </summary>
    /// <param name="words">The packed dots of one line.</param>
    /// <param name="row">The destination row. Its length is the active width.</param>
    internal static void DecodeFilteredLine(ReadOnlySpan<ulong> words, Span<uint> row) =>
        DecodeColorLine(words, row, Phase0, Phase1, Phase2, Phase3);

    /// <summary>
    /// Looks up one filtered color from a packed 9-dot window and phase.
    /// </summary>
    /// <param name="phase">The subcarrier phase, <c>x &amp; 3</c>.</param>
    /// <param name="window">The packed window, oldest dot in bit 0.</param>
    /// <returns>The BGRA8888 pixel.</returns>
    internal static uint LookupFiltered(int phase, int window) =>
        (phase & (PhaseCount - 1)) switch
        {
            0 => Phase0[window],
            1 => Phase1[window],
            2 => Phase2[window],
            _ => Phase3[window],
        };

    private static void DecodeColorLine(
        ReadOnlySpan<ulong> words,
        Span<uint> row,
        ReadOnlySpan<uint> table0,
        ReadOnlySpan<uint> table1,
        ReadOnlySpan<uint> table2,
        ReadOnlySpan<uint> table3)
    {
        int width = row.Length;
        ulong shift = 0;
        int count = 0;
        int nextDot = -Radius;
        int x = 0;
        int aligned = width & ~(PhaseCount - 1);
        while (x < aligned)
        {
            if (count < QuartetBits)
            {
                Refill(ref shift, ref count, ref nextDot, words, width);
            }

            // A quartet needs 12 bits and then consumes 4, so one register yields (count - 8) / 4 groups.
            int batch = (count - (QuartetBits - PhaseCount)) >> 2;
            int remaining = (aligned - x) >> 2;
            if (batch > remaining)
            {
                batch = remaining;
            }

            for (int quartet = 0; quartet < batch; quartet++)
            {
                row[x] = table0[(int)(shift & WindowMask)];
                row[x + 1] = table1[(int)((shift >> 1) & WindowMask)];
                row[x + 2] = table2[(int)((shift >> 2) & WindowMask)];
                row[x + 3] = table3[(int)((shift >> 3) & WindowMask)];
                shift >>= PhaseCount;
                x += PhaseCount;
            }

            count -= batch << 2;
        }

        while (x < width)
        {
            if (count < WindowDots)
            {
                Refill(ref shift, ref count, ref nextDot, words, width);
            }

            int mask = (int)(shift & WindowMask);
            row[x] = (x & (PhaseCount - 1)) switch
            {
                0 => table0[mask],
                1 => table1[mask],
                2 => table2[mask],
                _ => table3[mask],
            };
            shift >>= 1;
            count--;
            x++;
        }
    }

    /// <summary>
    /// Appends the next dots to the shift register until it is full. Dots past the width are off.
    /// </summary>
    /// <param name="shift">The register. Bit 0 is the oldest loaded dot.</param>
    /// <param name="count">How many low bits of <paramref name="shift"/> are valid.</param>
    /// <param name="nextDot">The next dot index to load. Negative indexes are off.</param>
    /// <param name="words">The packed dots of one line.</param>
    /// <param name="width">The number of active dots.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Refill(
        ref ulong shift,
        ref int count,
        ref int nextDot,
        ReadOnlySpan<ulong> words,
        int width)
    {
        int room = Composite560Signal.BitsPerWord - count;
        ulong chunk = ReadDots(words, width, nextDot, room);
        shift |= chunk << count;
        count = Composite560Signal.BitsPerWord;
        nextDot += room;
    }

    /// <summary>
    /// Reads <paramref name="take"/> dots starting at <paramref name="start"/> into the low bits.
    /// </summary>
    /// <param name="words">The packed dots of one line, least significant bit first.</param>
    /// <param name="width">The number of active dots. Bits at this index and after are off.</param>
    /// <param name="start">The first dot index. Negative indexes are off.</param>
    /// <param name="take">How many dots to return, from 1 through 64.</param>
    /// <returns>The dots, oldest in bit 0. Indexes outside <c>0 .. width-1</c> are 0.</returns>
    private static ulong ReadDots(ReadOnlySpan<ulong> words, int width, int start, int take)
    {
        ulong packed = 0;
        int filled = 0;
        int dotIndex = start;
        if (dotIndex < 0)
        {
            int zeros = -dotIndex;
            if (zeros >= take)
            {
                return 0;
            }

            filled = zeros;
            dotIndex = 0;
        }

        while (filled < take && dotIndex < width)
        {
            int wordIndex = dotIndex >> Composite560Signal.WordShift;
            int bit = dotIndex & Composite560Signal.WordMask;
            int available = Composite560Signal.BitsPerWord - bit;
            int remainingWidth = width - dotIndex;
            int remainingTake = take - filled;
            int length = Math.Min(available, Math.Min(remainingWidth, remainingTake));
            ulong mask = length == Composite560Signal.BitsPerWord ? ulong.MaxValue : (1UL << length) - 1UL;
            ulong chunk = (words[wordIndex] >> bit) & mask;
            packed |= chunk << filled;
            filled += length;
            dotIndex += length;
        }

        return packed;
    }

    private static uint[] CreatePhaseTable(int phase)
    {
        var table = new uint[TableLength];
        Span<int> dots = stackalloc int[WindowDots];
        for (int mask = 0; mask < TableLength; mask++)
        {
            for (int tap = 0; tap < WindowDots; tap++)
            {
                dots[tap] = (mask >> tap) & 1;
            }

            table[mask] = ColorFromDots(phase, dots);
        }

        return table;
    }

    /// <summary>
    /// Converts one 9-dot window into a BGRA8888 pixel.
    /// </summary>
    /// <param name="phase">The subcarrier phase, <c>x &amp; 3</c>.</param>
    /// <param name="dots">Nine dots, index 0 oldest, each 0 or 1. The center dot is index 4.</param>
    /// <returns>The packed pixel, with alpha 255.</returns>
    private static uint ColorFromDots(int phase, ReadOnlySpan<int> dots)
    {
        const double Saturation = 0.90;
        const double ChromaDamp = 0.50;
        const double PhaseSum = 6.0;
        double yFlat = (dots[2] + (2.0 * dots[3]) + (2.0 * dots[4]) + (2.0 * dots[5]) + dots[6]) / 8.0;
        double ySharp = (dots[3] + (14.0 * dots[4]) + dots[5]) / 16.0;
        int mismatches = (dots[0] ^ dots[4])
            + (dots[1] ^ dots[5])
            + (dots[2] ^ dots[6])
            + (dots[3] ^ dots[7])
            + (dots[4] ^ dots[8]);
        double alpha = mismatches >= 2 ? 1.0 : (mismatches == 1 ? 0.5 : 0.0);
        double y = ((1.0 - alpha) * yFlat) + (alpha * ySharp);
        int c0 = 0;
        int c1 = 0;
        for (int tap = 0; tap < WindowDots; tap++)
        {
            if (dots[tap] == 0)
            {
                continue;
            }

            int weight = QuadratureWeights[tap];
            int subcarrier = (phase + tap) & (PhaseCount - 1);
            if (subcarrier == 0)
            {
                c0 += weight;
            }
            else if (subcarrier == 2)
            {
                c0 -= weight;
            }
            else if (subcarrier == 1)
            {
                c1 += weight;
            }
            else
            {
                c1 -= weight;
            }
        }

        double scale = Saturation * (1.0 - (ChromaDamp * alpha)) / (2.0 * PhaseSum);
        double nc0 = c0 * scale;
        double nc1 = c1 * scale;
        double phi = 48.0 * Math.PI / 180.0;
        double cosine = Math.Cos(phi);
        double sine = Math.Sin(phi);
        double i = (nc0 * cosine) - (nc1 * sine);
        double q = (nc0 * sine) + (nc1 * cosine);
        double red = y + (0.9563 * i) + (0.6210 * q);
        double green = y - (0.2721 * i) - (0.6474 * q);
        double blue = y - (1.1070 * i) + (1.7046 * q);
        return 0xFF000000u
            | ((uint)Quantize(red) << 16)
            | ((uint)Quantize(green) << 8)
            | Quantize(blue);
    }

    /// <summary>
    /// Quantizes one channel with banker's rounding and clamps it to a byte.
    /// </summary>
    /// <param name="channel">The channel value, nominally 0 through 1.</param>
    /// <returns>The clamped byte.</returns>
    private static byte Quantize(double channel) =>
        (byte)Math.Clamp((int)Math.Round(channel * 255.0, MidpointRounding.ToEven), 0, 255);
}