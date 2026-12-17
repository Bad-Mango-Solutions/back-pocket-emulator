// <copyright file="FrameProviderPerfTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering.Tests;

using System.Diagnostics;
using System.Runtime.CompilerServices;

using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Measures phosphor provide cost against the 120 µs budget.
/// </summary>
/// <remarks>
/// Under default tiered compilation the timed loop stays in tier-0 code. This probe re-runs
/// itself in a child process with <c>DOTNET_TieredCompilation=0</c>, matching the signal probe.
/// The child warms provide for a quarter second, then reports the median of several batches.
/// </remarks>
[TestFixture]
public sealed class FrameProviderPerfTests
{
    private const double BudgetMicroseconds = 120d;

    private static volatile uint pixelSink;

    /// <summary>
    /// Measures one 560×384 provide and enforces the 120 µs budget in the perf category.
    /// </summary>
    [Test]
    [Category("Perf")]
    [Explicit("Non-CI perf probe for phosphor provide cost.")]
    public void PhosphorProvide_PerFrameCost_IsAtMostOneHundredTwentyMicroseconds()
    {
        if (Environment.GetEnvironmentVariable("DOTNET_TieredCompilation") != "0")
        {
            RunOptimizedProbe();
            return;
        }

        GoldenCompositeSignal signal = GoldenCompositeSignal.ExerciseFrame();
        IFrameProvider<ICompositeSignal>[] providers =
        [
            new GreyscaleFrameProvider(),
            new GreenscaleFrameProvider(),
            new AmberscaleFrameProvider(),
        ];
        VideoFrameGeometry geometry = providers[0].GetOutputGeometry(signal);
        var pixels = new uint[geometry.Stride * geometry.Height];
        const int batch = 64;
        const int measuredBatches = 11;
        long warmupStart = Stopwatch.GetTimestamp();
        long warmupTicks = Stopwatch.Frequency / 4;
        while (Stopwatch.GetTimestamp() - warmupStart < warmupTicks)
        {
            for (int index = 0; index < providers.Length; index++)
            {
                providers[index].Provide(signal, pixels);
            }
        }

        var reports = new string[providers.Length];
        var medians = new double[providers.Length];
        for (int index = 0; index < providers.Length; index++)
        {
            var samples = new double[measuredBatches];
            for (int sample = 0; sample < measuredBatches; sample++)
            {
                long ticks = TimeBatch(providers[index], signal, pixels, batch);
                samples[sample] = ticks * (1_000_000d / Stopwatch.Frequency) / batch;
            }

            Array.Sort(samples);
            medians[index] = samples[measuredBatches / 2];
            reports[index] =
                $"{providers[index].Id} provide cost: {medians[index]:F2} µs/frame (median of {measuredBatches} optimized batches; min {samples[0]:F2}, max {samples[measuredBatches - 1]:F2}; sink {pixelSink:X8})";
            Console.WriteLine(reports[index]);
            TestContext.Out.WriteLine(reports[index]);
        }

        Assert.Multiple(() =>
        {
            for (int index = 0; index < providers.Length; index++)
            {
                Assert.That(medians[index], Is.LessThanOrEqualTo(BudgetMicroseconds), reports[index]);
            }
        });
    }

    /// <summary>
    /// Re-runs this probe in a child process compiled with tiered compilation off.
    /// </summary>
    private static void RunOptimizedProbe()
    {
        string assemblyPath = typeof(FrameProviderPerfTests).Assembly.Location;
        const string filter =
            "FullyQualifiedName=BadMango.Emulator.Rendering.Tests.FrameProviderPerfTests.PhosphorProvide_PerFrameCost_IsAtMostOneHundredTwentyMicroseconds";
        var start = new ProcessStartInfo
        {
            FileName = "dotnet",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add("test");
        start.ArgumentList.Add(assemblyPath);
        start.ArgumentList.Add("--filter");
        start.ArgumentList.Add(filter);
        start.ArgumentList.Add("--nologo");
        start.ArgumentList.Add("--logger");
        start.ArgumentList.Add("console;verbosity=detailed");
        start.Environment["DOTNET_TieredCompilation"] = "0";

        using Process process = Process.Start(start)
            ?? throw new InvalidOperationException("Failed to start the optimized phosphor probe.");
        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(120_000))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail("Optimized phosphor probe did not finish within 120 seconds.");
        }

        string stdout = stdoutTask.GetAwaiter().GetResult();
        string stderr = stderrTask.GetAwaiter().GetResult();
        TestContext.Out.WriteLine(stdout);
        if (stderr.Length > 0)
        {
            TestContext.Out.WriteLine(stderr);
        }

        Assert.That(process.ExitCode, Is.Zero, stdout + stderr);
    }

    /// <summary>
    /// Times one batch of provides. The sink read keeps the write from being removed.
    /// </summary>
    /// <param name="provider">The phosphor provider under test.</param>
    /// <param name="signal">The reused composite signal.</param>
    /// <param name="pixels">The reused destination.</param>
    /// <param name="count">How many provides to time.</param>
    /// <returns>Elapsed timestamp ticks.</returns>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long TimeBatch(
        IFrameProvider<ICompositeSignal> provider,
        GoldenCompositeSignal signal,
        uint[] pixels,
        int count)
    {
        uint sink = 0;
        long started = Stopwatch.GetTimestamp();
        for (int i = 0; i < count; i++)
        {
            provider.Provide(signal, pixels);
            sink ^= pixels[0] ^ pixels[pixels.Length / 2] ^ pixels[^1];
        }

        long elapsed = Stopwatch.GetTimestamp() - started;
        pixelSink = sink;
        return elapsed;
    }
}