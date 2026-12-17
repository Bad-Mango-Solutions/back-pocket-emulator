// <copyright file="ScannerAddressTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Diagnostics;
using System.Runtime.CompilerServices;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Devices.Interfaces;

using Moq;

/// <summary>
/// Tests scanner-address computation and floating-bus reads.
/// </summary>
[TestFixture]
public sealed class ScannerAddressTests
{
    private static volatile byte readSink;

    /// <summary>
    /// Verifies known scanner-address literals across display modes and blanking regions.
    /// </summary>
    /// <param name="vertical">Vertical line counter.</param>
    /// <param name="horizontal">Horizontal cycle within the line.</param>
    /// <param name="text">Whether text mode is on.</param>
    /// <param name="hires">Whether hi-res mode is on.</param>
    /// <param name="page2">Whether page 2 is selected.</param>
    /// <param name="mixed">Whether mixed mode is on.</param>
    /// <param name="expected">Expected scanner address.</param>
    [TestCase(0, 0, true, false, false, false, 0x0468)]
    [TestCase(0, 24, true, false, false, false, 0x047F)]
    [TestCase(0, 25, true, false, false, false, 0x0400)]
    [TestCase(0, 64, true, false, false, false, 0x0427)]
    [TestCase(8, 25, true, false, false, false, 0x0480)]
    [TestCase(64, 25, true, false, false, false, 0x0428)]
    [TestCase(0, 25, true, false, true, false, 0x0800)]
    [TestCase(0, 25, false, true, false, false, 0x2000)]
    [TestCase(0, 25, false, true, true, false, 0x4000)]
    [TestCase(191, 25, true, false, false, false, 0x07D0)]
    [TestCase(191, 64, false, true, true, true, 0x0BF7)]
    [TestCase(192, 0, true, false, false, false, 0x0460)]
    [TestCase(192, 25, true, false, false, false, 0x0478)]
    [TestCase(192, 25, false, true, false, false, 0x2078)]
    [TestCase(224, 25, false, true, false, true, 0x0678)]
    [TestCase(256, 25, true, false, false, false, 0x07F8)]
    [TestCase(261, 25, true, false, false, false, 0x07F8)]
    [TestCase(261, 64, false, true, false, false, 0x3F9F)]
    public void Compute_KnownModesAndPositions_ReturnsExpectedAddress(
        int vertical,
        int horizontal,
        bool text,
        bool hires,
        bool page2,
        bool mixed,
        int expected)
    {
        DisplaySwitchState switches = DisplaySwitchState.Default
            .With(DisplaySwitch.Text, text)
            .With(DisplaySwitch.HiRes, hires)
            .With(DisplaySwitch.Page2, page2)
            .With(DisplaySwitch.Mixed, mixed);

        ushort address = ScannerAddress.Compute(vertical, horizontal, switches);

        Assert.That(address, Is.EqualTo((ushort)expected));
    }

    /// <summary>
    /// The displayed-fetch address matches <see cref="ScannerAddress.Compute"/> at every picture cycle.
    /// </summary>
    [Test]
    public void ComputeFetch_MatchesCompute_ForEveryDisplayedFetch()
    {
        DisplaySwitchState[] states =
        [
            DisplaySwitchState.Default,
            DisplaySwitchState.Default.With(DisplaySwitch.Page2, true),
            DisplaySwitchState.Default.With(DisplaySwitch.Text, false).With(DisplaySwitch.HiRes, true),
            DisplaySwitchState.Default.With(DisplaySwitch.Text, false).With(DisplaySwitch.HiRes, true).With(DisplaySwitch.Page2, true),
            DisplaySwitchState.Default.With(DisplaySwitch.Text, false).With(DisplaySwitch.HiRes, true).With(DisplaySwitch.Mixed, true),
            DisplaySwitchState.Default.With(DisplaySwitch.Text, false).With(DisplaySwitch.HiRes, true).With(DisplaySwitch.Page2, true).With(DisplaySwitch.Store80, true),
            DisplaySwitchState.Default.With(DisplaySwitch.Text, false).With(DisplaySwitch.Page2, true),
        ];

        foreach (DisplaySwitchState switches in states)
        {
            for (int y = 0; y < ScannerAddress.DisplayLines; y++)
            {
                for (int column = 0; column < ScannerAddress.FetchesPerLine; column++)
                {
                    ushort fast = ScannerAddress.ComputeFetch(y, column, switches);
                    ushort slow = ScannerAddress.Compute(y, ScannerAddress.HorizontalBlankCycles + column, switches);
                    if (fast != slow)
                    {
                        Assert.Fail($"y={y} column={column} bits={switches.Bits:X4} fast={fast:X4} slow={slow:X4}");
                    }
                }
            }
        }
    }

    /// <summary>
    /// Verifies floating-bus reads return the byte at the scanner-computed address.
    /// </summary>
    [Test]
    public void FloatingBusRead_UsesComputedAddress()
    {
        var ram = new byte[65536];
        for (int i = 0; i < ram.Length; i++)
        {
            ram[i] = (byte)(i ^ 0x5A);
        }

        var scheduler = new Mock<IScheduler>();
        scheduler.SetupGet(s => s.Now).Returns(0ul);

        var context = new Mock<IEventContext>();
        context.SetupGet(c => c.Scheduler).Returns(scheduler.Object);
        context.SetupGet(c => c.Bus).Returns(Mock.Of<IMemoryBus>());
        context.Setup(c => c.GetComponent<IMainMemoryProvider>()).Returns(new FakeMainMemoryProvider(ram));

        var video = new VideoDevice();
        video.Initialize(context.Object);

        const ulong cycle = 25ul;
        ushort address = ScannerAddress.Compute(0, 25, DisplaySwitchState.Default);
        byte value = video.ReadFloatingBus(cycle);

        Assert.That(value, Is.EqualTo(ram[address]));
    }

    /// <summary>
    /// Verifies power-on is the top displayed line and the first VBlank is the first blanking line.
    /// </summary>
    [Test]
    public void FloatingBusRead_PowerOnAndVBlank_UseDisplayRelativeLines()
    {
        var ram = new byte[65536];
        ram[0x0468] = 0x11;
        ram[0x0400] = 0x22;
        ram[0x0460] = 0x33;

        var video = CreateVideo(ram);
        ulong vblank = VideoDevice.CyclesPerFrame - VideoDevice.VBlankDurationCycles;

        Assert.Multiple(() =>
        {
            Assert.That(video.GetFrameStartCycle(), Is.EqualTo(-(long)VideoDevice.VBlankDurationCycles));
            Assert.That(video.ReadFloatingBus(0), Is.EqualTo(0x11));
            Assert.That(video.ReadFloatingBus(25), Is.EqualTo(0x22));
            Assert.That(video.ReadFloatingBus(vblank), Is.EqualTo(0x33));
        });
    }

    /// <summary>
    /// Verifies a cycle before the recorded frame start keeps the scanner phase.
    /// </summary>
    [Test]
    public void FloatingBusRead_BeforeFrameStart_FoldsIntoTheFrame()
    {
        var ram = new byte[65536];
        var video = CreateVideo(ram);
        video.CaptureAndPublishForTest(VideoDevice.CyclesPerFrame);

        ulong before = VideoDevice.CyclesPerFrame - 1;
        int folded = (int)(VideoDevice.CyclesPerFrame - 1);
        int cycleLine = folded / ScannerAddress.CyclesPerLine;
        int horizontal = folded % ScannerAddress.CyclesPerLine;
        int vertical = (cycleLine + ScannerAddress.DisplayLines) % ScannerAddress.LinesPerFrame;
        ushort foldedAddress = ScannerAddress.Compute(vertical, horizontal, DisplaySwitchState.Default);
        ushort blankingAddress = ScannerAddress.Compute(ScannerAddress.DisplayLines, 0, DisplaySwitchState.Default);
        ram[foldedAddress] = 0x5C;
        ram[blankingAddress] = 0x00;

        Assert.That(video.ReadFloatingBus(before), Is.EqualTo(0x5C));
    }

    /// <summary>
    /// Verifies 80STORE and PAGE2 read auxiliary text memory, and HIRES extends that to hi-res page 1.
    /// </summary>
    [Test]
    public void FloatingBusRead_80StorePage2_ReadsAuxiliaryDisplayMemory()
    {
        var main = new byte[65536];
        var aux = new byte[65536];
        main[0x0400] = 0x10;
        aux[0x0400] = 0xA4;
        main[0x2000] = 0x20;
        aux[0x2000] = 0xB2;

        var extended = new Extended80ColumnDevice();
        extended.AuxiliaryRam[0x0400] = aux[0x0400];
        extended.AuxiliaryRam[0x2000] = aux[0x2000];

        var video = CreateVideo(main, extended);
        video.Record(DisplaySwitch.Store80, true);
        video.SetPage2(true);

        byte text = video.ReadFloatingBus(25);
        video.Record(DisplaySwitch.Text, false);
        video.SetHiRes(true);
        byte hires = video.ReadFloatingBus(25);
        video.SetHiRes(false);
        byte lores = video.ReadFloatingBus(25);

        Assert.Multiple(() =>
        {
            Assert.That(text, Is.EqualTo(0xA4));
            Assert.That(hires, Is.EqualTo(0xB2));
            Assert.That(lores, Is.EqualTo(0xA4));
        });
    }

    /// <summary>
    /// Verifies a missing physical RAM provider does not read the mapped bus.
    /// </summary>
    [Test]
    public void FloatingBusRead_WithoutPhysicalRam_DoesNotFollowTheBusMap()
    {
        var bus = new Mock<IMemoryBus>();
        bus.Setup(b => b.Read8(It.IsAny<BusAccess>())).Returns(0x11);

        var scheduler = new Mock<IScheduler>();
        scheduler.SetupGet(s => s.Now).Returns(0ul);
        var context = new Mock<IEventContext>();
        context.SetupGet(c => c.Scheduler).Returns(scheduler.Object);
        context.SetupGet(c => c.Bus).Returns(bus.Object);
        context.Setup(c => c.GetComponent<IMainMemoryProvider>()).Returns((IMainMemoryProvider?)null);
        context.Setup(c => c.GetComponent<IExtended80ColumnDevice>()).Returns((IExtended80ColumnDevice?)null);

        var video = new VideoDevice();
        video.Initialize(context.Object);

        Assert.That(video.ReadFloatingBus(25), Is.EqualTo(FloatingBus.DefaultValue));
        bus.Verify(b => b.Read8(It.IsAny<BusAccess>()), Times.Never);
    }

    /// <summary>
    /// Verifies a floating-bus read allocates nothing after warm-up.
    /// </summary>
    [Test]
    public void FloatingBusRead_AllocatesZeroBytes_For1000IterationsAfterWarmup()
    {
        var ram = new byte[65536];
        var video = CreateVideo(ram);
        for (int i = 0; i < 128; i++)
        {
            _ = video.ReadFloatingBus((ulong)i);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            _ = video.ReadFloatingBus((ulong)i);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.That(allocated, Is.Zero);
    }

    /// <summary>
    /// Measures a floating-bus read and enforces the 20 ns budget in the perf category.
    /// </summary>
    /// <remarks>
    /// Under default tiered compilation the timed loop stays in tier-0 code. This probe re-runs
    /// itself in a child process with <c>DOTNET_TieredCompilation=0</c>, matching the 4a switch-log
    /// and 4b capture probes. The child warms the core for a quarter second, then reports the
    /// median of several batches.
    /// </remarks>
    [Test]
    [Category("Perf")]
    [Explicit("Non-CI perf probe for floating-bus read cost.")]
    public void FloatingBusRead_PerReadCost_IsAtMostTwentyNanoseconds()
    {
        if (Environment.GetEnvironmentVariable("DOTNET_TieredCompilation") != "0")
        {
            RunOptimizedProbe();
            return;
        }

        var ram = new byte[65536];
        var video = CreateVideo(ram);
        const int batch = 4096;
        const int measuredBatches = 11;

        long warmupStart = Stopwatch.GetTimestamp();
        long warmupTicks = Stopwatch.Frequency / 4;
        while (Stopwatch.GetTimestamp() - warmupStart < warmupTicks)
        {
            _ = TimeReadBatch(video, batch);
        }

        var samples = new double[measuredBatches];
        for (int call = 0; call < measuredBatches; call++)
        {
            long ticks = TimeReadBatch(video, batch);
            samples[call] = ticks * (1_000_000_000d / Stopwatch.Frequency) / batch;
        }

        Array.Sort(samples);
        double median = samples[measuredBatches / 2];
        string report =
            $"Floating-bus cost: {median:F2} ns/read (median of {measuredBatches} optimized batches; min {samples[0]:F2}, max {samples[measuredBatches - 1]:F2}; sink {readSink:X2})";
        Console.WriteLine(report);
        TestContext.Out.WriteLine(report);
        Assert.That(median, Is.LessThanOrEqualTo(20d));
    }

    /// <summary>
    /// Re-runs this probe in a child process compiled with tiered compilation off.
    /// </summary>
    private static void RunOptimizedProbe()
    {
        string assemblyPath = typeof(ScannerAddressTests).Assembly.Location;
        const string filter =
            "FullyQualifiedName=BadMango.Emulator.Devices.Tests.ScannerAddressTests.FloatingBusRead_PerReadCost_IsAtMostTwentyNanoseconds";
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
            ?? throw new InvalidOperationException("Failed to start the optimized floating-bus probe.");
        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(120_000))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail("Optimized floating-bus probe did not finish within 120 seconds.");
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
    /// Times one batch of <see cref="VideoDevice.ReadFloatingBus"/> calls.
    /// </summary>
    /// <param name="video">The device under test.</param>
    /// <param name="count">How many reads to time.</param>
    /// <returns>Elapsed timestamp ticks.</returns>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long TimeReadBatch(VideoDevice video, int count)
    {
        byte sink = 0;
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < count; i++)
        {
            sink ^= video.ReadFloatingBus((ulong)i);
        }

        long elapsed = Stopwatch.GetTimestamp() - start;
        readSink = sink;
        return elapsed;
    }

    private static VideoDevice CreateVideo(byte[] ram, IExtended80ColumnDevice? extended = null)
    {
        var scheduler = new Mock<IScheduler>();
        scheduler.SetupGet(s => s.Now).Returns(0ul);

        var context = new Mock<IEventContext>();
        context.SetupGet(c => c.Scheduler).Returns(scheduler.Object);
        context.SetupGet(c => c.Bus).Returns(Mock.Of<IMemoryBus>());
        context.Setup(c => c.GetComponent<IMainMemoryProvider>()).Returns(new FakeMainMemoryProvider(ram));
        context.Setup(c => c.GetComponent<IExtended80ColumnDevice>()).Returns(extended);

        var video = new VideoDevice();
        video.Initialize(context.Object);
        return video;
    }

    private sealed class FakeMainMemoryProvider(byte[] memory) : IMainMemoryProvider
    {
        public ReadOnlyMemory<byte> MainRam => memory;

        public byte ReadMainRam(ushort address) => memory[address];
    }
}