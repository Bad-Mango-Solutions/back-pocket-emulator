// <copyright file="VideoPipelineFrameReadyTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Interfaces.Signaling;
using BadMango.Emulator.Devices.Interfaces;
using BadMango.Emulator.Rendering;

using Moq;
using Serilog;
using Serilog.Core;
using Serilog.Events;

/// <summary>
/// FrameReady dispatch, RequestFrame, and Composite560Out as a signal source.
/// </summary>
[TestFixture]
public sealed class VideoPipelineFrameReadyTests
{
    private const int MeasuredIterations = 1000;
    private const int WarmupIterations = 64;

    /// <summary>
    /// Every subscriber receives the published sequence, and an unsubscribed handler stops receiving it.
    /// </summary>
    [Test]
    public void FrameReady_NotifiesAllSubscribers()
    {
        PipelineFixture fixture = PipelineFixture.Create();
        using (fixture.Hub)
        {
            var first = new List<ulong>();
            var second = new List<ulong>();
            void First(ulong sequence) => first.Add(sequence);
            void Second(ulong sequence) => second.Add(sequence);
            fixture.Output.FrameReady += First;
            fixture.Output.FrameReady += Second;

            fixture.Video.CaptureAndPublishForTest(10);
            fixture.Output.FrameReady -= Second;
            fixture.Video.CaptureAndPublishForTest(20);

            Assert.Multiple(() =>
            {
                Assert.That(first, Is.EqualTo(new[] { 1ul, 2ul }));
                Assert.That(second, Is.EqualTo(new[] { 1ul }));
            });
        }
    }

    /// <summary>
    /// Three handlers; the second throws. The first and third still run, one error is counted
    /// and logged, and the next VBlank is scheduled normally.
    /// </summary>
    [Test]
    public void FrameReady_ThrowingSubscriber_DoesNotStopLaterHandlersOrVBlank()
    {
        var sink = new ListSink();
        using Logger logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();
        PipelineFixture fixture = PipelineFixture.Create(logger);
        using (fixture.Hub)
        {
            int first = 0;
            int third = 0;
            fixture.Output.FrameReady += _ => first++;
            fixture.Output.FrameReady += _ => throw new InvalidOperationException("handler boom");
            fixture.Output.FrameReady += _ => third++;

            fixture.AdvanceToNextVBlankStart();
            Assert.Multiple(() =>
            {
                Assert.That(first, Is.EqualTo(1));
                Assert.That(third, Is.EqualTo(1));
                Assert.That(fixture.Hub.GetStats().SubscriberErrors, Is.EqualTo(1));
                Assert.That(fixture.Video.GetSubscriberErrors(), Is.Zero);
                Assert.That(CountErrors(sink, "FrameReady"), Is.EqualTo(1));
                Assert.That(fixture.Video.GetReadySwitchLogSlot().Sequence, Is.EqualTo(1ul));
            });

            fixture.AdvanceToNextVBlankStart();
            Assert.Multiple(() =>
            {
                Assert.That(first, Is.EqualTo(2));
                Assert.That(third, Is.EqualTo(2));
                Assert.That(fixture.Video.GetReadySwitchLogSlot().Sequence, Is.EqualTo(2ul));
                Assert.That(fixture.Hub.GetStats().LatestSequence, Is.EqualTo(2ul));
            });
        }
    }

    /// <summary>
    /// While paused, RequestFrame captures inline and raises FrameReady once.
    /// While running, it does not capture. A requested frame does not advance FlashOn.
    /// </summary>
    [Test]
    public void RequestFrame_PausedCapturesInline_RunningDoesNotCapture_AndFlashDoesNotAdvance()
    {
        PipelineFixture fixture = PipelineFixture.Create();
        using (fixture.Hub)
        {
            var sequences = new List<ulong>();
            fixture.Output.FrameReady += sequences.Add;
            fixture.Machine.State = MachineState.Paused;

            fixture.Output.RequestFrame();
            Assert.Multiple(() =>
            {
                Assert.That(sequences, Is.EqualTo(new[] { 1ul }));
                Assert.That(fixture.Output.LatestSequence, Is.EqualTo(1ul));
                Assert.That(fixture.Video.GetReadySwitchLogSlot().CapturedState.FlashOn, Is.False);
                Assert.That(fixture.Machine.Posts, Is.EqualTo(1));
                Assert.That(fixture.Machine.LastPostRanInline, Is.True);
            });

            fixture.Machine.State = MachineState.Running;
            fixture.Output.RequestFrame();
            Assert.Multiple(() =>
            {
                Assert.That(sequences, Is.EqualTo(new[] { 1ul }));
                Assert.That(fixture.Video.GetReadySwitchLogSlot().Sequence, Is.EqualTo(1ul));
                Assert.That(fixture.Machine.Posts, Is.EqualTo(1));
            });

            fixture.Machine.State = MachineState.Paused;
            for (int i = 0; i < 15; i++)
            {
                fixture.AdvanceToNextVBlankStart();
            }

            bool flashBeforeRequest = fixture.Video.GetReadySwitchLogSlot().CapturedState.FlashOn;
            fixture.Output.RequestFrame();
            bool flashAfterRequest = fixture.Video.GetReadySwitchLogSlot().CapturedState.FlashOn;
            fixture.AdvanceToNextVBlankStart();
            Assert.Multiple(() =>
            {
                Assert.That(flashBeforeRequest, Is.False);
                Assert.That(flashAfterRequest, Is.False);
                Assert.That(fixture.Video.GetReadySwitchLogSlot().CapturedState.FlashOn, Is.True);
            });
        }
    }

    /// <summary>
    /// A failed requested capture counts CaptureErrors and raises no FrameReady.
    /// </summary>
    [Test]
    public void RequestFrame_FailedCapture_CountsCaptureErrors_AndRaisesNoFrameReady()
    {
        var character = new FaultingCharacterDevice();
        PipelineFixture fixture = PipelineFixture.Create(characterDevice: character);
        using (fixture.Hub)
        {
            int ready = 0;
            fixture.Output.FrameReady += _ => ready++;
            fixture.Machine.State = MachineState.Stopped;
            fixture.Video.CaptureAndPublishForTest(1);
            character.GlyphVersion++;
            character.ThrowOnCopy = true;

            fixture.Output.RequestFrame();
            Assert.Multiple(() =>
            {
                Assert.That(ready, Is.EqualTo(1));
                Assert.That(fixture.Video.GetCaptureErrors(), Is.EqualTo(1));
                Assert.That(fixture.Video.GetReadySwitchLogSlot().Sequence, Is.EqualTo(1ul));
                Assert.That(fixture.Hub.GetStats().CaptureErrors, Is.EqualTo(1));
            });
        }
    }

    /// <summary>
    /// A requested capture keeps the current frame's switch history for the next VBlank.
    /// </summary>
    [Test]
    public void RequestFrame_PreservesSwitchHistory_ForTheNextVBlank()
    {
        PipelineFixture fixture = PipelineFixture.Create();
        using (fixture.Hub)
        {
            fixture.Machine.State = MachineState.Paused;
            fixture.AdvanceToNextVBlankStart();
            long frameStart = fixture.Video.GetFrameStartCycle();
            fixture.Advance((ulong)fixture.Scheduler.Now + 3000);
            fixture.Video.Record(DisplaySwitch.Page2, true);

            fixture.Output.RequestFrame();
            DisplaySwitchLogSlot requested = fixture.Video.GetReadySwitchLogSlot();
            ulong requestedSequence = requested.Sequence;
            bool requestedStartPage2 = requested.StartSwitches[DisplaySwitch.Page2];
            int requestedCount = requested.Count;
            DisplaySwitchEvent requestedEvent = requested.Events[0];
            long frameStartAfterRequest = fixture.Video.GetFrameStartCycle();

            fixture.AdvanceToNextVBlankStart();
            DisplaySwitchLogSlot next = fixture.Video.GetReadySwitchLogSlot();
            Assert.Multiple(() =>
            {
                Assert.That(requestedSequence, Is.EqualTo(2ul));
                Assert.That(requestedStartPage2, Is.False);
                Assert.That(requestedCount, Is.EqualTo(1));
                Assert.That(requestedEvent, Is.EqualTo(new DisplaySwitchEvent(3000, DisplaySwitch.Page2, true)));
                Assert.That(frameStartAfterRequest, Is.EqualTo(frameStart));
                Assert.That(next.StartSwitches[DisplaySwitch.Page2], Is.False);
                Assert.That(next.Count, Is.EqualTo(1));
                Assert.That(next.Events[0], Is.EqualTo(new DisplaySwitchEvent(3000, DisplaySwitch.Page2, true)));
            });
        }
    }

    /// <summary>
    /// A switch recorded after a requested capture still belongs to the current VBlank frame.
    /// </summary>
    [Test]
    public void RequestFrame_LaterSwitch_IsLoggedOnTheNextVBlank()
    {
        PipelineFixture fixture = PipelineFixture.Create();
        using (fixture.Hub)
        {
            fixture.Machine.State = MachineState.Paused;
            fixture.AdvanceToNextVBlankStart();
            fixture.Advance((ulong)fixture.Scheduler.Now + 3000);
            fixture.Video.Record(DisplaySwitch.Page2, true);
            fixture.Output.RequestFrame();

            fixture.Advance((ulong)fixture.Scheduler.Now + 500);
            fixture.Video.Record(DisplaySwitch.HiRes, true);
            fixture.AdvanceToNextVBlankStart();
            DisplaySwitchLogSlot next = fixture.Video.GetReadySwitchLogSlot();
            Assert.Multiple(() =>
            {
                Assert.That(next.StartSwitches[DisplaySwitch.Page2], Is.False);
                Assert.That(next.StartSwitches[DisplaySwitch.HiRes], Is.False);
                Assert.That(next.Count, Is.EqualTo(2));
                Assert.That(next.Events[0], Is.EqualTo(new DisplaySwitchEvent(3000, DisplaySwitch.Page2, true)));
                Assert.That(next.Events[1], Is.EqualTo(new DisplaySwitchEvent(3500, DisplaySwitch.HiRes, true)));
            });
        }
    }

    /// <summary>
    /// A failed requested capture leaves the current frame's switch history in place.
    /// </summary>
    [Test]
    public void RequestFrame_FailedCapture_PreservesSwitchHistory()
    {
        var character = new FaultingCharacterDevice();
        PipelineFixture fixture = PipelineFixture.Create(characterDevice: character);
        using (fixture.Hub)
        {
            fixture.Machine.State = MachineState.Paused;
            fixture.AdvanceToNextVBlankStart();
            fixture.Advance((ulong)fixture.Scheduler.Now + 3000);
            fixture.Video.Record(DisplaySwitch.Page2, true);
            character.GlyphVersion++;
            character.ThrowOnCopy = true;

            fixture.Output.RequestFrame();
            character.ThrowOnCopy = false;
            fixture.AdvanceToNextVBlankStart();
            DisplaySwitchLogSlot next = fixture.Video.GetReadySwitchLogSlot();
            Assert.Multiple(() =>
            {
                Assert.That(fixture.Video.GetCaptureErrors(), Is.EqualTo(1));
                Assert.That(next.StartSwitches[DisplaySwitch.Page2], Is.False);
                Assert.That(next.Count, Is.EqualTo(1));
                Assert.That(next.Events[0], Is.EqualTo(new DisplaySwitchEvent(3000, DisplaySwitch.Page2, true)));
            });
        }
    }

    /// <summary>
    /// After the hub is disposed, handlers are released, RequestFrame does nothing,
    /// acquires through Composite560Out return false, and a lease taken earlier stays readable.
    /// </summary>
    [Test]
    public void Dispose_ReleasesHandlers_RequestFrameDoesNothing_AndKeepsOutstandingLease()
    {
        PipelineFixture fixture = PipelineFixture.Create();
        fixture.Video.CaptureAndPublishForTest(9);
        Assert.That(fixture.Output.TryAcquireLatestFrame(new GreyscaleFrameProvider(), out VideoFrame frame), Is.True);
        uint pixel = frame.Pixels.Span[0];
        int ready = 0;
        fixture.Output.FrameReady += _ => ready++;
        fixture.Machine.State = MachineState.Paused;

        fixture.Hub.Dispose();
        fixture.Output.RequestFrame();
        fixture.Video.CaptureAndPublishForTest(10);

        Assert.Multiple(() =>
        {
            Assert.That(ready, Is.Zero);
            Assert.That(fixture.Machine.Posts, Is.Zero);
            Assert.That(fixture.Output.TryAcquireLatestSignal(out SignalLease<ICompositeSignal> _), Is.False);
            Assert.That(fixture.Output.TryAcquireLatestFrame(new GreyscaleFrameProvider(), out VideoFrame _), Is.False);
            Assert.That(frame.Pixels.Span[0], Is.EqualTo(pixel));
        });

        frame.Dispose();
        fixture.Output.Dispose();
    }

    /// <summary>
    /// Dispatching FrameReady allocates nothing after warm-up.
    /// </summary>
    [Test]
    [NonParallelizable]
    public void FrameReady_Dispatch_AllocatesZeroBytes_For1000Iterations()
    {
        PipelineFixture fixture = PipelineFixture.Create();
        using (fixture.Hub)
        {
            fixture.Output.FrameReady += static _ => { };
            ulong cycle = 1;
            for (int i = 0; i < WarmupIterations; i++)
            {
                fixture.Video.CaptureAndPublishForTest(cycle);
                cycle++;
            }

            CollectBeforeMeasure();
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < MeasuredIterations; i++)
            {
                fixture.Video.CaptureAndPublishForTest(cycle);
                cycle++;
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.That(allocated, Is.Zero);
        }
    }

    /// <summary>
    /// Composite560Out reports its connector identity, latest sequence, stats, and visitor dispatch.
    /// </summary>
    [Test]
    public void Composite560Out_ReportsIdentitySequenceStatsAndAccept()
    {
        PipelineFixture fixture = PipelineFixture.Create();
        using (fixture.Hub)
        {
            fixture.Video.CaptureAndPublishForTest(4);
            var visitor = new SignalTypeVisitor();
            Assert.Multiple(() =>
            {
                Assert.That(fixture.Output.Name, Is.EqualTo("composite"));
                Assert.That(fixture.Output.SignalType, Is.EqualTo(typeof(ICompositeSignal)));
                Assert.That(fixture.Output.LatestSequence, Is.EqualTo(1ul));
                Assert.That(fixture.Output.GetStats().LatestSequence, Is.EqualTo(1ul));
                Assert.That(fixture.Output.GetStats().FramesCaptured, Is.EqualTo(1));
                Assert.That(fixture.Output.Accept(visitor), Is.EqualTo(typeof(ICompositeSignal)));
            });
        }
    }

    /// <summary>
    /// Acquires through Composite560Out return the stamped signal and a provided frame.
    /// </summary>
    [Test]
    public void Composite560Out_AcquiresStampedSignalAndProvidedFrame()
    {
        PipelineFixture fixture = PipelineFixture.Create();
        using (fixture.Hub)
        {
            fixture.Ram[0x0400] = 0x41;
            fixture.Video.CaptureAndPublishForTest(77);
            Assert.That(fixture.Output.TryAcquireLatestSignal(out SignalLease<ICompositeSignal> signal), Is.True);
            using (signal)
            {
                Assert.Multiple(() =>
                {
                    Assert.That(signal.Signal.Sequence, Is.EqualTo(1ul));
                    Assert.That(signal.Signal.Cycle, Is.EqualTo(77ul));
                    Assert.That(signal.Signal.Dots.Length, Is.GreaterThan(0));
                });
            }

            Assert.That(fixture.Output.TryAcquireLatestFrame(new GreyscaleFrameProvider(), out VideoFrame frame), Is.True);
            using (frame)
            {
                Assert.Multiple(() =>
                {
                    Assert.That(frame.Info.Sequence, Is.EqualTo(1ul));
                    Assert.That(frame.Info.Cycle, Is.EqualTo(77ul));
                    Assert.That(frame.Pixels.Length, Is.GreaterThan(0));
                });
            }
        }
    }

    private static int CountErrors(ListSink sink, string text)
    {
        int count = 0;
        for (int i = 0; i < sink.Events.Count; i++)
        {
            if (sink.Events[i].Level == LogEventLevel.Error
                && sink.Events[i].RenderMessage().Contains(text, StringComparison.Ordinal))
            {
                count++;
            }
        }

        return count;
    }

    private static void CollectBeforeMeasure()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    private sealed class SignalTypeVisitor : IVideoOutputVisitor<Type>
    {
        public Type Visit<TSignal>(IVideoSignalSource<TSignal> output)
            where TSignal : class, IVideoSignal =>
            output.SignalType;
    }

    private sealed class TestMachine : IMachineDispatcher
    {
        public bool IsOnMachineThread => true;

        public MachineState State { get; set; } = MachineState.Stopped;

        public int Posts { get; private set; }

        public bool LastPostRanInline { get; private set; }

        public void Post(Action action)
        {
            ArgumentNullException.ThrowIfNull(action);
            Posts++;
            LastPostRanInline = true;
            action();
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

    private sealed class FaultingCharacterDevice : ICharacterDevice
    {
        public event Action? CharacterRomChanged;

        public string Name => "Faulting Character";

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

        public long GlyphVersion { get; set; } = 1;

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
                throw new InvalidOperationException("requested capture boom");
            }

            destination.Clear();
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

    private sealed class PipelineFixture
    {
        private bool firstCapture = true;

        private PipelineFixture(
            Scheduler scheduler,
            VideoDevice video,
            byte[] ram,
            Composite560Out output,
            VideoPipelineHub<Pocket2CapturedState> hub,
            TestMachine machine)
        {
            Scheduler = scheduler;
            Video = video;
            Ram = ram;
            Output = output;
            Hub = hub;
            Machine = machine;
        }

        internal Scheduler Scheduler { get; }

        internal VideoDevice Video { get; }

        internal byte[] Ram { get; }

        internal Composite560Out Output { get; }

        internal VideoPipelineHub<Pocket2CapturedState> Hub { get; }

        internal TestMachine Machine { get; }

        internal static PipelineFixture Create(ILogger? logger = null, ICharacterDevice? characterDevice = null)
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
            bus.Setup(value => value.Read8(in It.Ref<BusAccess>.IsAny)).Returns((byte)0);
            bus.Setup(value => value.Write8(in It.Ref<BusAccess>.IsAny, It.IsAny<byte>()));

            var context = new EventContext(scheduler, signals.Object, bus.Object);
            scheduler.SetEventContext(context);
            var ram = new byte[0x10000];
            var provider = new Mock<IMainMemoryProvider>(MockBehavior.Strict);
            provider.SetupGet(value => value.MainRam).Returns(ram.AsMemory());
            provider.Setup(value => value.ReadMainRam(It.IsAny<ushort>())).Returns((ushort address) => ram[address]);
            context.AddComponent(provider.Object);
            context.AddComponent(new MachineLogger((logger ?? Logger.None).ForContext<VideoPipelineFrameReadyTests>()));
            if (characterDevice is not null)
            {
                context.AddComponent(characterDevice);
            }

            var video = new VideoDevice();
            context.AddComponent(video);
            video.Initialize(context);

            var output = new Composite560Out();
            var adapter = new Composite560HubOutput(output);
            var machine = new TestMachine();
            var hub = new VideoPipelineHub<Pocket2CapturedState>(
                video,
                new Pocket2VideoScanner(),
                [adapter],
                logger ?? Logger.None,
                readMachineState: () => machine.State,
                machineDispatcher: machine);
            return new PipelineFixture(scheduler, video, ram, output, hub, machine);
        }

        internal void AdvanceToNextVBlankStart()
        {
            ulong amount = firstCapture
                ? VideoDevice.CyclesPerFrame - VideoDevice.VBlankDurationCycles
                : VideoDevice.CyclesPerFrame;
            firstCapture = false;
            Scheduler.Advance(new Cycle(amount));
        }

        internal void Advance(ulong targetCycle)
        {
            ulong now = Scheduler.Now;
            if (targetCycle > now)
            {
                Scheduler.Advance(new Cycle(targetCycle - now));
            }
        }
    }
}