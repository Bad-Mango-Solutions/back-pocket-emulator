// <copyright file="NtscFilteredYiqTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering.Tests;

using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Locks <see cref="NtscDecoder.FilteredYiq"/>: ripple-free lo-res colors, the white color killer,
/// edge and word-boundary windows, and a legible 1-dot stroke.
/// </summary>
[TestFixture]
public sealed class NtscFilteredYiqTests
{
    private const int WindowDots = 9;

    private const int Radius = 4;

    private const int PhaseCount = 4;

    private static readonly int[] QuadratureWeights = [1, 2, 3, 4, 4, 4, 3, 2, 1];

    private static readonly NtscFrameProvider Provider = new(new NtscOptions { Decoder = NtscDecoder.FilteredYiq });

    /// <summary>
    /// Ripple-free BGRA8888 for solid lo-res colors 0 through 15, identical at every phase.
    /// </summary>
    private static readonly uint[] SolidLoRes =
    [
        0xFF000000,
        0xFFBE007C,
        0xFF1E25FF,
        0xFFDC19FF,
        0xFF008C03,
        0xFF808080,
        0xFF00B1FF,
        0xFF9DA5FF,
        0xFF625A00,
        0xFFFF4E00,
        0xFF808080,
        0xFFFF73FC,
        0xFF23E600,
        0xFFE1DA00,
        0xFF41FF83,
        0xFFFFFFFF,
    ];

    /// <summary>
    /// Pinned BGRA values for the boundary pattern on a 560-dot line.
    /// </summary>
    private static readonly (int Dot, uint Color)[] PinnedFullLine =
    [
        (0, 0xFF0A0C35),
        (60, 0xFF5F4657),
        (61, 0xFFF7D5D6),
        (62, 0xFF3B1804),
        (63, 0xFFFFE7D4),
        (64, 0xFFFFE7D4),
        (65, 0xFF3B1804),
        (66, 0xFFEFDDBF),
        (67, 0xFF545334),
        (68, 0xFF808080),
        (559, 0xFFE5E4BA),
    ];

    /// <summary>
    /// Pinned BGRA values for the same pattern where the line ends inside the second word.
    /// </summary>
    private static readonly (int Dot, uint Color)[] PinnedShortLine =
    [
        (60, 0xFF5F4657),
        (61, 0xFFF7D5D6),
        (62, 0xFF3B1804),
        (63, 0xFFFFE7D4),
        (64, 0xFFFFE7D4),
        (65, 0xFF3B1804),
        (66, 0xFFFAD7C4),
        (67, 0xFF381517),
        (68, 0xFFF4D2E9),
        (69, 0xFF25031A),
    ];

    /// <summary>
    /// A solid lo-res nibble is the same color at every phase once the window is inside the run.
    /// Black, both grays, and white are the exact flat values.
    /// </summary>
    /// <param name="colorIndex">The lo-res color, 0 through 15.</param>
    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    [TestCase(4)]
    [TestCase(5)]
    [TestCase(6)]
    [TestCase(7)]
    [TestCase(8)]
    [TestCase(9)]
    [TestCase(10)]
    [TestCase(11)]
    [TestCase(12)]
    [TestCase(13)]
    [TestCase(14)]
    [TestCase(15)]
    public void SolidLoRes_MatchesAcrossAllPhases(int colorIndex)
    {
        AssertInterior(colorIndex, Composite560Signal.ActiveDotsPerLine);
    }

    /// <summary>
    /// The same solid colors stay flat on widths that end mid-word and on a short tail.
    /// </summary>
    [Test]
    public void SolidLoRes_StaysFlatOnUnalignedWidths()
    {
        foreach (int width in new[] { 9, 15, 16, 17, 63, 64, 65, 70, 127, 128, 129 })
        {
            for (int colorIndex = 0; colorIndex < SolidLoRes.Length; colorIndex++)
            {
                AssertInterior(colorIndex, width);
            }
        }
    }

    /// <summary>
    /// A burst-off line is white on black. The same dots with burst are not that monochrome pair.
    /// </summary>
    [Test]
    public void BurstOffLine_IsWhiteMonochrome_AndBurstOnLine_IsColor()
    {
        int width = Composite560Signal.ActiveDotsPerLine;
        ulong[] words = new ulong[Composite560Signal.WordsPerLine];
        SetDot(words, 10);
        SetDot(words, 64);
        SetDot(words, 65);
        GoldenCompositeSignal quiet = FromWords(width, words, ScanlineFlags.None);
        GoldenCompositeSignal burst = FromWords(width, words, ScanlineFlags.ColorBurst);
        uint[] quietPixels = Provide(quiet);
        uint[] burstPixels = Provide(burst);
        uint[] greyscale = Provide(new GreyscaleFrameProvider(), quiet);

        Assert.Multiple(() =>
        {
            Assert.That(quietPixels, Is.EqualTo(greyscale));
            Assert.That(burstPixels, Is.Not.EqualTo(quietPixels));
            Assert.That(
                burstPixels.Any(pixel => pixel != GreyscaleFrameProvider.Phosphor && pixel != GreyscaleFrameProvider.Background),
                Is.True);
            Assert.That(
                quietPixels.Distinct().Order().ToArray(),
                Is.EqualTo(new[] { GreyscaleFrameProvider.Background, GreyscaleFrameProvider.Phosphor }));
            Assert.That(quietPixels[10], Is.EqualTo(GreyscaleFrameProvider.Phosphor));
            Assert.That(quietPixels[64], Is.EqualTo(GreyscaleFrameProvider.Phosphor));
            Assert.That(burstPixels[10], Is.Not.EqualTo(GreyscaleFrameProvider.Phosphor));
            Assert.That(burstPixels[64], Is.Not.EqualTo(quietPixels[64]));
        });
    }

    /// <summary>
    /// Dots outside the line are off, stray bits past the width are ignored, and the 64-bit
    /// boundary matches a direct window calculation.
    /// </summary>
    [Test]
    public void EdgesAndWordBoundary_MatchTheReference()
    {
        foreach (int width in new[] { 1, 3, 4, 5, 7, 8, 9, 15, 16, 17, 63, 64, 65, 68, 70, 127, 128, 129, 559, 560 })
        {
            ulong[] words = Pattern(width, 0x9E3779B97F4A7C15UL);
            AssertMatchesReference(FromWords(width, words, ScanlineFlags.ColorBurst), $"{width} burst");
            AssertMatchesReference(FromWords(width, words, ScanlineFlags.None), $"{width} quiet");
        }

        AssertMatchesReference(BoundarySignal(Composite560Signal.ActiveDotsPerLine), "boundary 560");
        AssertMatchesReference(BoundarySignal(70), "boundary 70");
        AssertPinnedBoundary(Composite560Signal.ActiveDotsPerLine, PinnedFullLine);
        AssertPinnedBoundary(70, PinnedShortLine);
        AssertStrayBitsIgnored();

        ulong[] full = Pattern(Composite560Signal.ActiveDotsPerLine, 0x123456789ABCDEFUL);
        var mixed = new GoldenCompositeSignal(
            Composite560Signal.ActiveDotsPerLine,
            3,
            full.Length,
            Repeat(full, 3),
            [ScanlineFlags.ColorBurst, ScanlineFlags.None, ScanlineFlags.ColorBurst]);
        AssertMatchesReference(mixed, "mixed burst");
        var empty = new GoldenCompositeSignal(0, 0, 0, [], []);
        Provider.Provide(empty, []);
        Assert.Throws<ArgumentNullException>(() => Provider.Provide(null!, []));
    }

    /// <summary>
    /// An isolated 1-dot stroke on a burst line has a bright center and dark adjacent gaps.
    /// The center is brighter than the four-dot window's single-bit smear.
    /// </summary>
    /// <param name="dot">The on dot. Each residue mod 4 is a different subcarrier phase.</param>
    [TestCase(64)]
    [TestCase(80)]
    [TestCase(81)]
    [TestCase(82)]
    [TestCase(83)]
    public void IsolatedDot_IsLegibleOnABurstLine(int dot)
    {
        int width = Composite560Signal.ActiveDotsPerLine;
        ulong[] words = new ulong[Composite560Signal.WordsPerLine];
        SetDot(words, dot);
        GoldenCompositeSignal signal = FromWords(width, words, ScanlineFlags.ColorBurst);
        uint[] yiq = Provide(signal);
        uint[] window = Provide(new NtscFrameProvider(), signal);
        int center = Luma(yiq[dot]);
        int left = Luma(yiq[dot - 1]);
        int right = Luma(yiq[dot + 1]);
        int windowPeak = 0;
        for (int offset = -3; offset <= 3; offset++)
        {
            int luma = Luma(window[dot + offset]);
            if (luma > windowPeak)
            {
                windowPeak = luma;
            }
        }

        Assert.Multiple(() =>
        {
            Assert.That(center, Is.GreaterThan(160), $"center luma {center} at {dot}");
            Assert.That(left, Is.LessThan(80), $"left luma {left} at {dot}");
            Assert.That(right, Is.LessThan(80), $"right luma {right} at {dot}");
            Assert.That(center - left, Is.GreaterThan(100), $"left contrast at {dot}");
            Assert.That(center - right, Is.GreaterThan(100), $"right contrast at {dot}");
            Assert.That(center, Is.GreaterThan(windowPeak), $"yiq {center} vs four-dot peak {windowPeak} at {dot}");
            Assert.That(yiq[dot + width], Is.EqualTo(yiq[dot]), $"doubled center at {dot}");
            Assert.That(yiq[dot - 8], Is.EqualTo(0xFF000000), $"far left at {dot}");
            Assert.That(yiq[dot + 8], Is.EqualTo(0xFF000000), $"far right at {dot}");
        });
    }

    private static void AssertInterior(int colorIndex, int width)
    {
        uint expected = SolidLoRes[colorIndex];
        uint[] pixels = Provide(FromWords(width, SolidWords(colorIndex, width), ScanlineFlags.ColorBurst));
        int last = width - Radius - 1;
        for (int x = Radius; x <= last; x++)
        {
            if (pixels[x] != expected || pixels[width + x] != expected)
            {
                Assert.Fail(
                    $"color {colorIndex} width {width} phase {x & 3} x {x}: 0x{pixels[x]:X8} / 0x{pixels[width + x]:X8}, expected 0x{expected:X8}.");
            }
        }
    }

    private static void AssertMatchesReference(GoldenCompositeSignal signal, string name)
    {
        uint[] pixels = Provide(signal);
        ReadOnlySpan<ulong> dots = signal.Dots.Span;
        ReadOnlySpan<ScanlineFlags> flags = signal.LineFlags.Span;
        int width = signal.DotsPerLine;
        for (int line = 0; line < signal.Lines; line++)
        {
            ReadOnlySpan<ulong> words = dots.Slice(line * signal.StrideWords, signal.StrideWords);
            bool burst = (flags[line] & ScanlineFlags.ColorBurst) != 0;
            for (int y = 0; y < FrameOutput.CompositeScanlineRepeat; y++)
            {
                int row = (line * FrameOutput.CompositeScanlineRepeat) + y;
                for (int x = 0; x < width; x++)
                {
                    uint expected = burst
                        ? ReferenceColor(words, width, x)
                        : Dot(words, width, x) != 0 ? GreyscaleFrameProvider.Phosphor : GreyscaleFrameProvider.Background;
                    if (pixels[(row * width) + x] != expected)
                    {
                        Assert.Fail(
                            $"{name} line {line} x {x}: 0x{pixels[(row * width) + x]:X8}, expected 0x{expected:X8}.");
                    }
                }
            }
        }
    }

    private static void AssertPinnedBoundary(int width, (int Dot, uint Color)[] pinned)
    {
        uint[] pixels = Provide(BoundarySignal(width));
        foreach ((int dot, uint color) in pinned)
        {
            if (pixels[dot] != color)
            {
                Assert.Fail($"pinned width {width} x {dot}: 0x{pixels[dot]:X8}, expected 0x{color:X8}.");
            }
        }
    }

    private static void AssertStrayBitsIgnored()
    {
        int width = Composite560Signal.ActiveDotsPerLine;
        ulong[] words = Pattern(width, 0xC0FFEEUL);
        ulong[] flipped = (ulong[])words.Clone();
        int past = width & Composite560Signal.WordMask;
        flipped[^1] ^= ~((1UL << past) - 1UL);
        uint[] original = Provide(FromWords(width, words, ScanlineFlags.ColorBurst));
        uint[] changed = Provide(FromWords(width, flipped, ScanlineFlags.ColorBurst));
        Assert.That(changed, Is.EqualTo(original), "560 stray bits");

        ulong[] clean = new ulong[2];
        FillBoundary(clean, 64);
        ulong[] dirty = (ulong[])clean.Clone();
        dirty[1] = ulong.MaxValue;
        var cleanFlags = new[] { ScanlineFlags.ColorBurst };
        var cleanSignal = new GoldenCompositeSignal(64, 1, 2, clean, cleanFlags);
        var dirtySignal = new GoldenCompositeSignal(64, 1, 2, dirty, [ScanlineFlags.ColorBurst]);
        Assert.That(Provide(dirtySignal), Is.EqualTo(Provide(cleanSignal)), "word after a 64-dot line");
        AssertMatchesReference(cleanSignal, "64 with a spare word");
    }

    /// <summary>
    /// Direct 9-dot YIQ calculation. It does not use the provider tables or the shift register.
    /// </summary>
    /// <param name="words">The packed dots of one line.</param>
    /// <param name="width">The number of active dots.</param>
    /// <param name="x">The dot whose color is required.</param>
    /// <returns>The BGRA8888 pixel.</returns>
    private static uint ReferenceColor(ReadOnlySpan<ulong> words, int width, int x)
    {
        const double Saturation = 0.90;
        const double ChromaDamp = 0.50;
        const double PhaseSum = 6.0;
        Span<int> dots = stackalloc int[WindowDots];
        for (int tap = 0; tap < WindowDots; tap++)
        {
            dots[tap] = Dot(words, width, x + tap - Radius);
        }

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
        int phase = x & (PhaseCount - 1);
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

    private static byte Quantize(double channel) =>
        (byte)Math.Clamp((int)Math.Round(channel * 255.0, MidpointRounding.ToEven), 0, 255);

    private static int Dot(ReadOnlySpan<ulong> words, int width, int x) =>
        x < 0 || x >= width
            ? 0
            : (int)((words[x >> Composite560Signal.WordShift] >> (x & Composite560Signal.WordMask)) & 1UL);

    private static int Luma(uint pixel)
    {
        int red = (int)((pixel >> 16) & 0xFF);
        int green = (int)((pixel >> 8) & 0xFF);
        int blue = (int)(pixel & 0xFF);
        return ((red * 299) + (green * 587) + (blue * 114) + 500) / 1000;
    }

    private static uint[] Provide(GoldenCompositeSignal signal) => Provide(Provider, signal);

    private static uint[] Provide(IFrameProvider<ICompositeSignal> provider, GoldenCompositeSignal signal)
    {
        VideoFrameGeometry geometry = provider.GetOutputGeometry(signal);
        var pixels = new uint[geometry.Stride * geometry.Height];
        provider.Provide(signal, pixels);
        return pixels;
    }

    private static GoldenCompositeSignal FromWords(int width, ulong[] words, ScanlineFlags flags) =>
        new(width, 1, words.Length, words, [flags]);

    private static GoldenCompositeSignal BoundarySignal(int width)
    {
        ulong[] words = WordsFor(width);
        FillBoundary(words, width);
        return FromWords(width, words, ScanlineFlags.ColorBurst);
    }

    private static void FillBoundary(ulong[] words, int width)
    {
        for (int x = 0; x < width; x++)
        {
            if (BoundaryDot(x) != 0)
            {
                SetDot(words, x);
            }
        }
    }

    /// <summary>
    /// On-dot pattern pinned at the 64-bit boundary. Low bit of <c>x</c> xor bit 6 of <c>x</c>.
    /// </summary>
    /// <param name="x">The dot index, already known to lie on the line.</param>
    /// <returns>1 when the dot is on.</returns>
    private static int BoundaryDot(int x) => (x ^ (x >> 6)) & 1;

    private static ulong[] Repeat(ulong[] line, int lines)
    {
        var dots = new ulong[line.Length * lines];
        for (int y = 0; y < lines; y++)
        {
            line.CopyTo(dots, y * line.Length);
        }

        return dots;
    }

    private static ulong[] SolidWords(int colorIndex, int width)
    {
        ulong[] words = WordsFor(width);
        for (int x = 0; x < width; x++)
        {
            if (((colorIndex >> (x & (PhaseCount - 1))) & 1) != 0)
            {
                SetDot(words, x);
            }
        }

        return words;
    }

    private static ulong[] Pattern(int width, ulong seed)
    {
        ulong[] words = WordsFor(width);
        ulong state = seed == 0 ? 1UL : seed;
        for (int x = 0; x < width; x++)
        {
            state = (state * 0x9E3779B97F4A7C15UL) + 1;
            if ((state & 1UL) != 0)
            {
                SetDot(words, x);
            }
        }

        return words;
    }

    private static ulong[] WordsFor(int width) =>
        new ulong[(width + Composite560Signal.BitsPerWord - 1) / Composite560Signal.BitsPerWord];

    private static void SetDot(ulong[] words, int x)
    {
        words[x >> Composite560Signal.WordShift] |= 1UL << (x & Composite560Signal.WordMask);
    }
}