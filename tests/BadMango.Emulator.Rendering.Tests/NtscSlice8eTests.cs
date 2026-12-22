// <copyright file="NtscSlice8eTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering.Tests;

using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Locks slice 8e: filtered lo-res equals the 4-dot decoder, crisp lo-res cells, default options,
/// and the hi-res rules on synthetic patterns, including fixtures from the issue reference.
/// </summary>
[TestFixture]
public sealed class NtscSlice8eTests
{
    private const int CellDots = 7;

    private const int CellSample = 3;

    private static readonly NtscOptions[] Decoders =
    [
        FrameGoldenHelper.FourDotPlain,
        FrameGoldenHelper.FilteredPlain,
    ];

    /// <summary>
    /// Default options are filtered YIQ with both crisp options on, and the default provider matches them.
    /// </summary>
    [Test]
    public void DefaultOptions_AreFilteredYiqWithBothCrispOptionsOn()
    {
        var defaults = new NtscOptions();
        var provider = new NtscFrameProvider();
        var explicitDefaults = new NtscFrameProvider(defaults);
        GoldenCompositeSignal signal = PatternSignal(ScanlineFlags.ColorBurst);
        Assert.Multiple(() =>
        {
            Assert.That(defaults.Decoder, Is.EqualTo(NtscDecoder.FilteredYiq));
            Assert.That(defaults.MonochromeTextLines, Is.True);
            Assert.That(defaults.CrispLoRes, Is.True);
            Assert.That(provider.Options, Is.EqualTo(defaults));
            Assert.That(Provide(provider, signal), Is.EqualTo(Provide(explicitDefaults, signal)));
        });
    }

    /// <summary>
    /// Filtered lo-res and double lo-res rows equal the 4-dot decoder with the same options.
    /// Text and burst-off rows stay on the previous filtered or monochrome picture.
    /// </summary>
    [Test]
    public void FilteredLoRes_EqualsFourDot_AndTextAndBurstOffStayPut()
    {
        GoldenCompositeSignal loRes = LoResSignal(doubleLoRes: false);
        GoldenCompositeSignal doubleLoRes = LoResSignal(doubleLoRes: true);
        GoldenCompositeSignal text = PatternSignal(ScanlineFlags.ColorBurst | ScanlineFlags.Text);
        GoldenCompositeSignal quiet = PatternSignal(ScanlineFlags.None);
        foreach (bool crisp in new[] { false, true })
        {
            foreach (bool mono in new[] { false, true })
            {
                var four = new NtscFrameProvider(FrameGoldenHelper.FourDotPlain with
                {
                    CrispLoRes = crisp,
                    MonochromeTextLines = mono,
                });
                var filtered = new NtscFrameProvider(FrameGoldenHelper.FilteredPlain with
                {
                    CrispLoRes = crisp,
                    MonochromeTextLines = mono,
                });
                string name = $"crisp {crisp} mono {mono}";
                Assert.That(Provide(filtered, loRes), Is.EqualTo(Provide(four, loRes)), name);
                Assert.That(Provide(filtered, doubleLoRes), Is.EqualTo(Provide(four, doubleLoRes)), name);
            }
        }

        var filteredPlain = new NtscFrameProvider(FrameGoldenHelper.FilteredPlain);
        var filteredMono = new NtscFrameProvider(FrameGoldenHelper.FilteredMonoText);
        uint[] greyscale = Provide(new GreyscaleFrameProvider(), quiet);
        Assert.Multiple(() =>
        {
            Assert.That(Provide(filteredMono, text), Is.EqualTo(greyscale));
            Assert.That(Provide(filteredPlain, quiet), Is.EqualTo(greyscale));
            Assert.That(Provide(filteredPlain, text), Is.Not.EqualTo(greyscale));
        });
    }

    /// <summary>
    /// Crisp lo-res fills every 7-dot cell with the plain 4-dot color of dots 3 to 6.
    /// Text, hi-res, double hi-res, and burst-off rows ignore the option.
    /// </summary>
    [Test]
    public void CrispLoRes_FillsEachCell_AndLeavesOtherRowsAlone()
    {
        foreach (NtscOptions decoder in Decoders)
        {
            var plain = new NtscFrameProvider(decoder);
            var crisp = new NtscFrameProvider(decoder with { CrispLoRes = true });
            foreach (bool wide in new[] { false, true })
            {
                GoldenCompositeSignal signal = LoResSignal(wide);
                uint[] plainPixels = Provide(plain, signal);
                uint[] crispPixels = Provide(crisp, signal);
                int width = signal.DotsPerLine;
                Assert.Multiple(() =>
                {
                    for (int cell = 0; cell < width / CellDots; cell++)
                    {
                        int start = cell * CellDots;
                        uint color = plainPixels[start + CellSample];
                        for (int offset = CellSample; offset < CellDots; offset++)
                        {
                            Assert.That(plainPixels[start + offset], Is.EqualTo(color), $"plain cell {cell} {decoder.Decoder}");
                        }

                        for (int offset = 0; offset < CellDots; offset++)
                        {
                            Assert.That(crispPixels[start + offset], Is.EqualTo(color), $"crisp cell {cell} {decoder.Decoder}");
                        }
                    }
                });
            }

            GoldenCompositeSignal hiRes = PatternSignal(ScanlineFlags.ColorBurst);
            GoldenCompositeSignal text = PatternSignal(ScanlineFlags.ColorBurst | ScanlineFlags.Text);
            GoldenCompositeSignal quiet = PatternSignal(ScanlineFlags.None);
            Assert.That(Provide(crisp, hiRes), Is.EqualTo(Provide(plain, hiRes)), decoder.Decoder.ToString());
            Assert.That(Provide(crisp, text), Is.EqualTo(Provide(plain, text)), decoder.Decoder.ToString());
            Assert.That(Provide(crisp, quiet), Is.EqualTo(Provide(plain, quiet)), decoder.Decoder.ToString());
        }
    }

    /// <summary>
    /// Hi-res rules on small synthetic patterns, including the first and last row, both ends,
    /// and 64-dot word boundaries.
    /// </summary>
    [Test]
    public void HiResRules_MatchTheIssueOnSyntheticPatterns()
    {
        var filtered = new NtscFrameProvider(FrameGoldenHelper.FilteredPlain);
        var four = new NtscFrameProvider(FrameGoldenHelper.FourDotPlain);
        int width = Composite560Signal.ActiveDotsPerLine;

        ulong[] stroke = Words(width);
        Fill(stroke, 20, 12);
        uint[] strokeFiltered = Provide(filtered, Signal(width, 1, stroke, ScanlineFlags.ColorBurst | ScanlineFlags.Text));
        uint[] strokeHiRes = Provide(filtered, Signal(width, 1, stroke, ScanlineFlags.ColorBurst));
        int whiteDots = 0;
        for (int x = 16; x < 36; x++)
        {
            uint pixel = strokeFiltered[x];
            int red = (int)((pixel >> 16) & 0xFF);
            int green = (int)((pixel >> 8) & 0xFF);
            int blue = (int)(pixel & 0xFF);
            if (Math.Min(red, Math.Min(green, blue)) >= 200)
            {
                Assert.That(strokeHiRes[x], Is.EqualTo(pixel), $"white stroke x {x}");
                whiteDots++;
            }
        }

        Assert.That(whiteDots, Is.GreaterThan(0), "white stroke");
        Assert.That(strokeHiRes[19], Is.EqualTo(strokeFiltered[19]), "white stroke soft edge");
        Assert.That(strokeHiRes[32], Is.EqualTo(strokeFiltered[32]), "white stroke soft edge");

        ulong[] solid = Words(width);
        for (int x = 0; x < width; x++)
        {
            if ((x & 1) == 0)
            {
                SetDot(solid, x);
            }
        }

        uint[] solidHiRes = Provide(filtered, Signal(width, 1, solid, ScanlineFlags.ColorBurst));
        uint[] solidFour = Provide(four, Signal(width, 1, solid, ScanlineFlags.ColorBurst));
        Assert.That(solidHiRes[100], Is.EqualTo(solidFour[100]), "solid run");

        ulong[] beside = Words(width);
        Fill(beside, 48, 10);
        Fill(beside, 62, 2);
        ulong[] alone = Words(width);
        Fill(alone, 62, 2);
        uint[] besidePixels = Provide(filtered, Signal(width, 1, beside, ScanlineFlags.ColorBurst));
        uint[] besideFiltered = Provide(filtered, Signal(width, 1, beside, ScanlineFlags.ColorBurst | ScanlineFlags.Text));
        uint[] alonePixels = Provide(filtered, Signal(width, 1, alone, ScanlineFlags.ColorBurst));
        uint[] aloneFiltered = Provide(filtered, Signal(width, 1, alone, ScanlineFlags.ColorBurst | ScanlineFlags.Text));
        Assert.That(besidePixels[62], Is.EqualTo(besideFiltered[62]), "lone piece beside a stroke");
        Assert.That(alonePixels[62], Is.Not.EqualTo(aloneFiltered[62]), "lone piece on its own");

        ulong[] tip = Words(width);
        ulong[] neighbor = Words(width);
        Fill(tip, 300, 2);
        Fill(neighbor, 298, 10);
        ulong[] twoLines = Repeat(tip, 2);
        neighbor.CopyTo(twoLines, Words(width).Length);
        var stacked = new GoldenCompositeSignal(
            width,
            2,
            Words(width).Length,
            twoLines,
            [ScanlineFlags.ColorBurst, ScanlineFlags.ColorBurst]);
        uint[] stackedPixels = Provide(filtered, stacked);
        uint[] tipFiltered = Provide(filtered, Signal(width, 1, tip, ScanlineFlags.ColorBurst | ScanlineFlags.Text));
        Assert.That(stackedPixels[300], Is.EqualTo(tipFiltered[300]), "lone piece touching the next row");

        var textNeighbor = new GoldenCompositeSignal(
            width,
            2,
            Words(width).Length,
            twoLines,
            [ScanlineFlags.ColorBurst, ScanlineFlags.ColorBurst | ScanlineFlags.Text]);
        var loResNeighbor = new GoldenCompositeSignal(
            width,
            2,
            Words(width).Length,
            twoLines,
            [ScanlineFlags.ColorBurst, ScanlineFlags.ColorBurst | ScanlineFlags.LoRes]);
        uint[] aloneRow = Provide(filtered, Signal(width, 1, tip, ScanlineFlags.ColorBurst));
        Assert.That(Provide(filtered, textNeighbor)[300], Is.EqualTo(aloneRow[300]), "text neighbor");
        Assert.That(Provide(filtered, loResNeighbor)[300], Is.EqualTo(aloneRow[300]), "lo-res neighbor");

        ulong[] ends = Words(width);
        ends[0] = 1UL;
        SetDot(ends, 63);
        SetDot(ends, 64);
        SetDot(ends, 559);
        var firstLast = new GoldenCompositeSignal(
            width,
            2,
            Words(width).Length,
            Repeat(ends, 2),
            [ScanlineFlags.ColorBurst, ScanlineFlags.ColorBurst]);
        uint[] endPixels = Provide(filtered, firstLast);
        AssertMatchesScalar(firstLast, endPixels, "row ends");
    }

    /// <summary>
    /// Full hi-res and double hi-res fixtures generated by the issue reference match the decoder.
    /// </summary>
    /// <param name="fileName">The fixture file.</param>
    [TestCase("hires_full.hrd.gz")]
    [TestCase("dhires_full.hrd.gz")]
    public void FullFrame_MatchesTheReferenceFixture(string fileName)
    {
        (int width, int lines, byte[][] dots, uint[][] expected) = HiResReference.LoadFrame(fileName);
        int stride = (width + Composite560Signal.BitsPerWord - 1) / Composite560Signal.BitsPerWord;
        var words = new ulong[lines * stride];
        var flags = new ScanlineFlags[lines];
        for (int y = 0; y < lines; y++)
        {
            flags[y] = ScanlineFlags.ColorBurst;
            for (int x = 0; x < width; x++)
            {
                if (HiResReference.Dot(dots[y], x) != 0)
                {
                    words[(y * stride) + (x >> Composite560Signal.WordShift)] |=
                        1UL << (x & Composite560Signal.WordMask);
                }
            }
        }

        var signal = new GoldenCompositeSignal(width, lines, stride, words, flags);
        uint[] pixels = Provide(new NtscFrameProvider(FrameGoldenHelper.FilteredPlain), signal);
        for (int y = 0; y < lines; y++)
        {
            for (int x = 0; x < width; x++)
            {
                uint actual = pixels[((y * FrameOutput.CompositeScanlineRepeat) * width) + x];
                if (actual != expected[y][x])
                {
                    Assert.Fail($"{fileName} {x},{y}: 0x{actual:X8}, expected 0x{expected[y][x]:X8}.");
                }
            }
        }
    }

    private static void AssertSameRange(uint[] actual, uint[] expected, int start, int length, string name)
    {
        for (int i = 0; i < length; i++)
        {
            Assert.That(actual[start + i], Is.EqualTo(expected[start + i]), $"{name} x {start + i}");
        }
    }

    private static uint[] Provide(IFrameProvider<ICompositeSignal> provider, GoldenCompositeSignal signal)
    {
        VideoFrameGeometry geometry = provider.GetOutputGeometry(signal);
        var pixels = new uint[geometry.Stride * geometry.Height];
        provider.Provide(signal, pixels);
        return pixels;
    }

    private static GoldenCompositeSignal PatternSignal(ScanlineFlags flags)
    {
        int width = Composite560Signal.ActiveDotsPerLine;
        ulong[] words = Words(width);
        ulong state = 0x9E3779B97F4A7C15UL;
        for (int x = 0; x < width; x++)
        {
            state = (state * 0x9E3779B97F4A7C15UL) + 1;
            if ((state & 1UL) != 0)
            {
                SetDot(words, x);
            }
        }

        return Signal(width, 1, words, flags);
    }

    private static GoldenCompositeSignal LoResSignal(bool doubleLoRes)
    {
        int width = Composite560Signal.ActiveDotsPerLine;
        ulong[] words = Words(width);
        int cell = doubleLoRes ? 7 : 14;
        for (int x = 0; x < width; x++)
        {
            int color = ((x / cell) + (doubleLoRes ? 3 : 1)) & 15;
            if (((color >> (x & 3)) & 1) != 0)
            {
                SetDot(words, x);
            }
        }

        return Signal(width, 1, words, ScanlineFlags.ColorBurst | ScanlineFlags.LoRes);
    }

    private static GoldenCompositeSignal Signal(int width, int lines, ulong[] words, ScanlineFlags flags)
    {
        var lineFlags = new ScanlineFlags[lines];
        Array.Fill(lineFlags, flags);
        return new GoldenCompositeSignal(width, lines, words.Length / lines, words, lineFlags);
    }

    private static ulong[] Words(int width) =>
        new ulong[(width + Composite560Signal.BitsPerWord - 1) / Composite560Signal.BitsPerWord];

    private static ulong[] Repeat(ulong[] line, int lines)
    {
        var dots = new ulong[line.Length * lines];
        for (int y = 0; y < lines; y++)
        {
            line.CopyTo(dots, y * line.Length);
        }

        return dots;
    }

    private static void Fill(ulong[] words, int start, int length)
    {
        for (int x = start; x < start + length; x++)
        {
            SetDot(words, x);
        }
    }

    private static void SetDot(ulong[] words, int x) =>
        words[x >> Composite560Signal.WordShift] |= 1UL << (x & Composite560Signal.WordMask);

    private static void AssertMatchesScalar(GoldenCompositeSignal signal, uint[] actual, string name)
    {
        int width = signal.DotsPerLine;
        int stride = signal.StrideWords;
        ReadOnlySpan<ulong> dots = signal.Dots.Span;
        ReadOnlySpan<ScanlineFlags> flags = signal.LineFlags.Span;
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
        for (int line = 0; line < signal.Lines; line++)
        {
            ScalarHiResDecode.DecodeLine(
                dots,
                flags,
                stride,
                line,
                signal.Lines,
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
            foreach (int x in new[] { 0, 63, 64, width - 1 })
            {
                Assert.That(actual[(row * width) + x], Is.EqualTo(expected[x]), $"{name} line {line} x {x}");
            }
        }
    }
}