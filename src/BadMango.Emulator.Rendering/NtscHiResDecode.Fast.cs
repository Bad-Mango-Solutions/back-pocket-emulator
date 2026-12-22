// <copyright file="NtscHiResDecode.Fast.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

using BadMango.Emulator.Devices;

/// <content>
/// Word-parallel hi-res decode. The picture matches the dot-by-dot rules.
/// </content>
internal static partial class NtscHiResDecode
{
    /// <summary>
    /// Zero bits kept before dot 0 and after the last dot, so a window never leaves the row.
    /// </summary>
    private const int PadBits = Composite560Signal.BitsPerWord;

    /// <summary>
    /// Guard words on each side of the padded row.
    /// </summary>
    private const int GuardWords = 2;

    /// <summary>
    /// Bits in the filtered window that colors one quartet, dots <c>x−4</c> through <c>x+7</c>.
    /// </summary>
    private const int QuartetWindowBits = FilteredWindowDots + PhaseCount - 1;

    /// <summary>
    /// Mask for <see cref="QuartetWindowBits"/>.
    /// </summary>
    private const int QuartetWindowMask = (1 << QuartetWindowBits) - 1;

    /// <summary>
    /// Bits that recolor one quartet, dots <c>x−6</c> through <c>x+9</c>.
    /// </summary>
    private const int QuartetAreaBits = AreaDots + PhaseCount - 1;

    /// <summary>
    /// Mask for <see cref="QuartetAreaBits"/>.
    /// </summary>
    private const int QuartetAreaMask = (1 << QuartetAreaBits) - 1;

    /// <summary>
    /// White flags for four filtered dots. Index is the packed window, oldest dot in bit 0.
    /// </summary>
    private static readonly byte[] WhiteQuartet = CreateWhiteQuartet();

    /// <summary>
    /// Set when the recolor differs from the plain filtered color. Index matches <see cref="AreaColour"/>.
    /// </summary>
    private static readonly ulong[] AreaChanges = CreateAreaChanges();

    /// <summary>
    /// Recolor-change flags for four dots. Index is the packed window, oldest dot in bit 0.
    /// </summary>
    private static readonly byte[] ChangeQuartet = CreateChangeQuartet();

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
    /// <param name="wideCache">Wide-run bits for each line, <see cref="BitWordCount"/> words per line.</param>
    /// <param name="wideCacheState">Zero until that line's wide-run bits are stored.</param>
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
        Span<ulong> wideCache,
        Span<int> wideCacheState)
    {
        int width = row.Length;
        if (width == 0)
        {
            return;
        }

        NtscYiqDecode.DecodeFilteredLine(lineWords, filtered);
        NtscWindowDecode.DecodeFourDotLine(lineWords, four);

        int bitWords = BitWordCount(width);
        Span<ulong> lineBits = stackalloc ulong[bitWords];
        Span<ulong> onStart = stackalloc ulong[bitWords];
        Span<ulong> scratch = stackalloc ulong[bitWords];
        Span<ulong> shifted = stackalloc ulong[bitWords];
        LoadLine(lineWords, width, lineBits);

        ShiftTowardEnd(lineBits, 1, scratch);
        AndNot(lineBits, scratch, onStart);

        Span<ulong> whiteBits = stackalloc ulong[bitWords];
        MarkWhite(lineBits, width, whiteBits);
        Span<ulong> nearWhite = stackalloc ulong[bitWords];
        Dilate(whiteBits, WhiteRadius, width, nearWhite, scratch);

        Span<ulong> solidBits = stackalloc ulong[bitWords];
        MarkSolidRuns(lineBits, four, width, solidBits, scratch, shifted);

        Span<ulong> candidates = stackalloc ulong[bitWords];
        for (int word = 0; word < bitWords; word++)
        {
            candidates[word] = ~whiteBits[word] & (solidBits[word] | ~nearWhite[word]);
        }

        ClearOutside(candidates, width);

        Span<ulong> changed = stackalloc ulong[bitWords];
        MarkRecolorChanges(lineBits, width, changed);
        for (int word = 0; word < bitWords; word++)
        {
            changed[word] &= candidates[word];
        }

        filtered.CopyTo(row);
        RecolorChanged(lineBits, changed, width, row);
        RestoreLonePieces(
            dots,
            flags,
            strideWords,
            line,
            lines,
            lineBits,
            onStart,
            width,
            filtered,
            row,
            wideCache,
            wideCacheState,
            scratch);
    }

    /// <summary>
    /// Words in one padded bit row, including a guard word on each side.
    /// </summary>
    /// <param name="width">The number of active dots.</param>
    /// <returns>The word count.</returns>
    internal static int BitWordCount(int width) =>
        width <= 0 ? 0 : ((width + PadBits - 1) / PadBits) + GuardWords;

    private static void RestoreLonePieces(
        ReadOnlySpan<ulong> dots,
        ReadOnlySpan<ScanlineFlags> flags,
        int strideWords,
        int line,
        int lines,
        ReadOnlySpan<ulong> lineBits,
        ReadOnlySpan<ulong> onStart,
        int width,
        ReadOnlySpan<uint> filtered,
        Span<uint> row,
        Span<ulong> wideCache,
        Span<int> wideCacheState,
        Span<ulong> scratch)
    {
        int bitWords = lineBits.Length;
        Span<ulong> wideStart = stackalloc ulong[bitWords];
        MarkWideStarts(lineBits, onStart, wideStart, scratch);

        Span<ulong> lone = stackalloc ulong[bitWords];
        bool anyLone = false;
        for (int word = 0; word < bitWords; word++)
        {
            lone[word] = onStart[word] & ~wideStart[word];
            anyLone |= lone[word] != 0;
        }

        if (!anyLone)
        {
            return;
        }

        Span<ulong> wide = WideSlot(wideCache, line, bitWords);
        if (wideCacheState[line] == 0)
        {
            FillRun(wideStart, lineBits, wide, scratch);
            wideCacheState[line] = 1;
        }

        Span<ulong> neighborWide = stackalloc ulong[bitWords];
        neighborWide.Clear();
        Span<ulong> neighborBits = stackalloc ulong[bitWords];
        Span<ulong> neighborStart = stackalloc ulong[bitWords];
        Span<ulong> neighborWideStart = stackalloc ulong[bitWords];
        for (int side = -1; side <= 1; side += 2)
        {
            int neighbor = line + side;
            if (neighbor < 0 || neighbor >= lines || !IsHiRes(flags[neighbor]))
            {
                continue;
            }

            Span<ulong> slot = WideSlot(wideCache, neighbor, bitWords);
            if (wideCacheState[neighbor] == 0)
            {
                LoadLine(dots.Slice(neighbor * strideWords, strideWords), width, neighborBits);
                ShiftTowardEnd(neighborBits, 1, scratch);
                AndNot(neighborBits, scratch, neighborStart);
                MarkWideStarts(neighborBits, neighborStart, neighborWideStart, scratch);
                FillRun(neighborWideStart, neighborBits, slot, scratch);
                wideCacheState[neighbor] = 1;
            }

            for (int word = 0; word < bitWords; word++)
            {
                neighborWide[word] |= slot[word];
            }
        }

        ref uint row0 = ref MemoryMarshal.GetReference(row);
        ref uint filtered0 = ref MemoryMarshal.GetReference(filtered);
        int payloadWords = bitWords - 1;
        for (int word = 1; word < payloadWords; word++)
        {
            ulong bits = lone[word];
            while (bits != 0)
            {
                int bit = BitOperations.TrailingZeroCount(bits);
                bits &= bits - 1;
                int start = (word * PadBits) + bit - PadBits;
                int length = 1;
                while (GetBit(lineBits, width, start + length))
                {
                    length++;
                }

                int end = start + length;
                if (TouchesNearbyRun(lineBits, width, start, end))
                {
                    continue;
                }

                if (!AnyBit(wide, width, start - SameRowClaimDots, end + SameRowClaimDots)
                    && !AnyBit(neighborWide, width, start - NeighborClaimDots, end + NeighborClaimDots))
                {
                    continue;
                }

                int previous = PreviousOn(lineBits, start - 1);
                int next = NextOn(lineBits, width, end);
                int gapLeft = previous >= 0 ? start - 1 - previous : OpenGap;
                int gapRight = next < width ? next - end : OpenGap;
                int padLeft = Math.Min(TipPadDots, (gapLeft / 2) + 1);
                int padRight = Math.Min(TipPadDots, (gapRight / 2) + 1);
                int from = start > padLeft ? start - padLeft : 0;
                int to = Math.Min(width, end + padRight);
                for (int x = from; x < to; x++)
                {
                    Unsafe.Add(ref row0, x) = Unsafe.Add(ref filtered0, x);
                }
            }
        }
    }

    private static bool TouchesNearbyRun(ReadOnlySpan<ulong> lineBits, int width, int start, int end) =>
        GetBit(lineBits, width, start - 2)
        || GetBit(lineBits, width, start - LoneGapDots)
        || GetBit(lineBits, width, end + 1)
        || GetBit(lineBits, width, end + 2);

    private static void MarkWhite(ReadOnlySpan<ulong> lineBits, int width, Span<ulong> whiteBits)
    {
        whiteBits.Clear();
        for (int x = 0; x < width; x += PhaseCount)
        {
            int packed = PackedBits(lineBits, x - FilteredRadius, QuartetWindowBits);
            whiteBits[(x + PadBits) >> Composite560Signal.WordShift] |=
                (ulong)WhiteQuartet[packed] << ((x + PadBits) & Composite560Signal.WordMask);
        }

        ClearOutside(whiteBits, width);
    }

    private static void MarkRecolorChanges(ReadOnlySpan<ulong> lineBits, int width, Span<ulong> changed)
    {
        changed.Clear();
        for (int x = 0; x < width; x += PhaseCount)
        {
            int packed = PackedBits(lineBits, x - AreaRadius, QuartetAreaBits);
            changed[(x + PadBits) >> Composite560Signal.WordShift] |=
                (ulong)ChangeQuartet[packed] << ((x + PadBits) & Composite560Signal.WordMask);
        }

        ClearOutside(changed, width);
    }

    private static void MarkSolidRuns(
        ReadOnlySpan<ulong> lineBits,
        ReadOnlySpan<uint> four,
        int width,
        Span<ulong> solidBits,
        Span<ulong> change,
        Span<ulong> shifted)
    {
        ShiftTowardEnd(lineBits, PhaseCount, shifted);
        for (int word = 0; word < lineBits.Length; word++)
        {
            change[word] = lineBits[word] ^ shifted[word];
        }

        int firstCompared = Math.Min(PhaseCount, width);
        for (int x = 0; x < firstCompared; x++)
        {
            SetBit(change, x, false);
        }

        ref uint four0 = ref MemoryMarshal.GetReference(four);
        for (int x = 1; x < width && x <= PhaseCount; x++)
        {
            if (Unsafe.Add(ref four0, x) != Unsafe.Add(ref four0, x - 1))
            {
                SetBit(change, x, true);
            }
        }

        if (width > 0)
        {
            SetBit(change, 0, true);
        }

        ClearOutside(change, width);
        solidBits.Clear();
        Span<ulong> runEnds = stackalloc ulong[lineBits.Length];
        ShiftTowardStart(change, 1, runEnds);
        if (width > 0)
        {
            SetBit(runEnds, width - 1, true);
        }

        int runStart = 0;
        int payloadWords = lineBits.Length - 1;
        for (int word = 1; word < payloadWords; word++)
        {
            ulong bits = runEnds[word];
            while (bits != 0)
            {
                int bit = BitOperations.TrailingZeroCount(bits);
                bits &= bits - 1;
                int end = (word * PadBits) + bit - PadBits + 1;
                if (end - runStart >= SolidRunDots && ChannelSpan(Unsafe.Add(ref four0, runStart)) > SolidChannelSpan)
                {
                    SetRange(solidBits, runStart, end);
                }

                runStart = end;
            }
        }
    }

    private static void RecolorChanged(ReadOnlySpan<ulong> lineBits, ReadOnlySpan<ulong> changed, int width, Span<uint> row)
    {
        ref uint row0 = ref MemoryMarshal.GetReference(row);
        ref uint table0 = ref MemoryMarshal.GetArrayDataReference(AreaColour);
        int payloadWords = lineBits.Length - 1;
        for (int word = 1; word < payloadWords; word++)
        {
            ulong bits = changed[word];
            while (bits != 0)
            {
                int bit = BitOperations.TrailingZeroCount(bits);
                bits &= bits - 1;
                int x = (word * PadBits) + bit - PadBits;
                int packed = PackedBits(lineBits, x - AreaRadius, AreaDots);
                Unsafe.Add(ref row0, x) = Unsafe.Add(ref table0, ((x & (PhaseCount - 1)) * AreaPatterns) + packed);
            }
        }
    }

    private static void MarkWideStarts(
        ReadOnlySpan<ulong> lineBits,
        ReadOnlySpan<ulong> onStart,
        Span<ulong> wideStart,
        Span<ulong> scratch)
    {
        onStart.CopyTo(wideStart);
        for (int step = 1; step < WideRunDots; step++)
        {
            ShiftTowardStart(lineBits, step, scratch);
            for (int word = 0; word < lineBits.Length; word++)
            {
                wideStart[word] &= scratch[word];
            }
        }
    }

    private static Span<ulong> WideSlot(Span<ulong> wideCache, int line, int bitWords) =>
        wideCache.Slice(line * bitWords, bitWords);

    private static bool AnyBit(ReadOnlySpan<ulong> row, int width, int from, int to)
    {
        int start = Math.Max(from, 0);
        int end = Math.Min(to, width);
        for (int x = start; x < end; x++)
        {
            if (GetBit(row, width, x))
            {
                return true;
            }
        }

        return false;
    }

    private static int PreviousOn(ReadOnlySpan<ulong> lineBits, int x)
    {
        if (x < 0)
        {
            return -1;
        }

        int padded = x + PadBits;
        int word = padded >> Composite560Signal.WordShift;
        int bit = padded & Composite560Signal.WordMask;
        ulong value = lineBits[word] & (ulong.MaxValue >> (PadBits - 1 - bit));
        while (true)
        {
            if (value != 0)
            {
                return (word * PadBits) + (PadBits - 1) - BitOperations.LeadingZeroCount(value) - PadBits;
            }

            if (word == 0)
            {
                return -1;
            }

            word--;
            value = lineBits[word];
        }
    }

    private static int NextOn(ReadOnlySpan<ulong> lineBits, int width, int x)
    {
        if (x >= width)
        {
            return width;
        }

        int padded = Math.Max(x, 0) + PadBits;
        int word = padded >> Composite560Signal.WordShift;
        ulong value = lineBits[word] & (ulong.MaxValue << (padded & Composite560Signal.WordMask));
        while (true)
        {
            if (value != 0)
            {
                return (word * PadBits) + BitOperations.TrailingZeroCount(value) - PadBits;
            }

            word++;
            if (word >= lineBits.Length)
            {
                return width;
            }

            value = lineBits[word];
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool GetBit(ReadOnlySpan<ulong> row, int width, int x) =>
        (uint)x < (uint)width
        && (row[(x + PadBits) >> Composite560Signal.WordShift] & (1UL << ((x + PadBits) & Composite560Signal.WordMask))) != 0;

    private static void SetBit(Span<ulong> row, int x, bool on)
    {
        int padded = x + PadBits;
        ulong mask = 1UL << (padded & Composite560Signal.WordMask);
        int word = padded >> Composite560Signal.WordShift;
        row[word] = on ? row[word] | mask : row[word] & ~mask;
    }

    private static int PackedBits(ReadOnlySpan<ulong> lineBits, int start, int count)
    {
        int padded = start + PadBits;
        int word = padded >> Composite560Signal.WordShift;
        int bit = padded & Composite560Signal.WordMask;
        ulong value = lineBits[word] >> bit;
        if (bit + count > PadBits)
        {
            value |= lineBits[word + 1] << (PadBits - bit);
        }

        return (int)(value & ((1UL << count) - 1UL));
    }

    private static void LoadLine(ReadOnlySpan<ulong> words, int width, Span<ulong> lineBits)
    {
        lineBits.Clear();
        int payloadWords = (width + PadBits - 1) / PadBits;
        int copied = Math.Min(payloadWords, words.Length);
        for (int index = 0; index < copied; index++)
        {
            lineBits[index + 1] = words[index];
        }

        ClearOutside(lineBits, width);
    }

    private static void ClearOutside(Span<ulong> row, int width)
    {
        row[0] = 0;
        int payloadWords = (width + PadBits - 1) / PadBits;
        int tail = width & Composite560Signal.WordMask;
        if (tail != 0)
        {
            row[payloadWords] &= (1UL << tail) - 1UL;
        }

        row[payloadWords + 1] = 0;
    }

    private static void SetRange(Span<ulong> row, int from, int to)
    {
        int start = from + PadBits;
        int end = to + PadBits;
        int first = start >> Composite560Signal.WordShift;
        int last = (end - 1) >> Composite560Signal.WordShift;
        ulong head = ulong.MaxValue << (start & Composite560Signal.WordMask);
        ulong tail = ulong.MaxValue >> (PadBits - 1 - ((end - 1) & Composite560Signal.WordMask));
        if (first == last)
        {
            row[first] |= head & tail;
            return;
        }

        row[first] |= head;
        for (int word = first + 1; word < last; word++)
        {
            row[word] = ulong.MaxValue;
        }

        row[last] |= tail;
    }

    /// <summary>
    /// Shifts toward higher dot indexes. A set bit moves to a later dot.
    /// </summary>
    private static void ShiftTowardEnd(ReadOnlySpan<ulong> source, int count, Span<ulong> destination)
    {
        for (int word = source.Length - 1; word >= 0; word--)
        {
            ulong high = source[word] << count;
            ulong low = word > 0 ? source[word - 1] >> (PadBits - count) : 0UL;
            destination[word] = high | low;
        }
    }

    /// <summary>
    /// Shifts toward lower dot indexes. A set bit moves to an earlier dot.
    /// </summary>
    private static void ShiftTowardStart(ReadOnlySpan<ulong> source, int count, Span<ulong> destination)
    {
        for (int word = 0; word < source.Length; word++)
        {
            ulong low = source[word] >> count;
            ulong high = word + 1 < source.Length ? source[word + 1] << (PadBits - count) : 0UL;
            destination[word] = low | high;
        }
    }

    private static void AndNot(ReadOnlySpan<ulong> bits, ReadOnlySpan<ulong> remove, Span<ulong> destination)
    {
        for (int word = 0; word < bits.Length; word++)
        {
            destination[word] = bits[word] & ~remove[word];
        }
    }

    private static void FillRun(ReadOnlySpan<ulong> starts, ReadOnlySpan<ulong> on, Span<ulong> destination, Span<ulong> scratch)
    {
        starts.CopyTo(destination);
        Span<ulong> reach = stackalloc ulong[on.Length];
        on.CopyTo(reach);
        for (int step = 1; step < PadBits; step <<= 1)
        {
            Spread(destination, reach, step, scratch);
        }

        int passes = ((on.Length * PadBits) + PadBits - 2) / (PadBits - 1);
        for (int pass = 0; pass < passes; pass++)
        {
            Spread(destination, reach, PadBits - 1, scratch);
        }
    }

    private static void Spread(Span<ulong> filled, Span<ulong> reach, int step, Span<ulong> scratch)
    {
        ShiftTowardEnd(filled, step, scratch);
        for (int word = 0; word < filled.Length; word++)
        {
            filled[word] |= scratch[word] & reach[word];
        }

        ShiftTowardEnd(reach, step, scratch);
        for (int word = 0; word < reach.Length; word++)
        {
            reach[word] &= scratch[word];
        }
    }

    private static void Dilate(ReadOnlySpan<ulong> source, int radius, int width, Span<ulong> destination, Span<ulong> scratch)
    {
        source.CopyTo(destination);
        for (int step = 1; step <= radius; step++)
        {
            ShiftTowardEnd(source, step, scratch);
            for (int word = 0; word < source.Length; word++)
            {
                destination[word] |= scratch[word];
            }

            ShiftTowardStart(source, step, scratch);
            for (int word = 0; word < source.Length; word++)
            {
                destination[word] |= scratch[word];
            }
        }

        ClearOutside(destination, width);
    }

    private static ulong[] CreateAreaChanges()
    {
        var changes = new ulong[((PhaseCount * AreaPatterns) + PadBits - 1) / PadBits];
        Span<int> dots = stackalloc int[AreaDots];
        for (int pattern = 0; pattern < AreaPatterns; pattern++)
        {
            for (int tap = 0; tap < AreaDots; tap++)
            {
                dots[tap] = (pattern >> tap) & 1;
            }

            for (int phase = 0; phase < PhaseCount; phase++)
            {
                int index = (phase * AreaPatterns) + pattern;
                if (AreaColour[index] != FilteredFromWindow(dots, phase))
                {
                    changes[index >> Composite560Signal.WordShift] |= 1UL << (index & Composite560Signal.WordMask);
                }
            }
        }

        return changes;
    }

    private static byte[] CreateWhiteQuartet()
    {
        var table = new byte[QuartetWindowMask + 1];
        for (int packed = 0; packed <= QuartetWindowMask; packed++)
        {
            int bits = 0;
            for (int phase = 0; phase < PhaseCount; phase++)
            {
                uint pixel = NtscYiqDecode.LookupFiltered(phase, (packed >> phase) & ((1 << FilteredWindowDots) - 1));
                bits |= IsWhite(pixel) ? 1 << phase : 0;
            }

            table[packed] = (byte)bits;
        }

        return table;
    }

    private static byte[] CreateChangeQuartet()
    {
        var table = new byte[QuartetAreaMask + 1];
        for (int packed = 0; packed <= QuartetAreaMask; packed++)
        {
            int bits = 0;
            for (int phase = 0; phase < PhaseCount; phase++)
            {
                int index = (phase * AreaPatterns) + ((packed >> phase) & (AreaPatterns - 1));
                bool changed = (AreaChanges[index >> Composite560Signal.WordShift] & (1UL << (index & Composite560Signal.WordMask))) != 0;
                bits |= changed ? 1 << phase : 0;
            }

            table[packed] = (byte)bits;
        }

        return table;
    }
}