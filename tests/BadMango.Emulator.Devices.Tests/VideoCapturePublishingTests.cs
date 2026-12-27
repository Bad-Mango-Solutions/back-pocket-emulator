// <copyright file="VideoCapturePublishingTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Diagnostics;
using System.Runtime.CompilerServices;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Interfaces.Signaling;

using BadMango.Emulator.Devices.Interfaces;

using Moq;
using Serilog;
using Serilog.Core;
using Serilog.Events;

/// <summary>
/// Tests VBlank capture publication for the 4b triple-buffer slice.
/// </summary>
[TestFixture]
public sealed class VideoCapturePublishingTests
{
    /// <summary>
    /// Verifies published sequences start at 1 and increment, and start switches carry to the next frame.
    /// </summary>
    /// <remarks>
    /// The first frame's sequence and start switches are snapshotted before the next publish.
    /// With no consumer, the producer overwrites the unconsumed ready slot on the following VBlank.
    /// </remarks>
    [Test]
    public void CapturePublish_SequenceStartsAtOne_AndStartSwitchesCarryForward()
    {
        var fixture = CaptureFixture.Create(withMainProvider: true);
        fixture.Video.Record(DisplaySwitch.Mixed, true);

        fixture.AdvanceToNextVBlankStart();
        DisplaySwitchLogSlot frame1 = fixture.Video.GetReadySwitchLogSlot();
        ulong sequence1 = frame1.Sequence;
        bool frame1Mixed = frame1.CapturedState.StartSwitches[DisplaySwitch.Mixed];

        fixture.Video.Record(DisplaySwitch.Page2, true);
        fixture.AdvanceToNextVBlankStart();
        DisplaySwitchLogSlot frame2 = fixture.Video.GetReadySwitchLogSlot();

        Assert.Multiple(() =>
        {
            Assert.That(sequence1, Is.EqualTo(1ul));
            Assert.That(frame2.Sequence, Is.EqualTo(2ul));
            Assert.That(frame1Mixed, Is.False);
            Assert.That(frame2.CapturedState.StartSwitches[DisplaySwitch.Mixed], Is.True);
            Assert.That(frame2.CapturedState.StartSwitches[DisplaySwitch.Page2], Is.False);
        });
    }

    /// <summary>
    /// Verifies VBlank capture publishes the switch log recorded during that frame.
    /// The published slot keeps its production-time cycle stamp and each event's cycle in frame,
    /// and the slot that becomes the back buffer is reset so later records are only the next frame's.
    /// </summary>
    [Test]
    public void CapturePublish_KeepsFrameSwitchLog_AndResetsBackSlotForNextFrame()
    {
        var fixture = CaptureFixture.Create(withMainProvider: true);
        static ulong VBlankCycle(int index) =>
            (VideoDevice.CyclesPerFrame - VideoDevice.VBlankDurationCycles)
            + ((ulong)index * VideoDevice.CyclesPerFrame);

        fixture.AdvanceTo(10);
        fixture.Video.Record(DisplaySwitch.Text, false);
        fixture.AdvanceTo(VBlankCycle(0));
        DisplaySwitchLogSlot firstPublished = fixture.Video.GetReadySwitchLogSlot();
        Assert.Multiple(() =>
        {
            Assert.That(firstPublished.Cycle, Is.EqualTo(VBlankCycle(0)));
            Assert.That(firstPublished.Count, Is.EqualTo(1));
            Assert.That(firstPublished.Events[0], Is.EqualTo(new DisplaySwitchEvent((uint)(10 + VideoDevice.VBlankDurationCycles), DisplaySwitch.Text, false)));
        });

        fixture.AdvanceTo(VBlankCycle(0) + 20);
        fixture.Video.Record(DisplaySwitch.Mixed, true);
        fixture.AdvanceTo(VBlankCycle(1));

        ulong frameStart = VBlankCycle(1);
        fixture.AdvanceTo(frameStart + 100);
        fixture.Video.Record(DisplaySwitch.Page2, true);
        fixture.AdvanceTo(frameStart + 250);
        fixture.Video.Record(DisplaySwitch.HiRes, true);
        ulong producedAt = VBlankCycle(2);
        fixture.AdvanceTo(producedAt);

        DisplaySwitchLogSlot published = fixture.Video.GetReadySwitchLogSlot();
        DisplaySwitchLogSlot back = fixture.Video.GetBackSwitchLogSlot();
        Assert.Multiple(() =>
        {
            Assert.That(published.Cycle, Is.EqualTo(producedAt));
            Assert.That(fixture.Video.GetFrameStartCycle(), Is.EqualTo((long)producedAt));
            Assert.That(published.Count, Is.EqualTo(2));
            Assert.That(published.Events[0], Is.EqualTo(new DisplaySwitchEvent(100, DisplaySwitch.Page2, true)));
            Assert.That(published.Events[1], Is.EqualTo(new DisplaySwitchEvent(250, DisplaySwitch.HiRes, true)));

            // No consumer: the producer ping-pongs two slots, so the first published slot is ready again.
            Assert.That(ReferenceEquals(published, firstPublished), Is.True);
            Assert.That(ReferenceEquals(back, firstPublished), Is.False);
            Assert.That(back.Count, Is.Zero);
            Assert.That(back.Sequence, Is.EqualTo(0ul));
            Assert.That(back.Cycle, Is.EqualTo(0ul));
        });

        const uint nextFrameOffset = 40;
        fixture.AdvanceTo(producedAt + nextFrameOffset);
        fixture.Video.Record(DisplaySwitch.Col80, true);

        Assert.Multiple(() =>
        {
            Assert.That(back.Count, Is.EqualTo(1));
            Assert.That(back.Events[0], Is.EqualTo(new DisplaySwitchEvent(nextFrameOffset, DisplaySwitch.Col80, true)));
            Assert.That(published.Count, Is.EqualTo(2));
            Assert.That(published.Cycle, Is.EqualTo(producedAt));
            Assert.That(published.Events[0].CycleInFrame, Is.EqualTo(100u));
            Assert.That(published.Events[1].CycleInFrame, Is.EqualTo(250u));
        });
    }

    /// <summary>
    /// Verifies glyph capture copies only when the effective glyph version changes.
    /// </summary>
    [Test]
    public void CapturePublish_GlyphCopy_HappensOnlyOnGlyphVersionChange()
    {
        var character = new CaptureFixture.CountingCharacterDevice(7);
        var fixture = CaptureFixture.Create(withMainProvider: true, characterDevice: character);
        fixture.AdvanceToNextVBlankStart();
        byte glyph0 = fixture.Video.GetReadySwitchLogSlot().CapturedState.Glyphs[0];

        fixture.AdvanceToNextVBlankStart();
        byte glyph1 = fixture.Video.GetReadySwitchLogSlot().CapturedState.Glyphs[0];

        character.GlyphVersion++;
        fixture.AdvanceToNextVBlankStart();
        byte glyph2 = fixture.Video.GetReadySwitchLogSlot().CapturedState.Glyphs[0];

        Assert.Multiple(() =>
        {
            Assert.That(character.CopyCount, Is.EqualTo(2));
            Assert.That(glyph0, Is.EqualTo(1));
            Assert.That(glyph1, Is.EqualTo(1));
            Assert.That(glyph2, Is.EqualTo(2));
        });
    }

    /// <summary>
    /// Verifies captures report no aux bank when no 80-column device is present.
    /// </summary>
    [Test]
    public void CapturePublish_WithoutExtended80Column_HasAuxFalse()
    {
        var fixture = CaptureFixture.Create(withMainProvider: true, extended80ColumnDevice: null);
        fixture.AdvanceToNextVBlankStart();
        Pocket2CapturedState state = fixture.Video.GetReadySwitchLogSlot().CapturedState;
        Assert.Multiple(() =>
        {
            Assert.That(state.HasAux, Is.False);
            Assert.That(state.Aux.Length, Is.Zero);
        });
    }

    /// <summary>
    /// Verifies an 80-column device sets <see cref="Pocket2CapturedState.HasAux"/> and copies auxiliary bytes.
    /// </summary>
    [Test]
    public void CapturePublish_WithExtended80Column_CopiesAuxBytes()
    {
        var extended = new Extended80ColumnDevice();
        extended.WriteAuxRam(0x0400, 0xA1);
        extended.WriteAuxRam(0x2000, 0xB2);
        extended.WriteAuxRam(0x5FFF, 0xC3);
        var fixture = CaptureFixture.Create(withMainProvider: true, extended80ColumnDevice: extended);
        fixture.AdvanceToNextVBlankStart();

        Pocket2CapturedState state = fixture.Video.GetReadySwitchLogSlot().CapturedState;
        Assert.Multiple(() =>
        {
            Assert.That(state.HasAux, Is.True);
            Assert.That(state.Aux[0], Is.EqualTo(0xA1));
            Assert.That(state.Aux[0x2000 - Pocket2CapturedState.BaseAddress], Is.EqualTo(0xB2));
            Assert.That(state.Aux[^1], Is.EqualTo(0xC3));
        });
    }

    /// <summary>
    /// Verifies physical main RAM is used when available and bus fallback is only used when unavailable.
    /// </summary>
    [Test]
    public void CapturePublish_MainRam_UsesPhysicalThenBusFallback()
    {
        int busReadsWithPhysical = 0;
        var withPhysical = CaptureFixture.Create(
            withMainProvider: true,
            busRead: access =>
            {
                busReadsWithPhysical++;
                return 0xEE;
            });
        withPhysical.MainRam[0x0400] = 0x11;
        withPhysical.MainRam[0x5FFF] = 0x22;
        withPhysical.AdvanceToNextVBlankStart();
        Pocket2CapturedState physicalState = withPhysical.Video.GetReadySwitchLogSlot().CapturedState;

        bool invalidFallbackAccess = false;
        int busReadsWithoutPhysical = 0;
        var withoutPhysical = CaptureFixture.Create(
            withMainProvider: true,
            mainRamLength: 0,
            busRead: access =>
            {
                busReadsWithoutPhysical++;
                if (!access.IsSideEffectFree || access.Intent != AccessIntent.DmaRead)
                {
                    invalidFallbackAccess = true;
                }

                return (byte)(access.Address & 0xFF);
            });
        withoutPhysical.AdvanceToNextVBlankStart();
        Pocket2CapturedState fallbackState = withoutPhysical.Video.GetReadySwitchLogSlot().CapturedState;

        Assert.Multiple(() =>
        {
            Assert.That(busReadsWithPhysical, Is.Zero);
            Assert.That(physicalState.Main[0], Is.EqualTo(0x11));
            Assert.That(physicalState.Main[^1], Is.EqualTo(0x22));
            Assert.That(busReadsWithoutPhysical, Is.EqualTo(0x5C00));
            Assert.That(invalidFallbackAccess, Is.False);
            Assert.That(fallbackState.Main[0], Is.EqualTo(0x00));
            Assert.That(fallbackState.Main[1], Is.EqualTo(0x01));
        });
    }

    /// <summary>
    /// Verifies a capture failure leaves the last good ready slot and its sequence published,
    /// increments CaptureErrors, skips notification, and does not consume the next sequence.
    /// The slot identity is snapshotted before the recovery publish, which reuses that slot.
    /// </summary>
    [Test]
    public void CapturePublish_Failure_KeepsPreviousReady_IncrementsCaptureErrors_AndSkipsNotification()
    {
        var character = new CaptureFixture.CountingCharacterDevice(1);
        var fixture = CaptureFixture.Create(withMainProvider: true, characterDevice: character);
        var sequences = new List<ulong>();
        fixture.Video.CapturePublished += sequences.Add;

        fixture.AdvanceToNextVBlankStart();
        DisplaySwitchLogSlot published = fixture.Video.GetReadySwitchLogSlot();
        ulong publishedSequence = published.Sequence;

        character.GlyphVersion++;
        character.ThrowOnCopy = true;
        fixture.AdvanceToNextVBlankStart();
        DisplaySwitchLogSlot afterFailure = fixture.Video.GetReadySwitchLogSlot();
        bool sameSlot = ReferenceEquals(published, afterFailure);
        ulong sequenceAfterFailure = afterFailure.Sequence;

        character.ThrowOnCopy = false;
        fixture.AdvanceToNextVBlankStart();
        DisplaySwitchLogSlot recovered = fixture.Video.GetReadySwitchLogSlot();

        Assert.Multiple(() =>
        {
            Assert.That(publishedSequence, Is.EqualTo(1ul));
            Assert.That(sameSlot, Is.True);
            Assert.That(sequenceAfterFailure, Is.EqualTo(publishedSequence));
            Assert.That(fixture.Video.GetCaptureErrors(), Is.EqualTo(1));
            Assert.That(sequences, Is.EqualTo(new[] { 1ul, 2ul }));
            Assert.That(recovered.Sequence, Is.EqualTo(2ul));
        });
    }

    /// <summary>
    /// Verifies a throwing subscriber is logged, does not increment CaptureErrors, and does not stop later subscribers.
    /// </summary>
    [Test]
    public void CapturePublish_SubscriberFailure_IsLoggedAndDoesNotCountAsCaptureError()
    {
        var sink = new ListSink();
        using Logger logger = new LoggerConfiguration().MinimumLevel.Debug().WriteTo.Sink(sink).CreateLogger();
        var fixture = CaptureFixture.Create(withMainProvider: true, logger: logger);
        int laterSubscribers = 0;
        int vblanks = 0;
        fixture.Video.CapturePublished += _ => throw new InvalidOperationException("subscriber boom");
        fixture.Video.CapturePublished += _ => laterSubscribers++;
        fixture.Video.VBlankOccurred += () => vblanks++;

        fixture.AdvanceToNextVBlankStart();
        DisplaySwitchLogSlot published = fixture.Video.GetReadySwitchLogSlot();

        Assert.Multiple(() =>
        {
            Assert.That(published.Sequence, Is.EqualTo(1ul));
            Assert.That(fixture.Video.GetCaptureErrors(), Is.Zero);
            Assert.That(fixture.Video.GetSubscriberErrors(), Is.EqualTo(1));
            Assert.That(laterSubscribers, Is.EqualTo(1));
            Assert.That(vblanks, Is.EqualTo(1));
            Assert.That(sink.Events, Has.Count.EqualTo(1));
            Assert.That(sink.Events[0].Level, Is.EqualTo(LogEventLevel.Error));
            Assert.That(sink.Events[0].Exception, Is.InstanceOf<InvalidOperationException>());
            Assert.That(sink.Events[0].MessageTemplate.Text, Does.Contain("subscriber"));
        });

        fixture.AdvanceToNextVBlankStart();
        Assert.Multiple(() =>
        {
            Assert.That(fixture.Video.GetReadySwitchLogSlot().Sequence, Is.EqualTo(2ul));
            Assert.That(fixture.Video.GetCaptureErrors(), Is.Zero);
            Assert.That(fixture.Video.GetSubscriberErrors(), Is.EqualTo(2));
            Assert.That(laterSubscribers, Is.EqualTo(2));
        });
    }

    /// <summary>
    /// Verifies a critical subscriber exception propagates and is not counted as a capture error.
    /// </summary>
    [Test]
    public void CapturePublish_CriticalSubscriberException_PropagatesAndIsNotACaptureError()
    {
        var fixture = CaptureFixture.Create(withMainProvider: true);
        fixture.Video.CapturePublished += _ => throw new InvalidProgramException("critical subscriber");

        Assert.Throws<InvalidProgramException>(() => fixture.AdvanceToNextVBlankStart());
        Assert.Multiple(() =>
        {
            Assert.That(fixture.Video.GetCaptureErrors(), Is.Zero);
            Assert.That(fixture.Video.GetSubscriberErrors(), Is.Zero);
            Assert.That(fixture.Video.GetReadySwitchLogSlot().Sequence, Is.EqualTo(1ul));
        });
    }

    /// <summary>
    /// Verifies FlashOn toggles every 16 successful captures.
    /// </summary>
    [Test]
    public void CapturePublish_FlashOn_TogglesEverySixteenCaptures()
    {
        var fixture = CaptureFixture.Create(withMainProvider: true);
        var flashStates = new bool[32];
        for (int i = 0; i < flashStates.Length; i++)
        {
            fixture.AdvanceToNextVBlankStart();
            flashStates[i] = fixture.Video.GetReadySwitchLogSlot().CapturedState.FlashOn;
        }

        Assert.Multiple(() =>
        {
            Assert.That(flashStates.Take(15).All(static value => !value), Is.True);
            Assert.That(flashStates[15], Is.True);
            Assert.That(flashStates.Skip(16).Take(15).All(static value => value), Is.True);
            Assert.That(flashStates[31], Is.False);
        });
    }

    /// <summary>
    /// Verifies capture, publish, and notification allocate zero bytes after warm-up.
    /// </summary>
    /// <remarks>
    /// Warm-up runs past the tiered-compilation call-count threshold so measurement sees
    /// steady-state code. A blocking collect before the counter starts drops this thread's
    /// allocation context; otherwise a background GC can report that context's unused
    /// remainder as allocated bytes. The assertion still fails if capture or publish
    /// allocates in steady state.
    /// </remarks>
    [Test]
    public void CapturePublish_AllocatesZeroBytes_For1000IterationsAfterWarmup()
    {
        var fixture = CaptureFixture.Create(withMainProvider: true);
        fixture.Video.CapturePublished += static _ => { };
        const int warmupIterations = 128;
        for (int i = 0; i < warmupIterations; i++)
        {
            fixture.Video.CaptureAndPublishForTest((ulong)i);
        }

        CollectBeforeMeasure();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            fixture.Video.CaptureAndPublishForTest((ulong)(i + warmupIterations));
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.That(allocated, Is.Zero);
    }

    /// <summary>
    /// Measures capture and publish cost and enforces the 2 µs capture budget in the perf category.
    /// </summary>
    [Test]
    [Category("Perf")]
    [Explicit("Non-CI perf probe for VBlank capture/publish cost.")]
    public void CapturePublish_PerFrameCost_IsAtMostTwoMicroseconds()
    {
        if (Environment.GetEnvironmentVariable("DOTNET_TieredCompilation") != "0")
        {
            RunOptimizedProbe();
            return;
        }

        var fixture = CaptureFixture.Create(withMainProvider: true);
        fixture.Video.CapturePublished += static _ => { };
        const int measuredFrames = 33;

        long warmupStart = Stopwatch.GetTimestamp();
        long warmupTicks = Stopwatch.Frequency / 4;
        while (Stopwatch.GetTimestamp() - warmupStart < warmupTicks)
        {
            fixture.AdvanceToNextVBlankStart();
        }

        var samples = new double[measuredFrames];
        for (int i = 0; i < measuredFrames; i++)
        {
            samples[i] = TimeSingleCaptureMicroseconds(fixture);
        }

        Array.Sort(samples);
        double median = samples[measuredFrames / 2];
        string report =
            $"Capture+publish cost: {median:F3} µs/frame (median of {measuredFrames} optimized frames; min {samples[0]:F3}, max {samples[^1]:F3})";
        Console.WriteLine(report);
        TestContext.Out.WriteLine(report);
        Assert.That(median, Is.LessThanOrEqualTo(2d));
    }

    private static void RunOptimizedProbe()
    {
        string assemblyPath = typeof(VideoCapturePublishingTests).Assembly.Location;
        const string filter =
            "FullyQualifiedName=BadMango.Emulator.Devices.Tests.VideoCapturePublishingTests.CapturePublish_PerFrameCost_IsAtMostTwoMicroseconds";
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
            ?? throw new InvalidOperationException("Failed to start the optimized capture probe.");
        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(60_000))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail("Optimized capture probe did not finish within 60 seconds.");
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

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static double TimeSingleCaptureMicroseconds(CaptureFixture fixture)
    {
        long start = Stopwatch.GetTimestamp();
        fixture.AdvanceToNextVBlankStart();
        long elapsed = Stopwatch.GetTimestamp() - start;
        return elapsed * 1_000_000d / Stopwatch.Frequency;
    }

    private static void CollectBeforeMeasure()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    private sealed class CaptureFixture
    {
        private bool firstCapture = true;

        private CaptureFixture(Scheduler scheduler, VideoDevice video, byte[] mainRam)
        {
            Scheduler = scheduler;
            Video = video;
            MainRam = mainRam;
        }

        public Scheduler Scheduler { get; }

        public VideoDevice Video { get; }

        public byte[] MainRam { get; }

        public static CaptureFixture Create(
            bool withMainProvider,
            IExtended80ColumnDevice? extended80ColumnDevice = null,
            ICharacterDevice? characterDevice = null,
            Func<BusAccess, byte>? busRead = null,
            ILogger? logger = null,
            int mainRamLength = 0x10000)
        {
            var scheduler = new Scheduler();
            var signals = new Mock<ISignalBus>(MockBehavior.Strict);
            var bus = new Mock<IMemoryBus>(MockBehavior.Loose);
            bus.SetupGet(value => value.PageShift).Returns(12);
            bus.SetupGet(value => value.PageMask).Returns((Addr)0x0FFF);
            bus.SetupGet(value => value.PageCount).Returns(16);
            bus.SetupGet(value => value.FaultRing).Returns((IBusFaultRing?)null);
            bus.SetupGet(value => value.MappingTrace).Returns(Mock.Of<IMappingTraceRing>());
            bus.SetupProperty(value => value.FaultRecordingEnabled, false);
            bus.SetupProperty(value => value.MappingTraceEnabled, false);
            bus.SetupGet(value => value.HasMappingTraceRange).Returns(false);
            bus.SetupGet(value => value.MappingTraceRangeStart).Returns(0u);
            bus.SetupGet(value => value.MappingTraceRangeEnd).Returns(0u);
            bus.SetupGet(value => value.FaultStatus).Returns(FaultKind.None);
            bus.SetupGet(value => value.FaultAddress).Returns((Addr)0);
            bus.Setup(value => value.ClearFaultStatus());
            bus.Setup(value => value.SetMappingTraceRange(It.IsAny<uint>(), It.IsAny<uint>()));
            bus.Setup(value => value.ClearMappingTraceRange());
            bus.Setup(value => value.Read8(in It.Ref<BusAccess>.IsAny))
                .Returns((BusAccess access) => busRead is null ? (byte)0 : busRead(access));
            bus.Setup(value => value.Write8(in It.Ref<BusAccess>.IsAny, It.IsAny<byte>()));

            var context = new EventContext(scheduler, signals.Object, bus.Object);
            scheduler.SetEventContext(context);

            var mainRam = new byte[0x10000];
            if (withMainProvider)
            {
                var provider = new Mock<IMainMemoryProvider>(MockBehavior.Strict);
                provider.SetupGet(value => value.MainRam).Returns(mainRam.AsMemory(0, mainRamLength));
                provider.Setup(value => value.ReadMainRam(It.IsAny<ushort>())).Returns((ushort address) => mainRam[address]);
                context.AddComponent(provider.Object);
            }

            var video = new VideoDevice();
            context.AddComponent(new MachineLogger((logger ?? Serilog.Core.Logger.None).ForContext<CaptureFixture>()));
            context.AddComponent(video);
            if (extended80ColumnDevice is not null)
            {
                context.AddComponent(extended80ColumnDevice);
            }

            if (characterDevice is not null)
            {
                context.AddComponent(characterDevice);
            }

            video.Initialize(context);
            return new CaptureFixture(scheduler, video, mainRam);
        }

        public void AdvanceToNextVBlankStart()
        {
            ulong amount = firstCapture
                ? VideoDevice.CyclesPerFrame - VideoDevice.VBlankDurationCycles
                : VideoDevice.CyclesPerFrame;
            firstCapture = false;
            Scheduler.Advance(new Cycle(amount));
        }

        public void AdvanceTo(ulong targetCycle)
        {
            ulong now = Scheduler.Now;
            if (targetCycle > now)
            {
                Scheduler.Advance(new Cycle(targetCycle - now));
            }
        }

        internal sealed class CountingCharacterDevice : ICharacterDevice
        {
            private readonly byte[] glyph = new byte[0x1000];

            public CountingCharacterDevice(long glyphVersion)
            {
                GlyphVersion = glyphVersion;
            }

            public event Action? CharacterRomChanged;

            public string Name => "Counting Character";

            public string DeviceType => "Character";

            public PeripheralKind Kind => PeripheralKind.Motherboard;

            public bool IsCharacterRomLoaded => true;

            public bool IsAltCharSet => false;

            public bool IsAltGlyph1Enabled => false;

            public bool IsAltGlyph2Enabled => false;

            public bool IsNoFlash1Enabled => false;

            public bool IsNoFlash2Enabled => true;

            public bool IsGlyphReadEnabled => false;

            public bool IsGlyphWriteEnabled => false;

            public long GlyphVersion { get; set; }

            public int CopyCount { get; private set; }

            public bool ThrowOnCopy { get; set; }

            public void Initialize(IEventContext context)
            {
            }

            public void RegisterHandlers(IOPageDispatcher dispatcher)
            {
            }

            public void Reset()
            {
            }

            public void CopyEffectiveGlyphs(Span<byte> destination)
            {
                if (ThrowOnCopy)
                {
                    throw new InvalidOperationException("boom");
                }

                CopyCount++;
                glyph[0] = (byte)CopyCount;
                glyph.CopyTo(destination);
            }

            public void LoadCharacterRom(byte[] romData)
            {
            }

            public void GetScanlineRow(ReadOnlySpan<byte> characterCodes, int scanline, bool useAltCharSet, bool flashState, Span<byte> outputBuffer)
            {
                outputBuffer.Clear();
            }

            public byte GetCharacterScanlineWithEffects(byte charCode, int scanline, bool useAltCharSet, bool flashState) => 0;

            public void OnVBlank()
            {
                CharacterRomChanged?.Invoke();
            }

            public byte GetCharacterScanline(byte charCode, int scanline, bool useAltCharSet) => 0;

            public Memory<byte> GetCharacterBitmap(byte charCode, bool useAltCharSet) => Memory<byte>.Empty;

            public Memory<byte> GetCharacterRomData() => Memory<byte>.Empty;
        }
    }

    private sealed class ListSink : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];

        public void Emit(LogEvent logEvent)
        {
            ArgumentNullException.ThrowIfNull(logEvent);
            Events.Add(logEvent);
        }
    }
}