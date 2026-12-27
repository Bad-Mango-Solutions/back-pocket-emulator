// <copyright file="VideoStreamAllocationTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering.Tests;

using BadMango.Emulator.Host.Contracts;

/// <summary>
/// Zero-copy views and latest-frame publication allocate nothing after warm-up.
/// </summary>
[TestFixture]
public sealed class VideoStreamAllocationTests
{
    private static volatile int sink;

    /// <summary>
    /// Wrapping a leased composite signal views the existing buffers. Reading those views allocates 0 B.
    /// </summary>
    [Test]
    public void WrapComposite_ViewReadsAllocateZeroBytes_For1000IterationsAfterWarmup()
    {
        GoldenCompositeSignal signal = GoldenCompositeSignal.ExerciseFrame();
        HostCompositeSignal host = HostPresentationMapping.WrapComposite(signal);
        sink = host.Dots.Span[0] + host.LineFlags.Span[0];

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            sink += host.Dots.Span[i % host.Dots.Length] + host.LineFlags.Span[i % host.LineFlags.Length];
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.That(allocated, Is.Zero, $"sink {sink}");
        Assert.That(host.Dots.Length, Is.EqualTo(signal.Lines * signal.StrideWords * 8));
    }

    /// <summary>
    /// Latest-slot publish and acquire stay non-blocking. A held lease is released when the slot moves on.
    /// </summary>
    [Test]
    public void LatestSlot_SlowConsumerDoesNotBlock_AndReleasesLeases()
    {
        using var slot = new VideoStreamLatestSlot();
        var first = new TrackingLease();
        var second = new TrackingLease();
        HostPresentationSample sample1 = new(HostVideoKind.Composite, 1, 1, new HostBgraFrame(1, 1, 1, 1, 4, new byte[] { 1, 2, 3, 4 }), null);
        HostPresentationSample sample2 = new(HostVideoKind.Composite, 2, 2, new HostBgraFrame(2, 2, 1, 1, 4, new byte[] { 5, 6, 7, 8 }), null);

        slot.Publish(sample1, first);
        Assert.That(slot.TryReadLatest(out HostPresentationSample? held), Is.True);
        Assert.That(held, Is.SameAs(sample1));

        slot.Publish(sample2, second);
        Assert.That(first.Disposed, Is.True);
        Assert.That(second.Disposed, Is.False);
        Assert.That(slot.TryReadLatest(out HostPresentationSample? latest), Is.True);
        Assert.That(latest, Is.SameAs(sample2));

        slot.Dispose();
        Assert.That(second.Disposed, Is.True);
    }

    /// <summary>
    /// Reading the latest sample after warm-up allocates 0 B.
    /// </summary>
    [Test]
    public void LatestSlot_TryReadLatest_AllocatesZeroBytes_For1000IterationsAfterWarmup()
    {
        using var slot = new VideoStreamLatestSlot();
        HostPresentationSample sample = new(HostVideoKind.Composite, 1, 1, new HostBgraFrame(1, 1, 1, 1, 4, new byte[] { 1, 2, 3, 4 }), null);
        slot.Publish(sample);
        Assert.That(slot.TryReadLatest(out _), Is.True);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            slot.TryReadLatest(out HostPresentationSample? read);
            sink += (int)read!.Sequence;
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.That(allocated, Is.Zero, $"sink {sink}");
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