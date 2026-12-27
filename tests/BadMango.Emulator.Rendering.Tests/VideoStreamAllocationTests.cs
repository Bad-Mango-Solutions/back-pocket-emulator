// <copyright file="VideoStreamAllocationTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering.Tests;

using BadMango.Emulator.Devices;
using BadMango.Emulator.Host.Contracts;

/// <summary>
/// Zero-copy views and latest-frame publication allocate nothing after warm-up.
/// </summary>
[TestFixture]
public sealed class VideoStreamAllocationTests
{
    private volatile int sink;

    /// <summary>
    /// Wrapping a leased composite signal on the hot path allocates 0 B after warm-up.
    /// </summary>
    [Test]
    public void WrapComposite_AllocatesZeroBytes_For1000IterationsAfterWarmup()
    {
        GoldenCompositeSignal signal = GoldenCompositeSignal.ExerciseFrame();
        var mapper = new HostPresentationMapper();
        HostCompositeSignal warm = mapper.WrapComposite(signal);
        sink = warm.Dots.Span[0];

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            HostCompositeSignal host = mapper.WrapComposite(signal);
            sink += host.Dots.Span[i % host.Dots.Length] + host.LineFlags.Span[i % host.LineFlags.Length];
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.That(allocated, Is.Zero, $"sink {sink}");
        Assert.That(warm.Dots.Length, Is.EqualTo(signal.Lines * signal.StrideWords * 8));
    }

    /// <summary>
    /// Mapping a decoded packet onto host records allocates 0 B after warm-up.
    /// </summary>
    [Test]
    public void PacketDecode_AllocatesZeroBytes_For1000IterationsAfterWarmup()
    {
        GoldenCompositeSignal signal = GoldenCompositeSignal.ExerciseFrame();
        using VideoStreamPacket packet = VideoStreamSignals.EncodeComposite(signal, new VideoStreamIdentity("m", "composite", 0));
        sink = packet.ToCompositeSignal().Dots.Span[0];

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            HostCompositeSignal host = packet.ToCompositeSignal();
            sink += host.Dots.Span[i % host.Dots.Length];
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.That(allocated, Is.Zero, $"sink {sink}");
    }

    /// <summary>
    /// Latest-slot publish and acquire stay non-blocking. A held reader keeps its buffer valid until it releases the lease.
    /// </summary>
    [Test]
    public void LatestSlot_SlowConsumerDoesNotBlock_AndReleasesLeases()
    {
        using var slot = new VideoStreamLatestSlot();
        var first = new TrackingLease();
        var second = new TrackingLease();
        var unread = new TrackingLease();
        byte[] firstPixels = [1, 2, 3, 4];
        HostPresentationSample sample1 = new(HostVideoKind.Composite, 1, 1, new HostBgraFrame(1, 1, 1, 1, 4, firstPixels), null);
        HostPresentationSample sample2 = new(HostVideoKind.Composite, 2, 2, new HostBgraFrame(2, 2, 1, 1, 4, new byte[] { 5, 6, 7, 8 }), null);
        HostPresentationSample sample3 = new(HostVideoKind.Composite, 3, 3, new HostBgraFrame(3, 3, 1, 1, 4, new byte[] { 9, 9, 9, 9 }), null);

        slot.Publish(sample1, first);
        Assert.That(slot.TryAcquireLatest(out VideoStreamSampleLease held), Is.True);
        Assert.That(held.Sample, Is.SameAs(sample1));
        Assert.That(held.Sample.Frame!.Bgra.Span[0], Is.EqualTo(1));

        slot.Publish(sample2, second);
        Assert.That(first.Disposed, Is.False);
        Assert.That(held.IsHeld, Is.True);
        Assert.That(held.Sample.Frame!.Bgra.Span[0], Is.EqualTo(1));
        Assert.That(slot.TryAcquireLatest(out VideoStreamSampleLease latest), Is.True);
        Assert.That(latest.Sample, Is.SameAs(sample2));

        held.Dispose();
        Assert.Throws<ObjectDisposedException>(() => _ = held.Sample);
        Assert.That(first.Disposed, Is.True);
        Assert.That(second.Disposed, Is.False);

        latest.Dispose();
        slot.Publish(sample3, unread);
        Assert.That(second.Disposed, Is.True);
        Assert.That(unread.Disposed, Is.False);

        slot.Dispose();
        Assert.That(unread.Disposed, Is.True);
    }

    /// <summary>
    /// Acquiring and releasing the latest sample after warm-up allocates 0 B.
    /// </summary>
    [Test]
    public void LatestSlot_TryAcquireLatest_AllocatesZeroBytes_For1000IterationsAfterWarmup()
    {
        using var slot = new VideoStreamLatestSlot();
        HostPresentationSample sample = new(HostVideoKind.Composite, 1, 1, new HostBgraFrame(1, 1, 1, 1, 4, new byte[] { 1, 2, 3, 4 }), null);
        slot.Publish(sample);
        Assert.That(slot.TryAcquireLatest(out VideoStreamSampleLease warm), Is.True);
        warm.Dispose();

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            slot.TryAcquireLatest(out VideoStreamSampleLease read);
            sink += (int)read.Sample.Sequence;
            read.Dispose();
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.That(allocated, Is.Zero, $"sink {sink}");
    }

    /// <summary>
    /// Publishing a second RGB sample does not mutate the first sample's packed side data.
    /// </summary>
    [Test]
    public void WrapRgb_SecondPublish_DoesNotMutateFirstSample()
    {
        RgbSignal first = BuildRgb(textOn: true, palette: 1);
        RgbSignal second = BuildRgb(textOn: false, palette: 0);
        var mapper = new HostPresentationMapper();
        using HostMappedSample mappedFirst = mapper.WrapRgb(first);
        byte[] palette = mappedFirst.Sample.RgbSignal!.HiResPalette.ToArray();
        byte[] text = mappedFirst.Sample.RgbSignal.TextFetches.ToArray();

        using HostMappedSample mappedSecond = mapper.WrapRgb(second);
        Assert.That(mappedFirst.Sample.RgbSignal.HiResPalette.ToArray(), Is.EqualTo(palette));
        Assert.That(mappedFirst.Sample.RgbSignal.TextFetches.ToArray(), Is.EqualTo(text));
        Assert.That(mappedSecond.Sample.RgbSignal!.HiResPalette.Span[0], Is.EqualTo(0));
        Assert.That(mappedFirst.Sample.Frame, Is.Not.Null);
        Assert.That(mappedFirst.Sample.Kind, Is.EqualTo(HostVideoKind.Rgb));
    }

    /// <summary>
    /// Re-wrapping the same RGB signal after disposing the prior sample returns a fresh, valid sample.
    /// </summary>
    [Test]
    public void WrapRgb_AfterDispose_RewrappingSameSignalReturnsFreshSample()
    {
        RgbSignal signal = BuildRgb(textOn: true, palette: 1);
        var mapper = new HostPresentationMapper();
        HostMappedSample first = mapper.WrapRgb(signal);
        first.Dispose();

        using HostMappedSample second = mapper.WrapRgb(signal);
        Assert.That(second, Is.Not.SameAs(first));
        Assert.That(second.Sample.RgbSignal!.HiResPalette.Span[0], Is.EqualTo(1));
        Assert.That(second.Sample.RgbSignal.TextFetches.Span[0], Is.EqualTo(0xFF));
    }

    private static RgbSignal BuildRgb(bool textOn, byte palette)
    {
        var signal = new RgbSignal();
        var text = new bool[ScannerAddress.FetchesPerLine];
        var six = new bool[ScannerAddress.FetchesPerLine];
        var bits = new byte[RgbSignal.HiResColumns];
        var palettes = new byte[ScannerAddress.FetchesPerLine];
        Array.Fill(text, textOn);
        Array.Fill(palettes, palette);
        for (int y = 0; y < signal.Height; y++)
        {
            signal.SetTextFetches(y, text);
            signal.SetSixColorLine(y, six, bits, palettes);
        }

        return signal;
    }

    private sealed class TrackingLease : IDisposable
    {
        public bool Disposed { get; private set; }

        public void Dispose()
        {
            Disposed = true;
        }
    }
}