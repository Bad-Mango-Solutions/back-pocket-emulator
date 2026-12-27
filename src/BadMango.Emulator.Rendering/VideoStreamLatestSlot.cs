// <copyright file="VideoStreamLatestSlot.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

using BadMango.Emulator.Host.Contracts;

/// <summary>
/// Latest-frame publication slot. A slow or absent reader never blocks publish or another reader.
/// </summary>
/// <remarks>
/// Publication replaces the previous sample and releases the previous lease. Readers take a
/// snapshot of the current sample by reference. The slot does not copy pixels.
/// </remarks>
public sealed class VideoStreamLatestSlot : IDisposable
{
    private readonly Lock gate = new();
    private HostPresentationSample? latest;
    private IDisposable? lease;
    private bool disposed;

    /// <summary>
    /// Publishes <paramref name="sample"/> as the latest value and releases the previous lease.
    /// </summary>
    /// <param name="sample">The sample. The caller must not mutate its buffers afterward.</param>
    /// <param name="ownedLease">The lease that keeps the sample buffers alive, or <see langword="null"/>.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="sample"/> is <see langword="null"/>.</exception>
    /// <exception cref="ObjectDisposedException">Thrown when the slot is disposed.</exception>
    public void Publish(HostPresentationSample sample, IDisposable? ownedLease = null)
    {
        ArgumentNullException.ThrowIfNull(sample);
        IDisposable? previous;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            previous = lease;
            latest = sample;
            lease = ownedLease;
        }

        previous?.Dispose();
    }

    /// <summary>
    /// Reads the latest sample without removing it.
    /// </summary>
    /// <param name="sample">The latest sample, or <see langword="null"/> when none has been published.</param>
    /// <returns><see langword="true"/> when a sample is available.</returns>
    public bool TryReadLatest(out HostPresentationSample? sample)
    {
        lock (gate)
        {
            if (disposed)
            {
                sample = null;
                return false;
            }

            sample = latest;
            return sample is not null;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        IDisposable? previous;
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            previous = lease;
            lease = null;
            latest = null;
        }

        previous?.Dispose();
    }
}