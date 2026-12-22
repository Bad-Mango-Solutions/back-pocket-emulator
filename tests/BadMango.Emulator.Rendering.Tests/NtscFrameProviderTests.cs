// <copyright file="NtscFrameProviderTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering.Tests;

using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Locks the four-dot NTSC window, the white color killer, and solid lo-res colors (§14.6, §14.9).
/// </summary>
[TestFixture]
public sealed class NtscFrameProviderTests
{
    private const int WindowBits = 4;

    private static readonly NtscFrameProvider FourDot = new(new NtscOptions
    {
        Decoder = NtscDecoder.FourDotWindow,
        MonochromeTextLines = false,
        CrispLoRes = false,
    });

    /// <summary>
    /// A solid lo-res nibble decodes to that palette color once the window is inside the run.
    /// The leading dots are the natural fringe and follow the same window rule.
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
    public void SolidLoRes_MatchesThePalettePastTheLeadingFringe(int colorIndex)
    {
        int width = Composite560Signal.ActiveDotsPerLine;
        GoldenCompositeSignal signal = FromWords(width, SolidWords(colorIndex, width), ScanlineFlags.ColorBurst);
        uint[] pixels = Provide(signal);
        uint expected = DisplayColors.GetLoResColor(colorIndex);
        int stride = width;

        Assert.Multiple(() =>
        {
            Assert.That(pixels.Length, Is.EqualTo(width * FrameOutput.CompositeScanlineRepeat));
            for (int x = WindowBits - 1; x < width; x++)
            {
                Assert.That(pixels[x], Is.EqualTo(expected), $"x {x}");
                Assert.That(pixels[stride + x], Is.EqualTo(expected), $"doubled x {x}");
            }

            AssertMatchesSpec(signal, pixels);
        });
    }

    /// <summary>
    /// A burst-off line is white on black. The same dots with burst show a color fringe.
    /// </summary>
    [Test]
    public void BurstOffLine_IsWhiteMonochrome_AndBurstOnLine_ShowsFringes()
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
            AssertMatchesSpec(quiet, quietPixels);
            AssertMatchesSpec(burst, burstPixels);
            Assert.That(burstPixels, Is.Not.EqualTo(quietPixels));
            Assert.That(
                burstPixels.Any(pixel => pixel != GreyscaleFrameProvider.Phosphor && pixel != GreyscaleFrameProvider.Background),
                Is.True);
            Assert.That(
                quietPixels.Distinct().Order().ToArray(),
                Is.EqualTo(new[] { GreyscaleFrameProvider.Background, GreyscaleFrameProvider.Phosphor }));
        });
    }

    /// <summary>
    /// The window rule holds at the left edge, across a 64-bit word, and on a short tail.
    /// A burst-off line between two burst lines stays monochrome.
    /// </summary>
    [Test]
    public void DotWindow_MatchesTheSpecAcrossEdgesAndWordBoundaries()
    {
        Assert.Multiple(() =>
        {
            foreach (int width in new[] { 1, 3, 6, 7, 63, 64, 65, 70, Composite560Signal.ActiveDotsPerLine })
            {
                ulong[] words = Pattern(width, 0x9E3779B97F4A7C15UL);
                AssertMatchesSpec(FromWords(width, words, ScanlineFlags.ColorBurst));
                AssertMatchesSpec(FromWords(width, words, ScanlineFlags.None));
            }

            ulong[] full = Pattern(Composite560Signal.ActiveDotsPerLine, 0x123456789ABCDEFUL);
            var mixed = new GoldenCompositeSignal(
                Composite560Signal.ActiveDotsPerLine,
                3,
                full.Length,
                Repeat(full, 3),
                [ScanlineFlags.ColorBurst, ScanlineFlags.None, ScanlineFlags.ColorBurst]);
            AssertMatchesSpec(mixed);
            var empty = new GoldenCompositeSignal(0, 0, 0, [], []);
            FourDot.Provide(empty, []);
            Assert.Throws<ArgumentNullException>(() => FourDot.Provide(null!, []));
        });
    }

    /// <summary>
    /// Bits past the active dot count stay out of the window, including the 16 unused bits of a 560-dot line.
    /// </summary>
    [Test]
    public void BitsPastTheActiveLine_AreIgnored()
    {
        int width = Composite560Signal.ActiveDotsPerLine;
        ulong[] words = Pattern(width, 0xC0FFEEUL);
        ulong[] flipped = (ulong[])words.Clone();
        int past = width & Composite560Signal.WordMask;
        flipped[^1] ^= ~((1UL << past) - 1);
        uint[] original = Provide(FromWords(width, words, ScanlineFlags.ColorBurst));
        uint[] changed = Provide(FromWords(width, flipped, ScanlineFlags.ColorBurst));

        Assert.That(changed, Is.EqualTo(original));
    }

    private static void AssertMatchesSpec(GoldenCompositeSignal signal, uint[]? provided = null)
    {
        uint[] pixels = provided ?? Provide(signal);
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
                        ? SpecColor(words, x)
                        : Dot(words, x) != 0 ? GreyscaleFrameProvider.Phosphor : GreyscaleFrameProvider.Background;
                    Assert.That(pixels[(row * width) + x], Is.EqualTo(expected), $"{signal.DotsPerLine} line {line} x {x}");
                }
            }
        }
    }

    private static uint SpecColor(ReadOnlySpan<ulong> words, int x)
    {
        int window = Dot(words, x - 3)
            | (Dot(words, x - 2) << 1)
            | (Dot(words, x - 1) << 2)
            | (Dot(words, x) << 3);
        int phase = (x + 1) & (WindowBits - 1);
        int shift = phase & (WindowBits - 1);
        int rotated = shift == 0
            ? window
            : ((window << shift) | (window >> (WindowBits - shift))) & ((1 << WindowBits) - 1);
        return DisplayColors.GetLoResColor(rotated);
    }

    private static int Dot(ReadOnlySpan<ulong> words, int x) =>
        x < 0
            ? 0
            : (int)((words[x >> Composite560Signal.WordShift] >> (x & Composite560Signal.WordMask)) & 1UL);

    private static uint[] Provide(GoldenCompositeSignal signal) => Provide(FourDot, signal);

    private static uint[] Provide(IFrameProvider<ICompositeSignal> provider, GoldenCompositeSignal signal)
    {
        VideoFrameGeometry geometry = provider.GetOutputGeometry(signal);
        var pixels = new uint[geometry.Stride * geometry.Height];
        provider.Provide(signal, pixels);
        return pixels;
    }

    private static GoldenCompositeSignal FromWords(int width, ulong[] words, ScanlineFlags flags) =>
        new(width, 1, words.Length, words, [flags]);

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
            if (((colorIndex >> (x & (WindowBits - 1))) & 1) != 0)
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