// <copyright file="DisplaySurfaceTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering.Tests;

using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// CRT, LCD/LED, and direct Display Surface presentation of true-resolution frames.
/// </summary>
[TestFixture]
public sealed class DisplaySurfaceTests
{
    /// <summary>
    /// Default CRT doubles each scanline and keeps source pixels on both copies.
    /// </summary>
    [Test]
    public void Crt_Default_DoublesScanlinesWithoutGaps()
    {
        uint[] source = [0xFF112233, 0xFF445566, 0xFF778899, 0xFFAABBCC];
        var geometry = new VideoFrameGeometry(2, 2, 2);
        uint[] presented = DisplaySurfaces.Apply(
            new CrtDisplaySurface(),
            source,
            geometry,
            DisplayFrameHints.None,
            out VideoFrameGeometry output);

        Assert.Multiple(() =>
        {
            Assert.That(output.Width, Is.EqualTo(2));
            Assert.That(output.Height, Is.EqualTo(4));
            Assert.That(presented[0], Is.EqualTo(source[0]));
            Assert.That(presented[2], Is.EqualTo(source[0]));
            Assert.That(presented[4], Is.EqualTo(source[2]));
            Assert.That(presented[6], Is.EqualTo(source[2]));
        });
    }

    /// <summary>
    /// CRT scanline gaps darken the second copy of each line.
    /// </summary>
    [Test]
    public void Crt_ScanlineGaps_DarkenTheSecondCopy()
    {
        uint[] source = [0xFF336699];
        var geometry = new VideoFrameGeometry(1, 1, 1);
        var surface = new CrtDisplaySurface(DisplaySurfaceOptions.DefaultCrt with { ScanlineGaps = true });
        uint[] presented = DisplaySurfaces.Apply(surface, source, geometry, DisplayFrameHints.None, out _);

        Assert.Multiple(() =>
        {
            Assert.That(presented[0], Is.EqualTo(0xFF336699u));
            Assert.That(presented[1], Is.Not.EqualTo(presented[0]));
            Assert.That(presented[1] & 0x00FFFFFFu, Is.LessThan(presented[0] & 0x00FFFFFFu));
        });
    }

    /// <summary>
    /// CRT phosphor softening remaps RGB text black and white and leaves graphics crisp.
    /// </summary>
    [Test]
    public void Crt_PhosphorSoftening_SoftensTextFetchesOnly()
    {
        uint[] source = [0xFF000000, 0xFFFFFFFF, 0xFF000000, 0xFFFFFFFF];
        var geometry = new VideoFrameGeometry(4, 1, 4);
        var hints = new DisplayFrameHints(2, 1, new[] { true, false });
        uint[] presented = DisplaySurfaces.Apply(
            new CrtDisplaySurface(),
            source,
            geometry,
            hints,
            out _);

        Assert.Multiple(() =>
        {
            Assert.That(presented[0], Is.EqualTo(DisplayColors.Black));
            Assert.That(presented[1], Is.EqualTo(DisplayColors.WhitePhosphor));
            Assert.That(presented[2], Is.EqualTo(0xFF000000u));
            Assert.That(presented[3], Is.EqualTo(0xFFFFFFFFu));
        });
    }

    /// <summary>
    /// LCD/LED keeps true-resolution pixels and ignores CRT cosmetics.
    /// </summary>
    [Test]
    public void LcdLed_KeepsTrueResolutionAndSkipsCrtCosmetics()
    {
        uint[] source = [0xFF000000, 0xFFFFFFFF];
        var geometry = new VideoFrameGeometry(2, 1, 2);
        var hints = new DisplayFrameHints(2, 1, new[] { true, true });
        var surface = new LcdLedDisplaySurface();
        uint[] presented = DisplaySurfaces.Apply(surface, source, geometry, hints, out VideoFrameGeometry output);

        Assert.Multiple(() =>
        {
            Assert.That(surface.GetPresentedPixelAspect(1, 2), Is.EqualTo((1, 2)));
            Assert.That(output, Is.EqualTo(geometry));
            Assert.That(presented, Is.EqualTo(source));
        });
    }

    /// <summary>
    /// Direct presentation copies the true-resolution frame unchanged.
    /// </summary>
    [Test]
    public void Direct_CopiesTrueResolutionFrame()
    {
        uint[] source = [0xFF010203, 0xFF040506];
        var geometry = new VideoFrameGeometry(2, 1, 2);
        uint[] presented = DisplaySurfaces.Apply(
            new DirectDisplaySurface(),
            source,
            geometry,
            DisplayFrameHints.None,
            out VideoFrameGeometry output);

        Assert.That(output, Is.EqualTo(geometry));
        Assert.That(presented, Is.EqualTo(source));
    }

    /// <summary>
    /// Brightness scales presented channels on both CRT and LCD surfaces.
    /// </summary>
    [Test]
    public void Brightness_ScalesPresentedPixels()
    {
        uint[] source = [0xFF808080];
        var geometry = new VideoFrameGeometry(1, 1, 1);
        uint[] crt = DisplaySurfaces.Apply(
            new CrtDisplaySurface(DisplaySurfaceOptions.DefaultCrt with { Brightness = 0.5f }),
            source,
            geometry,
            DisplayFrameHints.None,
            out _);
        uint[] lcd = DisplaySurfaces.Apply(
            new LcdLedDisplaySurface(DisplaySurfaceOptions.DefaultLcdLed with { Brightness = 0.5f }),
            source,
            geometry,
            DisplayFrameHints.None,
            out _);

        Assert.Multiple(() =>
        {
            Assert.That(crt[0], Is.Not.EqualTo(source[0]));
            Assert.That(lcd[0], Is.EqualTo(crt[0]));
            Assert.That(lcd[0] & 0xFFu, Is.LessThan(0x80u));
        });
    }

    /// <summary>
    /// Zero contrast stays mid-gray even when brightness overflows the channel multiply.
    /// </summary>
    [Test]
    public void BrightnessOverflow_WithZeroContrast_StaysMidGray()
    {
        uint[] source = [0xFF336699];
        var geometry = new VideoFrameGeometry(1, 1, 1);
        var surface = new LcdLedDisplaySurface(DisplaySurfaceOptions.DefaultLcdLed with
        {
            Brightness = float.MaxValue,
            Contrast = 0.0f,
        });
        uint[] presented = DisplaySurfaces.Apply(surface, source, geometry, DisplayFrameHints.None, out _);

        Assert.That(presented[0], Is.EqualTo(0xFF808080u));
    }

    /// <summary>
    /// A tiny contrast still saturates a white channel when brightness is at the float limit.
    /// </summary>
    [Test]
    public void BrightnessOverflow_WithTinyContrast_SaturatesWhite()
    {
        uint[] source = [0xFFFFFFFFu];
        var geometry = new VideoFrameGeometry(1, 1, 1);
        var surface = new LcdLedDisplaySurface(DisplaySurfaceOptions.DefaultLcdLed with
        {
            Brightness = float.MaxValue,
            Contrast = 1e-37f,
        });
        uint[] presented = DisplaySurfaces.Apply(surface, source, geometry, DisplayFrameHints.None, out _);

        Assert.That(presented[0], Is.EqualTo(0xFFFFFFFFu));
    }

    /// <summary>
    /// Surfaces accept arbitrary native dimensions, including a 200-line RGB frame.
    /// </summary>
    [Test]
    public void Surfaces_AcceptArbitraryNativeDimensions()
    {
        var sourceGeometry = new VideoFrameGeometry(640, 200, 640);
        var pixels = new uint[640 * 200];
        Array.Fill(pixels, 0xFF224466u);
        VideoFrameGeometry crt = new CrtDisplaySurface().GetOutputGeometry(sourceGeometry);
        VideoFrameGeometry lcd = new LcdLedDisplaySurface().GetOutputGeometry(sourceGeometry);

        Assert.Multiple(() =>
        {
            Assert.That(crt.Width, Is.EqualTo(640));
            Assert.That(crt.Height, Is.EqualTo(400));
            Assert.That(lcd, Is.EqualTo(sourceGeometry));
        });
    }

    /// <summary>
    /// Source pixel aspect ratio 2 keeps today's CRT, LCD/LED, and Direct geometry and presented aspect.
    /// </summary>
    [Test]
    public void SourcePixelAspectY2_MatchesTodaysPresentedGeometryAndAspect()
    {
        var sourceGeometry = new VideoFrameGeometry(4, 2, 4);
        uint[] source = [1, 2, 3, 4, 5, 6, 7, 8];
        var crt = new CrtDisplaySurface();
        var lcd = new LcdLedDisplaySurface();
        var direct = new DirectDisplaySurface();
        uint[] crtPresented = DisplaySurfaces.Apply(crt, source, sourceGeometry, DisplayFrameHints.None, out VideoFrameGeometry crtGeometry, 1, 2);
        uint[] lcdPresented = DisplaySurfaces.Apply(lcd, source, sourceGeometry, DisplayFrameHints.None, out VideoFrameGeometry lcdGeometry, 1, 2);
        uint[] directPresented = DisplaySurfaces.Apply(direct, source, sourceGeometry, DisplayFrameHints.None, out VideoFrameGeometry directGeometry, 1, 2);

        Assert.Multiple(() =>
        {
            Assert.That(crtGeometry.Height, Is.EqualTo(4));
            Assert.That(crt.GetPresentedPixelAspect(1, 2), Is.EqualTo((1, 1)));
            Assert.That(crtPresented[0], Is.EqualTo(source[0]));
            Assert.That(crtPresented[4], Is.EqualTo(source[0]));
            Assert.That(lcdGeometry, Is.EqualTo(sourceGeometry));
            Assert.That(lcd.GetPresentedPixelAspect(1, 2), Is.EqualTo((1, 2)));
            Assert.That(lcdPresented, Is.EqualTo(source));
            Assert.That(directGeometry, Is.EqualTo(sourceGeometry));
            Assert.That(direct.GetPresentedPixelAspect(1, 2), Is.EqualTo((1, 1)));
            Assert.That(directPresented, Is.EqualTo(source));
        });
    }

    /// <summary>
    /// Source pixel aspect ratio 1 keeps native height on every surface and presents at 1:1 pixel aspect.
    /// </summary>
    [Test]
    public void SourcePixelAspectY1_CrtDoesNotDouble_AndSurfacesPresentSquarePixels()
    {
        var sourceGeometry = new VideoFrameGeometry(4, 2, 4);
        uint[] source = [0xFF000000, 0xFFFFFFFF, 0xFF000000, 0xFFFFFFFF, 0xFF112233, 0xFF445566, 0xFF778899, 0xFFAABBCC];
        var hints = new DisplayFrameHints(2, 2, new[] { true, false, true, false });
        var crt = new CrtDisplaySurface();
        var lcd = new LcdLedDisplaySurface();
        var direct = new DirectDisplaySurface();
        uint[] crtPresented = DisplaySurfaces.Apply(crt, source, sourceGeometry, hints, out VideoFrameGeometry crtGeometry, 1, 1);
        uint[] lcdPresented = DisplaySurfaces.Apply(lcd, source, sourceGeometry, hints, out VideoFrameGeometry lcdGeometry, 1, 1);
        uint[] directPresented = DisplaySurfaces.Apply(direct, source, sourceGeometry, hints, out VideoFrameGeometry directGeometry, 1, 1);

        Assert.Multiple(() =>
        {
            Assert.That(crt.GetOutputGeometry(sourceGeometry, 1, 1).Height, Is.EqualTo(2));
            Assert.That(crtGeometry.Height, Is.EqualTo(2));
            Assert.That(crt.GetPresentedPixelAspect(1, 1), Is.EqualTo((1, 1)));
            Assert.That(crtPresented[0], Is.EqualTo(DisplayColors.Black));
            Assert.That(crtPresented[1], Is.EqualTo(DisplayColors.WhitePhosphor));
            Assert.That(lcdGeometry, Is.EqualTo(sourceGeometry));
            Assert.That(lcd.GetPresentedPixelAspect(1, 1), Is.EqualTo((1, 1)));
            Assert.That(lcdPresented, Is.EqualTo(source));
            Assert.That(directGeometry, Is.EqualTo(sourceGeometry));
            Assert.That(direct.GetPresentedPixelAspect(1, 1), Is.EqualTo((1, 1)));
            Assert.That(directPresented, Is.EqualTo(source));
        });
    }

    /// <summary>
    /// Wide 2:1 and fractional 5:6 source PAR pairs keep native CRT height and present the source pair.
    /// </summary>
    /// <param name="pixelAspectX">Horizontal source PAR term.</param>
    /// <param name="pixelAspectY">Vertical source PAR term.</param>
    [TestCase(2, 1)]
    [TestCase(5, 6)]
    public void SourcePixelAspectPair_WideAndFractional_KeepNativeCrtHeight(int pixelAspectX, int pixelAspectY)
    {
        var sourceGeometry = new VideoFrameGeometry(4, 2, 4);
        uint[] source = [1, 2, 3, 4, 5, 6, 7, 8];
        var crt = new CrtDisplaySurface();
        var lcd = new LcdLedDisplaySurface();
        var direct = new DirectDisplaySurface();
        DisplaySurfaces.Apply(crt, source, sourceGeometry, DisplayFrameHints.None, out VideoFrameGeometry crtGeometry, pixelAspectX, pixelAspectY);
        DisplaySurfaces.Apply(lcd, source, sourceGeometry, DisplayFrameHints.None, out VideoFrameGeometry lcdGeometry, pixelAspectX, pixelAspectY);
        DisplaySurfaces.Apply(direct, source, sourceGeometry, DisplayFrameHints.None, out VideoFrameGeometry directGeometry, pixelAspectX, pixelAspectY);

        Assert.Multiple(() =>
        {
            Assert.That(crtGeometry, Is.EqualTo(sourceGeometry));
            Assert.That(crt.GetPresentedPixelAspect(pixelAspectX, pixelAspectY), Is.EqualTo((pixelAspectX, pixelAspectY)));
            Assert.That(lcdGeometry, Is.EqualTo(sourceGeometry));
            Assert.That(lcd.GetPresentedPixelAspect(pixelAspectX, pixelAspectY), Is.EqualTo((pixelAspectX, pixelAspectY)));
            Assert.That(directGeometry, Is.EqualTo(sourceGeometry));
            Assert.That(direct.GetPresentedPixelAspect(pixelAspectX, pixelAspectY), Is.EqualTo((1, 1)));
        });
    }

    /// <summary>
    /// A large square PAR pair keeps native CRT height and presents 1:1 without overflowing.
    /// </summary>
    [Test]
    public void Crt_LargeSquarePixelAspect_KeepsNativeHeight()
    {
        var sourceGeometry = new VideoFrameGeometry(4, 2, 4);
        var crt = new CrtDisplaySurface();

        Assert.Multiple(() =>
        {
            Assert.That(crt.GetOutputGeometry(sourceGeometry, int.MaxValue, int.MaxValue), Is.EqualTo(sourceGeometry));
            Assert.That(crt.GetPresentedPixelAspect(int.MaxValue, int.MaxValue), Is.EqualTo((1, 1)));
        });
    }

    /// <summary>
    /// Square-pixel CRT with scanline gaps keeps native height, leaves even rows unchanged,
    /// and darkens odd rows.
    /// </summary>
    [Test]
    public void Crt_SquarePixelAspect_ScanlineGaps_DarkenOddRowsWithoutChangingHeight()
    {
        uint[] source = [0xFF336699, 0xFF336699, 0xFF336699, 0xFF336699];
        var geometry = new VideoFrameGeometry(2, 2, 2);
        var surface = new CrtDisplaySurface(DisplaySurfaceOptions.DefaultCrt with { ScanlineGaps = true });
        uint[] presented = DisplaySurfaces.Apply(surface, source, geometry, DisplayFrameHints.None, out VideoFrameGeometry output, 1, 1);

        Assert.Multiple(() =>
        {
            Assert.That(output.Height, Is.EqualTo(2));
            Assert.That(presented[0], Is.EqualTo(source[0]));
            Assert.That(presented[1], Is.EqualTo(source[1]));
            Assert.That(presented[2], Is.Not.EqualTo(presented[0]));
            Assert.That(presented[2] & 0x00FFFFFFu, Is.LessThan(presented[0] & 0x00FFFFFFu));
            Assert.That(presented[3] & 0x00FFFFFFu, Is.LessThan(presented[1] & 0x00FFFFFFu));
        });
    }

    /// <summary>
    /// Surface constructors reject NaN and infinite dials.
    /// </summary>
    [Test]
    public void Surfaces_RejectNonFiniteDials()
    {
        Assert.Multiple(() =>
        {
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                new CrtDisplaySurface(DisplaySurfaceOptions.DefaultCrt with { Brightness = float.NaN }));
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                new CrtDisplaySurface(DisplaySurfaceOptions.DefaultCrt with { Contrast = float.PositiveInfinity }));
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                new LcdLedDisplaySurface(DisplaySurfaceOptions.DefaultLcdLed with { Brightness = float.NegativeInfinity }));
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                new LcdLedDisplaySurface(DisplaySurfaceOptions.DefaultLcdLed with { Contrast = float.NaN }));
        });
    }

    /// <summary>
    /// Rows with different text-fetch counts still soften the fetches each row marks.
    /// </summary>
    [Test]
    public void FromRgb_PreservesRowsWithDifferentFetchCounts()
    {
        var signal = new MixedFetchSignal();
        DisplayFrameHints hints = DisplayFrameHints.FromRgb(signal);
        uint[] source =
        [
            0xFF000000, 0xFFFFFFFF, 0xFF000000, 0xFFFFFFFF,
            0xFF000000, 0xFFFFFFFF, 0xFF000000, 0xFFFFFFFF,
        ];
        var geometry = new VideoFrameGeometry(4, 2, 4);
        uint[] presented = DisplaySurfaces.Apply(new CrtDisplaySurface(), source, geometry, hints, out _);

        Assert.Multiple(() =>
        {
            Assert.That(hints.FetchesPerLine, Is.EqualTo(4));
            Assert.That(hints.Line(0).ToArray(), Is.EqualTo(new[] { true, true, false, false }));
            Assert.That(hints.Line(1).ToArray(), Is.EqualTo(new[] { true, false, true, false }));
            Assert.That(presented[0], Is.EqualTo(DisplayColors.Black));
            Assert.That(presented[1], Is.EqualTo(DisplayColors.WhitePhosphor));
            Assert.That(presented[2], Is.EqualTo(0xFF000000u));
            Assert.That(presented[3], Is.EqualTo(0xFFFFFFFFu));
            Assert.That(presented[8], Is.EqualTo(DisplayColors.Black));
            Assert.That(presented[9], Is.EqualTo(0xFFFFFFFFu));
            Assert.That(presented[10], Is.EqualTo(DisplayColors.Black));
            Assert.That(presented[11], Is.EqualTo(0xFFFFFFFFu));
        });
    }

    private sealed class MixedFetchSignal : IRgbSignal
    {
        private static readonly bool[] CoarseRow = [true, false];
        private static readonly bool[] FineRow = [true, false, true, false];

        public ulong Sequence => 1;

        public ulong Cycle => 0;

        public uint BorderColor => 0xFF000000;

        public int PixelAspectX => 1;

        public int PixelAspectY => 2;

        public int Width => 4;

        public int Height => 2;

        public int Stride => 4;

        public ReadOnlyMemory<uint> Pixels => ReadOnlyMemory<uint>.Empty;

        public ReadOnlySpan<bool> TextFetches(int y) => y == 0 ? CoarseRow : FineRow;
    }
}