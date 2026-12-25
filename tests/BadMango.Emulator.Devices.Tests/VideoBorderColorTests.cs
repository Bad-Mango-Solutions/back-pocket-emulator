// <copyright file="VideoBorderColorTests.cs" company="Bad Mango Solutions">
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

using Serilog.Core;

/// <summary>
/// Border color on Pocket2e signals and frames, and hub propagation of a non-black value.
/// </summary>
[TestFixture]
public sealed class VideoBorderColorTests
{
    private const uint OpaqueBlack = 0xFF000000;
    private const uint ProbeBorder = 0xFF3366CC;

    /// <summary>
    /// A default <see cref="VideoFrameInfo"/> reports opaque black.
    /// </summary>
    [Test]
    public void VideoFrameInfo_DefaultBorderColor_IsOpaqueBlack()
    {
        var info = new VideoFrameInfo(1, 2, 4, 2, 4);
        Assert.That(info.BorderColor, Is.EqualTo(OpaqueBlack));
    }

    /// <summary>
    /// Pocket2e composite and RGB signals report opaque black, and decoded frames carry the same value.
    /// </summary>
    [Test]
    public void Pocket2eSignalsAndDecodedFrames_ReportOpaqueBlackBorder()
    {
        (VideoDevice video, _) = CreateVideo();
        var composite = new Composite560HubOutput(new Composite560Out());
        var rgb = new RgbHubOutput(new RgbOut());
        using var hub = new VideoPipelineHub<Pocket2CapturedState>(
            video,
            new Pocket2VideoScanner(),
            [composite, rgb],
            Logger.None);
        video.CaptureAndPublishForTest(40);

        Assert.That(hub.TryAcquireSignal(composite, out SignalLease<ICompositeSignal> compositeSignal), Is.True);
        Assert.That(hub.TryAcquireSignal(rgb, out SignalLease<IRgbSignal> rgbSignal), Is.True);
        Assert.That(hub.TryAcquireFrame(composite, new GreyscaleFrameProvider(), out VideoFrame compositeFrame), Is.True);
        Assert.That(hub.TryAcquireFrame(composite, new NtscFrameProvider(), out VideoFrame ntscFrame), Is.True);
        Assert.That(hub.TryAcquireFrame(rgb, new RgbFrameProvider(), out VideoFrame rgbFrame), Is.True);
        using (compositeSignal)
        using (rgbSignal)
        using (compositeFrame)
        using (ntscFrame)
        using (rgbFrame)
        {
            Assert.Multiple(() =>
            {
                Assert.That(compositeSignal.Signal.BorderColor, Is.EqualTo(OpaqueBlack));
                Assert.That(rgbSignal.Signal.BorderColor, Is.EqualTo(OpaqueBlack));
                Assert.That(new Composite560Signal().BorderColor, Is.EqualTo(OpaqueBlack));
                Assert.That(new RgbSignal().BorderColor, Is.EqualTo(OpaqueBlack));
                Assert.That(compositeFrame.Info.BorderColor, Is.EqualTo(OpaqueBlack));
                Assert.That(ntscFrame.Info.BorderColor, Is.EqualTo(OpaqueBlack));
                Assert.That(rgbFrame.Info.BorderColor, Is.EqualTo(OpaqueBlack));
            });
        }
    }

    /// <summary>
    /// A test signal that supplies a non-black border color reaches the published signal
    /// and the decoded <see cref="VideoFrameInfo"/>.
    /// </summary>
    [Test]
    public void NonBlackBorderColor_PropagatesThroughHubToSignalAndFrame()
    {
        (VideoDevice video, _) = CreateVideo();
        var probe = new BorderProbeOutput(ProbeBorder);
        using var hub = new VideoPipelineHub<Pocket2CapturedState>(
            video,
            new Pocket2VideoScanner(),
            [probe],
            Logger.None);
        video.CaptureAndPublishForTest(12);

        Assert.That(hub.TryAcquireSignal(probe, out SignalLease<BorderProbeSignal> signal), Is.True);
        Assert.That(hub.TryAcquireFrame(probe, new BorderProbeFrameProvider(), out VideoFrame frame), Is.True);
        using (signal)
        using (frame)
        {
            Assert.Multiple(() =>
            {
                Assert.That(signal.Signal.BorderColor, Is.EqualTo(ProbeBorder));
                Assert.That(frame.Info.BorderColor, Is.EqualTo(ProbeBorder));
                Assert.That(frame.Info.Sequence, Is.EqualTo(signal.Signal.Sequence));
            });
        }
    }

    private static (VideoDevice Video, byte[] Ram) CreateVideo()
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
        context.AddComponent(new MachineLogger(Logger.None));
        var video = new VideoDevice();
        context.AddComponent(video);
        video.Initialize(context);
        return (video, ram);
    }

    private sealed class BorderProbeSignal : IVideoSignal, ISignalPublication
    {
        public BorderProbeSignal(uint borderColor)
        {
            BorderColor = borderColor;
        }

        public ulong Sequence { get; private set; }

        public ulong Cycle { get; private set; }

        public uint BorderColor { get; }

        public int PixelAspectX => 1;

        public int PixelAspectY => 2;

        public void SetPublication(ulong sequence, ulong cycle)
        {
            Sequence = sequence;
            Cycle = cycle;
        }
    }

    private sealed class BorderProbeOutput : IHubOutput
    {
        private readonly uint borderColor;

        internal BorderProbeOutput(uint borderColor)
        {
            this.borderColor = borderColor;
        }

        public string Name => "border-probe";

        public IVideoSignal CreateSignal() => new BorderProbeSignal(borderColor);

        public void DispatchFrameReady(ulong sequence)
        {
            _ = sequence;
        }

        public void ReleaseFrameReadyHandlers()
        {
        }

        public void Generate(ScanFrame scan, IVideoSignal destination)
        {
            _ = scan;
            _ = destination;
        }
    }

    private sealed class BorderProbeFrameProvider : IFrameProvider<BorderProbeSignal>
    {
        public string Id => "border-probe";

        public string DisplayName => "Border probe";

        public FrameProviderOptions Options { get; } = new MonochromeOptions();

        public VideoFrameGeometry GetOutputGeometry(BorderProbeSignal signal)
        {
            _ = signal;
            return new VideoFrameGeometry(4, 2, 4);
        }

        public void Provide(BorderProbeSignal signal, Span<uint> bgraOutput)
        {
            _ = signal;
            bgraOutput.Clear();
        }
    }
}