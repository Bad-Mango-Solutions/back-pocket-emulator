// <copyright file="NtscEndToEndPerfTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Diagnostics;
using System.Runtime.CompilerServices;

using BadMango.Emulator.Devices;
using BadMango.Emulator.Rendering;

/// <summary>
/// Measures scan plus composite signal plus NTSC provide against the §13 end-to-end budgets.
/// </summary>
/// <remarks>
/// Under default tiered compilation the timed loop stays in tier-0 code. This probe re-runs
/// itself in a child process with <c>DOTNET_TieredCompilation=0</c>. The child warms every
/// mode, then reports the median of several batches. Text modes are burst-off. Hi-res and
/// double hi-res are burst-on, so the NTSC window runs for the whole picture.
/// </remarks>
[TestFixture]
public sealed class NtscEndToEndPerfTests
{
    private static volatile uint pixelSink;

    /// <summary>
    /// Enforces Text40 ≤ 182 µs, Text80 ≤ 243 µs, HiRes ≤ 900 µs, and double hi-res ≤ 950 µs.
    /// </summary>
    [Test]
    [Category("Perf")]
    [Explicit("Non-CI perf probe for scan, signal, and NTSC provide.")]
    public void ScanSignalProvide_PerFrameCost_StaysWithinTheEndToEndBudgets()
    {
        if (Environment.GetEnvironmentVariable("DOTNET_TieredCompilation") != "0")
        {
            RunOptimizedProbe();
            return;
        }

        ModeProbe[] modes = CreateModes();
        var scanner = new Pocket2VideoScanner();
        var output = new Composite560Out();
        var scan = new ScanFrame();
        var signal = new Composite560Signal();
        var provider = new NtscFrameProvider();
        VideoFrameGeometry geometry = provider.GetOutputGeometry(signal);
        var pixels = new uint[geometry.Stride * geometry.Height];
        const int batch = 64;
        const int measuredBatches = 11;

        long warmupStart = Stopwatch.GetTimestamp();
        long warmupTicks = Stopwatch.Frequency / 4;
        while (Stopwatch.GetTimestamp() - warmupStart < warmupTicks)
        {
            for (int index = 0; index < modes.Length; index++)
            {
                _ = TimeBatch(scanner, output, provider, modes[index].Frame, scan, signal, pixels, batch);
            }
        }

        for (int index = 0; index < modes.Length; index++)
        {
            scanner.Scan(modes[index].Frame, scan);
            Assert.That(scan.Line(0)[0].Mode, Is.EqualTo(modes[index].Mode), modes[index].Name);
            ScanlineFlags line0Flags = modes[index].Mode is ScanMode.Text40 or ScanMode.Text80
                ? ScanlineFlags.Text
                : ScanlineFlags.ColorBurst;
            Assert.That(scan.LineFlags[0], Is.EqualTo(line0Flags), modes[index].Name);
        }

        var reports = new string[modes.Length];
        var medians = new double[modes.Length];
        for (int index = 0; index < modes.Length; index++)
        {
            var samples = new double[measuredBatches];
            for (int sample = 0; sample < measuredBatches; sample++)
            {
                long ticks = TimeBatch(scanner, output, provider, modes[index].Frame, scan, signal, pixels, batch);
                samples[sample] = ticks * (1_000_000d / Stopwatch.Frequency) / batch;
            }

            Array.Sort(samples);
            medians[index] = samples[measuredBatches / 2];
            reports[index] =
                $"{modes[index].Name} end-to-end cost: {medians[index]:F2} µs/frame (budget {modes[index].BudgetMicroseconds:F0}; median of {measuredBatches} optimized batches; min {samples[0]:F2}, max {samples[measuredBatches - 1]:F2}; sink {pixelSink:X8})";
            Console.WriteLine(reports[index]);
            TestContext.Out.WriteLine(reports[index]);
        }

        Assert.Multiple(() =>
        {
            for (int index = 0; index < modes.Length; index++)
            {
                Assert.That(medians[index], Is.LessThanOrEqualTo(modes[index].BudgetMicroseconds), reports[index]);
            }
        });
    }

    /// <summary>
    /// Re-runs this probe in a child process compiled with tiered compilation off.
    /// </summary>
    private static void RunOptimizedProbe()
    {
        string assemblyPath = typeof(NtscEndToEndPerfTests).Assembly.Location;
        const string filter =
            "FullyQualifiedName=BadMango.Emulator.Devices.Tests.NtscEndToEndPerfTests.ScanSignalProvide_PerFrameCost_StaysWithinTheEndToEndBudgets";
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
            ?? throw new InvalidOperationException("Failed to start the optimized end-to-end probe.");
        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(180_000))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail("Optimized end-to-end probe did not finish within 180 seconds.");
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
    /// Times one batch of scan, signal, and provide. The sink read keeps the write from being removed.
    /// </summary>
    /// <param name="scanner">The scanner under test.</param>
    /// <param name="output">The composite generator under test.</param>
    /// <param name="provider">The NTSC provider under test.</param>
    /// <param name="frame">The captured frame for this mode.</param>
    /// <param name="scan">The reused scan buffer.</param>
    /// <param name="signal">The reused signal.</param>
    /// <param name="pixels">The reused destination.</param>
    /// <param name="count">How many frames to time.</param>
    /// <returns>Elapsed timestamp ticks.</returns>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long TimeBatch(
        Pocket2VideoScanner scanner,
        Composite560Out output,
        NtscFrameProvider provider,
        CapturedFrame<Pocket2CapturedState> frame,
        ScanFrame scan,
        Composite560Signal signal,
        uint[] pixels,
        int count)
    {
        uint sink = 0;
        long started = Stopwatch.GetTimestamp();
        for (int i = 0; i < count; i++)
        {
            scanner.Scan(frame, scan);
            output.GenerateSignal(scan, signal);
            provider.Provide(signal, pixels);
            sink ^= pixels[0] ^ pixels[pixels.Length / 2] ^ pixels[^1];
        }

        long elapsed = Stopwatch.GetTimestamp() - started;
        pixelSink = sink;
        return elapsed;
    }

    private static ModeProbe[] CreateModes() =>
    [
        new ModeProbe(
            "Text40",
            ScanMode.Text40,
            182d,
            CreateFrame(DisplaySwitchState.Default, hasAux: false)),
        new ModeProbe(
            "Text80",
            ScanMode.Text80,
            243d,
            CreateFrame(DisplaySwitchState.Default.With(DisplaySwitch.Col80, true), hasAux: true)),
        new ModeProbe(
            "HiRes",
            ScanMode.HiRes,
            900d,
            CreateFrame(
                DisplaySwitchState.Default.With(DisplaySwitch.Text, false).With(DisplaySwitch.HiRes, true),
                hasAux: false)),
        new ModeProbe(
            "DHR",
            ScanMode.DoubleHiRes,
            950d,
            CreateFrame(
                DisplaySwitchState.Default
                    .With(DisplaySwitch.Text, false)
                    .With(DisplaySwitch.HiRes, true)
                    .With(DisplaySwitch.Col80, true),
                hasAux: true)),
    ];

    private static CapturedFrame<Pocket2CapturedState> CreateFrame(DisplaySwitchState start, bool hasAux)
    {
        var slot = new DisplaySwitchLogSlot(1);
        slot.Reset(start);
        slot.CapturedState.HasAux = hasAux;
        Span<byte> main = slot.CapturedState.MainBuffer;
        for (int i = 0; i < main.Length; i++)
        {
            main[i] = (byte)((i * 17) + 3);
        }

        if (hasAux)
        {
            Span<byte> aux = slot.CapturedState.AuxBuffer;
            for (int i = 0; i < aux.Length; i++)
            {
                aux[i] = (byte)(main[i] ^ 0x5A);
            }
        }

        DefaultCharacterRom.RomData.CopyTo(slot.CapturedState.GlyphBuffer);
        return new CapturedFrame<Pocket2CapturedState>(
            1,
            1,
            0,
            slot.CapturedState,
            slot.Events,
            0,
            false);
    }

    private readonly record struct ModeProbe(
        string Name,
        ScanMode Mode,
        double BudgetMicroseconds,
        CapturedFrame<Pocket2CapturedState> Frame);
}