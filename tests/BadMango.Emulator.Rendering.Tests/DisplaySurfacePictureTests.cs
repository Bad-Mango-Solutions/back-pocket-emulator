// <copyright file="DisplaySurfacePictureTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering.Tests;

using BadMango.Emulator.Devices;

/// <summary>
/// Shared Display Surface picture dials on CRT and LCD/LED, including integer scale mapping.
/// </summary>
[TestFixture]
public sealed class DisplaySurfacePictureTests
{
    /// <summary>
    /// Neutral defaults copy source pixels bit-for-bit on CRT and LCD/LED.
    /// </summary>
    [Test]
    public void NeutralDials_AreBitForBitPassThrough()
    {
        uint[] source = [0xFF112233, 0xFF445566, 0xFF778899, 0xFFAABBCC];
        var geometry = new VideoFrameGeometry(2, 2, 2);
        uint[] crt = DisplaySurfaces.Apply(new CrtDisplaySurface(), source, geometry, DisplayFrameHints.None, out _);
        uint[] lcd = DisplaySurfaces.Apply(new LcdLedDisplaySurface(), source, geometry, DisplayFrameHints.None, out _);

        Assert.Multiple(() =>
        {
            Assert.That(lcd, Is.EqualTo(source));
            Assert.That(crt[0], Is.EqualTo(source[0]));
            Assert.That(crt[2], Is.EqualTo(source[0]));
            Assert.That(crt[4], Is.EqualTo(source[2]));
            Assert.That(crt[6], Is.EqualTo(source[2]));
        });
    }

    /// <summary>
    /// Dials within the neutral tolerance copy source pixels bit-for-bit, while a one-step dial is not neutral.
    /// </summary>
    [Test]
    public void NearNeutralDials_WithinTolerance_AreBitForBitPassThrough()
    {
        const float within = 5e-7f;
        uint[] source = [0xFF112233, 0xFF445566, 0xFF778899, 0xFFAABBCC];
        var geometry = new VideoFrameGeometry(2, 2, 2);
        DisplaySurfaceOptions nearCrt = DisplaySurfaceOptions.DefaultCrt with
        {
            Brightness = 1.0f + within,
            Contrast = 1.0f - within,
            Sharpness = 1.0f + within,
            Saturation = 1.0f - within,
            Tint = within,
            Gamma = 1.0f - within,
            ColorTemperature = -within,
        };
        DisplaySurfaceOptions nearLcd = nearCrt with { Kind = DisplaySurfaceKind.LcdLed, PhosphorSoftening = false };
        uint[] crt = DisplaySurfaces.Apply(new CrtDisplaySurface(nearCrt), source, geometry, DisplayFrameHints.None, out _);
        uint[] lcd = DisplaySurfaces.Apply(new LcdLedDisplaySurface(nearLcd), source, geometry, DisplayFrameHints.None, out _);

        Assert.Multiple(() =>
        {
            Assert.That(nearCrt.HasNeutralPictureDials, Is.True);
            Assert.That(lcd, Is.EqualTo(source));
            Assert.That(crt[0], Is.EqualTo(source[0]));
            Assert.That(crt[2], Is.EqualTo(source[0]));
            Assert.That(crt[4], Is.EqualTo(source[2]));
            Assert.That(crt[6], Is.EqualTo(source[2]));
            Assert.That((nearCrt with { Brightness = DisplaySurfaceOptions.PercentToScale(51) }).HasNeutralPictureDials, Is.False);
            Assert.That((nearCrt with { Tint = DisplaySurfaceOptions.SignedPercentToUnit(1) }).HasNeutralPictureDials, Is.False);
            Assert.That((nearCrt with { Gamma = DisplaySurfaceOptions.PercentToGamma(49) }).HasNeutralPictureDials, Is.False);
        });
    }

    /// <summary>
    /// Integer monitor scales round-trip through the backend float helpers.
    /// </summary>
    [Test]
    public void IntegerScales_RoundTripThroughBackendHelpers()
    {
        Assert.Multiple(() =>
        {
            Assert.That(DisplaySurfaceOptions.PercentToScale(0), Is.EqualTo(0.0f));
            Assert.That(DisplaySurfaceOptions.PercentToScale(50), Is.EqualTo(1.0f));
            Assert.That(DisplaySurfaceOptions.PercentToScale(100), Is.EqualTo(2.0f));
            Assert.That(DisplaySurfaceOptions.ScaleToPercent(1.0f), Is.EqualTo(50));
            Assert.That(DisplaySurfaceOptions.PercentToGamma(50), Is.EqualTo(1.0f));
            Assert.That(DisplaySurfaceOptions.GammaToPercent(DisplaySurfaceOptions.PercentToGamma(25)), Is.EqualTo(25));
            Assert.That(DisplaySurfaceOptions.SignedPercentToUnit(-100), Is.EqualTo(-1.0f));
            Assert.That(DisplaySurfaceOptions.UnitToSignedPercent(0.0f), Is.EqualTo(0));
            Assert.That(DisplaySurfaceOptions.UnitToSignedPercent(DisplaySurfaceOptions.SignedPercentToUnit(40)), Is.EqualTo(40));
            Assert.Throws<ArgumentOutOfRangeException>(() => DisplaySurfaceOptions.PercentToScale(-1));
            Assert.Throws<ArgumentOutOfRangeException>(() => DisplaySurfaceOptions.SignedPercentToUnit(101));
        });
    }

    /// <summary>
    /// Surfaces reject out-of-range and non-finite picture dials.
    /// </summary>
    [Test]
    public void Surfaces_RejectInvalidPictureDials()
    {
        Assert.Multiple(() =>
        {
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                new CrtDisplaySurface(DisplaySurfaceOptions.DefaultCrt with { Sharpness = float.NaN }));
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                new CrtDisplaySurface(DisplaySurfaceOptions.DefaultCrt with { Saturation = -0.1f }));
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                new LcdLedDisplaySurface(DisplaySurfaceOptions.DefaultLcdLed with { Gamma = 0.0f }));
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                new LcdLedDisplaySurface(DisplaySurfaceOptions.DefaultLcdLed with { Tint = 1.5f }));
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                new CrtDisplaySurface(DisplaySurfaceOptions.DefaultCrt with { ColorTemperature = float.PositiveInfinity }));
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                new LcdLedDisplaySurface(DisplaySurfaceOptions.DefaultLcdLed with { Gamma = float.NaN }));
        });
    }

    /// <summary>
    /// Each picture dial changes CRT and LCD pixels the same way, and Direct ignores them.
    /// </summary>
    /// <param name="dial">The dial under test.</param>
    [TestCase("sharpness")]
    [TestCase("saturation")]
    [TestCase("tint")]
    [TestCase("gamma")]
    [TestCase("temperature")]
    public void PictureDials_ChangeCrtAndLcdPixels_AndLeaveDirectAlone(string dial)
    {
        uint[] source =
        [
            0xFF000000, 0xFFFF0000, 0xFF00FF00,
            0xFF0000FF, 0xFF808080, 0xFFFFFFFF,
            0xFF204060, 0xFFC0A080, 0xFF102030,
        ];
        var geometry = new VideoFrameGeometry(3, 3, 3);
        DisplaySurfaceOptions crtOptions = WithDial(DisplaySurfaceOptions.DefaultCrt, dial);
        DisplaySurfaceOptions lcdOptions = WithDial(DisplaySurfaceOptions.DefaultLcdLed, dial);
        DisplaySurfaceOptions directOptions = WithDial(DisplaySurfaceOptions.DefaultDirect, dial);
        uint[] crt = DisplaySurfaces.Apply(new CrtDisplaySurface(crtOptions), source, geometry, DisplayFrameHints.None, out VideoFrameGeometry crtGeometry);
        uint[] lcd = DisplaySurfaces.Apply(new LcdLedDisplaySurface(lcdOptions), source, geometry, DisplayFrameHints.None, out _);
        uint[] direct = DisplaySurfaces.Apply(new DirectDisplaySurface(directOptions), source, geometry, DisplayFrameHints.None, out _);
        uint[] identityLcd = DisplaySurfaces.Apply(new LcdLedDisplaySurface(), source, geometry, DisplayFrameHints.None, out _);
        uint[] identityCrt = DisplaySurfaces.Apply(new CrtDisplaySurface(), source, geometry, DisplayFrameHints.None, out _);
        uint[] crtLit = FirstCopies(crt, crtGeometry);

        Assert.Multiple(() =>
        {
            Assert.That(lcd, Is.Not.EqualTo(identityLcd));
            Assert.That(crt, Is.Not.EqualTo(identityCrt));
            Assert.That(direct, Is.EqualTo(source));
            Assert.That(crtLit, Is.EqualTo(lcd));
            Assert.That(ExpectedDirection(dial, source, lcd), Is.True);
            Assert.That(ExpectedDirection(dial, source, crtLit), Is.True);
        });
    }

    /// <summary>
    /// In-place LCD sharpness matches a separate destination buffer.
    /// </summary>
    [Test]
    public void LcdLed_InPlaceSharpness_MatchesSeparateBuffers()
    {
        uint[] source = [0xFF000000, 0xFFFFFFFF, 0xFF000000];
        var geometry = new VideoFrameGeometry(3, 1, 3);
        var surface = new LcdLedDisplaySurface(DisplaySurfaceOptions.DefaultLcdLed with { Sharpness = 0.0f });
        uint[] separate = DisplaySurfaces.Apply(surface, source, geometry, DisplayFrameHints.None, out _);
        uint[] inPlace = [.. source];
        surface.Present(inPlace, geometry, DisplayFrameHints.None, inPlace);

        Assert.That(inPlace, Is.EqualTo(separate));
        Assert.That(separate[0] & 0xFFu, Is.EqualTo(separate[1] & 0xFFu));
        Assert.That(separate[1] & 0xFFu, Is.EqualTo(separate[2] & 0xFFu));
    }

    private static DisplaySurfaceOptions WithDial(DisplaySurfaceOptions options, string dial) =>
        dial switch
        {
            "sharpness" => options with { Sharpness = 2.0f },
            "saturation" => options with { Saturation = 0.0f },
            "tint" => options with { Tint = 0.5f },
            "gamma" => options with { Gamma = 2.0f },
            _ => options with { ColorTemperature = 1.0f },
        };

    private static bool ExpectedDirection(string dial, uint[] source, uint[] presented) =>
        dial switch
        {
            "saturation" => IsGray(presented[1]),
            "gamma" => Channel(presented[4], 0) < Channel(source[4], 0),
            "temperature" => Channel(presented[4], 16) > Channel(presented[4], 0),
            "tint" => presented[1] != source[1],
            _ => presented[1] != source[1] || presented[4] != source[4],
        };

    private static bool IsGray(uint pixel)
    {
        uint blue = pixel & 0xFFu;
        uint green = (pixel >> 8) & 0xFFu;
        uint red = (pixel >> 16) & 0xFFu;
        return red == green && green == blue;
    }

    private static uint Channel(uint pixel, int shift) => (pixel >> shift) & 0xFFu;

    private static uint[] FirstCopies(uint[] crt, VideoFrameGeometry geometry)
    {
        var lit = new uint[geometry.Width * (geometry.Height / 2)];
        for (int y = 0; y < geometry.Height / 2; y++)
        {
            Array.Copy(crt, y * 2 * geometry.Stride, lit, y * geometry.Width, geometry.Width);
        }

        return lit;
    }
}