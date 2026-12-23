// <copyright file="DisplaySwitchLogRecordingTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Interfaces.Signaling;

using Moq;
using Serilog;
using Serilog.Core;
using Serilog.Events;

/// <summary>
/// Tests switch-log recording and ownership across video-related devices.
/// </summary>
[TestFixture]
public sealed class DisplaySwitchLogRecordingTests
{
    /// <summary>
    /// Verifies video-owned switches append one event per actual state change with frame-relative cycles.
    /// </summary>
    [Test]
    public void VideoSwitches_RecordOneEventPerActualChange_WithExpectedCycles()
    {
        var fixture = SwitchLogFixture.Create();
        fixture.RegisterVideoHandlers();

        fixture.AdvanceTo(10);
        fixture.Read(0x50);
        fixture.AdvanceTo(15);
        fixture.Read(0x50);
        fixture.AdvanceTo(22);
        fixture.Read(0x53);
        fixture.AdvanceTo(25);
        fixture.Read(0x55);
        fixture.AdvanceTo(27);
        fixture.Read(0x57);

        var events = fixture.BackLog();
        Assert.Multiple(() =>
        {
            Assert.That(events, Has.Length.EqualTo(4));
            Assert.That(events[0], Is.EqualTo(new DisplaySwitchEvent(FromPowerOn(10), DisplaySwitch.Text, false)));
            Assert.That(events[1], Is.EqualTo(new DisplaySwitchEvent(FromPowerOn(22), DisplaySwitch.Mixed, true)));
            Assert.That(events[2], Is.EqualTo(new DisplaySwitchEvent(FromPowerOn(25), DisplaySwitch.Page2, true)));
            Assert.That(events[3], Is.EqualTo(new DisplaySwitchEvent(FromPowerOn(27), DisplaySwitch.HiRes, true)));
        });
    }

    /// <summary>
    /// Verifies 80STORE changes are logged by <see cref="Extended80ColumnDevice"/> only on actual writes.
    /// </summary>
    [Test]
    public void Extended80Store_Writes_RecordOnlyActualChanges()
    {
        var fixture = SwitchLogFixture.Create();
        fixture.RegisterExtendedHandlers();

        fixture.AdvanceTo(7);
        fixture.Write(0x01);
        fixture.AdvanceTo(8);
        fixture.Write(0x01);
        fixture.AdvanceTo(19);
        fixture.Write(0x00);
        fixture.AdvanceTo(20);
        fixture.Write(0x00);

        var events = fixture.BackLog();
        Assert.Multiple(() =>
        {
            Assert.That(events, Has.Length.EqualTo(2));
            Assert.That(events[0], Is.EqualTo(new DisplaySwitchEvent(FromPowerOn(7), DisplaySwitch.Store80, true)));
            Assert.That(events[1], Is.EqualTo(new DisplaySwitchEvent(FromPowerOn(19), DisplaySwitch.Store80, false)));
        });
    }

    /// <summary>
    /// Verifies 80COL changes are logged by <see cref="Extended80ColumnDevice"/> only on actual writes.
    /// </summary>
    [Test]
    public void Extended80Col_Writes_RecordOnlyActualChanges()
    {
        var fixture = SwitchLogFixture.Create();
        fixture.RegisterExtendedHandlers();

        fixture.AdvanceTo(5);
        fixture.Write(0x0D);
        fixture.AdvanceTo(6);
        fixture.Write(0x0D);
        fixture.AdvanceTo(18);
        fixture.Write(0x0C);
        fixture.AdvanceTo(19);
        fixture.Write(0x0C);

        var events = fixture.BackLog();
        Assert.Multiple(() =>
        {
            Assert.That(events, Has.Length.EqualTo(2));
            Assert.That(events[0], Is.EqualTo(new DisplaySwitchEvent(FromPowerOn(5), DisplaySwitch.Col80, true)));
            Assert.That(events[1], Is.EqualTo(new DisplaySwitchEvent(FromPowerOn(18), DisplaySwitch.Col80, false)));
        });
    }

    /// <summary>
    /// Verifies AN3 changes log <see cref="DisplaySwitch.DoubleHiRes"/> for both reads and writes.
    /// </summary>
    [Test]
    public void Annunciator3_ReadsAndWrites_RecordDoubleHiResWithHardwareSemantics()
    {
        var fixture = SwitchLogFixture.Create();
        fixture.RegisterVideoHandlers();

        fixture.AdvanceTo(4);
        fixture.Read(0x5F);
        fixture.AdvanceTo(9);
        fixture.Read(0x5E);
        fixture.AdvanceTo(12);
        fixture.Write(0x5F);
        fixture.AdvanceTo(13);
        fixture.Write(0x5E);

        var events = fixture.BackLog();
        Assert.Multiple(() =>
        {
            Assert.That(events, Has.Length.EqualTo(4));
            Assert.That(events[0], Is.EqualTo(new DisplaySwitchEvent(FromPowerOn(4), DisplaySwitch.DoubleHiRes, false)));
            Assert.That(events[1], Is.EqualTo(new DisplaySwitchEvent(FromPowerOn(9), DisplaySwitch.DoubleHiRes, true)));
            Assert.That(events[2], Is.EqualTo(new DisplaySwitchEvent(FromPowerOn(12), DisplaySwitch.DoubleHiRes, false)));
            Assert.That(events[3], Is.EqualTo(new DisplaySwitchEvent(FromPowerOn(13), DisplaySwitch.DoubleHiRes, true)));
        });
    }

    /// <summary>
    /// Verifies character-device owned display switches are logged only when state changes.
    /// </summary>
    [Test]
    public void CharacterSwitches_RecordOnlyActualChanges()
    {
        var fixture = SwitchLogFixture.Create();
        fixture.RegisterCharacterHandlers();

        fixture.AdvanceTo(3);
        fixture.Write(0x0F);
        fixture.Write(0x0F);
        fixture.AdvanceTo(4);
        fixture.Write(0x47);
        fixture.Write(0x47);
        fixture.AdvanceTo(5);
        fixture.Write(0x48);
        fixture.Write(0x48);
        fixture.AdvanceTo(6);
        fixture.Write(0x4B);
        fixture.Write(0x4B);
        fixture.AdvanceTo(7);
        fixture.Write(0x4D);
        fixture.Write(0x4D);

        var events = fixture.BackLog();
        Assert.Multiple(() =>
        {
            Assert.That(events, Has.Length.EqualTo(5));
            Assert.That(events[0], Is.EqualTo(new DisplaySwitchEvent(FromPowerOn(3), DisplaySwitch.AltCharSet, true)));
            Assert.That(events[1], Is.EqualTo(new DisplaySwitchEvent(FromPowerOn(4), DisplaySwitch.NoFlash1, true)));
            Assert.That(events[2], Is.EqualTo(new DisplaySwitchEvent(FromPowerOn(5), DisplaySwitch.NoFlash2, false)));
            Assert.That(events[3], Is.EqualTo(new DisplaySwitchEvent(FromPowerOn(6), DisplaySwitch.AltGlyph1, true)));
            Assert.That(events[4], Is.EqualTo(new DisplaySwitchEvent(FromPowerOn(7), DisplaySwitch.AltGlyph2, true)));
        });
    }

    /// <summary>
    /// Verifies reset paths append cycle-stamped switch events only when those resets change state.
    /// </summary>
    [Test]
    public void ResetPathMethods_RecordChangesAtResetCycle()
    {
        var fixture = SwitchLogFixture.Create();
        fixture.RegisterVideoHandlers();
        fixture.RegisterExtendedHandlers();
        fixture.RegisterCharacterHandlers();

        fixture.Write(0x55);
        fixture.Write(0x57);
        fixture.Write(0x5F);
        fixture.Write(0x0D);
        fixture.Write(0x01);
        fixture.Write(0x0F);

        int before = fixture.Video.GetBackSwitchLogSlot().Count;
        const ulong resetCycle = 1234;
        fixture.Video.OnResetAsserted(new Cycle(resetCycle));
        fixture.Extended.OnResetAsserted(new Cycle(resetCycle));
        fixture.Character.OnResetAsserted(new Cycle(resetCycle));

        fixture.Video.OnResetReleased(new Cycle(1500));
        fixture.Extended.OnResetReleased(new Cycle(1500));
        fixture.Character.OnResetReleased(new Cycle(1500));

        fixture.AdvanceTo(2000);
        fixture.Video.Reset();
        fixture.Extended.Reset();
        fixture.Character.Reset();

        DisplaySwitchEvent[] after = fixture.BackLog()[before..];
        Assert.That(after.Any(e => e.CycleInFrame == FromPowerOn(resetCycle) && e.Switch == DisplaySwitch.Page2 && !e.Value), Is.True);
        Assert.That(after.Any(e => e.CycleInFrame == FromPowerOn(resetCycle) && e.Switch == DisplaySwitch.HiRes && !e.Value), Is.True);
        Assert.That(after.Any(e => e.CycleInFrame == FromPowerOn(resetCycle) && e.Switch == DisplaySwitch.DoubleHiRes && e.Value), Is.True);
        Assert.That(after.Any(e => e.CycleInFrame == FromPowerOn(resetCycle) && e.Switch == DisplaySwitch.Col80 && !e.Value), Is.True);
        Assert.That(after.Any(e => e.CycleInFrame == FromPowerOn(resetCycle) && e.Switch == DisplaySwitch.AltCharSet && !e.Value), Is.True);
        Assert.That(after.Any(e => e.CycleInFrame == FromPowerOn(1500) && e.Switch == DisplaySwitch.Store80 && !e.Value), Is.True);
        Assert.That(after.Any(e => e.CycleInFrame == FromPowerOn(2000) && e.Switch == DisplaySwitch.Store80 && !e.Value), Is.False);
    }

    /// <summary>
    /// Verifies overflow behavior flags the slot, increments the counter, and logs the first overflow.
    /// </summary>
    [Test]
    public void Overflow_SetsFlag_IncrementsCounter_AndLogsOnce()
    {
        var sink = new ListSink();
        using Logger logger = new LoggerConfiguration().MinimumLevel.Debug().WriteTo.Sink(sink).CreateLogger();
        var fixture = SwitchLogFixture.Create(logger);

        for (int i = 0; i < VideoDevice.SwitchLogCapacity; i++)
        {
            fixture.Video.Record(DisplaySwitch.Text, (i & 1) == 0);
        }

        fixture.Video.Record(DisplaySwitch.Text, true);
        fixture.Video.Record(DisplaySwitch.Text, false);

        Assert.Multiple(() =>
        {
            Assert.That(fixture.Video.GetBackSwitchLogSlot().Count, Is.EqualTo(VideoDevice.SwitchLogCapacity));
            Assert.That(fixture.Video.GetBackSwitchLogSlot().LogOverflowed, Is.True);
            Assert.That(fixture.Video.GetSwitchLogOverflows(), Is.EqualTo(1));
            Assert.That(sink.ErrorCount, Is.EqualTo(1));
        });
    }

    /// <summary>
    /// Repeated frame overflows inside five seconds log only the first one. The next report waits
    /// until the interval elapses, and the counter still increments for each suppressed overflow.
    /// </summary>
    [Test]
    public void Overflow_WithinFiveSeconds_LogsOnce_ThenSummarizes()
    {
        long now = 1_000;
        var sink = new ListSink();
        using Logger logger = new LoggerConfiguration().MinimumLevel.Debug().WriteTo.Sink(sink).CreateLogger();
        var fixture = SwitchLogFixture.Create(logger, () => now);

        OverflowBackSlot(fixture);
        OverflowBackSlot(fixture);
        Assert.That(sink.ErrorCount, Is.EqualTo(1));

        now += 4_999;
        OverflowBackSlot(fixture);
        Assert.Multiple(() =>
        {
            Assert.That(sink.ErrorCount, Is.EqualTo(1));
            Assert.That(fixture.Video.GetSwitchLogOverflows(), Is.EqualTo(3));
        });

        now += 1;
        OverflowBackSlot(fixture);
        Assert.Multiple(() =>
        {
            Assert.That(sink.ErrorCount, Is.EqualTo(2));
            Assert.That(fixture.Video.GetSwitchLogOverflows(), Is.EqualTo(4));
        });
    }

    /// <summary>
    /// Power-on <see cref="DisplaySwitchLogSlot.StartSwitches"/> matches AN3 off: DoubleHiRes is set,
    /// along with TEXT, NOFLASH2, and the RGB mode-register bits.
    /// </summary>
    [Test]
    public void PowerOn_StartSwitches_IncludeDoubleHiRes()
    {
        var fixture = SwitchLogFixture.Create();
        const ushort expected =
            (ushort)((1 << (int)DisplaySwitch.Text)
                | (1 << (int)DisplaySwitch.NoFlash2)
                | (1 << (int)DisplaySwitch.DoubleHiRes)
                | (1 << (int)DisplaySwitch.RgbMode0)
                | (1 << (int)DisplaySwitch.RgbMode1));
        DisplaySwitchState start = fixture.Video.GetBackSwitchLogSlot().StartSwitches;

        Assert.Multiple(() =>
        {
            Assert.That(start.Bits, Is.EqualTo(expected));
            Assert.That(DisplaySwitchState.Default.Bits, Is.EqualTo(expected));
            Assert.That(start[DisplaySwitch.Text], Is.True);
            Assert.That(start[DisplaySwitch.Mixed], Is.False);
            Assert.That(start[DisplaySwitch.Page2], Is.False);
            Assert.That(start[DisplaySwitch.HiRes], Is.False);
            Assert.That(start[DisplaySwitch.Col80], Is.False);
            Assert.That(start[DisplaySwitch.Store80], Is.False);
            Assert.That(start[DisplaySwitch.DoubleHiRes], Is.True);
            Assert.That(start[DisplaySwitch.AltCharSet], Is.False);
            Assert.That(start[DisplaySwitch.NoFlash1], Is.False);
            Assert.That(start[DisplaySwitch.NoFlash2], Is.True);
            Assert.That(start[DisplaySwitch.AltGlyph1], Is.False);
            Assert.That(start[DisplaySwitch.AltGlyph2], Is.False);
            Assert.That(start[DisplaySwitch.RgbMode0], Is.True);
            Assert.That(start[DisplaySwitch.RgbMode1], Is.True);
        });
    }

    /// <summary>
    /// A reset that leaves every logged switch where it already is records no events.
    /// </summary>
    [Test]
    public void Reset_WhenNoSwitchChanges_RecordsZeroEvents()
    {
        var fixture = SwitchLogFixture.Create();

        fixture.Video.Reset();
        fixture.Extended.Reset();
        fixture.Character.Reset();
        fixture.Video.OnResetAsserted(new Cycle(10));
        fixture.Extended.OnResetAsserted(new Cycle(10));
        fixture.Character.OnResetAsserted(new Cycle(10));
        fixture.Video.OnResetReleased(new Cycle(20));
        fixture.Extended.OnResetReleased(new Cycle(20));
        fixture.Character.OnResetReleased(new Cycle(20));

        Assert.That(fixture.BackLog(), Is.Empty);
    }

    /// <summary>
    /// A VBlank start advances <c>frameStartCycle</c>, so a later record is stamped from that cycle.
    /// </summary>
    [Test]
    public void VBlank_AdvancesFrameStartCycle_ForLaterCycleInFrame()
    {
        var fixture = SwitchLogFixture.Create();
        ulong vblankAt = VideoDevice.CyclesPerFrame - VideoDevice.VBlankDurationCycles;
        Assert.That(fixture.Video.GetFrameStartCycle(), Is.EqualTo(-(long)VideoDevice.VBlankDurationCycles));

        fixture.AdvanceTo(vblankAt + 40);
        fixture.Video.Record(DisplaySwitch.Mixed, true);

        DisplaySwitchEvent[] events = fixture.BackLog();
        Assert.Multiple(() =>
        {
            Assert.That(fixture.Video.GetFrameStartCycle(), Is.EqualTo((long)vblankAt));
            Assert.That(events, Has.Length.EqualTo(1));
            Assert.That(events[0], Is.EqualTo(new DisplaySwitchEvent(40, DisplaySwitch.Mixed, true)));
        });
    }

    /// <summary>
    /// VBlank clears the overflow flag when it opens the next frame window.
    /// </summary>
    [Test]
    public void VBlank_ClearsLogOverflowed()
    {
        var fixture = SwitchLogFixture.Create();
        OverflowBackSlot(fixture);
        Assert.That(fixture.Video.GetBackSwitchLogSlot().LogOverflowed, Is.True);

        ulong vblankAt = VideoDevice.CyclesPerFrame - VideoDevice.VBlankDurationCycles;
        fixture.AdvanceTo(vblankAt);

        Assert.Multiple(() =>
        {
            Assert.That(fixture.Video.GetBackSwitchLogSlot().LogOverflowed, Is.False);
            Assert.That(fixture.Video.GetBackSwitchLogSlot().Count, Is.Zero);
        });
    }

    /// <summary>
    /// An overflowed frame records the end switch state and the first dropped cycle.
    /// Later drops keep that cycle, reuse clears both, and a frame that did not overflow stays clear.
    /// </summary>
    [Test]
    public void Overflow_RecordsEndStateAndFirstDroppedCycle_AndResetClearsBoth()
    {
        var fixture = SwitchLogFixture.Create();
        for (int i = 0; i < VideoDevice.SwitchLogCapacity; i++)
        {
            fixture.Video.RecordAt(DisplaySwitch.Text, (i & 1) == 0, (ulong)i);
        }

        const ulong droppedAt = 100_000;
        fixture.Video.RecordAt(DisplaySwitch.Mixed, true, droppedAt);
        uint firstDropped = FromPowerOn(droppedAt);
        fixture.Video.RecordAt(DisplaySwitch.HiRes, true, droppedAt + 5_000);
        fixture.Video.RecordAt(DisplaySwitch.Page2, true, droppedAt + 9_000);

        DisplaySwitchLogSlot beforePublish = fixture.Video.GetBackSwitchLogSlot();
        Assert.Multiple(() =>
        {
            Assert.That(beforePublish.LogOverflowed, Is.True);
            Assert.That(beforePublish.FirstDroppedCycleInFrame, Is.EqualTo(firstDropped));
        });

        fixture.Video.CaptureAndPublishForTest(droppedAt + 20_000);
        DisplaySwitchLogSlot published = fixture.Video.GetReadySwitchLogSlot();
        DisplaySwitchLogSlot reused = fixture.Video.GetBackSwitchLogSlot();
        Assert.Multiple(() =>
        {
            Assert.That(published.LogOverflowed, Is.True);
            Assert.That(published.FirstDroppedCycleInFrame, Is.EqualTo(firstDropped));
            Assert.That(published.EndSwitches[DisplaySwitch.Text], Is.False);
            Assert.That(published.EndSwitches[DisplaySwitch.Mixed], Is.True);
            Assert.That(published.EndSwitches[DisplaySwitch.HiRes], Is.True);
            Assert.That(published.EndSwitches[DisplaySwitch.Page2], Is.True);
            Assert.That(published.EndSwitches[DisplaySwitch.NoFlash2], Is.True);
            Assert.That(published.EndSwitches[DisplaySwitch.DoubleHiRes], Is.True);
            Assert.That(reused.LogOverflowed, Is.False);
            Assert.That(reused.FirstDroppedCycleInFrame, Is.Zero);
            Assert.That(reused.EndSwitches.Bits, Is.Zero);
        });

        published.Reset(published.StartSwitches);
        Assert.Multiple(() =>
        {
            Assert.That(published.LogOverflowed, Is.False);
            Assert.That(published.FirstDroppedCycleInFrame, Is.Zero);
            Assert.That(published.EndSwitches.Bits, Is.Zero);
        });
    }

    /// <summary>
    /// A frame whose log did not overflow leaves the end state and first-dropped cycle unused.
    /// </summary>
    [Test]
    public void Publish_WithoutOverflow_LeavesEndStateUnset()
    {
        var fixture = SwitchLogFixture.Create();
        fixture.Video.RecordAt(DisplaySwitch.Mixed, true, 40);
        fixture.Video.CaptureAndPublishForTest(80);

        DisplaySwitchLogSlot published = fixture.Video.GetReadySwitchLogSlot();
        Assert.Multiple(() =>
        {
            Assert.That(published.LogOverflowed, Is.False);
            Assert.That(published.Count, Is.EqualTo(1));
            Assert.That(published.FirstDroppedCycleInFrame, Is.Zero);
            Assert.That(published.EndSwitches.Bits, Is.Zero);
        });
    }

    /// <summary>
    /// Verifies switch logging allocates zero bytes after warm-up over 1,000 writes.
    /// </summary>
    [Test]
    public void SwitchLogging_AllocatesZeroBytes_For1000IterationsAfterWarmup()
    {
        var fixture = SwitchLogFixture.Create();

        for (int i = 0; i < 128; i++)
        {
            fixture.Video.Record(DisplaySwitch.Mixed, (i & 1) == 0);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            fixture.Video.Record(DisplaySwitch.Mixed, (i & 1) == 0);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.That(allocated, Is.Zero);
    }

    /// <summary>
    /// Measures the switch-log hot-path cost and enforces the 5 ns budget in the perf category.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Under default tiered compilation the timed loop and <see cref="VideoDevice.Record"/> stay in
    /// tier-0 or on-stack-replacement code, about 16–26 ns here. Calling the batch method past the
    /// tier-1 threshold, waiting for the background compile, and marking that method aggressively
    /// optimized still did not reach the optimized cost, because the callees are not part of that
    /// compile. This probe therefore re-runs itself in a child process with
    /// <c>DOTNET_TieredCompilation=0</c>, which compiles the loop and the callees optimized from the
    /// start. The child warms the core for a quarter second, then reports the median of several batches.
    /// </para>
    /// <para>
    /// There is no <c>GC.Collect</c>. The append path allocates nothing, and a collection does not
    /// change the code the JIT is running.
    /// </para>
    /// </remarks>
    [Test]
    [Category("Perf")]
    [Explicit("Non-CI perf probe for switch-log hot-path cost.")]
    public void SwitchLogging_PerChangeCost_IsAtMostFiveNanoseconds()
    {
        if (Environment.GetEnvironmentVariable("DOTNET_TieredCompilation") != "0")
        {
            RunOptimizedProbe();
            return;
        }

        var fixture = SwitchLogFixture.Create();
        DisplaySwitchLogSlot slot = fixture.Video.GetBackSwitchLogSlot();
        VideoDevice video = fixture.Video;
        const int batch = VideoDevice.SwitchLogCapacity;
        const int measuredBatches = 11;

        // Tiering is already off in this process. The warm-up is so the processor leaves its idle
        // frequency before the timed batches; a cold core measured about 5.2 ns and a settled one about 3.7.
        long warmupStart = Stopwatch.GetTimestamp();
        long warmupTicks = Stopwatch.Frequency / 4;
        while (Stopwatch.GetTimestamp() - warmupStart < warmupTicks)
        {
            _ = TimeRecordBatch(video, batch);
            slot.Reset(DisplaySwitchState.Default);
        }

        var samples = new double[measuredBatches];
        for (int call = 0; call < measuredBatches; call++)
        {
            long ticks = TimeRecordBatch(video, batch);
            samples[call] = ticks * (1_000_000_000d / Stopwatch.Frequency) / batch;
            slot.Reset(DisplaySwitchState.Default);
        }

        Array.Sort(samples);
        double median = samples[measuredBatches / 2];
        string report =
            $"Switch-log cost: {median:F2} ns/change (median of {measuredBatches} optimized batches; min {samples[0]:F2}, max {samples[measuredBatches - 1]:F2})";
        Console.WriteLine(report);
        TestContext.Out.WriteLine(report);
        Assert.That(median, Is.LessThanOrEqualTo(5d));
    }

    /// <summary>
    /// Re-runs this probe in a child process compiled with tiered compilation off.
    /// </summary>
    private static void RunOptimizedProbe()
    {
        string assemblyPath = typeof(DisplaySwitchLogRecordingTests).Assembly.Location;
        const string filter =
            "FullyQualifiedName=BadMango.Emulator.Devices.Tests.DisplaySwitchLogRecordingTests.SwitchLogging_PerChangeCost_IsAtMostFiveNanoseconds";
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
            ?? throw new InvalidOperationException("Failed to start the optimized switch-log probe.");
        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(60_000))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail("Optimized switch-log probe did not finish within 60 seconds.");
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
    /// Times one full slot of <see cref="VideoDevice.Record"/> calls.
    /// </summary>
    /// <param name="video">The device under test.</param>
    /// <param name="count">How many changes to record. Kept at the slot capacity so the append path never overflows.</param>
    /// <returns>Elapsed timestamp ticks.</returns>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long TimeRecordBatch(VideoDevice video, int count)
    {
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < count; i++)
        {
            video.Record(DisplaySwitch.Mixed, (i & 1) == 0);
        }

        return Stopwatch.GetTimestamp() - start;
    }

    /// <summary>
    /// Converts a power-on scheduler cycle into the frame-relative stamp.
    /// </summary>
    /// <param name="cycle">The scheduler cycle, counted from power-on.</param>
    /// <returns>The cycle counted from the VBlank that precedes the top displayed line.</returns>
    private static uint FromPowerOn(ulong cycle) => (uint)(cycle + VideoDevice.VBlankDurationCycles);

    private static void OverflowBackSlot(SwitchLogFixture fixture)
    {
        DisplaySwitchLogSlot slot = fixture.Video.GetBackSwitchLogSlot();
        slot.Reset(slot.StartSwitches);
        slot.Count = VideoDevice.SwitchLogCapacity;
        fixture.Video.Record(DisplaySwitch.Text, true);
    }

    private sealed class SwitchLogFixture
    {
        private SwitchLogFixture(
            Scheduler scheduler,
            EventContext eventContext,
            VideoDevice video,
            Extended80ColumnDevice extended,
            CharacterDevice character,
            IOPageDispatcher dispatcher,
            BusAccess accessContext)
        {
            Scheduler = scheduler;
            EventContext = eventContext;
            Video = video;
            Extended = extended;
            Character = character;
            Dispatcher = dispatcher;
            AccessContext = accessContext;
        }

        public Scheduler Scheduler { get; }

        public EventContext EventContext { get; }

        public VideoDevice Video { get; }

        public Extended80ColumnDevice Extended { get; }

        public CharacterDevice Character { get; }

        public IOPageDispatcher Dispatcher { get; }

        public BusAccess AccessContext { get; }

        public static SwitchLogFixture Create(ILogger? logger = null, Func<long>? overflowClock = null)
        {
            var scheduler = new Scheduler();
            var signals = new Mock<ISignalBus>();
            var bus = new Mock<IMemoryBus>();
            var eventContext = new EventContext(scheduler, signals.Object, bus.Object);
            scheduler.SetEventContext(eventContext);

            var video = new VideoDevice(overflowClock ?? (static () => Environment.TickCount64));
            var extended = new Extended80ColumnDevice();
            var character = new CharacterDevice();

            eventContext.AddComponent(new MachineLogger(logger ?? Serilog.Core.Logger.None));
            eventContext.AddComponent(video);
            eventContext.AddComponent(extended);
            eventContext.AddComponent(character);

            video.Initialize(eventContext);
            extended.Initialize(eventContext);
            character.Initialize(eventContext);

            return new SwitchLogFixture(
                scheduler,
                eventContext,
                video,
                extended,
                character,
                new IOPageDispatcher(),
                CreateAccessContext());
        }

        public void RegisterVideoHandlers() => Video.RegisterHandlers(Dispatcher);

        public void RegisterExtendedHandlers() => Extended.RegisterHandlers(Dispatcher);

        public void RegisterCharacterHandlers() => Character.RegisterHandlers(Dispatcher);

        public byte Read(byte offset)
        {
            BusAccess context = AccessContext;
            return Dispatcher.Read(offset, in context);
        }

        public void Write(byte offset, byte value = 0x00)
        {
            BusAccess context = AccessContext;
            Dispatcher.Write(offset, value, in context);
        }

        public void AdvanceTo(ulong targetCycle)
        {
            ulong now = Scheduler.Now;
            if (targetCycle <= now)
            {
                return;
            }

            Scheduler.Advance(new Cycle(targetCycle - now));
        }

        public DisplaySwitchEvent[] BackLog()
        {
            DisplaySwitchLogSlot slot = Video.GetBackSwitchLogSlot();
            var result = new DisplaySwitchEvent[slot.Count];
            slot.Events.AsSpan(0, slot.Count).CopyTo(result);
            return result;
        }

        private static BusAccess CreateAccessContext()
        {
            return new(
                Address: 0xC000,
                Value: 0,
                WidthBits: 8,
                Mode: BusAccessMode.Decomposed,
                EmulationFlag: true,
                Intent: AccessIntent.DataRead,
                SourceId: 0,
                Cycle: 0,
                Flags: AccessFlags.None);
        }
    }

    private sealed class ListSink : ILogEventSink
    {
        public int ErrorCount { get; private set; }

        public void Emit(LogEvent logEvent)
        {
            if (logEvent.Level == LogEventLevel.Error)
            {
                ErrorCount++;
            }
        }
    }
}