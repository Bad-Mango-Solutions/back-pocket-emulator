// <copyright file="VideoPipelineHub.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;

using Interfaces;

using Serilog;

/// <summary>
/// Per-machine consumer of the capture buffer: one scan cache, one signal cache per output,
/// and a frame cache per output, provider, and options.
/// </summary>
/// <typeparam name="TState">The machine-specific snapshot. Pocket2 uses <see cref="Pocket2CapturedState"/>.</typeparam>
/// <remarks>
/// <para>
/// One <see cref="Lock"/> serializes the caches. The emulator thread never takes it.
/// The hub subscribes once to capture publication and forwards each sequence to every
/// output's <c>FrameReady</c> handlers. Dispatch does no scanning, signal generation, or providing.
/// A frame is scanned only when a consumer acquires. The first consumer to need a key does
/// the work; a second consumer waits on the lock instead of repeating it.
/// </para>
/// <para>
/// Scan, signal, and provide failures are logged and counted. The acquire returns false and the
/// cache is left unchanged so the next request retries. Critical exceptions propagate.
/// </para>
/// </remarks>
internal sealed class VideoPipelineHub<TState> : IDisposable, IVideoDebugSwitchLog
    where TState : class
{
    private const long ErrorLogIntervalMilliseconds = 5000;
    private readonly Lock gate = new();
    private readonly ICaptureSource<TState> capture;
    private readonly IVideoScanner<TState> scanner;
    private readonly ILogger logger;
    private readonly Func<long> clock;
    private readonly Func<MachineState>? readMachineState;
    private readonly IMachineDispatcher? machineDispatcher;
    private readonly Action<ulong> capturePublishedHandler;
    private readonly Action requestCapture;
    private readonly ScanFrame scan = new();
    private readonly OutputState[] outputs;
    private readonly FailureWindow scanFailures = new();
    private readonly FailureWindow signalFailures = new();
    private readonly FailureWindow provideFailures = new();
    private readonly FailureWindow exhaustedFailures = new();
    private long nextTicket;
    private ulong scannedSequence;
    private long scans;
    private long signalsGenerated;
    private long framesProvided;
    private long cacheHits;
    private long scanErrors;
    private long signalErrors;
    private long provideErrors;
    private long subscriberErrors;
    private long poolExhausted;
    private bool disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="VideoPipelineHub{TState}"/> class.
    /// </summary>
    /// <param name="capture">The machine's capture buffer. The hub does not dispose it.</param>
    /// <param name="scanner">The scanner that replays a captured frame. Called under the hub lock.</param>
    /// <param name="outputs">The outputs this hub serves. Each gets its own signal pool.</param>
    /// <param name="logger">The logger for scan, signal, provide, and pool-exhausted failures.</param>
    /// <param name="clock">
    /// Millisecond clock for the five-second error summary. The default is <see cref="Environment.TickCount64"/>.
    /// </param>
    /// <param name="readMachineState">
    /// Reads the machine lifecycle state for <see cref="RequestFrame"/>. When omitted, <see cref="RequestFrame"/> does nothing.
    /// </param>
    /// <param name="machineDispatcher">
    /// Posts a requested capture onto the machine thread. When omitted, <see cref="RequestFrame"/> does nothing.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="capture"/>, <paramref name="scanner"/>, <paramref name="outputs"/>,
    /// or <paramref name="logger"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="outputs"/> contains a null entry.</exception>
    internal VideoPipelineHub(
        ICaptureSource<TState> capture,
        IVideoScanner<TState> scanner,
        IReadOnlyList<IHubOutput> outputs,
        ILogger logger,
        Func<long>? clock = null,
        Func<MachineState>? readMachineState = null,
        IMachineDispatcher? machineDispatcher = null)
    {
        ArgumentNullException.ThrowIfNull(capture);
        ArgumentNullException.ThrowIfNull(scanner);
        ArgumentNullException.ThrowIfNull(outputs);
        ArgumentNullException.ThrowIfNull(logger);

        this.capture = capture;
        this.scanner = scanner;
        this.logger = logger.ForContext<VideoPipelineHub<TState>>();
        this.clock = clock ?? (static () => Environment.TickCount64);
        this.readMachineState = readMachineState;
        this.machineDispatcher = machineDispatcher;
        this.capturePublishedHandler = OnCapturePublished;
        this.requestCapture = capture.CaptureAndPublishRequested;
        this.outputs = new OutputState[outputs.Count];
        for (int i = 0; i < outputs.Count; i++)
        {
            IHubOutput output = outputs[i] ?? throw new ArgumentException("An output entry is null.", nameof(outputs));
            this.outputs[i] = new OutputState(output);
            if (this is VideoPipelineHub<Pocket2CapturedState> pocketHub)
            {
                if (output is Composite560HubOutput composite)
                {
                    composite.Attach(pocketHub);
                }
                else if (output is RgbHubOutput rgb)
                {
                    rgb.Attach(pocketHub);
                }
            }
        }

        capture.SubscribeCapturePublished(capturePublishedHandler);
    }

    /// <summary>
    /// Unsubscribes from capture publication, releases <c>FrameReady</c> handlers, and
    /// demotes cached slots so their buffers return to the pools once holders release.
    /// A lease taken before disposal stays readable until that lease is disposed.
    /// </summary>
    /// <remarks>A second call does nothing. Later acquires return false. <see cref="RequestFrame"/> does nothing.</remarks>
    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            capture.UnsubscribeCapturePublished(capturePublishedHandler);
            for (int i = 0; i < outputs.Length; i++)
            {
                OutputState state = outputs[i];
                state.Output.ReleaseFrameReadyHandlers();
                state.CachedSignal?.DemoteFromCache();
                state.CachedSignal = null;
                state.CachedSignalObject = null;
                for (int frameIndex = 0; frameIndex < state.FrameCount; frameIndex++)
                {
                    FrameEntry entry = state.Frames[frameIndex];
                    entry.Cached?.DemoteFromCache();
                    entry.Cached = null;
                }
            }
        }
    }

    /// <inheritdoc />
    public bool TryCopyLatestSwitchLog(out VideoDebugSwitchLog switchLog)
    {
        lock (gate)
        {
            if (disposed || !capture.TryConsumeFront(out CapturedFrame<TState> captured) || captured.Sequence == 0)
            {
                switchLog = null!;
                return false;
            }

            ReadOnlySpan<DisplaySwitchEvent> live = captured.SwitchLog;
            var copy = new DisplaySwitchEvent[live.Length];
            live.CopyTo(copy);
            DisplaySwitchState start = captured.State is ICapturedStartSwitches startState
                ? startState.StartSwitches
                : default;
            switchLog = new VideoDebugSwitchLog(
                captured.Sequence,
                captured.Cycle,
                start,
                copy,
                captured.LogOverflowed,
                captured.EndSwitches,
                captured.FirstDroppedCycleInFrame);
            return true;
        }
    }

    /// <summary>
    /// Asks for a capture when the machine is not running.
    /// </summary>
    /// <remarks>
    /// When the machine is <see cref="MachineState.Running"/>, or the hub is disposed, this does nothing.
    /// Otherwise the capture is posted through <see cref="IMachineDispatcher.Post"/> and runs inline
    /// when the machine is quiescent, so capture always happens on the machine thread.
    /// </remarks>
    internal void RequestFrame()
    {
        if (Volatile.Read(ref disposed) || readMachineState is null || machineDispatcher is null)
        {
            return;
        }

        if (readMachineState() == MachineState.Running)
        {
            return;
        }

        machineDispatcher.Post(requestCapture);
    }

    /// <summary>
    /// Logs and counts one <c>FrameReady</c> handler failure.
    /// </summary>
    /// <param name="ex">The exception the handler threw.</param>
    /// <param name="sequence">The sequence that was being dispatched.</param>
    internal void NoteFrameReadyFailure(Exception ex, ulong sequence)
    {
        long total = Interlocked.Increment(ref subscriberErrors);
        logger.Error(ex, "Video FrameReady subscriber failed for sequence {Sequence} ({Total} total).", sequence, total);
    }

    /// <summary>
    /// Leases the latest signal for <paramref name="output"/>, generating it on a miss.
    /// </summary>
    /// <typeparam name="TSignal">The signal type <paramref name="output"/> produces.</typeparam>
    /// <param name="output">An output passed to the constructor.</param>
    /// <param name="lease">The lease when this method returns <see langword="true"/>.</param>
    /// <returns>
    /// <see langword="false"/> when nothing has been published, the hub is disposed, generation failed,
    /// or the signal pool cannot take another holder.
    /// </returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="output"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="output"/> was not registered or does not produce <typeparamref name="TSignal"/>.
    /// </exception>
    internal bool TryAcquireSignal<TSignal>(IHubOutput output, out SignalLease<TSignal> lease)
        where TSignal : class, IVideoSignal
    {
        ArgumentNullException.ThrowIfNull(output);
        lock (gate)
        {
            if (disposed || !TryTakeCaptured(out CapturedFrame<TState> captured))
            {
                lease = default;
                return false;
            }

            OutputState state = FindOutput(output);
            if (!TryPrepareSignal<TSignal>(state, captured, out _))
            {
                lease = default;
                return false;
            }

            return TryLeaseSignal(state.CachedSignal!, out lease);
        }
    }

    /// <summary>
    /// Leases the latest frame for <paramref name="provider"/> on <paramref name="output"/>.
    /// </summary>
    /// <typeparam name="TSignal">The signal <paramref name="provider"/> accepts.</typeparam>
    /// <param name="output">An output passed to the constructor.</param>
    /// <param name="provider">The monitor that writes the frame. Options participate in the cache key by value.</param>
    /// <param name="frame">The lease when this method returns <see langword="true"/>.</param>
    /// <returns>
    /// <see langword="false"/> when nothing has been published, the hub is disposed, scan, signal, or
    /// provide failed, or the frame pool cannot take another holder.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="output"/> or <paramref name="provider"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="output"/> was not registered, the provider options are null,
    /// or the output does not produce <typeparamref name="TSignal"/>.
    /// </exception>
    internal bool TryAcquireFrame<TSignal>(
        IHubOutput output,
        IFrameProvider<TSignal> provider,
        out VideoFrame frame)
        where TSignal : class, IVideoSignal
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(provider);
        if (provider.Options is null)
        {
            throw new ArgumentException("The provider options are null.", nameof(provider));
        }

        lock (gate)
        {
            if (disposed || !TryTakeCaptured(out CapturedFrame<TState> captured))
            {
                frame = default;
                return false;
            }

            OutputState state = FindOutput(output);
            FrameEntry? entry = FindFrameEntry(state, provider.Id, provider.Options);
            if (entry is not null && entry.Cached is not null && entry.Sequence == captured.Sequence)
            {
                Interlocked.Increment(ref cacheHits);
                return TryLeaseFrame(entry.Cached, entry.Info, out frame);
            }

            if (!TryPrepareSignal(state, captured, out TSignal signal))
            {
                frame = default;
                return false;
            }

            entry ??= CreateFrameEntry(state, provider, signal);
            return TryProvide(state, entry, provider, signal, captured, out frame);
        }
    }

    /// <summary>
    /// Gets a snapshot of the pipeline counters.
    /// </summary>
    /// <returns>
    /// Producer counters from the capture source, consumer counters from this hub.
    /// <see cref="VideoPipelineStats.SubscriberErrors"/> is the <c>FrameReady</c> failures counted
    /// here plus the capture source's own post-publish subscriber errors.
    /// <see cref="VideoPipelineStats.RecorderDroppedFrames"/> stays 0 until the recorder exists.
    /// </returns>
    internal VideoPipelineStats GetStats()
    {
        lock (gate)
        {
            return new VideoPipelineStats(
                FramesCaptured: (long)capture.PublishedSequence,
                SwitchEvents: capture.SwitchEvents,
                SwitchLogOverflows: capture.SwitchLogOverflows,
                Scans: Volatile.Read(ref scans),
                SignalsGenerated: Volatile.Read(ref signalsGenerated),
                FramesProvided: Volatile.Read(ref framesProvided),
                CacheHits: Volatile.Read(ref cacheHits),
                CaptureErrors: capture.CaptureErrors,
                ScanErrors: Volatile.Read(ref scanErrors),
                SignalErrors: Volatile.Read(ref signalErrors),
                ProvideErrors: Volatile.Read(ref provideErrors),
                SubscriberErrors: Volatile.Read(ref subscriberErrors) + capture.CaptureSubscriberErrors,
                LeasesOutstanding: CountLeases(),
                PoolExhausted: Volatile.Read(ref poolExhausted),
                RecorderDroppedFrames: 0,
                LatestSequence: capture.PublishedSequence);
        }
    }

    private void OnCapturePublished(ulong sequence)
    {
        if (Volatile.Read(ref disposed))
        {
            return;
        }

        for (int i = 0; i < outputs.Length; i++)
        {
            try
            {
                outputs[i].Output.DispatchFrameReady(sequence);
            }
            catch (Exception ex) when (!VideoPipelineExceptions.IsCritical(ex))
            {
                NoteFrameReadyFailure(ex, sequence);
            }
        }
    }

    private bool TryTakeCaptured(out CapturedFrame<TState> captured)
    {
        if (!capture.TryConsumeFront(out captured) || captured.Sequence == 0)
        {
            return false;
        }

        if (scannedSequence == captured.Sequence)
        {
            return true;
        }

        try
        {
            scanner.Scan(captured, scan);
        }
        catch (Exception ex) when (!VideoPipelineExceptions.IsCritical(ex))
        {
            NoteFailure(ref scanErrors, scanFailures, ex, "scan");
            return false;
        }

        scannedSequence = captured.Sequence;
        Interlocked.Increment(ref scans);
        return true;
    }

    private bool TryPrepareSignal<TSignal>(
        OutputState state,
        CapturedFrame<TState> captured,
        out TSignal signal)
        where TSignal : class, IVideoSignal
    {
        if (state.Signals.Prototype is not null and not TSignal)
        {
            throw new ArgumentException(
                $"Output '{state.Output.Name}' does not produce {typeof(TSignal).Name}.",
                "output");
        }

        if (state.CachedSignal is not null && state.CachedSignalSequence == captured.Sequence)
        {
            if (state.CachedSignalObject is TSignal cached)
            {
                signal = cached;
                return true;
            }

            throw new ArgumentException(
                $"Output '{state.Output.Name}' does not produce {typeof(TSignal).Name}.",
                "output");
        }

        if (state.CachedSignal is not null)
        {
            state.CachedSignal.DemoteFromCache();
            state.CachedSignal = null;
            state.CachedSignalObject = null;
        }

        if (!state.Signals.TryTakeFree(out FrameSlot? slot, out IVideoSignal? buffer) || slot is null || buffer is null)
        {
            NotePoolExhausted();
            signal = null!;
            return false;
        }

        if (buffer is not TSignal typed || typed is not ISignalPublication publication)
        {
            throw new InvalidOperationException(
                $"Signal '{buffer.GetType().Name}' cannot be published as {typeof(TSignal).Name}.");
        }

        try
        {
            state.Output.Generate(scan, typed);
            publication.SetPublication(captured.Sequence, captured.Cycle);
        }
        catch (Exception ex) when (!VideoPipelineExceptions.IsCritical(ex))
        {
            NoteFailure(ref signalErrors, signalFailures, ex, "signal");
            signal = null!;
            return false;
        }

        var info = new VideoFrameInfo(captured.Sequence, captured.Cycle, 0, 0, 0, typed.BorderColor, typed.PixelAspectX, typed.PixelAspectY);
        if (!slot.TryPublishSignal(typed, info))
        {
            NotePoolExhausted();
            signal = null!;
            return false;
        }

        state.CachedSignal = slot;
        state.CachedSignalObject = typed;
        state.CachedSignalSequence = captured.Sequence;
        Interlocked.Increment(ref signalsGenerated);
        signal = typed;
        return true;
    }

    private bool TryProvide<TSignal>(
        OutputState state,
        FrameEntry entry,
        IFrameProvider<TSignal> provider,
        TSignal signal,
        CapturedFrame<TState> captured,
        out VideoFrame frame)
        where TSignal : class, IVideoSignal
    {
        VideoFrameGeometry geometry = provider.GetOutputGeometry(signal);
        int required = checked(geometry.Stride * geometry.Height);
        if (required != entry.Pool.PixelLength)
        {
            throw new InvalidOperationException(
                $"Provider '{provider.Id}' changed frame size from {entry.Pool.PixelLength} pixels to {required}.");
        }

        if (entry.Cached is not null)
        {
            entry.Cached.DemoteFromCache();
            entry.Cached = null;
        }

        if (!entry.Pool.TryTakeFree(out FrameSlot? slot, out _) || slot is null)
        {
            NotePoolExhausted();
            frame = default;
            return false;
        }

        try
        {
            provider.Provide(signal, slot.PixelBuffer);
        }
        catch (Exception ex) when (!VideoPipelineExceptions.IsCritical(ex))
        {
            NoteFailure(ref provideErrors, provideFailures, ex, "provide");
            frame = default;
            return false;
        }

        var info = new VideoFrameInfo(
            captured.Sequence,
            captured.Cycle,
            geometry.Width,
            geometry.Height,
            geometry.Stride,
            signal.BorderColor,
            signal.PixelAspectX,
            signal.PixelAspectY);
        if (!slot.TryCommitFrame(info))
        {
            NotePoolExhausted();
            frame = default;
            return false;
        }

        entry.Cached = slot;
        entry.Sequence = captured.Sequence;
        entry.Info = info;
        Interlocked.Increment(ref framesProvided);
        return TryLeaseFrame(slot, info, out frame);
    }

    private FrameEntry CreateFrameEntry<TSignal>(
        OutputState state,
        IFrameProvider<TSignal> provider,
        TSignal signal)
        where TSignal : class, IVideoSignal
    {
        VideoFrameGeometry geometry = provider.GetOutputGeometry(signal);
        int length = checked(geometry.Stride * geometry.Height);
        if (length <= 0)
        {
            throw new InvalidOperationException($"Provider '{provider.Id}' reported an empty frame.");
        }

        var entry = new FrameEntry(provider.Id, provider.Options, new HubLeasePool(length, createSignal: null));
        if (state.FrameCount == state.Frames.Length)
        {
            var grown = new FrameEntry[state.Frames.Length * 2];
            state.Frames.CopyTo(grown, 0);
            state.Frames = grown;
        }

        state.Frames[state.FrameCount++] = entry;
        return entry;
    }

    private FrameEntry? FindFrameEntry(OutputState state, string id, FrameProviderOptions options)
    {
        for (int i = 0; i < state.FrameCount; i++)
        {
            FrameEntry entry = state.Frames[i];
            if (string.Equals(entry.Id, id, StringComparison.Ordinal) && entry.Options.Equals(options))
            {
                return entry;
            }
        }

        return null;
    }

    private bool TryLeaseSignal<TSignal>(FrameSlot slot, out SignalLease<TSignal> lease)
        where TSignal : class, IVideoSignal
    {
        long ticket = NextTicket();
        if (!slot.TryHold(ticket))
        {
            NotePoolExhausted();
            lease = default;
            return false;
        }

        lease = new SignalLease<TSignal>(slot, ticket);
        return true;
    }

    private bool TryLeaseFrame(FrameSlot slot, VideoFrameInfo info, out VideoFrame frame)
    {
        long ticket = NextTicket();
        if (!slot.TryHold(ticket))
        {
            NotePoolExhausted();
            frame = default;
            return false;
        }

        frame = new VideoFrame(slot, ticket, info);
        return true;
    }

    private long NextTicket()
    {
        long ticket = Interlocked.Increment(ref nextTicket);
        return ticket == 0 ? Interlocked.Increment(ref nextTicket) : ticket;
    }

    private OutputState FindOutput(IHubOutput output)
    {
        for (int i = 0; i < outputs.Length; i++)
        {
            if (ReferenceEquals(outputs[i].Output, output))
            {
                return outputs[i];
            }
        }

        throw new ArgumentException($"Video output '{output.Name}' is not registered with this hub.", nameof(output));
    }

    private long CountLeases()
    {
        long count = 0;
        for (int i = 0; i < outputs.Length; i++)
        {
            OutputState state = outputs[i];
            count += state.Signals.CountHolders();
            for (int frameIndex = 0; frameIndex < state.FrameCount; frameIndex++)
            {
                count += state.Frames[frameIndex].Pool.CountHolders();
            }
        }

        return count;
    }

    private void NoteFailure(ref long counter, FailureWindow window, Exception ex, string kind)
    {
        long total = Interlocked.Increment(ref counter);
        long now = clock();
        if (window.NextSummaryAt == long.MinValue)
        {
            window.NextSummaryAt = now + ErrorLogIntervalMilliseconds;
            logger.Error(ex, "Video {Kind} failed ({Total} total).", kind, total);
            return;
        }

        window.Suppressed++;
        if (now < window.NextSummaryAt)
        {
            return;
        }

        logger.Error(
            "Video {Kind} failed {SuppressedCount} more times since the last report ({Total} total).",
            kind,
            window.Suppressed,
            total);
        window.Suppressed = 0;
        window.NextSummaryAt = now + ErrorLogIntervalMilliseconds;
    }

    private void NotePoolExhausted()
    {
        long total = Interlocked.Increment(ref poolExhausted);
        long now = clock();
        if (exhaustedFailures.NextSummaryAt == long.MinValue)
        {
            exhaustedFailures.NextSummaryAt = now + ErrorLogIntervalMilliseconds;
            logger.Warning("Video lease pool exhausted ({PoolExhausted} total).", total);
            return;
        }

        exhaustedFailures.Suppressed++;
        if (now < exhaustedFailures.NextSummaryAt)
        {
            return;
        }

        logger.Warning(
            "Video lease pool exhausted {SuppressedCount} more times since the last report ({PoolExhausted} total).",
            exhaustedFailures.Suppressed,
            total);
        exhaustedFailures.Suppressed = 0;
        exhaustedFailures.NextSummaryAt = now + ErrorLogIntervalMilliseconds;
    }

    private sealed class OutputState
    {
        internal OutputState(IHubOutput output)
        {
            Output = output;
            Signals = new HubLeasePool(0, output.CreateSignal);
            Frames = new FrameEntry[4];
        }

        internal IHubOutput Output { get; }

        internal HubLeasePool Signals { get; }

        internal FrameSlot? CachedSignal { get; set; }

        internal IVideoSignal? CachedSignalObject { get; set; }

        internal ulong CachedSignalSequence { get; set; }

        internal FrameEntry[] Frames { get; set; }

        internal int FrameCount { get; set; }
    }

    private sealed class FrameEntry
    {
        internal FrameEntry(string id, FrameProviderOptions options, HubLeasePool pool)
        {
            Id = id;
            Options = options;
            Pool = pool;
        }

        internal string Id { get; }

        internal FrameProviderOptions Options { get; }

        internal HubLeasePool Pool { get; }

        internal FrameSlot? Cached { get; set; }

        internal ulong Sequence { get; set; }

        internal VideoFrameInfo Info { get; set; }
    }

    private sealed class FailureWindow
    {
        internal long NextSummaryAt { get; set; } = long.MinValue;

        internal long Suppressed { get; set; }
    }
}