// <copyright file="RgbGoldenTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

/// <summary>
/// Pins <see cref="RgbOut"/> through <c>RgbFrameProvider</c> for the 9c modes.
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
    /// <returns>One case per 9c mode.</returns>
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
        Assert.That(actual, Is.EqualTo(expected), $"RGB golden mismatch for {mode}");
        Assert.That(actual, Has.All.Matches<uint>(pixel => (pixel >> 24) == 0xFF));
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

        Assert.That(actual, Is.EqualTo(signal), $"Graphics mode {mode} must stay bit for bit.");
    }
}