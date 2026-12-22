// <copyright file="VideoDebugSwitchLogTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Interfaces.Signaling;
using BadMango.Emulator.Devices.Interfaces;

using Moq;
using Serilog.Core;

/// <summary>
/// Debug-only switch-log copies from the video pipeline hub.
/// </summary>
[TestFixture]
public sealed class VideoDebugSwitchLogTests
{
    /// <summary>
    /// The debug read returns false before the first frame.
    /// </summary>
    [Test]
    public void TryCopyLatestSwitchLog_BeforeFirstFrame_ReturnsFalse()
    {
        (VideoDevice video, VideoPipelineHub<Pocket2CapturedState> hub, Composite560HubOutput _) = CreatePipeline();
        using (hub)
        {
            Assert.That(hub.TryCopyLatestSwitchLog(out VideoDebugSwitchLog log), Is.False);
            Assert.That(log, Is.Null);
            _ = video;
        }
    }

    /// <summary>
    /// The copy stays valid after later captures reuse the slot, and the read does not scan,
    /// generate a signal, or provide a frame.
    /// </summary>
    [Test]
    public void TryCopyLatestSwitchLog_CopiesUnderHubLock_AndLeavesConsumerCountersUnchanged()
    {
        (VideoDevice video, VideoPipelineHub<Pocket2CapturedState> hub, Composite560HubOutput _) = CreatePipeline();
        using (hub)
        {
            video.RecordAt(DisplaySwitch.Page2, true, 10);
            video.CaptureAndPublishForTest(65);
            VideoPipelineStats before = hub.GetStats();

            Assert.That(hub.TryCopyLatestSwitchLog(out VideoDebugSwitchLog first), Is.True);
            DisplaySwitchEvent[] snapshot = first.Events.ToArray();
            ulong firstSequence = first.Sequence;

            video.RecordAt(DisplaySwitch.HiRes, true, 80);
            video.CaptureAndPublishForTest(130);
            video.CaptureAndPublishForTest(195);
            video.CaptureAndPublishForTest(260);

            VideoPipelineStats after = hub.GetStats();
            Assert.Multiple(() =>
            {
                Assert.That(first.Sequence, Is.EqualTo(firstSequence));
                Assert.That(first.Events.ToArray(), Is.EqualTo(snapshot));
                Assert.That(snapshot, Has.Length.EqualTo(1));
                Assert.That(snapshot[0].Switch, Is.EqualTo(DisplaySwitch.Page2));
                Assert.That(snapshot[0].Value, Is.True);
                Assert.That(after.Scans, Is.EqualTo(before.Scans));
                Assert.That(after.SignalsGenerated, Is.EqualTo(before.SignalsGenerated));
                Assert.That(after.FramesProvided, Is.EqualTo(before.FramesProvided));
                Assert.That(after.LatestSequence, Is.GreaterThan(firstSequence));
            });

            Assert.That(hub.TryCopyLatestSwitchLog(out VideoDebugSwitchLog latest), Is.True);
            Assert.That(latest.Sequence, Is.EqualTo(after.LatestSequence));
        }
    }

    /// <summary>
    /// After the hub is disposed, the debug read returns false.
    /// </summary>
    [Test]
    public void TryCopyLatestSwitchLog_AfterDispose_ReturnsFalse()
    {
        (VideoDevice video, VideoPipelineHub<Pocket2CapturedState> hub, Composite560HubOutput _) = CreatePipeline();
        video.CaptureAndPublishForTest(1);
        hub.Dispose();
        Assert.That(hub.TryCopyLatestSwitchLog(out _), Is.False);
    }

    private static (VideoDevice Video, VideoPipelineHub<Pocket2CapturedState> Hub, Composite560HubOutput Output) CreatePipeline()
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
        context.AddComponent(new MachineLogger(Logger.None.ForContext<VideoDebugSwitchLogTests>()));
        var video = new VideoDevice();
        context.AddComponent(video);
        video.Initialize(context);

        var output = new Composite560Out();
        var adapter = new Composite560HubOutput(output);
        var hub = new VideoPipelineHub<Pocket2CapturedState>(
            video,
            new Pocket2VideoScanner(),
            [adapter],
            Logger.None);
        return (video, hub, adapter);
    }
}