// <copyright file="SerialReceiveBackpressure.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Shared receive-backpressure wait, resume, and single-flusher loop for PocketSerial transports.
/// </summary>
internal sealed class SerialReceiveBackpressure : IDisposable
{
    private readonly Lock gate;
    private readonly ManualResetEventSlim resumeEvent = new(false);
    private readonly ManualResetEventSlim readPauseSignal = new(false);
    private ISerialTransportHost? host;
    private Action<bool>? handler;
    private int readPauseCount;
    private bool flushing;
    private bool flushAgain;
    private bool disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="SerialReceiveBackpressure"/> class.
    /// </summary>
    /// <param name="gate">The owning transport's session lock.</param>
    public SerialReceiveBackpressure(Lock gate)
    {
        this.gate = gate;
    }

    /// <summary>
    /// Gets how many times a read loop has recorded a pause.
    /// </summary>
    public int ReadPauseCount => Volatile.Read(ref readPauseCount);

    /// <summary>
    /// Gets the signal raised when a read loop records a pause.
    /// </summary>
    public ManualResetEventSlim ReadPauseSignal => readPauseSignal;

    /// <summary>
    /// Subscribes to card receive backpressure and invokes <paramref name="onAvailable"/> when space opens.
    /// </summary>
    /// <param name="host">The card host.</param>
    /// <param name="onAvailable">The callback invoked when the card can accept bytes.</param>
    public void Attach(ISerialTransportHost host, Action onAvailable)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(onAvailable);
        Detach();
        this.host = host;
        handler = canAccept =>
        {
            if (canAccept)
            {
                onAvailable();
            }
        };
        host.ReceiveBackpressureChanged += handler;
    }

    /// <summary>
    /// Unsubscribes from card receive backpressure.
    /// </summary>
    public void Detach()
    {
        if (host is not null && handler is not null)
        {
            host.ReceiveBackpressureChanged -= handler;
        }

        host = null;
        handler = null;
    }

    /// <summary>
    /// Wakes workers waiting for socket, queue, or backpressure progress.
    /// </summary>
    public void Signal()
    {
        try
        {
            resumeEvent.Set();
        }
        catch (ObjectDisposedException)
        {
            // Dispose raced with a late signal.
        }
    }

    /// <summary>
    /// Records that a read loop is about to wait because it cannot read.
    /// </summary>
    public void RecordReadPause()
    {
        Interlocked.Increment(ref readPauseCount);
        try
        {
            readPauseSignal.Set();
        }
        catch (ObjectDisposedException)
        {
            // Dispose raced with a late pause record.
        }
    }

    /// <summary>
    /// Waits up to 50 ms for a resume signal, then resets the event.
    /// </summary>
    /// <param name="token">The wait cancellation token.</param>
    public void Wait(CancellationToken token)
    {
        try
        {
            resumeEvent.Wait(TimeSpan.FromMilliseconds(50), token);
            resumeEvent.Reset();
        }
        catch (OperationCanceledException)
        {
            // Stop unblocks the wait.
        }
        catch (ObjectDisposedException)
        {
            // Stop unblocks the wait.
        }
    }

    /// <summary>
    /// Posts queued guest bytes while <paramref name="postNext"/> succeeds.
    /// </summary>
    /// <param name="postNext">Posts one accepted byte and returns whether another pass should continue.</param>
    /// <param name="canRetry">Returns whether a concurrent flush request should run another pass.</param>
    /// <param name="token">Optional cancellation. Only host-serial passes a token.</param>
    /// <returns><see langword="true"/> when <paramref name="token"/> is not canceled.</returns>
    public bool Flush(Func<bool> postNext, Func<bool> canRetry, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(postNext);
        ArgumentNullException.ThrowIfNull(canRetry);
        lock (gate)
        {
            if (flushing)
            {
                flushAgain = true;
                return true;
            }

            flushing = true;
        }

        bool released = false;
        try
        {
            while (true)
            {
                lock (gate)
                {
                    flushAgain = false;
                }

                while (!token.IsCancellationRequested && postNext())
                {
                    // postNext posts one accepted byte per iteration.
                }

                if (token.IsCancellationRequested)
                {
                    break;
                }

                lock (gate)
                {
                    bool again = flushAgain;
                    flushAgain = false;
                    bool retry = again && canRetry();
                    if (!retry && flushAgain)
                    {
                        continue;
                    }

                    if (!retry)
                    {
                        flushing = false;
                        released = true;
                        break;
                    }
                }
            }
        }
        finally
        {
            if (!released)
            {
                lock (gate)
                {
                    flushing = false;
                }
            }
        }

        return !token.IsCancellationRequested;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        Detach();
        resumeEvent.Dispose();
        readPauseSignal.Dispose();
    }
}