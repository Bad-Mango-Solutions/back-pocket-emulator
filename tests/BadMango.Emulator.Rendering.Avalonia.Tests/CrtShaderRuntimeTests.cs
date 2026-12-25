// <copyright file="CrtShaderRuntimeTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering.Avalonia.Tests;

using BadMango.Emulator.Rendering;
using BadMango.Unit.Components;

/// <summary>
/// SkSL compile, raster fallback, and resolution-agnostic CRT shader draws.
/// </summary>
[TestFixture]
public sealed class CrtShaderRuntimeTests
{
    /// <summary>
    /// The CRT SkSL compiles on this host.
    /// </summary>
    [Test]
    public void TryCompile_Succeeds()
    {
        using var runtime = new CrtShaderRuntime(Generator.Log().Object);

        Assert.That(runtime.TryCompile(), Is.True, runtime.CompileError);
        Assert.That(runtime.CompilationFailed, Is.False);
    }

    /// <summary>
    /// Two runtimes compile independently and dispose without sharing state.
    /// </summary>
    [Test]
    public void TwoRuntimes_CompileIndependently()
    {
        using var first = new CrtShaderRuntime(Generator.Log().Object);
        using var second = new CrtShaderRuntime(Generator.Log().Object);

        Assert.That(first.TryCompile(), Is.True, first.CompileError);
        first.Dispose();
        Assert.That(second.TryCompile(), Is.True, second.CompileError);
    }

    /// <summary>
    /// Curvature paints the destination corners opaque black.
    /// </summary>
    [Test]
    public void Raster_Curvature_PaintsCornersBlack()
    {
        uint[] source = Fill(32, 16, 0xFF3366CC);
        uint[] drawn = Render(source, 32, 16, 64, 32, 1f, CrtShaderOptions.Classic);

        Assert.Multiple(() =>
        {
            Assert.That(drawn[0], Is.EqualTo(0xFF000000u));
            Assert.That(drawn[63], Is.EqualTo(0xFF000000u));
            Assert.That(drawn[31 * 64], Is.EqualTo(0xFF000000u));
            Assert.That(drawn[^1], Is.EqualTo(0xFF000000u));
            Assert.That(drawn[(16 * 64) + 32] & 0x00FFFFFFu, Is.Not.EqualTo(0u));
        });
    }

    /// <summary>
    /// Glow raises luminance next to a lit pixel on a dark field.
    /// </summary>
    [Test]
    public void Raster_Glow_RaisesNeighborLuminance()
    {
        const int width = 16;
        const int height = 16;
        uint[] source = Fill(width, height, 0xFF000000);
        source[(8 * width) + 8] = 0xFFFFFFFF;
        var glowOnly = CrtShaderOptions.FromStrengths(0.8f, 0f, 0f, CrtMaskStyle.ApertureGrille);
        uint[] drawn = Render(source, width, height, width, height, 1f, glowOnly);
        uint radiusNeighbor = drawn[(8 * width) + 10];
        uint sourceNeighbor = source[(8 * width) + 10];

        Assert.That(radiusNeighbor & 0x00FFFFFFu, Is.GreaterThan(sourceNeighbor & 0x00FFFFFFu));
    }

    /// <summary>
    /// The aperture grille repeats every three logical destination pixels.
    /// </summary>
    [Test]
    public void Raster_ApertureGrille_HasThreePixelPeriod()
    {
        uint[] source = Fill(12, 4, 0xFFFFFFFF);
        var maskOnly = CrtShaderOptions.FromStrengths(0f, 0f, 1f, CrtMaskStyle.ApertureGrille);
        uint[] drawn = Render(source, 12, 4, 12, 4, 1f, maskOnly);

        Assert.Multiple(() =>
        {
            Assert.That(drawn[0], Is.Not.EqualTo(drawn[1]));
            Assert.That(drawn[0], Is.EqualTo(drawn[3]));
            Assert.That(drawn[1], Is.EqualTo(drawn[4]));
        });
    }

    /// <summary>
    /// Shadow-mask output differs from the aperture-grille pattern.
    /// </summary>
    [Test]
    public void Raster_ShadowMask_DiffersFromApertureGrille()
    {
        uint[] source = Fill(12, 8, 0xFFCCCCCC);
        var grille = CrtShaderOptions.FromStrengths(0f, 0f, 1f, CrtMaskStyle.ApertureGrille);
        var shadow = CrtShaderOptions.FromStrengths(0f, 0f, 1f, CrtMaskStyle.ShadowMask);
        uint[] grillePixels = Render(source, 12, 8, 12, 8, 1f, grille);
        uint[] shadowPixels = Render(source, 12, 8, 12, 8, 1f, shadow);

        Assert.That(shadowPixels, Is.Not.EqualTo(grillePixels));
    }

    /// <summary>
    /// Linear sampling keeps the last source column instead of blending it with its neighbor.
    /// </summary>
    [Test]
    public void Raster_MaskOnly_PreservesLastColumn()
    {
        uint[] source = [0xFFFF0000, 0xFF0000FF];
        var maskOnly = CrtShaderOptions.FromStrengths(0f, 0f, 0.01f, CrtMaskStyle.ApertureGrille);
        uint[] drawn = Render(source, 2, 1, 2, 1, 1f, maskOnly);
        uint last = drawn[1];
        int lastBlue = (int)(last & 0xFFu);
        int lastRed = (int)((last >> 16) & 0xFFu);

        Assert.That(lastBlue, Is.GreaterThan(lastRed));
    }

    /// <summary>
    /// The shader accepts a CRT surface size other than 560×384.
    /// </summary>
    [Test]
    public void Raster_ArbitrarySourceSize_Draws()
    {
        uint[] source = Fill(20, 10, 0xFF2288AA);
        uint[] drawn = Render(source, 20, 10, 40, 20, 1f, CrtShaderOptions.Subtle);

        Assert.That(drawn.Length, Is.EqualTo(40 * 20));
        Assert.That(drawn[(10 * 40) + 20] & 0xFF000000u, Is.EqualTo(0xFF000000u));
    }

    /// <summary>
    /// Render scaling 2 keeps a three-logical-pixel grille period as six physical pixels.
    /// </summary>
    [Test]
    public void Raster_HighDpiMask_UsesLogicalPeriod()
    {
        uint[] source = Fill(8, 4, 0xFFFFFFFF);
        var maskOnly = CrtShaderOptions.FromStrengths(0f, 0f, 1f, CrtMaskStyle.ApertureGrille);
        uint[] drawn = Render(source, 8, 4, 16, 8, 2f, maskOnly);

        Assert.Multiple(() =>
        {
            Assert.That(drawn[0], Is.EqualTo(drawn[1]));
            Assert.That(drawn[0], Is.Not.EqualTo(drawn[2]));
            Assert.That(drawn[0], Is.EqualTo(drawn[6]));
        });
    }

    /// <summary>
    /// Software Skia draws the same SkSL onto a raster surface.
    /// </summary>
    [Test]
    public void RenderRaster_Subtle_WritesOpaquePixels()
    {
        uint[] source = Fill(8, 4, 0xFF44AA22);
        uint[] drawn = Render(source, 8, 4, 16, 8, 1f, CrtShaderOptions.Subtle);

        Assert.That(drawn[(4 * 16) + 8] & 0xFF000000u, Is.EqualTo(0xFF000000u));
    }

    /// <summary>
    /// The shader draws an undoubled CRT image whose height equals the native source height.
    /// </summary>
    [Test]
    public void RenderRaster_UndoubledCrtHeight_WritesOpaquePixels()
    {
        uint[] source = Fill(8, 2, 0xFF44AA22);
        uint[] drawn = Render(source, 8, 2, 16, 4, 1f, CrtShaderOptions.Subtle);

        Assert.That(drawn.Length, Is.EqualTo(16 * 4));
        Assert.That(drawn[(2 * 16) + 8] & 0xFF000000u, Is.EqualTo(0xFF000000u));
    }

    /// <summary>
    /// Disposing a runtime rejects later compiles.
    /// </summary>
    [Test]
    public void Dispose_RejectsFurtherUse()
    {
        var runtime = new CrtShaderRuntime(Generator.Log().Object);
        runtime.Dispose();

        Assert.Throws<ObjectDisposedException>(() => runtime.TryCompile());
    }

    /// <summary>
    /// The same 30-frame warm-up and 120-frame loop used by the GPU budget runs on raster and stays correct.
    /// </summary>
    /// <param name="scale">The integer window scale.</param>
    /// <param name="goldenFile">The matching raster golden PNG.</param>
    [TestCase(1, "classic_1x.png")]
    [TestCase(2, "classic_2x.png")]
    public void RasterClassic_WarmupAndMeasureLoop_StaysCorrect(int scale, string goldenFile)
    {
        uint[] source = CrtShaderGoldenHelper.CreateFrozenFrame();
        int width = CrtShaderGoldenHelper.SourceWidth * scale;
        int height = CrtShaderGoldenHelper.SourceHeight * scale;
        using var runtime = new CrtShaderRuntime(Generator.Log().Object);
        uint[]? first = null;
        uint[]? last = null;
        for (int frame = 0; frame < 150; frame++)
        {
            uint[] drawn = runtime.RenderRaster(
                source,
                CrtShaderGoldenHelper.SourceWidth,
                CrtShaderGoldenHelper.SourceHeight,
                CrtShaderGoldenHelper.SourceWidth,
                width,
                height,
                1f,
                CrtShaderOptions.Classic,
                false);
            first ??= drawn;
            last = drawn;
        }

        uint[] expected = runtime.RenderRaster(
            source,
            CrtShaderGoldenHelper.SourceWidth,
            CrtShaderGoldenHelper.SourceHeight,
            CrtShaderGoldenHelper.SourceWidth,
            width,
            height,
            1f,
            CrtShaderOptions.Classic,
            false);
        uint[] golden = CrtShaderGoldenHelper.ReadGolden(CrtShaderGoldenHelper.ResolvePath(goldenFile), width, height);
        Assert.That(first, Is.Not.Null);
        Assert.That(last, Is.Not.Null);
        CrtShaderGoldenHelper.AssertSamePixels(last!, first!, width, $"classic_{scale}x_loop");
        CrtShaderGoldenHelper.AssertSamePixels(last!, expected, width, $"classic_{scale}x_repeat");
        CrtShaderGoldenHelper.AssertSamePixels(last!, golden, width, goldenFile);
        Assert.That(last![(height / 2 * width) + (width / 2)] & 0xFF000000u, Is.EqualTo(0xFF000000u));
    }

    /// <summary>
    /// Two runtimes keep independent Classic and Subtle raster output.
    /// </summary>
    [Test]
    public void TwoRuntimes_ClassicAndSubtle_StayIndependent()
    {
        uint[] source = CrtShaderGoldenHelper.CreateFrozenFrame();
        using var classicRuntime = new CrtShaderRuntime(Generator.Log().Object);
        using var subtleRuntime = new CrtShaderRuntime(Generator.Log().Object);
        uint[] classic = classicRuntime.RenderRaster(
            source,
            CrtShaderGoldenHelper.SourceWidth,
            CrtShaderGoldenHelper.SourceHeight,
            CrtShaderGoldenHelper.SourceWidth,
            CrtShaderGoldenHelper.SourceWidth,
            CrtShaderGoldenHelper.SourceHeight,
            1f,
            CrtShaderOptions.Classic,
            false);
        uint[] subtle = subtleRuntime.RenderRaster(
            source,
            CrtShaderGoldenHelper.SourceWidth,
            CrtShaderGoldenHelper.SourceHeight,
            CrtShaderGoldenHelper.SourceWidth,
            CrtShaderGoldenHelper.SourceWidth,
            CrtShaderGoldenHelper.SourceHeight,
            1f,
            CrtShaderOptions.Subtle,
            false);
        uint[] classicAgain = classicRuntime.RenderRaster(
            source,
            CrtShaderGoldenHelper.SourceWidth,
            CrtShaderGoldenHelper.SourceHeight,
            CrtShaderGoldenHelper.SourceWidth,
            CrtShaderGoldenHelper.SourceWidth,
            CrtShaderGoldenHelper.SourceHeight,
            1f,
            CrtShaderOptions.Classic,
            false);

        Assert.That(classic, Is.Not.EqualTo(subtle));
        CrtShaderGoldenHelper.AssertSamePixels(classicAgain, classic, CrtShaderGoldenHelper.SourceWidth, "classic_runtime");
    }

    private static uint[] Render(
        uint[] source,
        int sourceWidth,
        int sourceHeight,
        int physicalWidth,
        int physicalHeight,
        float renderScaling,
        CrtShaderOptions options)
    {
        using var runtime = new CrtShaderRuntime(Generator.Log().Object);
        return runtime.RenderRaster(
            source,
            sourceWidth,
            sourceHeight,
            sourceWidth,
            physicalWidth,
            physicalHeight,
            renderScaling,
            options,
            false);
    }

    private static uint[] Fill(int width, int height, uint color)
    {
        var pixels = new uint[width * height];
        Array.Fill(pixels, color);
        return pixels;
    }
}