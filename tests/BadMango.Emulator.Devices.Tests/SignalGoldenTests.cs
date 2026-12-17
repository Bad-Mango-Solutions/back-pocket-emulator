// <copyright file="SignalGoldenTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

/// <summary>
/// Locks <see cref="Composite560Signal"/> dots and line flags for the shared reference memory fixture.
/// </summary>
[TestFixture]
public sealed class SignalGoldenTests
{
    /// <summary>
    /// Rewrites the signal goldens when <see cref="SignalGoldenHelper.UpdateGoldenEnvironmentVariable"/> is 1.
    /// </summary>
    [OneTimeSetUp]
    public static void EnsureSignalGoldensAreCurrent()
    {
        if (!string.Equals(
            Environment.GetEnvironmentVariable(SignalGoldenHelper.UpdateGoldenEnvironmentVariable),
            "1",
            StringComparison.Ordinal))
        {
            return;
        }

        foreach ((VideoMode mode, bool isPage2, bool useAltCharSet, bool flashOn) in ScanGoldenHelper.EnumerateCells())
        {
            Composite560Signal signal = SignalGoldenHelper.GenerateCell(mode, isPage2, useAltCharSet, flashOn);
            SignalGoldenHelper.Write(mode, isPage2, useAltCharSet, flashOn, SignalGoldenHelper.Serialize(signal));
        }
    }

    /// <summary>
    /// Gets the signal-golden cells.
    /// </summary>
    /// <returns>One case per mode, page, ALTCHAR, and flash combination.</returns>
    public static IEnumerable<TestCaseData> Cells()
    {
        foreach ((VideoMode mode, bool isPage2, bool useAltCharSet, bool flashOn) in ScanGoldenHelper.EnumerateCells())
        {
            string page = isPage2 ? "p2" : "p1";
            string alt = useAltCharSet ? "altchar1" : "altchar0";
            string flash = flashOn ? "flash1" : "flash0";
            yield return new TestCaseData(mode, isPage2, useAltCharSet, flashOn)
                .SetName($"{mode}_{page}_{alt}_{flash}");
        }
    }

    /// <summary>
    /// Verifies signal generation matches the stored signal golden.
    /// </summary>
    /// <param name="mode">The video mode.</param>
    /// <param name="isPage2">Whether page 2 is selected.</param>
    /// <param name="useAltCharSet">Whether ALTCHAR is on.</param>
    /// <param name="flashOn">Whether flashing characters are shown.</param>
    [TestCaseSource(nameof(Cells))]
    public void Generator_MatchesStoredSignal(VideoMode mode, bool isPage2, bool useAltCharSet, bool flashOn)
    {
        byte[] actual = SignalGoldenHelper.Serialize(SignalGoldenHelper.GenerateCell(mode, isPage2, useAltCharSet, flashOn));
        byte[] expected = SignalGoldenHelper.Load(mode, isPage2, useAltCharSet, flashOn);
        string name = $"{mode}_{(isPage2 ? "p2" : "p1")}_{(useAltCharSet ? "altchar1" : "altchar0")}_{(flashOn ? "flash1" : "flash0")}";
        Assert.That(actual, Is.EqualTo(expected), $"Signal golden mismatch for {name}");
    }
}