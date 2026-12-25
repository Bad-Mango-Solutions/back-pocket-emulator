// <copyright file="CrtShaderGoldenTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering.Avalonia.Tests;

using BadMango.Emulator.Rendering;
using BadMango.Unit.Components;

/// <summary>
/// Deterministic Skia raster goldens for CRT shader presets and Custom single-effect cases.
/// </summary>
[TestFixture]
public sealed class CrtShaderGoldenTests
{
    /// <summary>
    /// Rewrites the CRT shader goldens when <see cref="CrtShaderGoldenHelper.UpdateGoldenEnvironmentVariable"/> is 1.
    /// </summary>
    [OneTimeSetUp]
    public static void WriteGoldensWhenRequested()
    {
        if (!CrtShaderGoldenHelper.UpdateRequested)
        {
            return;
        }

        CrtShaderGoldenHelper.WriteAll();
    }

    /// <summary>
    /// Gets every Slice 3 raster golden case.
    /// </summary>
    /// <returns>One case per golden PNG.</returns>
    public static IEnumerable<TestCaseData> GoldenCells()
    {
        foreach (CrtShaderGoldenHelper.GoldenCase goldenCase in CrtShaderGoldenHelper.Cases)
        {
            yield return new TestCaseData(goldenCase.FileId).SetName(goldenCase.FileId);
        }
    }

    /// <summary>
    /// Raster output for one preset or Custom case matches the checked-in PNG.
    /// </summary>
    /// <param name="fileId">The golden file stem.</param>
    [TestCaseSource(nameof(GoldenCells))]
    public void RasterPreset_MatchesStoredPng(string fileId)
    {
        CrtShaderGoldenHelper.GoldenCase goldenCase = CrtShaderGoldenHelper.Cases.Single(candidate => candidate.FileId == fileId);
        uint[] source = CrtShaderGoldenHelper.CreateFrozenFrame();
        using var runtime = new CrtShaderRuntime(Generator.Log().Object);
        uint[] drawn = CrtShaderGoldenHelper.RenderRaster(runtime, source, goldenCase);
        int width = CrtShaderGoldenHelper.SourceWidth * goldenCase.Scale;
        int height = CrtShaderGoldenHelper.SourceHeight * goldenCase.Scale;
        string path = CrtShaderGoldenHelper.ResolvePath(goldenCase.FileName);
        if (!File.Exists(path))
        {
            Assert.Fail(
                $"CRT shader golden not found: {path}. Set {CrtShaderGoldenHelper.UpdateGoldenEnvironmentVariable}=1 to write it.");
        }

        uint[] expected = CrtShaderGoldenHelper.ReadGolden(path, width, height);
        Assert.That(drawn.Length, Is.EqualTo(width * height));
        CrtShaderGoldenHelper.AssertSamePixels(drawn, expected, width, goldenCase.FileName);
    }

    /// <summary>
    /// Classic CRT at 2× window scale and render scaling 2.0 draws a 2240×1536 physical frame.
    /// </summary>
    [Test]
    public void RasterClassic_HighDpi_PhysicalSizeIs2240By1536()
    {
        uint[] source = CrtShaderGoldenHelper.CreateFrozenFrame();
        using var runtime = new CrtShaderRuntime(Generator.Log().Object);
        uint[] drawn = runtime.RenderRaster(
            source,
            CrtShaderGoldenHelper.SourceWidth,
            CrtShaderGoldenHelper.SourceHeight,
            CrtShaderGoldenHelper.SourceWidth,
            2240,
            1536,
            2f,
            CrtShaderOptions.Classic,
            false);

        Assert.That(drawn.Length, Is.EqualTo(2240 * 1536));
        Assert.That(drawn[0], Is.EqualTo(0xFF000000u));
    }
}