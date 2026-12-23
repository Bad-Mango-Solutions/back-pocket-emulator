// <copyright file="RgbGoldenTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using BadMango.Emulator.Rendering;

/// <summary>
/// Pins <see cref="RgbOut"/> through <c>RgbFrameProvider</c> for the RGB modes.
/// </summary>
[TestFixture]
public sealed class RgbGoldenTests
{
    /// <summary>
    /// Rewrites the RGB goldens when <see cref="RgbGoldenHelper.UpdateGoldenEnvironmentVariable"/> is 1.
    /// </summary>
    [OneTimeSetUp]
    public static void WriteGoldensWhenRequested()
    {
        if (!RgbGoldenHelper.UpdateRequested)
        {
            return;
        }

        foreach (string mode in RgbGoldenHelper.Modes)
        {
            RgbGoldenHelper.Write(mode, RgbGoldenHelper.Render(mode));
        }
    }

    /// <summary>
    /// Gets the RGB golden mode names.
    /// </summary>
    /// <returns>One case per RGB golden mode.</returns>
    public static IEnumerable<string> Modes() => RgbGoldenHelper.Modes;

    /// <summary>
    /// Each 9c mode maps through the Video-7 table. Graphics goldens match the signal
    /// bit for bit. Text goldens use the RGB monitor's softened black and white.
    /// </summary>
    /// <param name="mode">The golden mode name.</param>
    [TestCaseSource(nameof(Modes))]
    public void RgbOut_MatchesGolden_AndProviderAppliesTextSoftening(string mode)
    {
        uint[] actual = RgbGoldenHelper.Render(mode);
        uint[] expected = RgbGoldenHelper.Load(mode);
        uint[] signal = RgbGoldenHelper.RenderSignal(mode);
        Assert.That(signal, Has.Length.EqualTo(RgbSignal.ActiveWidth * ScannerAddress.DisplayLines));
        Assert.That(actual, Has.Length.EqualTo(RgbSignal.ActiveWidth * ScannerAddress.DisplayLines * 2));
        Assert.That(actual, Is.EqualTo(expected), $"RGB golden mismatch for {mode}");
        Assert.That(actual, Has.All.Matches<uint>(pixel => (pixel >> 24) == 0xFF));
        AssertDoubledRows(actual, RgbSignal.ActiveWidth, ScannerAddress.DisplayLines);
        if (mode is "text" or "fb_text")
        {
            Assert.That(signal, Has.Some.EqualTo(0xFF000000u).Or.EqualTo(0xFFFFFFFFu));
            Assert.That(actual, Has.None.EqualTo(0xFF000000u));
            Assert.That(actual, Has.None.EqualTo(0xFFFFFFFFu));
            return;
        }

        if (mode is "hires_pair" or "hires_isolated")
        {
            return;
        }

        if (mode is "dhgr_mixed")
        {
            AssertMixedDoubleHiRes(actual, signal);
            return;
        }

        Assert.That(actual, Is.EqualTo(DoubleScanlines(signal, RgbSignal.ActiveWidth, ScannerAddress.DisplayLines)), $"Graphics mode {mode} must stay bit for bit on both copies.");
    }

    private static void AssertMixedDoubleHiRes(uint[] actual, uint[] signal)
    {
        Assert.That(signal, Has.Some.EqualTo(0xFF000000u).Or.EqualTo(0xFFFFFFFFu));
        for (int y = 0; y < ScannerAddress.DisplayLines; y++)
        {
            bool textRow = ScannerAddress.IsMixedTextLine(y);
            for (int x = 0; x < RgbSignal.ActiveWidth; x++)
            {
                uint source = signal[(y * RgbSignal.ActiveWidth) + x];
                uint expected = textRow ? SoftenText(source) : source;
                Assert.That(actual[(y * 2 * RgbSignal.ActiveWidth) + x], Is.EqualTo(expected), $"mixed first {x},{y}");
                Assert.That(actual[(((y * 2) + 1) * RgbSignal.ActiveWidth) + x], Is.EqualTo(expected), $"mixed second {x},{y}");
            }
        }

        int textY = 160 * 2 * RgbSignal.ActiveWidth;
        Assert.That(actual[textY], Is.EqualTo(DisplayColors.Black).Or.EqualTo(DisplayColors.WhitePhosphor));
    }

    private static uint SoftenText(uint pixel) =>
        pixel == 0xFF000000u
            ? DisplayColors.Black
            : pixel == 0xFFFFFFFFu
                ? DisplayColors.WhitePhosphor
                : pixel;

    private static void AssertDoubledRows(uint[] pixels, int width, int sourceHeight)
    {
        for (int y = 0; y < sourceHeight; y++)
        {
            int first = y * 2 * width;
            int second = ((y * 2) + 1) * width;
            for (int x = 0; x < width; x++)
            {
                Assert.That(pixels[second + x], Is.EqualTo(pixels[first + x]), $"line {y} pixel {x}");
            }
        }
    }

    private static uint[] DoubleScanlines(uint[] source, int stride, int height)
    {
        var doubled = new uint[stride * height * 2];
        for (int y = 0; y < height; y++)
        {
            Array.Copy(source, y * stride, doubled, y * 2 * stride, stride);
            Array.Copy(source, y * stride, doubled, ((y * 2) + 1) * stride, stride);
        }

        return doubled;
    }
}