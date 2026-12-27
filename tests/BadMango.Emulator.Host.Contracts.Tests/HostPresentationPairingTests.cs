// <copyright file="HostPresentationPairingTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Contracts.Tests;

/// <summary>
/// Runtime pairing, output listing, provider options, and latest-frame loopback behavior.
/// </summary>
[TestFixture]
public sealed class HostPresentationPairingTests
{
    /// <summary>
    /// NTSC on RGB and RGB on composite are rejected. Unknown outputs are rejected.
    /// </summary>
    [Test]
    public void Subscribe_RejectsMismatchedMonitorAndUnknownOutput()
    {
        using LoopbackHostSession session = HostSessions.Open();
        MachineId composite = HostSessions.Add(session, "Composite");
        MachineId rgb = HostSessions.Add(session, "Rgb", output: HostVideoKind.Rgb);

        Assert.Throws<InvalidOperationException>(() => session.Presentation.Subscribe(composite, "ntsc-on-rgb", HostMonitorChoice.Rgb));
        Assert.Throws<InvalidOperationException>(() => session.Presentation.Subscribe(rgb, "rgb-ntsc", HostMonitorChoice.Ntsc));
        Assert.Throws<InvalidOperationException>(() => session.Presentation.Subscribe(composite, "missing", "vga", HostMonitorChoice.Ntsc));
        Assert.Throws<InvalidOperationException>(() =>
            session.Presentation.Subscribe(composite, "green-ntsc-options", "composite", HostMonitorChoice.Green, new HostProviderOptions(HostMonitorChoice.Ntsc)));
    }

    /// <summary>
    /// Provider options survive subscribe and SetMonitor, and ListOutputs reports the live outputs.
    /// </summary>
    [Test]
    public void Subscribe_RoundTripsProviderOptionsAndListsOutputs()
    {
        using LoopbackHostSession session = HostSessions.Open();
        MachineId id = HostSessions.Add(session, "Workshop");
        ((ILoopbackMachineEdge)session).SetOutputs(
            id,
            [
                new HostVideoOutputInfo("composite", 0, HostVideoKind.Composite),
                new HostVideoOutputInfo("rgb", 1, HostVideoKind.Rgb),
            ]);

        IReadOnlyList<HostVideoOutputInfo> outputs = session.Presentation.ListOutputs(id);
        HostProviderOptions ntsc = new(HostMonitorChoice.Ntsc, Decoder: 0, CrispLoRes: false);
        using IPresentationSubscription window = session.Presentation.Subscribe(id, "main", "composite", HostMonitorChoice.Ntsc, ntsc);

        Assert.Multiple(() =>
        {
            Assert.That(outputs, Has.Count.EqualTo(2));
            Assert.That(outputs[1].Name, Is.EqualTo("rgb"));
            Assert.That(window.OutputName, Is.EqualTo("composite"));
            Assert.That(window.OutputKind, Is.EqualTo(HostVideoKind.Composite));
            Assert.That(window.ProviderOptions, Is.EqualTo(ntsc));
        });

        HostProviderOptions shaded = new(HostMonitorChoice.Green, MonochromeMode: 1, MonochromeTextLines: false);
        window.SetMonitor(HostMonitorChoice.Green, shaded);
        Assert.That(window.Monitor, Is.EqualTo(HostMonitorChoice.Green));
        Assert.That(window.ProviderOptions, Is.EqualTo(shaded));
        Assert.Throws<InvalidOperationException>(() => window.SetMonitor(HostMonitorChoice.Rgb));
    }

    /// <summary>
    /// An RGB sample may carry a raw RGB signal beside the finished frame.
    /// </summary>
    [Test]
    public void RgbSample_AcceptsFinishedFrameAndOptionalRgbSignal()
    {
        using LoopbackHostSession session = HostSessions.Open();
        MachineId id = HostSessions.Add(session, "Rgb", output: HostVideoKind.Rgb);
        using IPresentationSubscription window = session.Presentation.Subscribe(id, "main");
        HostBgraFrame frame = new(4, 100, 1, 1, 4, new byte[] { 1, 2, 3, 4 });
        HostRgbSignal rgb = new(4, 100, 1, 1, 1, new byte[] { 1, 2, 3, 4 }, 0, 0, default, default, default, default);
        HostPresentationSample sample = new(HostVideoKind.Rgb, 4, 100, frame, null, "rgb", rgb);
        ((ILoopbackMachineEdge)session).PublishFrame(id, sample);

        Assert.That(window.TryReadLatest(out HostPresentationSample? read), Is.True);
        Assert.That(read, Is.SameAs(sample));
        Assert.That(read!.RgbSignal, Is.SameAs(rgb));
    }

    /// <summary>
    /// A consumer that never drains does not block another consumer. Latest-wins still holds.
    /// </summary>
    [Test]
    public void SlowConsumer_DoesNotBlockAnotherReader()
    {
        using LoopbackHostSession session = HostSessions.Open();
        MachineId id = HostSessions.Add(session, "Workshop");
        using IPresentationSubscription slow = session.Presentation.Subscribe(id, "slow");
        using IPresentationSubscription fast = session.Presentation.Subscribe(id, "fast");
        ILoopbackMachineEdge edge = session;

        for (ulong sequence = 1; sequence <= 5; sequence++)
        {
            HostBgraFrame frame = new(sequence, sequence, 1, 1, 4, new byte[] { (byte)sequence, 0, 0, 0xFF });
            edge.PublishFrame(id, new HostPresentationSample(HostVideoKind.Composite, sequence, sequence, frame, null));
            Assert.That(fast.TryReadLatest(out HostPresentationSample? sample), Is.True);
            Assert.That(sample!.Sequence, Is.EqualTo(sequence));
        }

        Assert.That(slow.TryReadLatest(out HostPresentationSample? latest), Is.True);
        Assert.That(latest!.Sequence, Is.EqualTo(5ul));
    }

    /// <summary>
    /// Composite and RGB outputs on one machine keep independent latest samples.
    /// </summary>
    [Test]
    public void MultiOutput_ReadersSeeOnlyTheirOutputSample()
    {
        using LoopbackHostSession session = HostSessions.Open();
        MachineId id = HostSessions.Add(session, "Workshop");
        ILoopbackMachineEdge edge = session;
        edge.SetOutputs(
            id,
            [
                new HostVideoOutputInfo("composite", 0, HostVideoKind.Composite),
                new HostVideoOutputInfo("rgb", 1, HostVideoKind.Rgb),
            ]);

        using IPresentationSubscription composite = session.Presentation.Subscribe(id, "comp", "composite", HostMonitorChoice.Ntsc);
        using IPresentationSubscription rgb = session.Presentation.Subscribe(id, "rgb", "rgb", HostMonitorChoice.Rgb);

        HostPresentationSample compositeSample = new(
            HostVideoKind.Composite,
            1,
            10,
            null,
            new HostCompositeSignal(1, 10, 8, 1, new byte[72], new byte[] { 0x01 }),
            "composite");
        HostPresentationSample rgbSample = new(
            HostVideoKind.Rgb,
            2,
            20,
            new HostBgraFrame(2, 20, 1, 1, 4, new byte[] { 9, 8, 7, 6 }),
            null,
            "rgb");
        edge.PublishFrame(id, compositeSample);
        edge.PublishFrame(id, rgbSample);

        Assert.That(composite.TryReadLatest(out HostPresentationSample? compositeRead), Is.True);
        Assert.That(compositeRead, Is.SameAs(compositeSample));
        Assert.That(rgb.TryReadLatest(out HostPresentationSample? rgbRead), Is.True);
        Assert.That(rgbRead, Is.SameAs(rgbSample));
        Assert.That(composite.Timing.LastSequence, Is.EqualTo(1ul));
        Assert.That(rgb.Timing.LastSequence, Is.EqualTo(2ul));

        using VideoStreamPacket packet = VideoStreamCodec.EncodeComposite(compositeSample.Signal!, new VideoStreamIdentity(id.Value, "composite", 0));
        packet.EnsureIdentity(id.Value, composite.OutputName);
        Assert.Throws<InvalidOperationException>(() => packet.EnsureIdentity(id.Value, rgb.OutputName));
    }
}