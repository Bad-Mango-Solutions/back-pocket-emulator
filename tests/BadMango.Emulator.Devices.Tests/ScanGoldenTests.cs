// <copyright file="ScanGoldenTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

/// <summary>
/// Locks <see cref="ScanFrame"/> output for the shared reference memory fixture.
/// </summary>
[TestFixture]
public sealed class ScanGoldenTests
{
    /// <summary>
    /// Rewrites the scan goldens when <see cref="ScanGoldenHelper.UpdateGoldenEnvironmentVariable"/> is 1.
    /// </summary>
    [OneTimeSetUp]
    public static void EnsureScanGoldensAreCurrent()
    {
        if (!string.Equals(
            Environment.GetEnvironmentVariable(ScanGoldenHelper.UpdateGoldenEnvironmentVariable),
            "1",
            StringComparison.Ordinal))
        {
            return;
        }

        foreach ((VideoMode mode, bool isPage2, bool useAltCharSet, bool flashOn) in ScanGoldenHelper.EnumerateCells())
        {
            ScanFrame scan = ScanGoldenHelper.ScanCell(mode, isPage2, useAltCharSet, flashOn);
            ScanGoldenHelper.Write(mode, isPage2, useAltCharSet, flashOn, ScanGoldenHelper.Serialize(scan));
        }
    }

    /// <summary>
    /// Gets the scan-golden cells.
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
    /// Verifies the scanner matches the stored scan golden.
    /// </summary>
    /// <param name="mode">The video mode.</param>
    /// <param name="isPage2">Whether page 2 is selected.</param>
    /// <param name="useAltCharSet">Whether ALTCHAR is on.</param>
    /// <param name="flashOn">Whether flashing characters are shown.</param>
    [TestCaseSource(nameof(Cells))]
    public void Scanner_MatchesStoredScan(VideoMode mode, bool isPage2, bool useAltCharSet, bool flashOn)
    {
        byte[] actual = ScanGoldenHelper.Serialize(ScanGoldenHelper.ScanCell(mode, isPage2, useAltCharSet, flashOn));
        byte[] expected = ScanGoldenHelper.Load(mode, isPage2, useAltCharSet, flashOn);
        string name = $"{mode}_{(isPage2 ? "p2" : "p1")}_{(useAltCharSet ? "altchar1" : "altchar0")}_{(flashOn ? "flash1" : "flash0")}";
        Assert.That(actual, Is.EqualTo(expected), $"Scan golden mismatch for {name}");
    }
}