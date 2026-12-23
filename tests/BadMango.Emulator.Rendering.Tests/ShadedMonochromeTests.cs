// <copyright file="ShadedMonochromeTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering.Tests;

using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Shaded greyscale-family rendering: luminance shades, burst-off raw dots, and crisp mixed text.
/// </summary>
[TestFixture]
public sealed class ShadedMonochromeTests
{
    private const int FrameOutputRepeat = 2;

    private static readonly MonochromeOptions ShadedCrisp = new()
    {
        Mode = MonochromeMode.Shaded,
        MonochromeTextLines = true,
    };

    private static readonly MonochromeOptions ShadedDots = new()
    {
        Mode = MonochromeMode.Shaded,
        MonochromeTextLines = false,
    };

    /// <summary>
    /// Default providers stay on raw dots, and shaded hi-res replaces the 1-0-1-0 carrier stripes
    /// with intermediate phosphor shades.
    /// </summary>
    [Test]
    public void ShadedHiRes_RemovesCarrierStriping_AndUsesIntermediateShades()
    {
        GoldenCompositeSignal signal = Load("HiRes_p1_altchar0_flash0");
        Assert.Multiple(() =>
        {
            foreach ((string id, uint phosphor, uint background) in Phosphors())
            {
                uint[] raw = Provide(RawProvider(id), signal);
                uint[] shaded = Provide(ShadedProvider(id, crispText: true), signal);
                Assert.That(shaded, Is.Not.EqualTo(raw), id);
                Assert.That(CountBinaryPixels(raw, phosphor, background), Is.EqualTo(raw.Length), id);
                Assert.That(CountBinaryPixels(shaded, phosphor, background), Is.LessThan(shaded.Length), id);
                Assert.That(CountAdjacentBinaryFlips(raw, phosphor, background), Is.GreaterThan(CountAdjacentBinaryFlips(shaded, phosphor, background)), id);
            }
        });
    }

    /// <summary>
    /// Different lo-res colors produce distinct mean luminance on a shaded greyscale frame.
    /// </summary>
    [Test]
    public void ShadedLoRes_GivesDistinctShadesToDifferentColors()
    {
        GoldenCompositeSignal signal = Load("LoRes_p1_altchar0_flash0");
        uint[] shaded = Provide(new GreyscaleFrameProvider(ShadedCrisp), signal);
        var means = new Dictionary<uint, double>();
        int width = Composite560Signal.ActiveDotsPerLine;
        int cell = 14;
        for (int row = 0; row < 24; row++)
        {
            int y = ((row * 8) * 2) + 1;
            for (int column = 0; column < 40; column++)
            {
                int x = column * cell;
                uint sample = shaded[(y * width) + x + 4];
                means[sample] = MeanLuma(shaded, width, x, y, cell);
            }
        }

        Assert.That(means.Count, Is.GreaterThan(2));
        Assert.That(means.Values.Distinct().Count(), Is.GreaterThan(2));
    }

    /// <summary>
    /// Shaded color-burst rows match Rec. 601 luminance of the default NTSC picture,
    /// and crisp lo-res cells stay flat across each 14-pixel block.
    /// </summary>
    [Test]
    public void ShadedGraphics_MatchDefaultNtscLuminance_AndKeepCrispLoResBlocks()
    {
        GoldenCompositeSignal loRes = Load("LoRes_p1_altchar0_flash0");
        GoldenCompositeSignal hiRes = Load("HiRes_p1_altchar0_flash0");
        uint[] ntscLoRes = Provide(new NtscFrameProvider(), loRes);
        uint[] ntscHiRes = Provide(new NtscFrameProvider(), hiRes);
        Assert.Multiple(() =>
        {
            foreach ((string id, uint phosphor, uint background) in Phosphors())
            {
                uint[] shadedLoRes = Provide(ShadedProvider(id, crispText: true), loRes);
                uint[] shadedHiRes = Provide(ShadedProvider(id, crispText: true), hiRes);
                Assert.That(shadedLoRes, Is.EqualTo(ShadeNtsc(ntscLoRes, phosphor, background)), id);
                Assert.That(shadedHiRes, Is.EqualTo(ShadeNtsc(ntscHiRes, phosphor, background)), id);
                AssertCrispLoResBlocks(shadedLoRes, id);
            }
        });
    }

    /// <summary>
    /// Burst-off text stays raw dots in shaded mode, matching the default phosphor picture.
    /// </summary>
    [Test]
    public void ShadedText_MatchesRawDots()
    {
        GoldenCompositeSignal signal = Load("Text40_p1_altchar0_flash0");
        Assert.Multiple(() =>
        {
            foreach ((string id, uint _, uint _) in Phosphors())
            {
                uint[] raw = Provide(RawProvider(id), signal);
                uint[] shaded = Provide(ShadedProvider(id, crispText: true), signal);
                uint[] shadedDots = Provide(ShadedProvider(id, crispText: false), signal);
                Assert.That(shaded, Is.EqualTo(raw), id);
                Assert.That(shadedDots, Is.EqualTo(raw), id);
            }
        });
    }

    /// <summary>
    /// Mixed-mode text rows stay crisp when the option is on, and shade when it is off.
    /// Graphics rows stay shaded either way.
    /// </summary>
    [Test]
    public void ShadedMixedText_HonorsCrispTextOnBurstRows()
    {
        GoldenCompositeSignal signal = Load("HiResMixed_p1_altchar0_flash0");
        Assert.Multiple(() =>
        {
            foreach ((string id, uint _, uint _) in Phosphors())
            {
                uint[] raw = Provide(RawProvider(id), signal);
                uint[] crisp = Provide(ShadedProvider(id, crispText: true), signal);
                uint[] dots = Provide(ShadedProvider(id, crispText: false), signal);
                Assert.That(crisp, Is.Not.EqualTo(raw), id);
                Assert.That(dots, Is.Not.EqualTo(crisp), id);
                AssertTextRows(signal, raw, crisp, equal: true, id);
                AssertTextRows(signal, raw, dots, equal: false, id);
                AssertGraphicsRowsDiffer(signal, raw, crisp, id);
            }
        });
    }

    /// <summary>
    /// Raw-dots mode ignores the crisp-text flag, and shaded mode reads burst.
    /// </summary>
    [Test]
    public void RawDots_IgnoreCrispText_AndShadedReadsBurst()
    {
        GoldenCompositeSignal hiRes = Load("HiRes_p1_altchar0_flash0");
        uint[] rawOn = Provide(new GreyscaleFrameProvider(new MonochromeOptions { MonochromeTextLines = true }), hiRes);
        uint[] rawOff = Provide(new GreyscaleFrameProvider(new MonochromeOptions { MonochromeTextLines = false }), hiRes);
        ulong[] dots = hiRes.Dots.ToArray();
        var quietFlags = new ScanlineFlags[hiRes.Lines];
        var quiet = new GoldenCompositeSignal(hiRes.DotsPerLine, hiRes.Lines, hiRes.StrideWords, dots, quietFlags);
        uint[] shadedBurst = Provide(new GreyscaleFrameProvider(ShadedCrisp), hiRes);
        uint[] shadedQuiet = Provide(new GreyscaleFrameProvider(ShadedCrisp), quiet);
        uint[] rawQuiet = Provide(new GreyscaleFrameProvider(), quiet);

        Assert.Multiple(() =>
        {
            Assert.That(rawOff, Is.EqualTo(rawOn));
            Assert.That(shadedBurst, Is.Not.EqualTo(rawOn));
            Assert.That(shadedQuiet, Is.EqualTo(rawQuiet));
        });
    }

    private static IEnumerable<(string Id, uint Phosphor, uint Background)> Phosphors()
    {
        yield return ("greyscale", GreyscaleFrameProvider.Phosphor, GreyscaleFrameProvider.Background);
        yield return ("greenscale", GreenscaleFrameProvider.Phosphor, GreenscaleFrameProvider.Background);
        yield return ("amberscale", AmberscaleFrameProvider.Phosphor, AmberscaleFrameProvider.Background);
    }

    private static IFrameProvider<ICompositeSignal> RawProvider(string id) => id switch
    {
        "greenscale" => new GreenscaleFrameProvider(),
        "amberscale" => new AmberscaleFrameProvider(),
        _ => new GreyscaleFrameProvider(),
    };

    private static IFrameProvider<ICompositeSignal> ShadedProvider(string id, bool crispText)
    {
        MonochromeOptions options = crispText ? ShadedCrisp : ShadedDots;
        return id switch
        {
            "greenscale" => new GreenscaleFrameProvider(options),
            "amberscale" => new AmberscaleFrameProvider(options),
            _ => new GreyscaleFrameProvider(options),
        };
    }

    private static GoldenCompositeSignal Load(string stem)
    {
        string path = FrameGoldenHelper.ListSignalGoldenPaths()
            .Single(candidate => FrameGoldenHelper.SignalStem(candidate) == stem);
        return FrameGoldenHelper.LoadSignal(path);
    }

    private static uint[] Provide(IFrameProvider<ICompositeSignal> provider, GoldenCompositeSignal signal)
    {
        VideoFrameGeometry geometry = provider.GetOutputGeometry(signal);
        var pixels = new uint[geometry.Stride * geometry.Height];
        provider.Provide(signal, pixels);
        return pixels;
    }

    private static int CountBinaryPixels(uint[] pixels, uint phosphor, uint background)
    {
        int count = 0;
        for (int i = 0; i < pixels.Length; i++)
        {
            if (pixels[i] == phosphor || pixels[i] == background)
            {
                count++;
            }
        }

        return count;
    }

    private static int CountAdjacentBinaryFlips(uint[] pixels, uint phosphor, uint background)
    {
        int width = Composite560Signal.ActiveDotsPerLine;
        int flips = 0;
        for (int i = 1; i < pixels.Length; i++)
        {
            if (i % width == 0)
            {
                continue;
            }

            bool previousBinary = pixels[i - 1] == phosphor || pixels[i - 1] == background;
            bool currentBinary = pixels[i] == phosphor || pixels[i] == background;
            if (previousBinary && currentBinary && pixels[i] != pixels[i - 1])
            {
                flips++;
            }
        }

        return flips;
    }

    private static uint[] ShadeNtsc(uint[] ntsc, uint phosphor, uint background)
    {
        var shaded = new uint[ntsc.Length];
        for (int i = 0; i < ntsc.Length; i++)
        {
            shaded[i] = ShadedMonochrome.ShadePixel(ntsc[i], phosphor, background);
        }

        return shaded;
    }

    private static void AssertCrispLoResBlocks(uint[] shaded, string name)
    {
        int width = Composite560Signal.ActiveDotsPerLine;
        int cell = 14;
        for (int row = 0; row < 24; row++)
        {
            int y = ((row * 8) * 2) + 1;
            for (int column = 0; column < 40; column++)
            {
                int x = column * cell;
                uint fill = shaded[(y * width) + x + 4];
                for (int dx = 1; dx < cell - 1; dx++)
                {
                    Assert.That(shaded[(y * width) + x + dx], Is.EqualTo(fill), $"{name} cell {column},{row}");
                }
            }
        }
    }

    private static double MeanLuma(uint[] pixels, int width, int x, int y, int cell)
    {
        double sum = 0;
        int count = 0;
        for (int dx = 0; dx < cell; dx++)
        {
            uint color = pixels[(y * width) + x + dx];
            int red = (int)((color >> 16) & 0xFF);
            int green = (int)((color >> 8) & 0xFF);
            int blue = (int)(color & 0xFF);
            sum += (0.299 * red) + (0.587 * green) + (0.114 * blue);
            count++;
        }

        return sum / count;
    }

    private static void AssertTextRows(
        GoldenCompositeSignal signal,
        uint[] raw,
        uint[] shaded,
        bool equal,
        string name)
    {
        int width = Composite560Signal.ActiveDotsPerLine;
        ReadOnlySpan<ScanlineFlags> flags = signal.LineFlags.Span;
        bool sawText = false;
        bool sawDifferingText = false;
        for (int line = 0; line < signal.Lines; line++)
        {
            if ((flags[line] & ScanlineFlags.Text) == 0)
            {
                continue;
            }

            sawText = true;
            int start = line * FrameOutputRepeat * width;
            uint[] rawRow = raw.AsSpan(start, width * FrameOutputRepeat).ToArray();
            uint[] shadedRow = shaded.AsSpan(start, width * FrameOutputRepeat).ToArray();
            if (equal)
            {
                Assert.That(shadedRow, Is.EqualTo(rawRow), $"{name} text line {line}");
            }
            else if (!shadedRow.AsSpan().SequenceEqual(rawRow))
            {
                sawDifferingText = true;
            }
        }

        Assert.That(sawText, Is.True, name);
        if (!equal)
        {
            Assert.That(sawDifferingText, Is.True, name);
        }
    }

    private static void AssertGraphicsRowsDiffer(
        GoldenCompositeSignal signal,
        uint[] raw,
        uint[] shaded,
        string name)
    {
        int width = Composite560Signal.ActiveDotsPerLine;
        ReadOnlySpan<ScanlineFlags> flags = signal.LineFlags.Span;
        bool sawGraphics = false;
        for (int line = 0; line < signal.Lines; line++)
        {
            if ((flags[line] & ScanlineFlags.ColorBurst) == 0 || (flags[line] & ScanlineFlags.Text) != 0)
            {
                continue;
            }

            sawGraphics = true;
            int start = line * FrameOutputRepeat * width;
            uint[] rawRow = raw.AsSpan(start, width * FrameOutputRepeat).ToArray();
            uint[] shadedRow = shaded.AsSpan(start, width * FrameOutputRepeat).ToArray();
            Assert.That(shadedRow, Is.Not.EqualTo(rawRow), $"{name} graphics line {line}");
            break;
        }

        Assert.That(sawGraphics, Is.True, name);
    }
}