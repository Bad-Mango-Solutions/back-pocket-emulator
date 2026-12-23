// <copyright file="FrameProviderRulesTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering.Tests;

using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Locks provider identity, exact options, burst handling, RGB pass-through, destination
/// length, padding, and the zero-allocation provide path, including NTSC.
/// </summary>
[TestFixture]
public sealed class FrameProviderRulesTests
{
    private static volatile uint allocationSink;

    /// <summary>
    /// Default options equal the exact records, and the provider ids and phosphor colors are the v1 values.
    /// </summary>
    [Test]
    public void DefaultOptions_EqualTheExactRecords()
    {
        var greyscale = new GreyscaleFrameProvider();
        var greenscale = new GreenscaleFrameProvider();
        var amberscale = new AmberscaleFrameProvider();
        var ntsc = new NtscFrameProvider();
        var rgb = new RgbFrameProvider();
        var explicitMonochrome = new GreyscaleFrameProvider(new MonochromeOptions { ScanlineGaps = false });
        var explicitNtsc = new NtscFrameProvider(new NtscOptions
        {
            Decoder = NtscDecoder.FilteredYiq,
            ColorKillerLagLines = 0,
            ScanlineGaps = false,
            MonochromeTextLines = true,
            CrispLoRes = true,
        });
        var explicitRgb = new RgbFrameProvider(new RgbOptions { Brightness = 1.0f, ScanlineGaps = false });

        Assert.Multiple(() =>
        {
            Assert.That(greyscale.Options, Is.EqualTo(new MonochromeOptions()));
            Assert.That(greenscale.Options, Is.EqualTo(new MonochromeOptions()));
            Assert.That(amberscale.Options, Is.EqualTo(new MonochromeOptions()));
            Assert.That(ntsc.Options, Is.EqualTo(new NtscOptions()));
            Assert.That(rgb.Options, Is.EqualTo(new RgbOptions()));
            Assert.That(explicitMonochrome.Options, Is.EqualTo(new MonochromeOptions()));
            Assert.That(explicitNtsc.Options, Is.EqualTo(new NtscOptions()));
            Assert.That(explicitRgb.Options, Is.EqualTo(new RgbOptions()));
            Assert.That(greyscale.Id, Is.EqualTo("greyscale"));
            Assert.That(greenscale.Id, Is.EqualTo("greenscale"));
            Assert.That(amberscale.Id, Is.EqualTo("amberscale"));
            Assert.That(ntsc.Id, Is.EqualTo("ntsc"));
            Assert.That(rgb.Id, Is.EqualTo("rgb"));
            Assert.That(greyscale.DisplayName, Is.EqualTo("Greyscale"));
            Assert.That(greenscale.DisplayName, Is.EqualTo("Greenscale"));
            Assert.That(amberscale.DisplayName, Is.EqualTo("Amberscale"));
            Assert.That(ntsc.DisplayName, Is.EqualTo("NTSC"));
            Assert.That(rgb.DisplayName, Is.EqualTo("RGB"));
            Assert.That(GreyscaleFrameProvider.Phosphor, Is.EqualTo(DisplayColors.WhitePhosphor));
            Assert.That(GreenscaleFrameProvider.Phosphor, Is.EqualTo(DisplayColors.GreenPhosphor));
            Assert.That(AmberscaleFrameProvider.Phosphor, Is.EqualTo(DisplayColors.AmberPhosphor));
            Assert.That(GreyscaleFrameProvider.Background, Is.EqualTo(DisplayColors.Black));
            Assert.That(GreenscaleFrameProvider.Background, Is.EqualTo(DisplayColors.Black));
            Assert.That(AmberscaleFrameProvider.Background, Is.EqualTo(DisplayColors.Black));
        });
    }

    /// <summary>
    /// Scanline gaps, NTSC lag, an undefined NTSC decoder, and a non-1 RGB brightness are rejected
    /// at construction and by <c>With</c>. <see cref="NtscDecoder.FilteredYiq"/> and crisp text lines
    /// are accepted.
    /// </summary>
    [Test]
    public void NonExactOptions_ThrowNotSupportedException_AndWithReturnsANewInstance()
    {
        var greyscale = new GreyscaleFrameProvider();
        var greenscale = new GreenscaleFrameProvider();
        var amberscale = new AmberscaleFrameProvider();
        var ntsc = new NtscFrameProvider();
        var rgb = new RgbFrameProvider();
        var gaps = new MonochromeOptions { ScanlineGaps = true };
        GreyscaleFrameProvider greyscaleCopy = greyscale.With(new MonochromeOptions());
        GreenscaleFrameProvider greenscaleCopy = greenscale.With(new MonochromeOptions());
        AmberscaleFrameProvider amberscaleCopy = amberscale.With(new MonochromeOptions());
        NtscFrameProvider ntscCopy = ntsc.With(new NtscOptions());
        RgbFrameProvider rgbCopy = rgb.With(new RgbOptions());

        Assert.Multiple(() =>
        {
            Assert.That(greyscaleCopy, Is.Not.SameAs(greyscale));
            Assert.That(greenscaleCopy, Is.Not.SameAs(greenscale));
            Assert.That(amberscaleCopy, Is.Not.SameAs(amberscale));
            Assert.That(ntscCopy, Is.Not.SameAs(ntsc));
            Assert.That(rgbCopy, Is.Not.SameAs(rgb));
            Assert.That(greyscaleCopy.Options, Is.EqualTo(greyscale.Options));
            Assert.That(ntscCopy.Options, Is.EqualTo(ntsc.Options));
            Assert.That(rgbCopy.Options, Is.EqualTo(rgb.Options));
            Assert.Throws<NotSupportedException>(() => new GreyscaleFrameProvider(gaps));
            Assert.Throws<NotSupportedException>(() => new GreenscaleFrameProvider(gaps));
            Assert.Throws<NotSupportedException>(() => new AmberscaleFrameProvider(gaps));
            Assert.Throws<NotSupportedException>(() => greyscale.With(gaps));
            Assert.Throws<NotSupportedException>(() => greenscale.With(gaps));
            Assert.Throws<NotSupportedException>(() => amberscale.With(gaps));
            Assert.Throws<NotSupportedException>(() => new GreyscaleFrameProvider(new MonochromeOptions { Mode = (MonochromeMode)255 }));
            Assert.DoesNotThrow(() => new GreyscaleFrameProvider(new MonochromeOptions { Mode = MonochromeMode.Shaded }));
            Assert.DoesNotThrow(() => new GreenscaleFrameProvider(new MonochromeOptions
            {
                Mode = MonochromeMode.Shaded,
                MonochromeTextLines = false,
            }));
            Assert.DoesNotThrow(() => new AmberscaleFrameProvider(new MonochromeOptions { Mode = MonochromeMode.Shaded }));
            Assert.Throws<NotSupportedException>(() => new NtscFrameProvider(new NtscOptions { ScanlineGaps = true }));
            Assert.Throws<NotSupportedException>(() => new NtscFrameProvider(new NtscOptions { ColorKillerLagLines = 3 }));
            Assert.Throws<NotSupportedException>(() => new NtscFrameProvider(new NtscOptions { ColorKillerLagLines = -1 }));
            Assert.Throws<NotSupportedException>(() => new NtscFrameProvider(new NtscOptions { Decoder = (NtscDecoder)255 }));
            Assert.Throws<NotSupportedException>(() => ntsc.With(new NtscOptions { Decoder = (NtscDecoder)255 }));
            Assert.Throws<NotSupportedException>(() => new NtscFrameProvider(new NtscOptions
            {
                Decoder = NtscDecoder.FilteredYiq,
                ScanlineGaps = true,
            }));
            var yiq = new NtscFrameProvider(new NtscOptions { Decoder = NtscDecoder.FilteredYiq });
            NtscFrameProvider yiqFromWith = ntsc.With(new NtscOptions { Decoder = NtscDecoder.FilteredYiq });
            Assert.That(yiq, Is.Not.SameAs(ntsc));
            Assert.That(yiqFromWith, Is.Not.SameAs(ntsc));
            Assert.That(yiqFromWith, Is.Not.SameAs(yiq));
            Assert.That(yiq.Options, Is.EqualTo(new NtscOptions { Decoder = NtscDecoder.FilteredYiq }));
            Assert.That(yiqFromWith.Options, Is.EqualTo(yiq.Options));
            Assert.That(((NtscOptions)yiq.Options).Decoder, Is.EqualTo(NtscDecoder.FilteredYiq));
            var monoText = new NtscFrameProvider(new NtscOptions { MonochromeTextLines = true });
            var yiqMonoText = new NtscFrameProvider(new NtscOptions
            {
                Decoder = NtscDecoder.FilteredYiq,
                MonochromeTextLines = true,
            });
            NtscFrameProvider monoFromWith = ntsc.With(new NtscOptions { MonochromeTextLines = true });
            NtscFrameProvider yiqMonoFromWith = yiq.With(new NtscOptions
            {
                Decoder = NtscDecoder.FilteredYiq,
                MonochromeTextLines = true,
            });
            Assert.That(monoText, Is.Not.SameAs(ntsc));
            Assert.That(monoFromWith, Is.Not.SameAs(ntsc));
            Assert.That(monoFromWith, Is.Not.SameAs(monoText));
            Assert.That(yiqMonoText, Is.Not.SameAs(yiq));
            Assert.That(yiqMonoFromWith, Is.Not.SameAs(yiq));
            Assert.That(yiqMonoFromWith, Is.Not.SameAs(yiqMonoText));
            Assert.That(monoText.Options, Is.EqualTo(new NtscOptions { MonochromeTextLines = true }));
            Assert.That(monoFromWith.Options, Is.EqualTo(monoText.Options));
            Assert.That(yiqMonoText.Options, Is.EqualTo(yiqMonoFromWith.Options));
            Assert.That(((NtscOptions)ntsc.Options).MonochromeTextLines, Is.True);
            Assert.That(((NtscOptions)yiq.Options).MonochromeTextLines, Is.True);
            Assert.That(((NtscOptions)ntsc.Options).CrispLoRes, Is.True);
            Assert.That(((NtscOptions)yiq.Options).Decoder, Is.EqualTo(NtscDecoder.FilteredYiq));
            Assert.Throws<NotSupportedException>(() => ntsc.With(new NtscOptions { ColorKillerLagLines = 3, ScanlineGaps = true }));
            Assert.Throws<ArgumentNullException>(() => new NtscFrameProvider(null!));
            Assert.Throws<ArgumentNullException>(() => ntsc.With(null!));
            Assert.Throws<NotSupportedException>(() => new RgbFrameProvider(new RgbOptions { ScanlineGaps = true }));
            Assert.Throws<NotSupportedException>(() => new RgbFrameProvider(new RgbOptions { Brightness = 0.5f }));
            Assert.DoesNotThrow(() => new RgbFrameProvider(new RgbOptions { HiResDecode = Video7HiResDecode.PairFill }));
            Assert.DoesNotThrow(() => new RgbFrameProvider(new RgbOptions { HiResDecode = Video7HiResDecode.IsolatedBit }));
            Assert.Throws<NotSupportedException>(() => new RgbFrameProvider(new RgbOptions { Brightness = 1.5f, ScanlineGaps = true }));
            Assert.Throws<NotSupportedException>(() => rgb.With(new RgbOptions { Brightness = 0.25f }));
            Assert.That(greyscale.Options, Is.EqualTo(new MonochromeOptions()));
            Assert.That(ntsc.Options, Is.EqualTo(new NtscOptions()));
            Assert.That(rgb.Options, Is.EqualTo(new RgbOptions()));
        });
    }

    /// <summary>
    /// A composite signal is 560 dots wide and twice as tall, with stride equal to the width.
    /// An RGB signal keeps its width and stride, and its height is doubled.
    /// </summary>
    [Test]
    public void OutputGeometry_DoublesCompositeAndRgbScanlines()
    {
        GoldenCompositeSignal composite = GoldenCompositeSignal.ExerciseFrame();
        var greyscale = new GreyscaleFrameProvider();
        VideoFrameGeometry geometry = greyscale.GetOutputGeometry(composite);
        HandBuiltRgbSignal padded = HandBuiltRgbSignal.Padded();
        VideoFrameGeometry rgbGeometry = new RgbFrameProvider().GetOutputGeometry(padded);
        HandBuiltRgbSignal pocket = PocketRgb();
        VideoFrameGeometry pocketGeometry = new RgbFrameProvider().GetOutputGeometry(pocket);
        HandBuiltRgbSignal superHiRes = SuperHiResRgb();
        VideoFrameGeometry superGeometry = new RgbFrameProvider().GetOutputGeometry(superHiRes);

        Assert.Multiple(() =>
        {
            Assert.That(geometry.Width, Is.EqualTo(Composite560Signal.ActiveDotsPerLine));
            Assert.That(geometry.Height, Is.EqualTo(ScannerAddress.DisplayLines * FrameOutput.CompositeScanlineRepeat));
            Assert.That(geometry.Stride, Is.EqualTo(geometry.Width));
            Assert.That(rgbGeometry.Width, Is.EqualTo(padded.Width));
            Assert.That(rgbGeometry.Height, Is.EqualTo(padded.Height * RgbFrameProvider.ScanlineRepeat));
            Assert.That(rgbGeometry.Stride, Is.EqualTo(padded.Stride));
            Assert.That(rgbGeometry.Stride, Is.GreaterThan(rgbGeometry.Width));
            Assert.That(pocketGeometry.Width, Is.EqualTo(560));
            Assert.That(pocketGeometry.Height, Is.EqualTo(384));
            Assert.That(pocketGeometry.Stride, Is.EqualTo(560));
            Assert.That(superGeometry.Width, Is.EqualTo(560));
            Assert.That(superGeometry.Height, Is.EqualTo(400));
            Assert.That(superGeometry.Stride, Is.EqualTo(560));
        });
    }

    /// <summary>
    /// One on dot becomes the phosphor on both doubled rows, and every other pixel is background.
    /// </summary>
    /// <param name="dot">The dot index that is on.</param>
    [TestCase(0)]
    [TestCase(1)]
    [TestCase(7)]
    [TestCase(8)]
    [TestCase(63)]
    [TestCase(64)]
    [TestCase(65)]
    [TestCase(511)]
    [TestCase(512)]
    [TestCase(559)]
    public void OnDot_IsPhosphorOnBothRows(int dot)
    {
        (IFrameProvider<ICompositeSignal> Provider, uint Phosphor, uint Background)[] monitors =
        [
            (new GreyscaleFrameProvider(), GreyscaleFrameProvider.Phosphor, GreyscaleFrameProvider.Background),
            (new GreenscaleFrameProvider(), GreenscaleFrameProvider.Phosphor, GreenscaleFrameProvider.Background),
            (new AmberscaleFrameProvider(), AmberscaleFrameProvider.Phosphor, AmberscaleFrameProvider.Background),
        ];

        Assert.Multiple(() =>
        {
            foreach ((IFrameProvider<ICompositeSignal> provider, uint phosphor, uint background) in monitors)
            {
                GoldenCompositeSignal signal = SingleDot(dot, ScanlineFlags.ColorBurst);
                VideoFrameGeometry geometry = provider.GetOutputGeometry(signal);
                var pixels = new uint[geometry.Stride * geometry.Height];
                provider.Provide(signal, pixels);
                int phosphorCount = 0;
                for (int i = 0; i < pixels.Length; i++)
                {
                    if (pixels[i] == phosphor)
                    {
                        phosphorCount++;
                    }
                    else
                    {
                        Assert.That(pixels[i], Is.EqualTo(background), $"{provider.Id} pixel {i}");
                    }
                }

                Assert.That(phosphorCount, Is.EqualTo(FrameOutput.CompositeScanlineRepeat), provider.Id);
                Assert.That(pixels[dot], Is.EqualTo(phosphor), provider.Id);
                Assert.That(pixels[dot + geometry.Stride], Is.EqualTo(phosphor), provider.Id);
            }
        });
    }

    /// <summary>
    /// The same dots with burst set and burst clear produce the same pixels.
    /// </summary>
    [Test]
    public void BurstFlag_DoesNotChangePixels()
    {
        GoldenCompositeSignal source = GoldenCompositeSignal.ExerciseFrame();
        ulong[] dots = source.Dots.ToArray();
        var burst = new ScanlineFlags[source.Lines];
        Array.Fill(burst, ScanlineFlags.ColorBurst);
        var quiet = new ScanlineFlags[source.Lines];
        var withBurst = new GoldenCompositeSignal(source.DotsPerLine, source.Lines, source.StrideWords, dots, burst);
        var withoutBurst = new GoldenCompositeSignal(source.DotsPerLine, source.Lines, source.StrideWords, dots, quiet);

        Assert.Multiple(() =>
        {
            foreach ((string _, IFrameProvider<ICompositeSignal> provider) in FrameGoldenHelper.Phosphors)
            {
                uint[] burstPixels = Provide(provider, withBurst);
                uint[] quietPixels = Provide(provider, withoutBurst);
                Assert.That(burstPixels, Is.EqualTo(quietPixels), provider.Id);
            }
        });
    }

    /// <summary>
    /// RGB copies finished pixels onto both doubled rows and does not replace padding in the destination.
    /// </summary>
    [Test]
    public void RgbProvider_CopiesActivePixels_AndLeavesPaddingUntouched()
    {
        HandBuiltRgbSignal signal = HandBuiltRgbSignal.Padded();
        var provider = new RgbFrameProvider();
        VideoFrameGeometry geometry = provider.GetOutputGeometry(signal);
        var destination = new uint[geometry.Stride * geometry.Height];
        Array.Fill(destination, 0xAAAAAAAAu);
        provider.Provide(signal, destination);
        uint[] source = signal.Pixels.ToArray();

        Assert.Multiple(() =>
        {
            for (int y = 0; y < geometry.Height; y++)
            {
                int sourceY = y / RgbFrameProvider.ScanlineRepeat;
                for (int x = 0; x < geometry.Stride; x++)
                {
                    int index = (y * geometry.Stride) + x;
                    uint expected = x < geometry.Width
                        ? source[(sourceY * signal.Stride) + x]
                        : 0xAAAAAAAAu;
                    Assert.That(destination[index], Is.EqualTo(expected), $"{x},{y}");
                }
            }
        });
    }

    /// <summary>
    /// A patterned RGB frame is returned unchanged on both copies of each scanline,
    /// including alpha and colors outside the Apple II palette.
    /// </summary>
    [Test]
    public void RgbProvider_PassesPixelsThroughUnchanged()
    {
        foreach (HandBuiltRgbSignal signal in new[] { HandBuiltRgbSignal.Solid(), HandBuiltRgbSignal.Pattern(), SuperHiResRgb() })
        {
            var provider = new RgbFrameProvider();
            VideoFrameGeometry geometry = provider.GetOutputGeometry(signal);
            var destination = new uint[geometry.Stride * geometry.Height];
            provider.Provide(signal, destination);
            Assert.That(destination, Is.EqualTo(DoubleScanlines(signal)), $"{geometry.Width}x{geometry.Height}");
        }
    }

    /// <summary>
    /// Each source scanline is written to two consecutive output rows, including a 200-line source.
    /// </summary>
    [Test]
    public void RgbProvider_WritesEachSourceScanlineTwice()
    {
        foreach (HandBuiltRgbSignal signal in new[] { HandBuiltRgbSignal.Pattern(), PocketRgb(), SuperHiResRgb() })
        {
            var provider = new RgbFrameProvider();
            VideoFrameGeometry geometry = provider.GetOutputGeometry(signal);
            var destination = new uint[geometry.Stride * geometry.Height];
            provider.Provide(signal, destination);
            Assert.That(geometry.Height, Is.EqualTo(signal.Height * 2), $"{signal.Width}x{signal.Height}");
            for (int y = 0; y < signal.Height; y++)
            {
                uint[] source = signal.Pixels.Span.Slice(y * signal.Stride, signal.Width).ToArray();
                uint[] first = destination.AsSpan(y * 2 * geometry.Stride, geometry.Width).ToArray();
                uint[] second = destination.AsSpan(((y * 2) + 1) * geometry.Stride, geometry.Width).ToArray();
                Assert.That(first, Is.EqualTo(source), $"first copy of line {y}");
                Assert.That(second, Is.EqualTo(source), $"second copy of line {y}");
            }
        }
    }

    /// <summary>
    /// A destination shorter than stride times height throws <see cref="ArgumentException"/>.
    /// An exact or longer buffer is accepted, and bytes past the frame stay put.
    /// </summary>
    [Test]
    public void Provide_ShortDestination_ThrowsArgumentException()
    {
        GoldenCompositeSignal composite = GoldenCompositeSignal.ExerciseFrame();
        Assert.Multiple(() =>
        {
            foreach ((string _, IFrameProvider<ICompositeSignal> provider) in FrameGoldenHelper.Phosphors)
            {
                VideoFrameGeometry geometry = provider.GetOutputGeometry(composite);
                int required = geometry.Stride * geometry.Height;
                var shortDestination = new uint[required - 1];
                ArgumentException missing = Assert.Throws<ArgumentException>(() => provider.Provide(composite, shortDestination))!;
                Assert.That(missing.ParamName, Is.EqualTo("bgraOutput"), provider.Id);
                ArgumentException empty = Assert.Throws<ArgumentException>(() => provider.Provide(composite, Span<uint>.Empty))!;
                Assert.That(empty.ParamName, Is.EqualTo("bgraOutput"), provider.Id);

                var exact = new uint[required];
                provider.Provide(composite, exact);
                var longer = new uint[required + 4];
                Array.Fill(longer, 0x11111111u);
                provider.Provide(composite, longer);
                Assert.That(longer[required], Is.EqualTo(0x11111111u), provider.Id);
                Assert.That(longer[^1], Is.EqualTo(0x11111111u), provider.Id);
            }

            HandBuiltRgbSignal rgbSignal = HandBuiltRgbSignal.Solid();
            var rgb = new RgbFrameProvider();
            VideoFrameGeometry rgbGeometry = rgb.GetOutputGeometry(rgbSignal);
            int rgbRequired = rgbGeometry.Stride * rgbGeometry.Height;
            ArgumentException rgbMissing = Assert.Throws<ArgumentException>(() => rgb.Provide(rgbSignal, new uint[rgbRequired - 1]))!;
            Assert.That(rgbMissing.ParamName, Is.EqualTo("bgraOutput"));

            var ntsc = new NtscFrameProvider();
            VideoFrameGeometry ntscGeometry = ntsc.GetOutputGeometry(composite);
            int ntscRequired = ntscGeometry.Stride * ntscGeometry.Height;
            ArgumentException ntscMissing = Assert.Throws<ArgumentException>(() => ntsc.Provide(composite, new uint[ntscRequired - 1]))!;
            Assert.That(ntscMissing.ParamName, Is.EqualTo("bgraOutput"));
            ArgumentException ntscEmpty = Assert.Throws<ArgumentException>(() => ntsc.Provide(composite, Span<uint>.Empty))!;
            Assert.That(ntscEmpty.ParamName, Is.EqualTo("bgraOutput"));
            var ntscLonger = new uint[ntscRequired + 4];
            Array.Fill(ntscLonger, 0x22222222u);
            ntsc.Provide(composite, ntscLonger);
            Assert.That(ntscLonger[ntscRequired], Is.EqualTo(0x22222222u));
            Assert.That(ntscLonger[^1], Is.EqualTo(0x22222222u));

            var yiq = new NtscFrameProvider(new NtscOptions { Decoder = NtscDecoder.FilteredYiq });
            VideoFrameGeometry yiqGeometry = yiq.GetOutputGeometry(composite);
            int yiqRequired = yiqGeometry.Stride * yiqGeometry.Height;
            ArgumentException yiqMissing = Assert.Throws<ArgumentException>(() => yiq.Provide(composite, new uint[yiqRequired - 1]))!;
            Assert.That(yiqMissing.ParamName, Is.EqualTo("bgraOutput"));
            ArgumentException yiqEmpty = Assert.Throws<ArgumentException>(() => yiq.Provide(composite, Span<uint>.Empty))!;
            Assert.That(yiqEmpty.ParamName, Is.EqualTo("bgraOutput"));
            var yiqLonger = new uint[yiqRequired + 4];
            Array.Fill(yiqLonger, 0x33333333u);
            yiq.Provide(composite, yiqLonger);
            Assert.That(yiqLonger[yiqRequired], Is.EqualTo(0x33333333u));
            Assert.That(yiqLonger[^1], Is.EqualTo(0x33333333u));

            var monoText = new NtscFrameProvider(new NtscOptions { MonochromeTextLines = true });
            var yiqMonoText = new NtscFrameProvider(new NtscOptions
            {
                Decoder = NtscDecoder.FilteredYiq,
                MonochromeTextLines = true,
            });
            foreach (NtscFrameProvider provider in new[] { monoText, yiqMonoText })
            {
                ArgumentException missing = Assert.Throws<ArgumentException>(() => provider.Provide(composite, new uint[ntscRequired - 1]))!;
                Assert.That(missing.ParamName, Is.EqualTo("bgraOutput"), provider.Options.ToString());
                ArgumentException empty = Assert.Throws<ArgumentException>(() => provider.Provide(composite, Span<uint>.Empty))!;
                Assert.That(empty.ParamName, Is.EqualTo("bgraOutput"), provider.Options.ToString());
                var longer = new uint[ntscRequired + 4];
                Array.Fill(longer, 0x44444444u);
                provider.Provide(composite, longer);
                Assert.That(longer[ntscRequired], Is.EqualTo(0x44444444u));
                Assert.That(longer[^1], Is.EqualTo(0x44444444u));
            }
        });
    }

    /// <summary>
    /// The shared row writer stores only the active width, which is the rule the NTSC provider reuses.
    /// </summary>
    [Test]
    public void FrameOutput_RowLeavesPaddingUntouched()
    {
        var geometry = new VideoFrameGeometry(2, 2, 5);
        var buffer = new uint[geometry.Stride * geometry.Height];
        Array.Fill(buffer, 0xA5A5A5A5u);
        FrameOutput.RequireDestination(buffer, geometry);
        FrameOutput.Row(buffer, geometry, 0)[0] = 1;
        FrameOutput.Row(buffer, geometry, 0)[1] = 2;
        FrameOutput.Row(buffer, geometry, 1)[0] = 3;
        FrameOutput.Row(buffer, geometry, 1)[1] = 4;
        uint[] expected =
        [
            1, 2, 0xA5A5A5A5, 0xA5A5A5A5, 0xA5A5A5A5,
            3, 4, 0xA5A5A5A5, 0xA5A5A5A5, 0xA5A5A5A5,
        ];

        Assert.Multiple(() =>
        {
            Assert.That(buffer, Is.EqualTo(expected));
            Assert.Throws<ArgumentException>(() => FrameOutput.RequireDestination(new uint[expected.Length - 1], geometry));
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                FrameOutput.RequireDestination(new uint[8], new VideoFrameGeometry(4, 1, 2)));
        });
    }

    /// <summary>
    /// Provide allocates nothing over 1,000 iterations after warm-up, for every v1 provider,
    /// for <see cref="NtscDecoder.FilteredYiq"/>, and for crisp text lines on either decoder.
    /// </summary>
    [Test]
    public void Provide_AllocatesZeroBytes_For1000IterationsAfterWarmup()
    {
        GoldenCompositeSignal composite = GoldenCompositeSignal.ExerciseFrame();
        VideoFrameGeometry geometry = new GreyscaleFrameProvider().GetOutputGeometry(composite);
        var compositePixels = new uint[geometry.Stride * geometry.Height];
        HandBuiltRgbSignal rgbSignal = HandBuiltRgbSignal.Pattern();
        VideoFrameGeometry rgbGeometry = new RgbFrameProvider().GetOutputGeometry(rgbSignal);
        var rgbPixels = new uint[rgbGeometry.Stride * rgbGeometry.Height];
        IFrameProvider<ICompositeSignal>[] phosphors =
        [
            new GreyscaleFrameProvider(),
            new GreenscaleFrameProvider(),
            new AmberscaleFrameProvider(),
            new GreyscaleFrameProvider(new MonochromeOptions { Mode = MonochromeMode.Shaded }),
            new GreenscaleFrameProvider(new MonochromeOptions { Mode = MonochromeMode.Shaded }),
            new AmberscaleFrameProvider(new MonochromeOptions
            {
                Mode = MonochromeMode.Shaded,
                MonochromeTextLines = false,
            }),
        ];
        var ntsc = new NtscFrameProvider();
        var yiq = new NtscFrameProvider(new NtscOptions { Decoder = NtscDecoder.FilteredYiq });
        var monoText = new NtscFrameProvider(new NtscOptions { MonochromeTextLines = true });
        var yiqMonoText = new NtscFrameProvider(new NtscOptions
        {
            Decoder = NtscDecoder.FilteredYiq,
            MonochromeTextLines = true,
        });
        ScanlineFlags[] textFlags = composite.LineFlags.ToArray();
        for (int line = 0; line < textFlags.Length; line++)
        {
            textFlags[line] |= ScanlineFlags.Text;
        }

        var textSignal = new GoldenCompositeSignal(
            composite.DotsPerLine,
            composite.Lines,
            composite.StrideWords,
            composite.Dots.ToArray(),
            textFlags);
        var rgb = new RgbFrameProvider();
        for (int i = 0; i < 32; i++)
        {
            foreach (IFrameProvider<ICompositeSignal> provider in phosphors)
            {
                provider.Provide(composite, compositePixels);
            }

            ntsc.Provide(composite, compositePixels);
            yiq.Provide(composite, compositePixels);
            monoText.Provide(textSignal, compositePixels);
            yiqMonoText.Provide(textSignal, compositePixels);
            rgb.Provide(rgbSignal, rgbPixels);
        }

        Assert.Multiple(() =>
        {
            foreach (IFrameProvider<ICompositeSignal> provider in phosphors)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                uint sink = 0;
                for (int i = 0; i < 1000; i++)
                {
                    provider.Provide(composite, compositePixels);
                    sink ^= compositePixels[0];
                }

                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                allocationSink = sink;
                Assert.That(allocated, Is.Zero, $"{provider.Id} sink 0x{allocationSink:X8}");
            }

            long ntscBefore = GC.GetAllocatedBytesForCurrentThread();
            uint ntscSink = 0;
            for (int i = 0; i < 1000; i++)
            {
                ntsc.Provide(composite, compositePixels);
                ntscSink ^= compositePixels[0];
            }

            long ntscAllocated = GC.GetAllocatedBytesForCurrentThread() - ntscBefore;
            allocationSink = ntscSink;
            Assert.That(ntscAllocated, Is.Zero, $"{ntsc.Id} sink 0x{allocationSink:X8}");

            long yiqBefore = GC.GetAllocatedBytesForCurrentThread();
            uint yiqSink = 0;
            for (int i = 0; i < 1000; i++)
            {
                yiq.Provide(composite, compositePixels);
                yiqSink ^= compositePixels[0];
            }

            long yiqAllocated = GC.GetAllocatedBytesForCurrentThread() - yiqBefore;
            allocationSink = yiqSink;
            Assert.That(yiqAllocated, Is.Zero, $"filtered-yiq sink 0x{allocationSink:X8}");

            long monoBefore = GC.GetAllocatedBytesForCurrentThread();
            uint monoSink = 0;
            for (int i = 0; i < 1000; i++)
            {
                monoText.Provide(textSignal, compositePixels);
                monoSink ^= compositePixels[0];
            }

            long monoAllocated = GC.GetAllocatedBytesForCurrentThread() - monoBefore;
            allocationSink = monoSink;
            Assert.That(monoAllocated, Is.Zero, $"monochrome-text sink 0x{allocationSink:X8}");

            long yiqMonoBefore = GC.GetAllocatedBytesForCurrentThread();
            uint yiqMonoSink = 0;
            for (int i = 0; i < 1000; i++)
            {
                yiqMonoText.Provide(textSignal, compositePixels);
                yiqMonoSink ^= compositePixels[0];
            }

            long yiqMonoAllocated = GC.GetAllocatedBytesForCurrentThread() - yiqMonoBefore;
            allocationSink = yiqMonoSink;
            Assert.That(yiqMonoAllocated, Is.Zero, $"filtered-yiq monochrome-text sink 0x{allocationSink:X8}");

            long rgbBefore = GC.GetAllocatedBytesForCurrentThread();
            uint rgbSink = 0;
            for (int i = 0; i < 1000; i++)
            {
                rgb.Provide(rgbSignal, rgbPixels);
                rgbSink ^= rgbPixels[0];
            }

            long rgbAllocated = GC.GetAllocatedBytesForCurrentThread() - rgbBefore;
            allocationSink = rgbSink;
            Assert.That(rgbAllocated, Is.Zero, $"{rgb.Id} sink 0x{allocationSink:X8}");
        });
    }

    private static HandBuiltRgbSignal PocketRgb()
    {
        const int width = 560;
        const int height = 192;
        var pixels = new uint[width * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                pixels[(y * width) + x] = 0xFF000000u | (uint)(y << 8) | (uint)(x & 0xFF);
            }
        }

        return new HandBuiltRgbSignal(width, height, width, pixels);
    }

    private static HandBuiltRgbSignal SuperHiResRgb()
    {
        const int width = 560;
        const int height = 200;
        var pixels = new uint[width * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                pixels[(y * width) + x] = 0xFF000000u | (uint)((y + 1) << 16) | (uint)x;
            }
        }

        return new HandBuiltRgbSignal(width, height, width, pixels);
    }

    private static uint[] DoubleScanlines(HandBuiltRgbSignal signal)
    {
        var doubled = new uint[signal.Stride * signal.Height * RgbFrameProvider.ScanlineRepeat];
        uint[] source = signal.Pixels.ToArray();
        for (int y = 0; y < signal.Height; y++)
        {
            Array.Copy(source, y * signal.Stride, doubled, y * 2 * signal.Stride, signal.Stride);
            Array.Copy(source, y * signal.Stride, doubled, ((y * 2) + 1) * signal.Stride, signal.Stride);
        }

        return doubled;
    }

    private static GoldenCompositeSignal SingleDot(int dot, ScanlineFlags flags)
    {
        var dots = new ulong[Composite560Signal.WordsPerLine];
        int wordIndex = dot >> Composite560Signal.WordShift;
        int bit = dot & Composite560Signal.WordMask;
        dots[wordIndex] = 1UL << bit;
        return new GoldenCompositeSignal(
            Composite560Signal.ActiveDotsPerLine,
            1,
            Composite560Signal.WordsPerLine,
            dots,
            [flags]);
    }

    private static uint[] Provide(IFrameProvider<ICompositeSignal> provider, GoldenCompositeSignal signal)
    {
        VideoFrameGeometry geometry = provider.GetOutputGeometry(signal);
        var pixels = new uint[geometry.Stride * geometry.Height];
        provider.Provide(signal, pixels);
        return pixels;
    }
}