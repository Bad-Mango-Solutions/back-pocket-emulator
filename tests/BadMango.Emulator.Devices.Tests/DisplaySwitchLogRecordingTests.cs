// <copyright file="DisplaySwitchLogRecordingTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Diagnostics;
using System.Linq;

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
            Assert.That(events[0], Is.EqualTo(new DisplaySwitchEvent(10, DisplaySwitch.Text, false)));
            Assert.That(events[1], Is.EqualTo(new DisplaySwitchEvent(22, DisplaySwitch.Mixed, true)));
            Assert.That(events[2], Is.EqualTo(new DisplaySwitchEvent(25, DisplaySwitch.Page2, true)));
            Assert.That(events[3], Is.EqualTo(new DisplaySwitchEvent(27, DisplaySwitch.HiRes, true)));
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
            Assert.That(events[0], Is.EqualTo(new DisplaySwitchEvent(7, DisplaySwitch.Store80, true)));
            Assert.That(events[1], Is.EqualTo(new DisplaySwitchEvent(19, DisplaySwitch.Store80, false)));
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
            Assert.That(events[0], Is.EqualTo(new DisplaySwitchEvent(5, DisplaySwitch.Col80, true)));
            Assert.That(events[1], Is.EqualTo(new DisplaySwitchEvent(18, DisplaySwitch.Col80, false)));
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
            Assert.That(events[0], Is.EqualTo(new DisplaySwitchEvent(4, DisplaySwitch.DoubleHiRes, false)));
            Assert.That(events[1], Is.EqualTo(new DisplaySwitchEvent(9, DisplaySwitch.DoubleHiRes, true)));
            Assert.That(events[2], Is.EqualTo(new DisplaySwitchEvent(12, DisplaySwitch.DoubleHiRes, false)));
            Assert.That(events[3], Is.EqualTo(new DisplaySwitchEvent(13, DisplaySwitch.DoubleHiRes, true)));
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
            Assert.That(events[0], Is.EqualTo(new DisplaySwitchEvent(3, DisplaySwitch.AltCharSet, true)));
            Assert.That(events[1], Is.EqualTo(new DisplaySwitchEvent(4, DisplaySwitch.NoFlash1, true)));
            Assert.That(events[2], Is.EqualTo(new DisplaySwitchEvent(5, DisplaySwitch.NoFlash2, false)));
            Assert.That(events[3], Is.EqualTo(new DisplaySwitchEvent(6, DisplaySwitch.AltGlyph1, true)));
            Assert.That(events[4], Is.EqualTo(new DisplaySwitchEvent(7, DisplaySwitch.AltGlyph2, true)));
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
        Assert.That(after.Any(e => e.CycleInFrame == resetCycle && e.Switch == DisplaySwitch.Page2 && !e.Value), Is.True);
        Assert.That(after.Any(e => e.CycleInFrame == resetCycle && e.Switch == DisplaySwitch.HiRes && !e.Value), Is.True);
        Assert.That(after.Any(e => e.CycleInFrame == resetCycle && e.Switch == DisplaySwitch.DoubleHiRes && e.Value), Is.True);
        Assert.That(after.Any(e => e.CycleInFrame == resetCycle && e.Switch == DisplaySwitch.Col80 && !e.Value), Is.True);
        Assert.That(after.Any(e => e.CycleInFrame == resetCycle && e.Switch == DisplaySwitch.AltCharSet && !e.Value), Is.True);
        Assert.That(after.Any(e => e.CycleInFrame == 1500 && e.Switch == DisplaySwitch.Store80 && !e.Value), Is.True);
        Assert.That(after.Any(e => e.CycleInFrame == 2000 && e.Switch == DisplaySwitch.Store80 && !e.Value), Is.False);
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
    /// along with TEXT and NOFLASH2.
    /// </summary>
    [Test]
    public void PowerOn_StartSwitches_IncludeDoubleHiRes()
    {
        var fixture = SwitchLogFixture.Create();
        const ushort expected =
            (ushort)((1 << (int)DisplaySwitch.Text)
                | (1 << (int)DisplaySwitch.NoFlash2)
                | (1 << (int)DisplaySwitch.DoubleHiRes));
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
        Assert.That(fixture.Video.GetFrameStartCycle(), Is.EqualTo(0ul));

        fixture.AdvanceTo(vblankAt + 40);
        fixture.Video.Record(DisplaySwitch.Mixed, true);

        DisplaySwitchEvent[] events = fixture.BackLog();
        Assert.Multiple(() =>
        {
            Assert.That(fixture.Video.GetFrameStartCycle(), Is.EqualTo(vblankAt));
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
    [Test]
    [Category("Perf")]
    [Explicit("Non-CI perf probe for switch-log hot-path cost.")]
    public void SwitchLogging_PerChangeCost_IsAtMostFiveNanoseconds()
    {
        var fixture = SwitchLogFixture.Create();
        DisplaySwitchLogSlot slot = fixture.Video.GetBackSwitchLogSlot();
        const int batch = VideoDevice.SwitchLogCapacity;
        const int warmupBatches = 8;
        const int measuredBatches = 256;

        for (int batchIndex = 0; batchIndex < warmupBatches; batchIndex++)
        {
            RecordBatch(fixture, batch);
            slot.Reset(DisplaySwitchState.Default);
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        long ticks = 0;
        int total = 0;
        for (int batchIndex = 0; batchIndex < measuredBatches; batchIndex++)
        {
            long start = Stopwatch.GetTimestamp();
            RecordBatch(fixture, batch);
            ticks += Stopwatch.GetTimestamp() - start;
            total += batch;
            slot.Reset(DisplaySwitchState.Default);
        }

        double nanosecondsPerChange = ticks * (1_000_000_000d / Stopwatch.Frequency) / total;
        TestContext.Out.WriteLine($"Switch-log cost: {nanosecondsPerChange:F2} ns/change over {total} records");
        Assert.That(nanosecondsPerChange, Is.LessThanOrEqualTo(5d));
    }

    private static void RecordBatch(SwitchLogFixture fixture, int count)
    {
        for (int i = 0; i < count; i++)
        {
            fixture.Video.Record(DisplaySwitch.Mixed, (i & 1) == 0);
        }
    }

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