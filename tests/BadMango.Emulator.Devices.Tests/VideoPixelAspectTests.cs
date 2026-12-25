// <copyright file="VideoPixelAspectTests.cs" company="Bad Mango Solutions">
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
/// Source pixel aspect ratio (PAR) on Pocket2e signals and frames, and hub propagation of a square-pixel hint.
/// </summary>
[TestFixture]
public sealed class VideoPixelAspectTests
{
    /// <summary>
    /// A default <see cref="VideoFrameInfo"/> reports pixel aspect ratio 2.
    /// </summary>
    [Test]
    public void VideoFrameInfo_DefaultPixelAspectY_IsTwo()
    {
        var info = new VideoFrameInfo(1, 2, 4, 2, 4);
        Assert.That(info.PixelAspectY, Is.EqualTo(2));
    }

    /// <summary>
    /// Pocket2e composite and RGB signals report pixel aspect ratio 2, and decoded frames carry the same value.
    /// </summary>
    [Test]
    public void Pocket2eSignalsAndDecodedFrames_ReportPixelAspectYTwo()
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
                Assert.That(compositeSignal.Signal.PixelAspectY, Is.EqualTo(2));
                Assert.That(rgbSignal.Signal.PixelAspectY, Is.EqualTo(2));
                Assert.That(new Composite560Signal().PixelAspectY, Is.EqualTo(2));
                Assert.That(new RgbSignal().PixelAspectY, Is.EqualTo(2));
                Assert.That(compositeFrame.Info.PixelAspectY, Is.EqualTo(2));
                Assert.That(ntscFrame.Info.PixelAspectY, Is.EqualTo(2));
                Assert.That(rgbFrame.Info.PixelAspectY, Is.EqualTo(2));
            });
        }
    }

    /// <summary>
    /// A test signal that reports square 1:1 pixels reaches the published signal
    /// and the decoded <see cref="VideoFrameInfo"/>.
    /// </summary>
    [Test]
    public void SquarePixelAspectY_PropagatesThroughHubToSignalAndFrame()
    {
        (VideoDevice video, _) = CreateVideo();
        var probe = new PixelAspectProbeOutput(1);
        using var hub = new VideoPipelineHub<Pocket2CapturedState>(
            video,
            new Pocket2VideoScanner(),
            [probe],
            Logger.None);
        video.CaptureAndPublishForTest(12);

        Assert.That(hub.TryAcquireSignal(probe, out SignalLease<PixelAspectProbeSignal> signal), Is.True);
        Assert.That(hub.TryAcquireFrame(probe, new PixelAspectProbeFrameProvider(), out VideoFrame frame), Is.True);
        using (signal)
        using (frame)
        {
            Assert.Multiple(() =>
            {
                Assert.That(signal.Signal.PixelAspectY, Is.EqualTo(1));
                Assert.That(frame.Info.PixelAspectY, Is.EqualTo(1));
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

    private sealed class PixelAspectProbeSignal : IVideoSignal, ISignalPublication
    {
        public PixelAspectProbeSignal(int pixelAspectY)
        {
            PixelAspectY = pixelAspectY;
        }

        public ulong Sequence { get; private set; }

        public ulong Cycle { get; private set; }

        public uint BorderColor => 0xFF000000;

        public int PixelAspectY { get; }

        public void SetPublication(ulong sequence, ulong cycle)
        {
            Sequence = sequence;
            Cycle = cycle;
        }
    }

    private sealed class PixelAspectProbeOutput : IHubOutput
    {
        private readonly int pixelAspectY;

        internal PixelAspectProbeOutput(int pixelAspectY)
        {
            this.pixelAspectY = pixelAspectY;
        }

        public string Name => "pixel-aspect-probe";

        public IVideoSignal CreateSignal() => new PixelAspectProbeSignal(pixelAspectY);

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

    private sealed class PixelAspectProbeFrameProvider : IFrameProvider<PixelAspectProbeSignal>
    {
        public string Id => "pixel-aspect-probe";

        public string DisplayName => "Pixel aspect probe";

        public FrameProviderOptions Options { get; } = new MonochromeOptions();

        public VideoFrameGeometry GetOutputGeometry(PixelAspectProbeSignal signal)
        {
            _ = signal;
            return new VideoFrameGeometry(4, 2, 4);
        }

        public void Provide(PixelAspectProbeSignal signal, Span<uint> bgraOutput)
        {
            _ = signal;
            bgraOutput.Clear();
        }
    }
}