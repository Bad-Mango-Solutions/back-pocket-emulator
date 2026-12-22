// <copyright file="NtscHiResIdentityTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering.Tests;

using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Proves the word-parallel hi-res decode matches the b5994147 dot-by-dot decode.
/// </summary>
[TestFixture]
public sealed class NtscHiResIdentityTests
{
    /// <summary>
    /// Every hi-res row matches the previous decode, including row ends, the first and last
    /// rows, 64-dot word boundaries, and lo-res, text, or burst-off rows beside hi-res rows.
    /// </summary>
    /// <param name="crisp">Whether crisp text and crisp lo-res are on.</param>
    [TestCase(false)]
    [TestCase(true)]
    public void FastDecode_MatchesThePreviousDotDecode(bool crisp)
    {
        var options = new NtscOptions
        {
            Decoder = NtscDecoder.FilteredYiq,
            MonochromeTextLines = crisp,
            CrispLoRes = crisp,
        };
        var provider = new NtscFrameProvider(options);
        Assert.Multiple(() =>
        {
            foreach ((string name, GoldenCompositeSignal signal) in Cases())
            {
                AssertFrame(provider, signal, name);
            }
        });
    }

    private static IEnumerable<(string Name, GoldenCompositeSignal Signal)> Cases()
    {
        int width = Composite560Signal.ActiveDotsPerLine;
        yield return ("edges", Frame(width, EdgeLines(width), EdgeFlags(8)));
        yield return ("random", Frame(width, RandomLines(width, 6, 0xA5A5UL), HiResFlags(6)));
        yield return ("neighbors", Frame(width, RandomLines(width, 5, 0x5A5AUL), NeighborFlags()));
        yield return ("short", Frame(70, RandomLines(70, 5, 0x1111UL), NeighborFlags()));
        yield return ("word", Frame(64, RandomLines(64, 3, 0x2222UL), HiResFlags(3)));
        yield return ("single", Frame(1, RandomLines(1, 3, 0x3333UL), HiResFlags(3)));
    }

    private static void AssertFrame(NtscFrameProvider provider, GoldenCompositeSignal signal, string name)
    {
        uint[] actual = Provide(provider, signal);
        int width = signal.DotsPerLine;
        int stride = signal.StrideWords;
        ReadOnlySpan<ulong> dots = signal.Dots.Span;
        ReadOnlySpan<ScanlineFlags> flags = signal.LineFlags.Span;
        int lines = signal.Lines;
        var filtered = new uint[width];
        var four = new uint[width];
        var white = new byte[width];
        var solid = new byte[width];
        int capacity = (width / 2) + 1;
        var starts = new int[capacity];
        var ends = new int[capacity];
        var aboveStarts = new int[capacity];
        var aboveEnds = new int[capacity];
        var belowStarts = new int[capacity];
        var belowEnds = new int[capacity];
        var cacheStarts = new int[capacity];
        var cacheEnds = new int[capacity];
        int cacheLine = -1;
        int cacheCount = 0;
        var expected = new uint[width];
        for (int line = 0; line < lines; line++)
        {
            ScanlineFlags lineFlags = flags[line];
            bool hiRes = (lineFlags & ScanlineFlags.ColorBurst) != 0
                && (lineFlags & ScanlineFlags.Text) == 0
                && (lineFlags & ScanlineFlags.LoRes) == 0;
            if (!hiRes)
            {
                continue;
            }

            ScalarHiResDecode.DecodeLine(
                dots,
                flags,
                stride,
                line,
                lines,
                dots.Slice(line * stride, stride),
                expected,
                filtered,
                four,
                white,
                solid,
                starts,
                ends,
                aboveStarts,
                aboveEnds,
                belowStarts,
                belowEnds,
                cacheStarts,
                cacheEnds,
                ref cacheLine,
                ref cacheCount);
            int row = line * FrameOutput.CompositeScanlineRepeat;
            for (int x = 0; x < width; x++)
            {
                uint pixel = actual[(row * width) + x];
                if (pixel != expected[x])
                {
                    Assert.Fail($"{name} line {line} x {x}: 0x{pixel:X8}, expected 0x{expected[x]:X8}.");
                }
            }
        }
    }

    private static uint[] Provide(NtscFrameProvider provider, GoldenCompositeSignal signal)
    {
        VideoFrameGeometry geometry = provider.GetOutputGeometry(signal);
        var pixels = new uint[geometry.Stride * geometry.Height];
        provider.Provide(signal, pixels);
        return pixels;
    }

    private static GoldenCompositeSignal Frame(int width, ulong[] dots, ScanlineFlags[] flags) =>
        new(width, flags.Length, dots.Length / flags.Length, dots, flags);

    private static ulong[] EdgeLines(int width)
    {
        int stride = Words(width);
        var dots = new ulong[stride * 8];
        for (int line = 0; line < 8; line++)
        {
            SetDot(dots, line, stride, 0);
            SetDot(dots, line, stride, 63);
            SetDot(dots, line, stride, 64);
            SetDot(dots, line, stride, width - 1);
            if (line > 0)
            {
                SetDot(dots, line, stride, 62);
                SetDot(dots, line, stride, 65);
            }
        }

        return dots;
    }

    private static ScanlineFlags[] EdgeFlags(int lines)
    {
        var flags = new ScanlineFlags[lines];
        Array.Fill(flags, ScanlineFlags.ColorBurst);
        return flags;
    }

    private static ScanlineFlags[] HiResFlags(int lines)
    {
        var flags = new ScanlineFlags[lines];
        Array.Fill(flags, ScanlineFlags.ColorBurst);
        return flags;
    }

    private static ScanlineFlags[] NeighborFlags() =>
    [
        ScanlineFlags.ColorBurst,
        ScanlineFlags.ColorBurst | ScanlineFlags.Text,
        ScanlineFlags.ColorBurst,
        ScanlineFlags.ColorBurst | ScanlineFlags.LoRes,
        ScanlineFlags.ColorBurst,
    ];

    private static ulong[] RandomLines(int width, int lines, ulong seed)
    {
        int stride = Words(width);
        var dots = new ulong[stride * lines];
        ulong state = seed;
        for (int line = 0; line < lines; line++)
        {
            for (int x = 0; x < width; x++)
            {
                state = (state * 0x9E3779B97F4A7C15UL) + 1;
                if ((state & 1UL) != 0)
                {
                    SetDot(dots, line, stride, x);
                }
            }
        }

        return dots;
    }

    private static int Words(int width) =>
        (width + Composite560Signal.BitsPerWord - 1) / Composite560Signal.BitsPerWord;

    private static void SetDot(ulong[] dots, int line, int stride, int x) =>
        dots[(line * stride) + (x >> Composite560Signal.WordShift)] |= 1UL << (x & Composite560Signal.WordMask);
}