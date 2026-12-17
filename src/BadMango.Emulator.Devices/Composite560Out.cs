// <copyright file="Composite560Out.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Generates the 560-dot composite signal for one <see cref="ScanFrame"/>.
/// </summary>
/// <remarks>
/// <para>
/// Each fetch becomes <see cref="Composite560Signal.DotsPerFetch"/> dots. The mode on that
/// fetch decides the dots, so a switch that changes mode mid-line changes the dots mid-line.
/// Line flags are copied from the scan, which already sampled the color-burst gate.
/// </para>
/// <para>
/// Text reads bit 6 as the leftmost dot. Graphics reads bit 0 as the leftmost dot.
/// Forty-column text and hi-res double each bit. Hi-res, when bit 7 is set, delays those
/// dots by one. The vacated dot repeats the previous fetch's last emitted dot, or 0 at
/// column 0. The delay does not cross lines. Eighty-column text and double hi-res place
/// seven auxiliary dots before seven main dots. Double hi-res ignores bit 7. Lo-res repeats
/// the 4-bit color in phase with the absolute dot. Double lo-res rotates the auxiliary
/// nibble one bit left, so an auxiliary block and a main block that store the same nibble
/// produce the same seven dots.
/// </para>
/// <para>
/// <see cref="GenerateSignal"/> writes through lookup tables and a 64-bit accumulator.
/// It allocates nothing and keeps no per-frame state. Pooling and the signal-source
/// surface arrive with the hub.
/// </para>
/// </remarks>
public sealed class Composite560Out
{
    private const int NibbleBits = 4;
    private const int NibbleCount = 1 << NibbleBits;
    private const int NibbleMask = NibbleCount - 1;
    private const int PhaseCount = NibbleBits;
    private const int PhaseMask = PhaseCount - 1;
    private const int GlyphRowLines = 8;
    private const int HiNibbleShift = GlyphRowLines / 2;
    private const int GroupDots = Composite560Signal.DotsPerFetch / 2;
    private const int SevenBitMask = (1 << GroupDots) - 1;
    private const int FetchDotMask = (1 << Composite560Signal.DotsPerFetch) - 1;

    private static readonly ushort[] Text40Dots = BuildText40Dots();
    private static readonly byte[] Text7Dots = BuildText7Dots();
    private static readonly ushort[] HiResDots = BuildHiResDots();
    private static readonly ushort[] LoResDots = BuildLoResDots();

    /// <summary>
    /// Writes <paramref name="scan"/> into <paramref name="destination"/>.
    /// </summary>
    /// <param name="scan">The scan to read. It is not retained.</param>
    /// <param name="destination">The signal to fill. Reused across generations.</param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="scan"/> or <paramref name="destination"/> is <see langword="null"/>.
    /// </exception>
    internal void GenerateSignal(ScanFrame scan, Composite560Signal destination)
    {
        ArgumentNullException.ThrowIfNull(scan);
        ArgumentNullException.ThrowIfNull(destination);

        scan.LineFlags.CopyTo(destination.LineFlagBuffer);
        Span<ulong> words = destination.DotBuffer;
        int wordIndex = 0;
        for (int y = 0; y < ScannerAddress.DisplayLines; y++)
        {
            ReadOnlySpan<ScanFetch> line = scan.Line(y);
            ulong accumulator = 0;
            int filled = 0;
            int carry = 0;
            for (int column = 0; column < ScannerAddress.FetchesPerLine; column++)
            {
                int pattern = PatternFor(line[column], y, column, ref carry);
                filled = Append(words, ref wordIndex, ref accumulator, filled, pattern);
            }

            words[wordIndex++] = accumulator;
        }
    }

    private static int PatternFor(ScanFetch fetch, int y, int column, ref int carry)
    {
        int pattern = fetch.Mode switch
        {
            ScanMode.Text40 => Text40Dots[fetch.MainBits & SevenBitMask],
            ScanMode.Text80 => Text7Dots[fetch.AuxBits & SevenBitMask]
                | (Text7Dots[fetch.MainBits & SevenBitMask] << GroupDots),
            ScanMode.LoRes => LoResDots[LoResKey(fetch.MainBits, y, column)],
            ScanMode.DoubleLoRes => DoubleLoResPattern(fetch, y, column),
            ScanMode.HiRes => HiResDots[fetch.MainBits & SevenBitMask],
            ScanMode.DoubleHiRes => (fetch.AuxBits & SevenBitMask)
                | ((fetch.MainBits & SevenBitMask) << GroupDots),
            _ => throw new ArgumentOutOfRangeException(nameof(fetch), fetch.Mode, "The fetch mode is not a composite mode."),
        };

        pattern = fetch.Mode == ScanMode.HiRes && fetch.Bit7
            ? ((pattern << 1) | carry) & FetchDotMask
            : pattern & FetchDotMask;
        carry = (pattern >> (Composite560Signal.DotsPerFetch - 1)) & 1;
        return pattern;
    }

    private static int DoubleLoResPattern(ScanFetch fetch, int y, int column)
    {
        int shift = y & HiNibbleShift;
        int phase = PhaseOf(column);
        int auxNibble = RotateNibbleLeft((fetch.AuxBits >> shift) & NibbleMask);
        int mainNibble = (fetch.MainBits >> shift) & NibbleMask;
        int auxDots = LoResDots[(auxNibble * PhaseCount) + phase] & SevenBitMask;
        int mainDots = LoResDots[(mainNibble * PhaseCount) + phase] >> GroupDots;
        return auxDots | (mainDots << GroupDots);
    }

    private static int LoResKey(byte bits, int y, int column)
    {
        int nibble = (bits >> (y & HiNibbleShift)) & NibbleMask;
        return (nibble * PhaseCount) + PhaseOf(column);
    }

    private static int PhaseOf(int column) => (column * Composite560Signal.DotsPerFetch) & PhaseMask;

    private static int RotateNibbleLeft(int nibble) =>
        ((nibble << 1) | (nibble >> (NibbleBits - 1))) & NibbleMask;

    private static int Append(Span<ulong> words, ref int wordIndex, ref ulong accumulator, int filled, int pattern)
    {
        int room = Composite560Signal.BitsPerWord - filled;
        if (room >= Composite560Signal.DotsPerFetch)
        {
            accumulator |= (ulong)pattern << filled;
            filled += Composite560Signal.DotsPerFetch;
            if (filled == Composite560Signal.BitsPerWord)
            {
                words[wordIndex++] = accumulator;
                accumulator = 0;
                return 0;
            }

            return filled;
        }

        accumulator |= (ulong)(pattern & ((1 << room) - 1)) << filled;
        words[wordIndex++] = accumulator;
        accumulator = (ulong)pattern >> room;
        return Composite560Signal.DotsPerFetch - room;
    }

    private static ushort[] BuildText40Dots()
    {
        var table = new ushort[SevenBitMask + 1];
        for (int glyph = 0; glyph < table.Length; glyph++)
        {
            int pattern = 0;
            for (int pair = 0; pair < GroupDots; pair++)
            {
                int bit = (glyph >> (GroupDots - 1 - pair)) & 1;
                pattern |= bit << (pair * 2);
                pattern |= bit << ((pair * 2) + 1);
            }

            table[glyph] = (ushort)pattern;
        }

        return table;
    }

    private static byte[] BuildText7Dots()
    {
        var table = new byte[SevenBitMask + 1];
        for (int glyph = 0; glyph < table.Length; glyph++)
        {
            int reversed = 0;
            for (int dot = 0; dot < GroupDots; dot++)
            {
                reversed |= ((glyph >> (GroupDots - 1 - dot)) & 1) << dot;
            }

            table[glyph] = (byte)reversed;
        }

        return table;
    }

    private static ushort[] BuildHiResDots()
    {
        var table = new ushort[SevenBitMask + 1];
        for (int pixels = 0; pixels < table.Length; pixels++)
        {
            int pattern = 0;
            for (int pixel = 0; pixel < GroupDots; pixel++)
            {
                int bit = (pixels >> pixel) & 1;
                pattern |= bit << (pixel * 2);
                pattern |= bit << ((pixel * 2) + 1);
            }

            table[pixels] = (ushort)pattern;
        }

        return table;
    }

    private static ushort[] BuildLoResDots()
    {
        var table = new ushort[NibbleCount * PhaseCount];
        for (int nibble = 0; nibble < NibbleCount; nibble++)
        {
            for (int phase = 0; phase < PhaseCount; phase++)
            {
                int pattern = 0;
                for (int dot = 0; dot < Composite560Signal.DotsPerFetch; dot++)
                {
                    int bit = (nibble >> ((phase + dot) & PhaseMask)) & 1;
                    pattern |= bit << dot;
                }

                table[(nibble * PhaseCount) + phase] = (ushort)pattern;
            }
        }

        return table;
    }
}