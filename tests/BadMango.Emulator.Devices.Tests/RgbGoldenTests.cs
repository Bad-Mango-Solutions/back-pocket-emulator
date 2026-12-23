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
    /// Each 9c mode maps through the Video-7 table and the RGB provider returns those pixels.
    /// </summary>
    /// <param name="mode">The golden mode name.</param>
    [TestCaseSource(nameof(Modes))]
    public void RgbOut_MatchesGolden_AndProviderReturnsPixelsBitForBit(string mode)
    {
        uint[] actual = RgbGoldenHelper.Render(mode);
        uint[] expected = RgbGoldenHelper.Load(mode);
        Assert.That(actual, Is.EqualTo(expected), $"RGB golden mismatch for {mode}");
        Assert.That(actual, Has.All.Matches<uint>(pixel => (pixel >> 24) == 0xFF));
    }
}