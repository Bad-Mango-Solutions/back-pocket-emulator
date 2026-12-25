// <copyright file="VideoPipelineHubTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Collections.Concurrent;
using System.Runtime.InteropServices;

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
/// Hub caches, lease pools, the triple-buffer consumer, and pipeline errors.
/// </summary>
[TestFixture]
public sealed class VideoPipelineHubTests
{
    private const int MeasuredIterations = 1000;

    /// <summary>
    /// The producer sets the fresh flag. The consumer clears it and keeps the taken slot
    /// while later publishes land elsewhere. A slow consumer sees the newest frame.
    /// </summary>
    [Test]
    public void TripleBuffer_ConsumerOwnsFront_AndSlowConsumerSeesLatest()
    {
        var scanner = new ObservingScanner();
        (VideoDevice video, byte[] ram) = CreateVideo();
        var composite = new Composite560HubOutput(new Composite560Out());
        using var hub = CreateHub(video, scanner, [composite], Logger.None);

        ram[0x0400] = 0x11;
        video.CaptureAndPublishForTest(40);
        Assert.That(video.GetReadySwitchLogSlotWord() & VideoDevice.SwitchLogSlotFreshBit, Is.Not.Zero);
        Assert.That(video.GetReadySwitchLogSlot().Sequence, Is.EqualTo(1ul));

        Assert.That(hub.TryAcquireSignal(composite, out SignalLease<ICompositeSignal> held), Is.True);
        using (held)
        {
            Assert.Multiple(() =>
            {
                Assert.That(video.FrontSlotIsHeld(), Is.True);
                Assert.That(video.GetReadySwitchLogSlotWord() & VideoDevice.SwitchLogSlotFreshBit, Is.Zero);
                Assert.That(held.Signal.Sequence, Is.EqualTo(1ul));
                Assert.That(held.Signal.Cycle, Is.EqualTo(40ul));
                Assert.That(video.GetFrontSwitchLogSlot().Sequence, Is.EqualTo(1ul));
                Assert.That(video.GetFrontSwitchLogSlot().CapturedState.Main[0], Is.EqualTo(0x11));
            });

            for (int i = 0; i < 12; i++)
            {
                ram[0x0400] = 0x22;
                video.CaptureAndPublishForTest((ulong)(100 + i));
            }

            Assert.Multiple(() =>
            {
                Assert.That(video.GetFrontSwitchLogSlot().Sequence, Is.EqualTo(1ul));
                Assert.That(video.GetFrontSwitchLogSlot().CapturedState.Main[0], Is.EqualTo(0x11));
                Assert.That(held.Signal.Sequence, Is.EqualTo(1ul));
                Assert.That(held.Signal.Cycle, Is.EqualTo(40ul));
            });
        }

        ram[0x0400] = 0x33;
        video.CaptureAndPublishForTest(10);
        video.CaptureAndPublishForTest(20);
        video.CaptureAndPublishForTest(30);
        Assert.That(hub.TryAcquireSignal(composite, out SignalLease<ICompositeSignal> latest), Is.True);
        using (latest)
        {
            Assert.Multiple(() =>
            {
                Assert.That(latest.Signal.Sequence, Is.EqualTo(16ul));
                Assert.That(latest.Signal.Cycle, Is.EqualTo(30ul));
                Assert.That(scanner.ObservedSequence, Is.EqualTo(16ul));
                Assert.That(scanner.ObservedByte, Is.EqualTo(0x33));
                Assert.That(scanner.Torn, Is.Zero);
            });
        }
    }

    /// <summary>
    /// A constructed hub that nobody acquires does no scan, signal, or provide work.
    /// </summary>
    [Test]
    public void NoAcquire_DoesNoConsumerWork()
    {
        (VideoDevice video, byte[] ram) = CreateVideo();
        var composite = new Composite560HubOutput(new Composite560Out());
        using var hub = CreateHub(video, new Pocket2VideoScanner(), [composite], Logger.None);
        for (int i = 0; i < 5; i++)
        {
            ram[0x0400] = (byte)i;
            video.CaptureAndPublishForTest((ulong)(i + 1));
        }

        VideoPipelineStats stats = hub.GetStats();
        Assert.Multiple(() =>
        {
            Assert.That(stats.Scans, Is.Zero);
            Assert.That(stats.SignalsGenerated, Is.Zero);
            Assert.That(stats.FramesProvided, Is.Zero);
            Assert.That(stats.FramesCaptured, Is.EqualTo(5));
            Assert.That(stats.LatestSequence, Is.EqualTo(5ul));
            Assert.That(stats.SubscriberErrors, Is.Zero);
            Assert.That(stats.RecorderDroppedFrames, Is.Zero);
        });
    }

    /// <summary>
    /// Two consumers of one provider share the scan, signal, and frame. Two providers share
    /// the scan and signal and each provide once.
    /// </summary>
    [Test]
    public void SharedWork_CountsOneScanSignalAndProvide_AndOneCacheHit()
    {
        (VideoDevice video, _) = CreateVideo();
        var composite = new Composite560HubOutput(new Composite560Out());
        var probe = new ProbeOutput(video);
        using var hub = CreateHub(video, new Pocket2VideoScanner(), [composite, probe], Logger.None);
        video.CaptureAndPublishForTest(7);
        var greyscale = new GreyscaleFrameProvider();
        var greenscale = new GreenscaleFrameProvider();

        Assert.That(hub.TryAcquireFrame(composite, greyscale, out VideoFrame first), Is.True);
        Assert.That(hub.TryAcquireFrame(composite, greyscale, out VideoFrame second), Is.True);
        Assert.That(hub.TryAcquireSignal(probe, out SignalLease<ProbeSignal> probeLease), Is.True);
        VideoPipelineStats shared = hub.GetStats();
        Assert.Multiple(() =>
        {
            Assert.That(shared.Scans, Is.EqualTo(1));
            Assert.That(shared.SignalsGenerated, Is.EqualTo(2));
            Assert.That(shared.FramesProvided, Is.EqualTo(1));
            Assert.That(shared.CacheHits, Is.EqualTo(1));
            Assert.That(SamePixels(first, second), Is.True);
        });

        first.Dispose();
        second.Dispose();
        probeLease.Dispose();

        Assert.That(hub.TryAcquireFrame(composite, greenscale, out VideoFrame other), Is.True);
        other.Dispose();
        VideoPipelineStats both = hub.GetStats();
        Assert.Multiple(() =>
        {
            Assert.That(both.Scans, Is.EqualTo(1));
            Assert.That(both.SignalsGenerated, Is.EqualTo(2));
            Assert.That(both.FramesProvided, Is.EqualTo(2));
            Assert.That(both.CacheHits, Is.EqualTo(1));
        });
    }

    /// <summary>
    /// Equal NTSC options share one frame. Monochrome text lines and filtered YIQ do not.
    /// </summary>
    [Test]
    public void EqualOptions_ShareOneFrame_DifferentOptionsDoNot()
    {
        (VideoDevice video, _) = CreateVideo();
        var composite = new Composite560HubOutput(new Composite560Out());
        using var hub = CreateHub(video, new Pocket2VideoScanner(), [composite], Logger.None);
        video.CaptureAndPublishForTest(3);
        var left = new NtscFrameProvider();
        var right = new NtscFrameProvider();
        var fourDot = new NtscFrameProvider(new NtscOptions
        {
            Decoder = NtscDecoder.FourDotWindow,
            MonochromeTextLines = false,
            CrispLoRes = false,
        });
        var yiq = new NtscFrameProvider(new NtscOptions
        {
            Decoder = NtscDecoder.FilteredYiq,
            MonochromeTextLines = false,
            CrispLoRes = false,
        });

        Assert.That(hub.TryAcquireFrame(composite, left, out VideoFrame first), Is.True);
        Assert.That(hub.TryAcquireFrame(composite, right, out VideoFrame second), Is.True);
        Assert.That(hub.TryAcquireFrame(composite, fourDot, out VideoFrame fourDotFrame), Is.True);
        Assert.That(hub.TryAcquireFrame(composite, yiq, out VideoFrame yiqFrame), Is.True);
        VideoPipelineStats stats = hub.GetStats();
        Assert.Multiple(() =>
        {
            Assert.That(stats.FramesProvided, Is.EqualTo(3));
            Assert.That(stats.CacheHits, Is.EqualTo(1));
            Assert.That(SamePixels(first, second), Is.True);
            Assert.That(SamePixels(first, fourDotFrame), Is.False);
            Assert.That(SamePixels(first, yiqFrame), Is.False);
            Assert.That(SamePixels(fourDotFrame, yiqFrame), Is.False);
        });

        first.Dispose();
        second.Dispose();
        fourDotFrame.Dispose();
        yiqFrame.Dispose();
    }

    /// <summary>
    /// Scan, signal, and provide failures are logged with a stack trace, counted, and retried.
    /// Repeats are summarized at most every five seconds. The previous lease stays readable.
    /// </summary>
    [Test]
    public void ScanSignalAndProvideFailures_LogCountAndLeaveThePreviousFrame()
    {
        var clock = new MutableClock { Now = 1_000 };
        var sink = new ListSink();
        using Logger logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();
        var scanner = new FaultyScanner();
        (VideoDevice video, _) = CreateVideo(logger);
        var composite = new Composite560HubOutput(new Composite560Out());
        var probe = new ProbeOutput(video);
        var provider = new FaultyProvider();
        using var hub = CreateHub(video, scanner, [composite, probe], logger, clock.Read);

        video.CaptureAndPublishForTest(5);
        Assert.That(hub.TryAcquireFrame(composite, provider, out VideoFrame previous), Is.True);
        uint previousPixel = previous.Pixels.Span[0];
        Assert.That(hub.TryAcquireSignal(probe, out SignalLease<ProbeSignal> previousSignal), Is.True);
        ulong previousSignalSequence = previousSignal.Signal.Sequence;

        video.CaptureAndPublishForTest(6);
        scanner.Throw = true;
        Assert.That(hub.TryAcquireSignal(composite, out SignalLease<ICompositeSignal> missedScan), Is.False);
        Assert.That(hub.TryAcquireSignal(composite, out missedScan), Is.False);
        clock.Now += 5_000;
        Assert.That(hub.TryAcquireSignal(composite, out missedScan), Is.False);
        scanner.Throw = false;
        Assert.That(hub.TryAcquireSignal(composite, out SignalLease<ICompositeSignal> recoveredScan), Is.True);

        probe.Throw = true;
        video.CaptureAndPublishForTest(7);
        Assert.That(hub.TryAcquireSignal(probe, out SignalLease<ProbeSignal> missedSignal), Is.False);
        probe.Throw = false;
        Assert.That(hub.TryAcquireSignal(probe, out SignalLease<ProbeSignal> recoveredSignal), Is.True);

        provider.Throw = true;
        Assert.That(hub.TryAcquireFrame(composite, provider, out VideoFrame missedFrame), Is.False);
        provider.Throw = false;
        Assert.That(hub.TryAcquireFrame(composite, provider, out VideoFrame recoveredFrame), Is.True);

        VideoPipelineStats stats = hub.GetStats();
        Assert.Multiple(() =>
        {
            Assert.That(stats.ScanErrors, Is.EqualTo(3));
            Assert.That(stats.SignalErrors, Is.EqualTo(1));
            Assert.That(stats.ProvideErrors, Is.EqualTo(1));
            Assert.That(previous.Pixels.Span[0], Is.EqualTo(previousPixel));
            Assert.That(previousSignal.Signal.Sequence, Is.EqualTo(previousSignalSequence));
            Assert.That(recoveredScan.Signal.Sequence, Is.EqualTo(2ul));
            Assert.That(recoveredSignal.Signal.Sequence, Is.EqualTo(3ul));
            Assert.That(recoveredFrame.Info.Sequence, Is.EqualTo(3ul));
            Assert.That(sink.Events[0].Exception, Is.InstanceOf<InvalidOperationException>());
            Assert.That(sink.Events[0].Exception!.StackTrace, Is.Not.Null.And.Not.Empty);
            Assert.That(sink.Events[0].RenderMessage(), Does.Contain("scan"));
            Assert.That(CountRendered(sink, "more times"), Is.EqualTo(1));
        });

        previous.Dispose();
        previousSignal.Dispose();
        recoveredScan.Dispose();
        recoveredSignal.Dispose();
        recoveredFrame.Dispose();
    }

    /// <summary>
    /// A critical scan exception propagates and is not counted.
    /// </summary>
    [Test]
    public void CriticalScanException_PropagatesAndIsNotCounted()
    {
        var scanner = new FaultyScanner { ThrowCritical = true };
        (VideoDevice video, _) = CreateVideo();
        var composite = new Composite560HubOutput(new Composite560Out());
        using var hub = CreateHub(video, scanner, [composite], Logger.None);
        video.CaptureAndPublishForTest(1);

        Assert.Throws<InvalidProgramException>(() => hub.TryAcquireSignal(composite, out SignalLease<ICompositeSignal> _));
        Assert.That(hub.GetStats().ScanErrors, Is.Zero);
    }

    /// <summary>
    /// After disposal, acquires return false. A lease taken earlier stays readable until disposed.
    /// </summary>
    [Test]
    public void Dispose_IsIdempotent_AndKeepsAnOutstandingLeaseReadable()
    {
        (VideoDevice video, _) = CreateVideo();
        var composite = new Composite560HubOutput(new Composite560Out());
        var hub = CreateHub(video, new Pocket2VideoScanner(), [composite], Logger.None);
        video.CaptureAndPublishForTest(9);
        Assert.That(hub.TryAcquireFrame(composite, new GreyscaleFrameProvider(), out VideoFrame frame), Is.True);
        uint pixel = frame.Pixels.Span[0];

        hub.Dispose();
        hub.Dispose();

        Assert.Multiple(() =>
        {
            Assert.That(hub.TryAcquireSignal(composite, out SignalLease<ICompositeSignal> _), Is.False);
            Assert.That(hub.TryAcquireFrame(composite, new GreyscaleFrameProvider(), out VideoFrame _), Is.False);
            Assert.That(frame.Pixels.Span[0], Is.EqualTo(pixel));
        });

        frame.Dispose();
        Assert.That(() => _ = frame.Pixels, Throws.TypeOf<ObjectDisposedException>());
    }

    /// <summary>
    /// The producer keeps publishing while a consumer is blocked inside a scan.
    /// </summary>
    [Test]
    public void EmulatorThread_PublishesWhileConsumerScanIsBlocked()
    {
        var gate = new ManualResetEventSlim(false);
        var entered = new ManualResetEventSlim(false);
        var scanner = new GatedScanner(gate, entered);
        (VideoDevice video, _) = CreateVideo();
        var composite = new Composite560HubOutput(new Composite560Out());
        using var hub = CreateHub(video, scanner, [composite], Logger.None);
        video.CaptureAndPublishForTest(1);

        using var consumerDone = new ManualResetEventSlim(false);
        var consumer = new Thread(() =>
        {
            try
            {
                if (hub.TryAcquireSignal(composite, out SignalLease<ICompositeSignal> lease))
                {
                    lease.Dispose();
                }
            }
            finally
            {
                consumerDone.Set();
            }
        });
        consumer.Start();
        try
        {
            Assert.That(entered.Wait(TimeSpan.FromSeconds(15)), Is.True, "The consumer did not enter the scan.");
            var producer = new Thread(() =>
            {
                for (int i = 0; i < 100; i++)
                {
                    video.CaptureAndPublishForTest((ulong)(i + 2));
                }
            });
            producer.Start();
            Assert.That(producer.Join(TimeSpan.FromSeconds(15)), Is.True, "The emulator thread blocked on the consumer.");
            Assert.That(((ICaptureSource<Pocket2CapturedState>)video).PublishedSequence, Is.EqualTo(101ul));
        }
        finally
        {
            gate.Set();
            Assert.That(consumerDone.Wait(TimeSpan.FromSeconds(10)), Is.True);
        }
    }

    /// <summary>
    /// Four consumers acquire signals and frames while one thread publishes 10,000 captures.
    /// </summary>
    [Test]
    [CancelAfter(180000)]
    public void Concurrency_TenThousandFrames_NoTearAndNoOutstandingLeases()
    {
        var scanner = new ObservingScanner();
        (VideoDevice video, byte[] ram) = CreateVideo();
        var composite = new Composite560HubOutput(new Composite560Out());
        var probe = new ProbeOutput(video);
        using var hub = CreateHub(video, scanner, [composite, probe], Logger.None);
        var errors = new ConcurrentQueue<Exception>();
        int producerDone = 0;
        int acquires = 0;
        var providers = new IFrameProvider<ICompositeSignal>[]
        {
            new GreyscaleFrameProvider(),
            new GreenscaleFrameProvider(),
            new NtscFrameProvider(),
        };
        var probeProvider = new ProbeFrameProvider();

        using var consumersReady = new Barrier(5);
        var consumers = new Thread[4];
        for (int index = 0; index < consumers.Length; index++)
        {
            int role = index;
            consumers[index] = new Thread(() =>
            {
                try
                {
                    if (!consumersReady.SignalAndWait(TimeSpan.FromSeconds(30)))
                    {
                        throw new TimeoutException("Consumers were not all running before publishing started.");
                    }

                    while (Volatile.Read(ref producerDone) == 0)
                    {
                        if (AcquireRole(hub, composite, probe, providers, probeProvider, role))
                        {
                            Interlocked.Increment(ref acquires);
                        }
                    }
                }
                catch (Exception ex)
                {
                    errors.Enqueue(ex);
                }
            });
        }

        foreach (Thread consumer in consumers)
        {
            consumer.Start();
        }

        Assert.That(consumersReady.SignalAndWait(TimeSpan.FromSeconds(30)), Is.True, "Consumers did not start.");

        var producer = new Thread(() =>
        {
            try
            {
                for (int i = 0; i < 10_000; i++)
                {
                    ram[0x0400] = (byte)(i & 0xFF);
                    video.Record(DisplaySwitch.Mixed, (i & 1) == 0);
                    video.CaptureAndPublishForTest((ulong)(i + 1));
                }
            }
            catch (Exception ex)
            {
                errors.Enqueue(ex);
            }
            finally
            {
                Volatile.Write(ref producerDone, 1);
            }
        });
        producer.Start();
        Assert.That(producer.Join(TimeSpan.FromSeconds(60)), Is.True, "The producer did not finish.");
        foreach (Thread consumer in consumers)
        {
            Assert.That(consumer.Join(TimeSpan.FromSeconds(120)), Is.True, "A consumer did not finish.");
        }

        VideoPipelineStats stats = hub.GetStats();
        Assert.Multiple(() =>
        {
            Assert.That(errors, Is.Empty);
            Assert.That(acquires, Is.GreaterThan(0));
            Assert.That(scanner.Torn, Is.Zero);
            Assert.That(probe.Torn, Is.Zero);
            Assert.That(stats.LeasesOutstanding, Is.Zero);
            Assert.That(stats.FramesCaptured, Is.EqualTo(10_000));
            Assert.That(stats.LatestSequence, Is.EqualTo(10_000ul));
            Assert.That(stats.PoolExhausted, Is.Zero);
        });
    }

    /// <summary>
    /// Signal generation and every composite provider's provide allocate nothing after warm-up.
    /// </summary>
    [Test]
    [NonParallelizable]
    public void SignalAndFrameAcquire_AllocateZeroBytes_For1000Iterations()
    {
        const int WarmupIterations = 64;
        (VideoDevice video, _) = CreateVideo();
        var composite = new Composite560HubOutput(new Composite560Out());
        using var hub = CreateHub(video, new Pocket2VideoScanner(), [composite], Logger.None);
        IFrameProvider<ICompositeSignal>[] providers = new IFrameProvider<ICompositeSignal>[FrameProviders.For<ICompositeSignal>().Count];
        for (int i = 0; i < providers.Length; i++)
        {
            providers[i] = FrameProviders.For<ICompositeSignal>()[i];
        }

        ulong sequence = 1;
        bool warmupFailed = false;
        for (int i = 0; i < WarmupIterations; i++)
        {
            video.CaptureAndPublishForTest(sequence);
            sequence++;
            if (!hub.TryAcquireSignal(composite, out SignalLease<ICompositeSignal> warmSignal))
            {
                warmupFailed = true;
                break;
            }

            _ = warmSignal.Signal.Sequence;
            warmSignal.Dispose();
            for (int providerIndex = 0; providerIndex < providers.Length; providerIndex++)
            {
                if (!hub.TryAcquireFrame(composite, providers[providerIndex], out VideoFrame warmFrame))
                {
                    warmupFailed = true;
                    break;
                }

                _ = warmFrame.Pixels.Span[0];
                warmFrame.Dispose();
            }
        }

        Assert.That(warmupFailed, Is.False, "Warm-up acquire failed.");
        CollectBeforeMeasure();

        bool signalFailed = false;
        long signalBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < MeasuredIterations; i++)
        {
            video.CaptureAndPublishForTest(sequence);
            sequence++;
            if (!hub.TryAcquireSignal(composite, out SignalLease<ICompositeSignal> lease))
            {
                signalFailed = true;
                break;
            }

            _ = lease.Signal.Sequence;
            lease.Dispose();
        }

        long signalAllocated = GC.GetAllocatedBytesForCurrentThread() - signalBefore;
        Assert.Multiple(() =>
        {
            Assert.That(signalFailed, Is.False);
            Assert.That(signalAllocated, Is.Zero);
        });

        var frameAllocated = new long[providers.Length];
        var frameFailed = new bool[providers.Length];
        for (int providerIndex = 0; providerIndex < providers.Length; providerIndex++)
        {
            CollectBeforeMeasure();
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < MeasuredIterations; i++)
            {
                video.CaptureAndPublishForTest(sequence);
                sequence++;
                if (!hub.TryAcquireFrame(composite, providers[providerIndex], out VideoFrame frame))
                {
                    frameFailed[providerIndex] = true;
                    break;
                }

                _ = frame.Pixels.Span[0];
                frame.Dispose();
            }

            frameAllocated[providerIndex] = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.Multiple(() =>
        {
            for (int providerIndex = 0; providerIndex < providers.Length; providerIndex++)
            {
                Assert.That(frameFailed[providerIndex], Is.False, providers[providerIndex].Id);
                Assert.That(frameAllocated[providerIndex], Is.Zero, providers[providerIndex].Id);
            }
        });
    }

    /// <summary>
    /// Double dispose and a disposed copy leave the other holder's pixels valid.
    /// Default and disposed leases throw on read and do nothing on dispose.
    /// </summary>
    [Test]
    public void LeaseSafety_NoisyDispose_AndDefaultLeases()
    {
        (VideoDevice video, _) = CreateVideo();
        var composite = new Composite560HubOutput(new Composite560Out());
        var provider = new FaultyProvider();
        using var hub = CreateHub(video, new Pocket2VideoScanner(), [composite], Logger.None);
        video.CaptureAndPublishForTest(1);
        Assert.That(hub.TryAcquireFrame(composite, provider, out VideoFrame first), Is.True);
        Assert.That(hub.TryAcquireFrame(composite, provider, out VideoFrame second), Is.True);
        Assert.That(hub.TryAcquireSignal(composite, out SignalLease<ICompositeSignal> signalFirst), Is.True);
        Assert.That(hub.TryAcquireSignal(composite, out SignalLease<ICompositeSignal> signalSecond), Is.True);
        uint pixel = second.Pixels.Span[0];
        ICompositeSignal signal = signalSecond.Signal;

        video.CaptureAndPublishForTest(2);
        Assert.That(hub.TryAcquireFrame(composite, provider, out VideoFrame newer), Is.True);
        VideoFrame copy = first;
        first.Dispose();
        first.Dispose();
        copy.Dispose();
        SignalLease<ICompositeSignal> signalCopy = signalFirst;
        signalFirst.Dispose();
        signalFirst.Dispose();
        signalCopy.Dispose();

        Assert.Multiple(() =>
        {
            Assert.That(second.Pixels.Span[0], Is.EqualTo(pixel));
            Assert.That(second.IsBufferFree, Is.False);
            Assert.That(signalSecond.Signal, Is.SameAs(signal));
            Assert.That(hub.GetStats().LeasesOutstanding, Is.EqualTo(3));
        });

        second.Dispose();
        signalSecond.Dispose();
        Assert.Multiple(() =>
        {
            Assert.That(second.IsBufferFree, Is.True);
            Assert.That(() => _ = second.Pixels, Throws.TypeOf<ObjectDisposedException>());
            Assert.That(() => _ = signalSecond.Signal, Throws.TypeOf<ObjectDisposedException>());
        });

        newer.Dispose();
        Assert.That(() => default(VideoFrame).Dispose(), Throws.Nothing);
        Assert.That(() => _ = default(VideoFrame).Pixels, Throws.TypeOf<ObjectDisposedException>());
        Assert.That(() => default(SignalLease<ICompositeSignal>).Dispose(), Throws.Nothing);
        Assert.That(() => _ = default(SignalLease<ICompositeSignal>).Signal, Throws.TypeOf<ObjectDisposedException>());
        Assert.That(hub.GetStats().LeasesOutstanding, Is.Zero);
    }

    /// <summary>
    /// A 17th holder, and a 9th buffer once eight are held, fail and count pool exhaustion.
    /// </summary>
    [Test]
    public void PoolExhausted_OnSeventeenthHolder_AndOnNinthBuffer()
    {
        var sink = new ListSink();
        using Logger logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();
        (VideoDevice video, _) = CreateVideo();
        var composite = new Composite560HubOutput(new Composite560Out());
        var provider = new FaultyProvider();
        using var hub = CreateHub(video, new Pocket2VideoScanner(), [composite], logger);
        video.CaptureAndPublishForTest(1);
        var holders = new VideoFrame[FrameSlot.MaxHolders];
        for (int i = 0; i < holders.Length; i++)
        {
            Assert.That(hub.TryAcquireFrame(composite, provider, out holders[i]), Is.True, $"holder {i + 1}");
        }

        Assert.That(hub.TryAcquireFrame(composite, provider, out VideoFrame rejected), Is.False);
        Assert.That(hub.GetStats().PoolExhausted, Is.EqualTo(1));
        Assert.That(WarningCount(sink), Is.EqualTo(1));
        for (int i = 0; i < holders.Length; i++)
        {
            holders[i].Dispose();
        }

        var signals = new SignalLease<ICompositeSignal>[FrameSlot.MaxHolders];
        for (int i = 0; i < signals.Length; i++)
        {
            Assert.That(hub.TryAcquireSignal(composite, out signals[i]), Is.True, $"signal holder {i + 1}");
        }

        Assert.That(hub.TryAcquireSignal(composite, out SignalLease<ICompositeSignal> rejectedSignal), Is.False);
        Assert.That(hub.GetStats().PoolExhausted, Is.EqualTo(2));
        for (int i = 0; i < signals.Length; i++)
        {
            signals[i].Dispose();
        }

        var buffers = new VideoFrame[HubLeasePool.MaxBufferCount];
        for (int i = 0; i < buffers.Length; i++)
        {
            video.CaptureAndPublishForTest((ulong)(i + 2));
            Assert.That(hub.TryAcquireFrame(composite, provider, out buffers[i]), Is.True, $"buffer {i + 1}");
        }

        video.CaptureAndPublishForTest(100);
        Assert.That(hub.TryAcquireFrame(composite, provider, out VideoFrame ninth), Is.False);
        Assert.That(hub.GetStats().PoolExhausted, Is.EqualTo(3));

        var signalBuffers = new SignalLease<ICompositeSignal>[HubLeasePool.MaxBufferCount];
        for (int i = 0; i < signalBuffers.Length; i++)
        {
            video.CaptureAndPublishForTest((ulong)(200 + i));
            Assert.That(hub.TryAcquireSignal(composite, out signalBuffers[i]), Is.True, $"signal buffer {i + 1}");
        }

        video.CaptureAndPublishForTest(400);
        Assert.That(hub.TryAcquireSignal(composite, out SignalLease<ICompositeSignal> ninthSignal), Is.False);
        Assert.That(hub.GetStats().PoolExhausted, Is.EqualTo(4));

        for (int i = 0; i < buffers.Length; i++)
        {
            buffers[i].Dispose();
            signalBuffers[i].Dispose();
        }
    }

#if DEBUG
    /// <summary>
    /// A buffer kept past dispose reads the poison pattern once it is freed.
    /// </summary>
    [Test]
    public void FreedBuffers_ArePoisonedInDebug()
    {
        (VideoDevice video, _) = CreateVideo();
        var composite = new Composite560HubOutput(new Composite560Out());
        var provider = new FaultyProvider();
        using var hub = CreateHub(video, new Pocket2VideoScanner(), [composite], Logger.None);
        video.CaptureAndPublishForTest(1);
        Assert.That(hub.TryAcquireFrame(composite, provider, out VideoFrame frame), Is.True);
        Assert.That(hub.TryAcquireSignal(composite, out SignalLease<ICompositeSignal> signal), Is.True);
        ReadOnlyMemory<uint> pixels = frame.Pixels;
        ReadOnlyMemory<ulong> dots = signal.Signal.Dots;
        ReadOnlyMemory<ScanlineFlags> flags = signal.Signal.LineFlags;
        uint livePixel = pixels.Span[0];

        video.CaptureAndPublishForTest(2);
        Assert.That(hub.TryAcquireFrame(composite, provider, out VideoFrame newerFrame), Is.True);
        Assert.That(hub.TryAcquireSignal(composite, out SignalLease<ICompositeSignal> newerSignal), Is.True);
        Assert.That(pixels.Span[0], Is.EqualTo(livePixel));

        frame.Dispose();
        signal.Dispose();
        Assert.Multiple(() =>
        {
            Assert.That(pixels.Span.ToArray(), Is.All.EqualTo(VideoPoison.Pixel));
            Assert.That(dots.Span[0], Is.EqualTo(VideoPoison.Dot));
            Assert.That(flags.Span[0], Is.EqualTo(VideoPoison.Flag));
        });

        newerFrame.Dispose();
        newerSignal.Dispose();
    }
#endif

    private static bool AcquireRole(
        VideoPipelineHub<Pocket2CapturedState> hub,
        Composite560HubOutput composite,
        ProbeOutput probe,
        IFrameProvider<ICompositeSignal>[] providers,
        ProbeFrameProvider probeProvider,
        int role)
    {
        if (role == 3)
        {
            if (!hub.TryAcquireSignal(probe, out SignalLease<ProbeSignal> signal))
            {
                return false;
            }

            using (signal)
            {
                ProbeSignal value = signal.Signal;
                if (value.Sequence == 0 || value.Sequence != value.ObservedSequence)
                {
                    throw new InvalidOperationException("Probe signal sequence was torn.");
                }

                return hub.TryAcquireFrame(probe, probeProvider, out VideoFrame frame)
                    && ReadFrame(frame);
            }
        }

        if ((role & 1) == 0)
        {
            if (!hub.TryAcquireSignal(composite, out SignalLease<ICompositeSignal> signal))
            {
                return false;
            }

            using (signal)
            {
                if (signal.Signal.Sequence == 0 || signal.Signal.Dots.Length == 0)
                {
                    throw new InvalidOperationException("Composite signal was empty.");
                }
            }
        }

        IFrameProvider<ICompositeSignal> provider = providers[role % providers.Length];
        if (!hub.TryAcquireFrame(composite, provider, out VideoFrame leased))
        {
            return false;
        }

        return ReadFrame(leased);
    }

    private static bool ReadFrame(VideoFrame frame)
    {
        using (frame)
        {
            ReadOnlySpan<uint> pixels = frame.Pixels.Span;
            if (pixels.Length == 0 || frame.Info.Sequence == 0)
            {
                throw new InvalidOperationException("Frame was empty.");
            }

            uint first = pixels[0];
            uint last = pixels[^1];
            if (pixels[0] != first || pixels[^1] != last)
            {
                throw new InvalidOperationException("Frame pixels changed while held.");
            }

            return true;
        }
    }

    private static bool SamePixels(VideoFrame left, VideoFrame right)
    {
        bool leftArray = MemoryMarshal.TryGetArray(left.Pixels, out ArraySegment<uint> leftBits);
        bool rightArray = MemoryMarshal.TryGetArray(right.Pixels, out ArraySegment<uint> rightBits);
        return leftArray && rightArray && ReferenceEquals(leftBits.Array, rightBits.Array);
    }

    private static int CountRendered(ListSink sink, string text)
    {
        int count = 0;
        for (int i = 0; i < sink.Events.Count; i++)
        {
            if (sink.Events[i].RenderMessage().Contains(text, StringComparison.Ordinal))
            {
                count++;
            }
        }

        return count;
    }

    private static int WarningCount(ListSink sink)
    {
        int count = 0;
        for (int i = 0; i < sink.Events.Count; i++)
        {
            if (sink.Events[i].Level == LogEventLevel.Warning)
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

    private static VideoPipelineHub<Pocket2CapturedState> CreateHub(
        VideoDevice video,
        IVideoScanner<Pocket2CapturedState> scanner,
        IReadOnlyList<IHubOutput> outputs,
        ILogger logger,
        Func<long>? clock = null) =>
        new(video, scanner, outputs, logger, clock);

    private static (VideoDevice Video, byte[] Ram) CreateVideo(ILogger? logger = null)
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
        context.AddComponent(new MachineLogger((logger ?? Logger.None).ForContext<VideoPipelineHubTests>()));
        var video = new VideoDevice();
        context.AddComponent(video);
        video.Initialize(context);
        return (video, ram);
    }

    private sealed class MutableClock
    {
        internal long Now { get; set; }

        internal long Read() => Now;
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

    private sealed class ObservingScanner : IVideoScanner<Pocket2CapturedState>
    {
        private readonly Pocket2VideoScanner inner = new();
        private int torn;

        internal int Torn => Volatile.Read(ref torn);

        internal byte ObservedByte { get; private set; }

        internal ulong ObservedSequence { get; private set; }

        public void Scan(CapturedFrame<Pocket2CapturedState> frame, ScanFrame destination)
        {
            byte before = frame.State.Main[0];
            ulong sequence = frame.Sequence;
            inner.Scan(frame, destination);
            if (before != frame.State.Main[0] || sequence != frame.Sequence)
            {
                Interlocked.Increment(ref torn);
            }

            ObservedByte = before;
            ObservedSequence = sequence;
        }
    }

    private sealed class GatedScanner : IVideoScanner<Pocket2CapturedState>
    {
        private readonly Pocket2VideoScanner inner = new();
        private readonly ManualResetEventSlim gate;
        private readonly ManualResetEventSlim entered;
        private int blocked;

        internal GatedScanner(ManualResetEventSlim gate, ManualResetEventSlim entered)
        {
            this.gate = gate;
            this.entered = entered;
        }

        public void Scan(CapturedFrame<Pocket2CapturedState> frame, ScanFrame destination)
        {
            if (Interlocked.Exchange(ref blocked, 1) == 0)
            {
                entered.Set();
                gate.Wait();
            }

            inner.Scan(frame, destination);
        }
    }

    private sealed class FaultyScanner : IVideoScanner<Pocket2CapturedState>
    {
        private readonly Pocket2VideoScanner inner = new();

        internal bool Throw { get; set; }

        internal bool ThrowCritical { get; set; }

        public void Scan(CapturedFrame<Pocket2CapturedState> frame, ScanFrame destination)
        {
            if (ThrowCritical)
            {
                throw new InvalidProgramException("critical scan");
            }

            if (Throw)
            {
                throw new InvalidOperationException("scan boom");
            }

            inner.Scan(frame, destination);
        }
    }

    private sealed class ProbeSignal : IVideoSignal, ISignalPublication
    {
        public ulong Sequence { get; private set; }

        public ulong Cycle { get; private set; }

        public uint BorderColor { get; set; } = 0xFF000000;

        public int PixelAspectX { get; set; } = 1;

        public int PixelAspectY { get; set; } = 2;

        internal ulong ObservedSequence { get; set; }

        internal byte Marker { get; set; }

        public void SetPublication(ulong sequence, ulong cycle)
        {
            Sequence = sequence;
            Cycle = cycle;
        }
    }

    private sealed class ProbeOutput : IHubOutput
    {
        private readonly VideoDevice video;
        private int torn;

        internal ProbeOutput(VideoDevice video)
        {
            this.video = video;
        }

        public string Name => "probe";

        internal int Torn => Volatile.Read(ref torn);

        internal bool Throw { get; set; }

        public IVideoSignal CreateSignal() => new ProbeSignal();

        public void DispatchFrameReady(ulong sequence)
        {
            _ = sequence;
        }

        public void ReleaseFrameReadyHandlers()
        {
        }

        public void Generate(ScanFrame scan, IVideoSignal destination)
        {
            if (Throw)
            {
                throw new InvalidOperationException("signal boom");
            }

            DisplaySwitchLogSlot slot = video.GetFrontSwitchLogSlot();
            ulong sequence = slot.Sequence;
            byte marker = slot.CapturedState.Main[0];
            _ = scan.LineFlags.Length;
            if (slot.Sequence != sequence || slot.CapturedState.Main[0] != marker)
            {
                Interlocked.Increment(ref torn);
            }

            var probe = (ProbeSignal)destination;
            probe.ObservedSequence = sequence;
            probe.Marker = marker;
        }
    }

    private sealed class ProbeFrameProvider : IFrameProvider<ProbeSignal>
    {
        public string Id => "probe";

        public string DisplayName => "Probe";

        public FrameProviderOptions Options { get; } = new MonochromeOptions();

        public VideoFrameGeometry GetOutputGeometry(ProbeSignal signal) => new(4, 2, 4);

        public void Provide(ProbeSignal signal, Span<uint> bgraOutput)
        {
            bgraOutput.Clear();
            bgraOutput[0] = (uint)signal.Sequence;
            bgraOutput[^1] = signal.Marker;
        }
    }

    private sealed class FaultyProvider : IFrameProvider<ICompositeSignal>
    {
        public bool Throw { get; set; }

        public string Id => "faulty";

        public string DisplayName => "Faulty";

        public FrameProviderOptions Options { get; } = new MonochromeOptions();

        public VideoFrameGeometry GetOutputGeometry(ICompositeSignal signal) => new(4, 2, 4);

        public void Provide(ICompositeSignal signal, Span<uint> bgraOutput)
        {
            if (Throw)
            {
                throw new InvalidOperationException("provide boom");
            }

            bgraOutput.Clear();
            bgraOutput[0] = (uint)signal.Sequence;
        }
    }
}