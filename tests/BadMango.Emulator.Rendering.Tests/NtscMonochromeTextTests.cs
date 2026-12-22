// <copyright file="NtscMonochromeTextTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering.Tests;

using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Locks the crisp-text opt-in: off leaves both decoders unchanged, and on draws text lines in white.
/// </summary>
[TestFixture]
public sealed class NtscMonochromeTextTests
{
    private static readonly NtscOptions[] ColorDecoders =
    [
        new NtscOptions
        {
            Decoder = NtscDecoder.FourDotWindow,
            MonochromeTextLines = false,
            CrispLoRes = false,
        },
        new NtscOptions
        {
            Decoder = NtscDecoder.FilteredYiq,
            MonochromeTextLines = false,
            CrispLoRes = false,
        },
    ];

    /// <summary>
    /// With the option off, a four-dot text line matches the same line without that flag.
    /// A filtered text line keeps the plain filtered decode.
    /// </summary>
    [Test]
    public void TextFlag_KeepsThePlainFilteredDecode_WhenTheOptionIsOff()
    {
        int width = Composite560Signal.ActiveDotsPerLine;
        ulong[] words = Pattern(width);
        GoldenCompositeSignal plain = Line(width, words, ScanlineFlags.ColorBurst);
        GoldenCompositeSignal marked = Line(width, words, ScanlineFlags.ColorBurst | ScanlineFlags.Text);
        var plainFiltered = new uint[width];
        NtscYiqDecode.DecodeFilteredLine(words, plainFiltered);

        Assert.Multiple(() =>
        {
            foreach (NtscOptions options in ColorDecoders)
            {
                var provider = new NtscFrameProvider(options);
                uint[] markedPixels = Provide(provider, marked);
                uint[] plainPixels = Provide(provider, plain);
                if (options.Decoder == NtscDecoder.FourDotWindow)
                {
                    Assert.That(markedPixels, Is.EqualTo(plainPixels), options.Decoder.ToString());
                }
                else
                {
                    Assert.That(markedPixels.AsSpan(0, width).ToArray(), Is.EqualTo(plainFiltered), options.Decoder.ToString());
                    Assert.That(markedPixels.AsSpan(width, width).ToArray(), Is.EqualTo(plainFiltered), options.Decoder.ToString());
                }
            }
        });
    }

    /// <summary>
    /// With the option on, a burst-on text line is white monochrome. Other burst-on lines stay in color,
    /// and burst-off lines stay white whether or not they are flagged as text.
    /// </summary>
    [Test]
    public void OptionOn_DrawsBurstOnTextLinesAsWhite_AndLeavesOtherLinesAlone()
    {
        int width = Composite560Signal.ActiveDotsPerLine;
        ulong[] words = new ulong[Composite560Signal.WordsPerLine];
        SetDot(words, 10);
        SetDot(words, 64);
        SetDot(words, 65);
        GoldenCompositeSignal colorLine = Line(width, words, ScanlineFlags.ColorBurst);
        GoldenCompositeSignal textLine = Line(width, words, ScanlineFlags.ColorBurst | ScanlineFlags.Text);
        GoldenCompositeSignal quiet = Line(width, words, ScanlineFlags.None);
        GoldenCompositeSignal quietText = Line(width, words, ScanlineFlags.Text);
        uint[] greyscale = Provide(new GreyscaleFrameProvider(), quiet);

        Assert.Multiple(() =>
        {
            foreach (NtscOptions options in ColorDecoders)
            {
                var plain = new NtscFrameProvider(options);
                var crisp = new NtscFrameProvider(options with { MonochromeTextLines = true });
                string name = options.Decoder.ToString();
                Assert.That(Provide(crisp, textLine), Is.EqualTo(greyscale), name);
                Assert.That(Provide(crisp, quiet), Is.EqualTo(greyscale), name);
                Assert.That(Provide(crisp, quietText), Is.EqualTo(greyscale), name);
                uint[] color = Provide(crisp, colorLine);
                Assert.That(color, Is.EqualTo(Provide(plain, colorLine)), name);
                Assert.That(
                    color.Any(pixel => pixel != GreyscaleFrameProvider.Phosphor && pixel != GreyscaleFrameProvider.Background),
                    Is.True,
                    name);
            }
        });
    }

    /// <summary>
    /// On a real double hi-res mixed frame, the doubled text rows match greyscale and the graphics
    /// rows match the default decoder.
    /// </summary>
    [Test]
    public void DoubleHiResMixed_TextRowsMatchGreyscale_AndGraphicsRowsMatchTheDefaultDecoder()
    {
        string path = FrameGoldenHelper.ListSignalGoldenPaths()
            .First(candidate => FrameGoldenHelper.SignalStem(candidate) == "DoubleHiResMixed_p1_altchar0_flash0");
        GoldenCompositeSignal signal = FrameGoldenHelper.LoadSignal(path);
        uint[] greyscale = Provide(new GreyscaleFrameProvider(), signal);
        int width = signal.DotsPerLine;
        int graphicsPixels = 320 * width;
        int textPixels = 64 * width;

        Assert.Multiple(() =>
        {
            foreach (NtscOptions options in ColorDecoders)
            {
                var plain = new NtscFrameProvider(options);
                var crisp = new NtscFrameProvider(options with { MonochromeTextLines = true });
                uint[] plainPixels = Provide(plain, signal);
                uint[] crispPixels = Provide(crisp, signal);
                string name = options.Decoder.ToString();
                AssertSameRange(crispPixels, plainPixels, 0, graphicsPixels, $"{name} graphics");
                AssertSameRange(crispPixels, greyscale, graphicsPixels, textPixels, $"{name} text");
                Assert.That(
                    crispPixels.AsSpan(graphicsPixels, textPixels).SequenceEqual(plainPixels.AsSpan(graphicsPixels, textPixels)),
                    Is.False,
                    $"{name} text rows differ from the color decoder");
            }
        });
    }

    private static void AssertSameRange(uint[] actual, uint[] expected, int start, int length, string name)
    {
        for (int index = 0; index < length; index++)
        {
            if (actual[start + index] != expected[start + index])
            {
                int pixel = start + index;
                Assert.Fail($"{name} differs at index {pixel}: 0x{actual[pixel]:X8}, expected 0x{expected[pixel]:X8}.");
            }
        }
    }

    private static uint[] Provide(IFrameProvider<ICompositeSignal> provider, GoldenCompositeSignal signal)
    {
        VideoFrameGeometry geometry = provider.GetOutputGeometry(signal);
        var pixels = new uint[geometry.Stride * geometry.Height];
        provider.Provide(signal, pixels);
        return pixels;
    }

    private static GoldenCompositeSignal Line(int width, ulong[] words, ScanlineFlags flags) =>
        new(width, 1, words.Length, words, [flags]);

    private static ulong[] Pattern(int width)
    {
        ulong[] words = new ulong[(width + Composite560Signal.BitsPerWord - 1) / Composite560Signal.BitsPerWord];
        ulong state = 0x9E3779B97F4A7C15UL;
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

    private static void SetDot(ulong[] words, int x)
    {
        words[x >> Composite560Signal.WordShift] |= 1UL << (x & Composite560Signal.WordMask);
    }
}