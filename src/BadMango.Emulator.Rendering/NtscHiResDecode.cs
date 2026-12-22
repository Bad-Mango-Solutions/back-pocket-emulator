// <copyright file="NtscHiResDecode.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

using System.Runtime.CompilerServices;

using BadMango.Emulator.Devices;

/// <summary>
/// Hi-res and double hi-res color correction for <see cref="NtscDecoder.FilteredYiq"/>.
/// </summary>
/// <remarks>
/// <para>
/// The row starts from the current filtered output. A dot whose every channel is at least
/// <see cref="WhiteChannel"/> never changes. Any other dot is recolored only when it is more
/// than <see cref="WhiteRadius"/> dots from such a white dot, or when it sits in a run of
/// <see cref="SolidRunDots"/> or more dots of one 4-dot color whose channels span more than
/// <see cref="SolidChannelSpan"/>. The replacement color depends only on dots
/// <c>x−6</c> through <c>x+6</c> and the phase, and is stored in a static immutable table.
/// </para>
/// <para>
/// A lone piece of 1 to 3 on-dots keeps the filtered output when a run of 4 or more dots is
/// within 8 dots on its own row, or within 2 dots on the row above or below. Only hi-res rows
/// count as neighbors. Neighboring rows are read only for those pieces.
/// </para>
/// </remarks>
internal static class NtscHiResDecode
{
    /// <summary>
    /// Dots on each side of the center that the recolor table inspects.
    /// </summary>
    private const int AreaRadius = 6;

    /// <summary>
    /// Dots in the recolor window, <c>x−6</c> through <c>x+6</c>.
    /// </summary>
    private const int AreaDots = (AreaRadius * 2) + 1;

    /// <summary>
    /// Entries in one phase of the recolor table.
    /// </summary>
    private const int AreaPatterns = 1 << AreaDots;

    /// <summary>
    /// Color phases. The recolor depends on <c>x &amp; 3</c>.
    /// </summary>
    private const int PhaseCount = 4;

    /// <summary>
    /// A filtered channel at least this bright counts as white.
    /// </summary>
    private const int WhiteChannel = 200;

    /// <summary>
    /// Recolor is skipped this many dots from a white dot, unless the dot is in a solid run.
    /// </summary>
    private const int WhiteRadius = 4;

    /// <summary>
    /// Shortest 4-dot run that counts as a solid color.
    /// </summary>
    private const int SolidRunDots = 8;

    /// <summary>
    /// A 4-dot color is chromatic when its channels span more than this.
    /// </summary>
    private const int SolidChannelSpan = 40;

    /// <summary>
    /// Longest lone piece that can keep the filtered output.
    /// </summary>
    private const int LonePieceDots = 3;

    /// <summary>
    /// A lone piece closer than this to another on-run is not isolated.
    /// </summary>
    private const int LoneGapDots = 3;

    /// <summary>
    /// Shortest run that can claim a nearby lone piece.
    /// </summary>
    private const int WideRunDots = 4;

    /// <summary>
    /// How far a wide run on the same row can claim a lone piece.
    /// </summary>
    private const int SameRowClaimDots = 8;

    /// <summary>
    /// How far a wide run on a neighboring hi-res row can claim a lone piece.
    /// </summary>
    private const int NeighborClaimDots = 2;

    /// <summary>
    /// How far the restored filtered output extends past a claimed lone piece.
    /// </summary>
    private const int TipPadDots = 4;

    /// <summary>
    /// Gap used when a lone piece has no neighbor on that side.
    /// </summary>
    private const int OpenGap = 1_000_000;

    /// <summary>
    /// Lettering grey uses this many sixteenths of the neighbor-weighted sample.
    /// </summary>
    private const int LetteringWeight = 14;

    /// <summary>
    /// Lettering sample divisor.
    /// </summary>
    private const int LetteringDivisor = 16;

    /// <summary>
    /// Lettering grey offset before the floor.
    /// </summary>
    private const double LetteringBias = 16.5;

    /// <summary>
    /// Lettering grey scale.
    /// </summary>
    private const int LetteringScale = 224;

    /// <summary>
    /// An isolated off-dot is lettering when this many of its 9-dot neighbors are on.
    /// </summary>
    private const int IsolatedSurroundDots = 8;

    /// <summary>
    /// Dots in the filtered window.
    /// </summary>
    private const int FilteredWindowDots = 9;

    /// <summary>
    /// Radius of the filtered window.
    /// </summary>
    private const int FilteredRadius = 4;

    /// <summary>
    /// A grey at least this bright falls back to the filtered color.
    /// </summary>
    private const int BrightGrey = 160;

    /// <summary>
    /// A grey at most this dark is remapped toward black.
    /// </summary>
    private const int DarkGrey = 64;

    /// <summary>
    /// Dark-grey remap subtracts this pedestal.
    /// </summary>
    private const int DarkPedestal = 16;

    /// <summary>
    /// Dark-grey remap numerator.
    /// </summary>
    private const int DarkScale = 255;

    /// <summary>
    /// Recolor for each 13-dot window and phase. Index is <c>(phase * AreaPatterns) + window</c>.
    /// Bit 0 of the window is dot <c>x−6</c>.
    /// </summary>
    private static readonly uint[] AreaColour = CreateAreaColour();

    /// <summary>
    /// Writes one hi-res or double hi-res row.
    /// </summary>
    /// <param name="dots">The packed dots of the whole frame.</param>
    /// <param name="flags">One flag value per line.</param>
    /// <param name="strideWords">Words stored for each line.</param>
    /// <param name="line">The line being decoded.</param>
    /// <param name="lines">The number of visible lines.</param>
    /// <param name="lineWords">The packed dots of <paramref name="line"/>.</param>
    /// <param name="row">The destination row.</param>
    /// <param name="filtered">Scratch for the current filtered colors. Length equals <paramref name="row"/>.</param>
    /// <param name="four">Scratch for the 4-dot colors. Length equals <paramref name="row"/>.</param>
    /// <param name="white">Scratch for white flags. Length equals <paramref name="row"/>.</param>
    /// <param name="solid">Scratch for solid-run flags. Length equals <paramref name="row"/>.</param>
    /// <param name="segmentStarts">Scratch for on-run starts on this row.</param>
    /// <param name="segmentEnds">Scratch for on-run ends on this row.</param>
    /// <param name="aboveStarts">Scratch for on-run starts on the row above.</param>
    /// <param name="aboveEnds">Scratch for on-run ends on the row above.</param>
    /// <param name="belowStarts">Scratch for on-run starts on the row below.</param>
    /// <param name="belowEnds">Scratch for on-run ends on the row below.</param>
    internal static void DecodeLine(
        ReadOnlySpan<ulong> dots,
        ReadOnlySpan<ScanlineFlags> flags,
        int strideWords,
        int line,
        int lines,
        ReadOnlySpan<ulong> lineWords,
        Span<uint> row,
        Span<uint> filtered,
        Span<uint> four,
        Span<byte> white,
        Span<byte> solid,
        Span<int> segmentStarts,
        Span<int> segmentEnds,
        Span<int> aboveStarts,
        Span<int> aboveEnds,
        Span<int> belowStarts,
        Span<int> belowEnds)
    {
        int width = row.Length;
        if (width == 0)
        {
            return;
        }

        NtscYiqDecode.DecodeFilteredLine(lineWords, filtered);
        NtscWindowDecode.DecodeFourDotLine(lineWords, four);
        solid.Clear();
        MarkSolid(four, solid);
        Recolor(lineWords, width, filtered, white, solid, row);
        RestoreTips(
            dots,
            flags,
            strideWords,
            line,
            lines,
            lineWords,
            width,
            filtered,
            row,
            segmentStarts,
            segmentEnds,
            aboveStarts,
            aboveEnds,
            belowStarts,
            belowEnds);
    }

    private static void MarkSolid(ReadOnlySpan<uint> four, Span<byte> solid)
    {
        int width = four.Length;
        int start = 0;
        for (int x = 1; x <= width; x++)
        {
            if (x == width || four[x] != four[start])
            {
                int length = x - start;
                if (length >= SolidRunDots && ChannelSpan(four[start]) > SolidChannelSpan)
                {
                    for (int fill = start; fill < x; fill++)
                    {
                        solid[fill] = 1;
                    }
                }

                start = x;
            }
        }
    }

    private static void Recolor(
        ReadOnlySpan<ulong> words,
        int width,
        ReadOnlySpan<uint> filtered,
        Span<byte> white,
        ReadOnlySpan<byte> solid,
        Span<uint> row)
    {
        for (int x = 0; x < width; x++)
        {
            white[x] = IsWhite(filtered[x]) ? (byte)1 : (byte)0;
        }

        int whiteNear = 0;
        int primed = width < WhiteRadius + 1 ? width : WhiteRadius + 1;
        for (int x = 0; x < primed; x++)
        {
            whiteNear += white[x];
        }

        uint[] table = AreaColour;
        for (int x = 0; x < width; x++)
        {
            uint pixel = filtered[x];
            if (white[x] != 0 || (solid[x] == 0 && whiteNear != 0))
            {
                row[x] = pixel;
            }
            else
            {
                row[x] = table[((x & (PhaseCount - 1)) * AreaPatterns) + PackWindow(words, width, x)];
            }

            int leave = x - WhiteRadius;
            if (leave >= 0)
            {
                whiteNear -= white[leave];
            }

            int enter = x + WhiteRadius + 1;
            if (enter < width)
            {
                whiteNear += white[enter];
            }
        }
    }

    private static void RestoreTips(
        ReadOnlySpan<ulong> dots,
        ReadOnlySpan<ScanlineFlags> flags,
        int strideWords,
        int line,
        int lines,
        ReadOnlySpan<ulong> lineWords,
        int width,
        ReadOnlySpan<uint> filtered,
        Span<uint> row,
        Span<int> starts,
        Span<int> ends,
        Span<int> aboveStarts,
        Span<int> aboveEnds,
        Span<int> belowStarts,
        Span<int> belowEnds)
    {
        int count = CollectSegments(lineWords, width, starts, ends);
        bool needsNeighbors = false;
        for (int i = 0; i < count; i++)
        {
            int start = starts[i];
            int end = ends[i];
            if (end - start > LonePieceDots)
            {
                continue;
            }

            int gapLeft = i == 0 ? OpenGap : start - ends[i - 1];
            int gapRight = i + 1 == count ? OpenGap : starts[i + 1] - end;
            if (Math.Min(gapLeft, gapRight) >= LoneGapDots)
            {
                needsNeighbors = true;
                break;
            }
        }

        int aboveCount = needsNeighbors
            ? NeighborSegments(dots, flags, strideWords, line - 1, lines, width, aboveStarts, aboveEnds)
            : 0;
        int belowCount = needsNeighbors
            ? NeighborSegments(dots, flags, strideWords, line + 1, lines, width, belowStarts, belowEnds)
            : 0;
        for (int i = 0; i < count; i++)
        {
            int start = starts[i];
            int end = ends[i];
            if (end - start > LonePieceDots)
            {
                continue;
            }

            int gapLeft = i == 0 ? OpenGap : start - ends[i - 1];
            int gapRight = i + 1 == count ? OpenGap : starts[i + 1] - end;
            if (Math.Min(gapLeft, gapRight) < LoneGapDots)
            {
                continue;
            }

            if (!HasWideRun(starts, ends, count, i, start - SameRowClaimDots, end + SameRowClaimDots)
                && !HasWideRun(aboveStarts, aboveEnds, aboveCount, 0, start - NeighborClaimDots, end + NeighborClaimDots)
                && !HasWideRun(belowStarts, belowEnds, belowCount, 0, start - NeighborClaimDots, end + NeighborClaimDots))
            {
                continue;
            }

            int padLeft = Math.Min(TipPadDots, (gapLeft / 2) + 1);
            int padRight = Math.Min(TipPadDots, (gapRight / 2) + 1);
            int from = start > padLeft ? start - padLeft : 0;
            int to = end + padRight;
            if (to > width)
            {
                to = width;
            }

            filtered.Slice(from, to - from).CopyTo(row.Slice(from, to - from));
        }
    }

    private static int NeighborSegments(
        ReadOnlySpan<ulong> dots,
        ReadOnlySpan<ScanlineFlags> flags,
        int strideWords,
        int neighbor,
        int lines,
        int width,
        Span<int> starts,
        Span<int> ends)
    {
        if (neighbor < 0 || neighbor >= lines || !IsHiRes(flags[neighbor]))
        {
            return 0;
        }

        return CollectSegments(dots.Slice(neighbor * strideWords, strideWords), width, starts, ends);
    }

    private static int CollectSegments(ReadOnlySpan<ulong> words, int width, Span<int> starts, Span<int> ends)
    {
        int count = 0;
        int start = -1;
        int x = 0;
        while (x < width)
        {
            int wordIndex = x >> Composite560Signal.WordShift;
            int bit = x & Composite560Signal.WordMask;
            ulong word = wordIndex < words.Length ? words[wordIndex] : 0UL;
            int limit = bit + (width - x);
            if (limit > Composite560Signal.BitsPerWord)
            {
                limit = Composite560Signal.BitsPerWord;
            }

            for (int current = bit; current < limit; current++, x++)
            {
                bool on = ((word >> current) & 1UL) != 0;
                if (on && start < 0)
                {
                    start = x;
                }
                else if (!on && start >= 0)
                {
                    starts[count] = start;
                    ends[count] = x;
                    count++;
                    start = -1;
                }
            }
        }

        if (start >= 0)
        {
            starts[count] = start;
            ends[count] = width;
            count++;
        }

        return count;
    }

    private static bool HasWideRun(
        ReadOnlySpan<int> starts,
        ReadOnlySpan<int> ends,
        int count,
        int origin,
        int from,
        int to)
    {
        for (int i = origin; i < count && starts[i] < to; i++)
        {
            if (ends[i] - starts[i] >= WideRunDots && ends[i] > from)
            {
                return true;
            }
        }

        for (int i = origin - 1; i >= 0 && ends[i] > from; i--)
        {
            if (ends[i] - starts[i] >= WideRunDots && starts[i] < to)
            {
                return true;
            }
        }

        return false;
    }

    private static uint[] CreateAreaColour()
    {
        var table = new uint[PhaseCount * AreaPatterns];
        Span<int> dots = stackalloc int[AreaDots];
        for (int pattern = 0; pattern < AreaPatterns; pattern++)
        {
            for (int tap = 0; tap < AreaDots; tap++)
            {
                dots[tap] = (pattern >> tap) & 1;
            }

            for (int phase = 0; phase < PhaseCount; phase++)
            {
                table[(phase * AreaPatterns) + pattern] = AreaColorFromDots(phase, dots);
            }
        }

        return table;
    }

    /// <summary>
    /// Recolor used away from white. Matches the issue reference for one 13-dot window.
    /// </summary>
    /// <param name="phase">The subcarrier phase, <c>x &amp; 3</c>.</param>
    /// <param name="dots">Thirteen dots, index 0 oldest (<c>x−6</c>). The center is index 6.</param>
    /// <returns>The packed pixel.</returns>
    private static uint AreaColorFromDots(int phase, ReadOnlySpan<int> dots)
    {
        int value = dots[AreaRadius];
        int left = Run(dots, AreaRadius - 1, -1, value, AreaRadius - AreaRadius);
        int right = Run(dots, AreaRadius + 1, 1, value, AreaRadius + AreaRadius);
        int length = left + right + 1;
        int near = Math.Min(left, WhiteRadius) + Math.Min(right, WhiteRadius) + 1;
        int others = 0;
        for (int offset = -WhiteRadius; offset <= WhiteRadius; offset++)
        {
            others += dots[AreaRadius + offset];
        }

        others -= value;
        bool lettering = near >= WideRunDots || (near == 1 && others == (value == 0 ? IsolatedSurroundDots : 0));
        Side(dots, value, left, -1, out bool longLeft, out bool beyondLeft);
        Side(dots, value, right, 1, out bool longRight, out bool beyondRight);
        if (!lettering && length is >= 2 and <= 3)
        {
            if (longLeft && longRight)
            {
                lettering = value == 0;
            }
            else if (longLeft != longRight)
            {
                lettering = length == 2 && (longLeft ? beyondRight : beyondLeft);
            }
        }

        uint color = lettering
            ? GreyPixel(LetteringGrey(dots, value))
            : FourDotFromWindow(dots, phase);
        int red = (int)((color >> 16) & 0xFF);
        int green = (int)((color >> 8) & 0xFF);
        int blue = (int)(color & 0xFF);
        if (red == green && green == blue)
        {
            if (red >= BrightGrey)
            {
                return FilteredFromWindow(dots, phase);
            }

            if (red <= DarkGrey)
            {
                int mapped = (int)Math.Round((red - DarkPedestal) * (double)DarkScale / LetteringScale, MidpointRounding.ToEven);
                return GreyPixel(Math.Max(0, mapped));
            }
        }

        return color;
    }

    private static void Side(
        ReadOnlySpan<int> dots,
        int value,
        int extent,
        int step,
        out bool farLong,
        out bool beyondLong)
    {
        int first = AreaRadius + (step * (extent + 1));
        int limit = AreaRadius + (step * AreaRadius);
        if ((first - limit) * step > 0)
        {
            farLong = true;
            beyondLong = true;
            return;
        }

        int gap = Run(dots, first, step, 1 - value, limit);
        int beyond = first + (step * gap);
        if ((beyond - limit) * step > 0)
        {
            farLong = gap >= LoneGapDots;
            beyondLong = true;
            return;
        }

        int far = Run(dots, beyond, step, value, limit);
        farLong = gap >= LoneGapDots;
        beyondLong = far >= LoneGapDots || beyond + (step * (far - 1)) == limit;
    }

    private static int Run(ReadOnlySpan<int> dots, int x, int step, int value, int limit)
    {
        int count = 0;
        while ((x - limit) * step <= 0 && AreaDot(dots, x) == value)
        {
            count++;
            x += step;
        }

        return count;
    }

    private static int AreaDot(ReadOnlySpan<int> dots, int x) =>
        (uint)x < (uint)dots.Length ? dots[x] : 0;

    private static int LetteringGrey(ReadOnlySpan<int> dots, int value)
    {
        int left = AreaDot(dots, AreaRadius - 1);
        int right = AreaDot(dots, AreaRadius + 1);
        return (int)Math.Floor(LetteringBias + (LetteringScale * (left + (LetteringWeight * value) + right) / (double)LetteringDivisor));
    }

    private static uint FourDotFromWindow(ReadOnlySpan<int> dots, int phase)
    {
        int window = dots[AreaRadius - 3]
            | (dots[AreaRadius - 2] << 1)
            | (dots[AreaRadius - 1] << 2)
            | (dots[AreaRadius] << 3);
        int fourPhase = (phase + 1) & (PhaseCount - 1);
        int rotated = RotateLeft(window, fourPhase);
        return DisplayColors.GetLoResColor(rotated);
    }

    private static uint FilteredFromWindow(ReadOnlySpan<int> dots, int phase)
    {
        int window = 0;
        for (int tap = 0; tap < FilteredWindowDots; tap++)
        {
            window |= dots[AreaRadius - FilteredRadius + tap] << tap;
        }

        return NtscYiqDecode.LookupFiltered(phase, window);
    }

    private static int RotateLeft(int window, int phase)
    {
        int shift = phase & (PhaseCount - 1);
        return shift == 0
            ? window
            : ((window << shift) | (window >> (PhaseCount - shift))) & ((1 << PhaseCount) - 1);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int PackWindow(ReadOnlySpan<ulong> words, int width, int x)
    {
        int start = x - AreaRadius;
        if (start >= 0 && start + AreaDots <= width)
        {
            int wordIndex = start >> Composite560Signal.WordShift;
            int bit = start & Composite560Signal.WordMask;
            ulong packed = words[wordIndex] >> bit;
            if (bit + AreaDots > Composite560Signal.BitsPerWord && wordIndex + 1 < words.Length)
            {
                packed |= words[wordIndex + 1] << (Composite560Signal.BitsPerWord - bit);
            }

            return (int)packed & (AreaPatterns - 1);
        }

        int pattern = 0;
        for (int tap = 0; tap < AreaDots; tap++)
        {
            pattern |= Dot(words, width, start + tap) << tap;
        }

        return pattern;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Dot(ReadOnlySpan<ulong> words, int width, int x) =>
        x < 0 || x >= width
            ? 0
            : (int)((words[x >> Composite560Signal.WordShift] >> (x & Composite560Signal.WordMask)) & 1UL);

    private static int PhaseOf(int x) => x & (PhaseCount - 1);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsWhite(uint pixel) =>
        ((pixel >> 16) & 0xFF) >= WhiteChannel
        && ((pixel >> 8) & 0xFF) >= WhiteChannel
        && (pixel & 0xFF) >= WhiteChannel;

    private static int MinChannel(uint pixel)
    {
        int red = (int)((pixel >> 16) & 0xFF);
        int green = (int)((pixel >> 8) & 0xFF);
        int blue = (int)(pixel & 0xFF);
        return Math.Min(red, Math.Min(green, blue));
    }

    private static int ChannelSpan(uint pixel)
    {
        int red = (int)((pixel >> 16) & 0xFF);
        int green = (int)((pixel >> 8) & 0xFF);
        int blue = (int)(pixel & 0xFF);
        return Math.Max(red, Math.Max(green, blue)) - Math.Min(red, Math.Min(green, blue));
    }

    private static uint GreyPixel(int grey)
    {
        uint channel = (uint)grey;
        return 0xFF000000u | (channel << 16) | (channel << 8) | channel;
    }

    private static bool IsHiRes(ScanlineFlags flags) =>
        (flags & ScanlineFlags.ColorBurst) != 0
        && (flags & ScanlineFlags.Text) == 0
        && (flags & ScanlineFlags.LoRes) == 0;
}