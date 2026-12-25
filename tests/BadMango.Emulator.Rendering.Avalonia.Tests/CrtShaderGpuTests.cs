// <copyright file="CrtShaderGpuTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering.Avalonia.Tests;

using System.Diagnostics;

using BadMango.Emulator.Rendering;
using BadMango.Unit.Components;

using SkiaSharp;

/// <summary>
/// GPU versus raster tolerance and Classic CRT frame-time budgets. CI does not run these cases.
/// </summary>
[TestFixture]
public sealed class CrtShaderGpuTests
{
    private const int WarmupFrames = 30;
    private const int MeasuredFrames = 120;

    /// <summary>
    /// GPU Classic CRT output stays within two levels of the raster golden path.
    /// </summary>
    /// <param name="scale">The integer window scale.</param>
    [Test]
    [Explicit("Requires a GPU GRContext.")]
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(4)]
    public void GpuDraw_Classic_StaysCloseToRaster(int scale)
    {
        using CrtShaderGpuSession session = RequireGpuSession();
        GRContext context = session.Context;
        uint[] source = CrtShaderGoldenHelper.CreateFrozenFrame();
        int width = CrtShaderGoldenHelper.SourceWidth * scale;
        int height = CrtShaderGoldenHelper.SourceHeight * scale;
        using var runtime = new CrtShaderRuntime(Generator.Log().Object);
        uint[] raster = runtime.RenderRaster(
            source,
            CrtShaderGoldenHelper.SourceWidth,
            CrtShaderGoldenHelper.SourceHeight,
            CrtShaderGoldenHelper.SourceWidth,
            width,
            height,
            1f,
            CrtShaderOptions.Classic,
            false);
        uint[] gpu = runtime.RenderGpu(
            source,
            CrtShaderGoldenHelper.SourceWidth,
            CrtShaderGoldenHelper.SourceHeight,
            CrtShaderGoldenHelper.SourceWidth,
            width,
            height,
            1f,
            CrtShaderOptions.Classic,
            false,
            context);

        AssertGpuCloseToRaster(gpu, raster, width);
    }

    /// <summary>
    /// Classic CRT meets the §8 GPU budget at 1×–4× after warm-up.
    /// </summary>
    /// <param name="scale">The integer window scale.</param>
    /// <param name="budgetMilliseconds">The p95 budget in milliseconds.</param>
    [Test]
    [Explicit("Requires a GPU GRContext.")]
    [TestCase(1, 1.0)]
    [TestCase(2, 1.5)]
    [TestCase(3, 2.5)]
    [TestCase(4, 4.0)]
    public void GpuClassic_FrameTime_MeetsBudget(int scale, double budgetMilliseconds)
    {
        using CrtShaderGpuSession session = RequireGpuSession();
        RequireHardwareGpu(session);
        MeasureGpuBudget(session.Context, scale, 1f, budgetMilliseconds);
    }

    /// <summary>
    /// 2× window scale at 200% render scaling uses the 4× physical-pixel budget.
    /// </summary>
    [Test]
    [Explicit("Requires a GPU GRContext.")]
    public void GpuClassic_TwoTimesAtDoubleScaling_MeetsFourTimesBudget()
    {
        using CrtShaderGpuSession session = RequireGpuSession();
        GRContext context = session.Context;
        if (session.IsHardwareAccelerated)
        {
            MeasureGpuBudget(context, 2, 2f, 4.0);
        }

        uint[] source = CrtShaderGoldenHelper.CreateFrozenFrame();
        using var runtime = new CrtShaderRuntime(Generator.Log().Object);
        uint[] drawn = runtime.RenderGpu(
            source,
            CrtShaderGoldenHelper.SourceWidth,
            CrtShaderGoldenHelper.SourceHeight,
            CrtShaderGoldenHelper.SourceWidth,
            2240,
            1536,
            2f,
            CrtShaderOptions.Classic,
            false,
            context);
        uint[] raster = runtime.RenderRaster(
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
        AssertGpuCloseToRaster(drawn, raster, 2240);
    }

    private static void MeasureGpuBudget(GRContext context, int scale, float renderScaling, double budgetMilliseconds)
    {
        uint[] source = CrtShaderGoldenHelper.CreateFrozenFrame();
        int physicalWidth = (int)Math.Round((double)CrtShaderGoldenHelper.SourceWidth * scale * renderScaling);
        int physicalHeight = (int)Math.Round((double)CrtShaderGoldenHelper.SourceHeight * scale * renderScaling);
        using var runtime = new CrtShaderRuntime(Generator.Log().Object);
        for (int frame = 0; frame < WarmupFrames; frame++)
        {
            runtime.DrawGpu(
                source,
                CrtShaderGoldenHelper.SourceWidth,
                CrtShaderGoldenHelper.SourceHeight,
                CrtShaderGoldenHelper.SourceWidth,
                physicalWidth,
                physicalHeight,
                renderScaling,
                CrtShaderOptions.Classic,
                false,
                context);
        }

        var samples = new double[MeasuredFrames];
        uint[]? last = null;
        for (int frame = 0; frame < MeasuredFrames; frame++)
        {
            long start = Stopwatch.GetTimestamp();
            runtime.DrawGpu(
                source,
                CrtShaderGoldenHelper.SourceWidth,
                CrtShaderGoldenHelper.SourceHeight,
                CrtShaderGoldenHelper.SourceWidth,
                physicalWidth,
                physicalHeight,
                renderScaling,
                CrtShaderOptions.Classic,
                false,
                context);
            samples[frame] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }

        last = runtime.RenderGpu(
            source,
            CrtShaderGoldenHelper.SourceWidth,
            CrtShaderGoldenHelper.SourceHeight,
            CrtShaderGoldenHelper.SourceWidth,
            physicalWidth,
            physicalHeight,
            renderScaling,
            CrtShaderOptions.Classic,
            false,
            context);
        Array.Sort(samples);
        double median = samples[samples.Length / 2];
        double p95 = Percentile(samples, 0.95);
        Assert.Multiple(() =>
        {
            Assert.That(last, Is.Not.Null);
            Assert.That(last!.Length, Is.EqualTo(physicalWidth * physicalHeight));
            Assert.That(last[(physicalHeight / 2 * physicalWidth) + (physicalWidth / 2)] & 0xFF000000u, Is.EqualTo(0xFF000000u));
            Assert.That(
                p95,
                Is.LessThanOrEqualTo(budgetMilliseconds),
                $"Classic CRT GPU p95 {p95:F3} ms (median {median:F3} ms) exceeds {budgetMilliseconds:F1} ms at scale {scale} scaling {renderScaling}.");
        });
    }

    private static CrtShaderGpuSession RequireGpuSession()
    {
        CrtShaderGpuSession? session = CrtShaderGpuSession.TryCreate();
        if (session is null)
        {
            Assert.Inconclusive("No GPU GRContext is available.");
        }

        Assume.That(session, Is.Not.Null, "No GPU GRContext is available.");
        return session!;
    }

    private static void RequireHardwareGpu(CrtShaderGpuSession session)
    {
        if (!session.IsHardwareAccelerated)
        {
            Assert.Inconclusive("The available GRContext is a software GL renderer.");
        }

        Assume.That(session.IsHardwareAccelerated, Is.True, "The available GRContext is a software GL renderer.");
    }

    private static void AssertGpuCloseToRaster(uint[] gpu, uint[] raster, int width)
    {
        Assert.That(gpu.Length, Is.EqualTo(raster.Length));
        int maxDelta = 0;
        long sum = 0;
        int channels = gpu.Length * 4;
        for (int i = 0; i < gpu.Length; i++)
        {
            for (int shift = 0; shift < 32; shift += 8)
            {
                int delta = Math.Abs((int)((gpu[i] >> shift) & 0xFFu) - (int)((raster[i] >> shift) & 0xFFu));
                if (delta > maxDelta)
                {
                    maxDelta = delta;
                }

                sum += delta;
            }
        }

        double mean = channels == 0 ? 0d : (double)sum / channels;
        Assert.Multiple(() =>
        {
            Assert.That(maxDelta, Is.LessThanOrEqualTo(2), $"GPU vs raster max per-channel delta {maxDelta} at width {width}.");
            Assert.That(mean, Is.LessThanOrEqualTo(0.5), $"GPU vs raster mean delta {mean:F4} at width {width}.");
        });
    }

    private static double Percentile(double[] sorted, double percentile)
    {
        int index = (int)Math.Ceiling(percentile * sorted.Length) - 1;
        if (index < 0)
        {
            index = 0;
        }

        return index >= sorted.Length ? sorted[^1] : sorted[index];
    }
}