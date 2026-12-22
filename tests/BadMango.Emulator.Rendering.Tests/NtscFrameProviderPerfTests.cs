// <copyright file="NtscFrameProviderPerfTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering.Tests;

using System.Diagnostics;
using System.Runtime.CompilerServices;

using BadMango.Emulator.Devices;

/// <summary>
/// Measures NTSC provide cost against the four-dot and filtered budgets.
/// </summary>
/// <remarks>
/// Under default tiered compilation the timed loop stays in tier-0 code. Each probe re-runs
/// itself in a child process with <c>DOTNET_TieredCompilation=0</c>, matching the phosphor probe.
/// The child warms provide for a quarter second, then reports the median of several batches.
/// The signal is a full 560×192 frame with color burst on every line, which is the decode path.
/// </remarks>
[TestFixture]
public sealed class NtscFrameProviderPerfTests
{
    private const double FourDotBudgetMicroseconds = 400d;

    private const double FilteredBudgetMicroseconds = 1350d;

    private const double FilteredLonePieceBudgetMicroseconds = 1250d;

    private static volatile uint pixelSink;

    /// <summary>
    /// Measures one 560×384 four-dot color provide and enforces the 400 µs budget.
    /// </summary>
    [Test]
    [Category("Perf")]
    [Explicit("Non-CI perf probe for NTSC provide cost.")]
    public void NtscProvide_PerFrameCost_IsAtMostFourHundredMicroseconds() =>
        Measure(
            FrameGoldenHelper.FourDotPlain,
            "ntsc provide cost",
            nameof(NtscProvide_PerFrameCost_IsAtMostFourHundredMicroseconds),
            FourDotBudgetMicroseconds);

    /// <summary>
    /// Measures one 560×384 filtered-YIQ color provide and enforces the filtered budget.
    /// </summary>
    [Test]
    [Category("Perf")]
    [Explicit("Non-CI perf probe for filtered YIQ NTSC provide cost.")]
    public void FilteredYiqProvide_PerFrameCost_StaysWithinTheBudget() =>
        Measure(
            FrameGoldenHelper.FilteredPlain,
            "filtered yiq provide cost",
            nameof(FilteredYiqProvide_PerFrameCost_StaysWithinTheBudget),
            ColorFrame(),
            FilteredBudgetMicroseconds);

    /// <summary>
    /// Measures filtered-YIQ provide on a frame of many lone pieces, the neighbor-check worst case.
    /// </summary>
    [Test]
    [Category("Perf")]
    [Explicit("Non-CI perf probe for filtered YIQ NTSC provide cost with many lone pieces.")]
    public void FilteredYiqProvide_ManyLonePieces_StaysWithinTheBudget() =>
        Measure(
            FrameGoldenHelper.FilteredPlain,
            "filtered yiq many lone pieces provide cost",
            nameof(FilteredYiqProvide_ManyLonePieces_StaysWithinTheBudget),
            LonePieceFrame(),
            FilteredLonePieceBudgetMicroseconds);

    /// <summary>
    /// Times <paramref name="selection"/> or re-runs this probe with tiered compilation off.
    /// </summary>
    /// <param name="selection">The NTSC options under test.</param>
    /// <param name="label">The report prefix.</param>
    /// <param name="testName">The test method the child process runs.</param>
    /// <param name="budgetMicroseconds">The budget for this probe.</param>
    private static void Measure(NtscOptions selection, string label, string testName, double budgetMicroseconds) =>
        Measure(selection, label, testName, ColorFrame(), budgetMicroseconds);

    /// <summary>
    /// Times <paramref name="selection"/> or re-runs this probe with tiered compilation off.
    /// </summary>
    /// <param name="selection">The NTSC options under test.</param>
    /// <param name="label">The report prefix.</param>
    /// <param name="testName">The test method the child process runs.</param>
    /// <param name="signal">The composite signal under test.</param>
    /// <param name="budgetMicroseconds">The budget for this probe.</param>
    private static void Measure(
        NtscOptions selection,
        string label,
        string testName,
        GoldenCompositeSignal signal,
        double budgetMicroseconds)
    {
        if (Environment.GetEnvironmentVariable("DOTNET_TieredCompilation") != "0")
        {
            RunOptimizedProbe(testName);
            return;
        }

        var provider = new NtscFrameProvider(selection);
        VideoFrameGeometry geometry = provider.GetOutputGeometry(signal);
        var pixels = new uint[geometry.Stride * geometry.Height];
        const int batch = 64;
        const int measuredBatches = 11;
        long warmupStart = Stopwatch.GetTimestamp();
        long warmupTicks = Stopwatch.Frequency / 4;
        while (Stopwatch.GetTimestamp() - warmupStart < warmupTicks)
        {
            _ = TimeBatch(provider, signal, pixels, batch);
        }

        var samples = new double[measuredBatches];
        for (int sample = 0; sample < measuredBatches; sample++)
        {
            long ticks = TimeBatch(provider, signal, pixels, batch);
            samples[sample] = ticks * (1_000_000d / Stopwatch.Frequency) / batch;
        }

        Array.Sort(samples);
        double median = samples[measuredBatches / 2];
        string report =
            $"{label}: {median:F2} µs/frame (median of {measuredBatches} optimized batches; min {samples[0]:F2}, max {samples[measuredBatches - 1]:F2}; sink {pixelSink:X8})";
        Console.WriteLine(report);
        TestContext.Out.WriteLine(report);
        Assert.That(median, Is.LessThanOrEqualTo(budgetMicroseconds), report);
    }

    /// <summary>
    /// Re-runs one probe in a child process compiled with tiered compilation off.
    /// </summary>
    /// <param name="testName">The test method to run.</param>
    private static void RunOptimizedProbe(string testName)
    {
        string assemblyPath = typeof(NtscFrameProviderPerfTests).Assembly.Location;
        string filter = "FullyQualifiedName=" + typeof(NtscFrameProviderPerfTests).FullName + "." + testName;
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
            ?? throw new InvalidOperationException("Failed to start the optimized NTSC probe.");
        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(120_000))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail("Optimized NTSC probe did not finish within 120 seconds.");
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
    /// <param name="provider">The NTSC provider under test.</param>
    /// <param name="signal">The reused composite signal.</param>
    /// <param name="pixels">The reused destination.</param>
    /// <param name="count">How many provides to time.</param>
    /// <returns>Elapsed timestamp ticks.</returns>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long TimeBatch(NtscFrameProvider provider, GoldenCompositeSignal signal, uint[] pixels, int count)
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

    private static GoldenCompositeSignal ColorFrame()
    {
        int lines = ScannerAddress.DisplayLines;
        int strideWords = Composite560Signal.WordsPerLine;
        var dots = new ulong[lines * strideWords];
        for (int i = 0; i < dots.Length; i++)
        {
            dots[i] = 0x0123456789ABCDEFUL ^ ((ulong)i * 0x9E3779B97F4A7C15UL);
        }

        var lineFlags = new ScanlineFlags[lines];
        Array.Fill(lineFlags, ScanlineFlags.ColorBurst);
        return new GoldenCompositeSignal(Composite560Signal.ActiveDotsPerLine, lines, strideWords, dots, lineFlags);
    }

    private static GoldenCompositeSignal LonePieceFrame()
    {
        int lines = ScannerAddress.DisplayLines;
        int strideWords = Composite560Signal.WordsPerLine;
        var dots = new ulong[lines * strideWords];
        for (int y = 0; y < lines; y++)
        {
            for (int x = 0; x < Composite560Signal.ActiveDotsPerLine; x += 8)
            {
                int length = 1 + (x & 2);
                for (int bit = 0; bit < length; bit++)
                {
                    int dot = x + bit;
                    dots[(y * strideWords) + (dot >> Composite560Signal.WordShift)] |=
                        1UL << (dot & Composite560Signal.WordMask);
                }
            }
        }

        var lineFlags = new ScanlineFlags[lines];
        Array.Fill(lineFlags, ScanlineFlags.ColorBurst);
        return new GoldenCompositeSignal(Composite560Signal.ActiveDotsPerLine, lines, strideWords, dots, lineFlags);
    }
}