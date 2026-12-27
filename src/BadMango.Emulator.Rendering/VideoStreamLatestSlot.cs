// <copyright file="VideoStreamLatestSlot.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

using BadMango.Emulator.Host.Contracts;

/// <summary>
/// Latest-frame publication slot. A slow or absent reader never blocks publish or another reader.
/// </summary>
/// <remarks>
/// Publication replaces the previous sample. Readers take a <see cref="VideoStreamSampleLease"/>
/// that keeps the underlying signal lease alive until the reader releases it. An overwritten
/// unread sample releases its lease immediately once no reader holds it. The slot does not copy pixels.
/// </remarks>
public sealed class VideoStreamLatestSlot : IDisposable
{
    private readonly Lock gate = new();
    private SlotEntry? latest;
    private long nextTicket;
    private bool disposed;

    /// <summary>
    /// Publishes <paramref name="sample"/> as the latest value.
    /// </summary>
    /// <param name="sample">The sample. The caller must not mutate its buffers afterward.</param>
    /// <param name="ownedLease">The lease that keeps the sample buffers alive, or <see langword="null"/>.</param>
    /// <param name="ownedBuffers">Packed side-data or hint storage owned by this publication, or <see langword="null"/>.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="sample"/> is <see langword="null"/>.</exception>
    /// <exception cref="ObjectDisposedException">Thrown when the slot is disposed.</exception>
    public void Publish(HostPresentationSample sample, IDisposable? ownedLease = null, IDisposable? ownedBuffers = null)
    {
        ArgumentNullException.ThrowIfNull(sample);
        SlotEntry? previous;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            previous = latest;
            latest = new SlotEntry(sample, ownedLease, ownedBuffers);
            previous?.DropSlotHold();
        }

        previous?.ReleaseIfUnheld();
    }

    /// <summary>
    /// Acquires a reader lease on the latest sample without removing it.
    /// </summary>
    /// <param name="lease">The reader lease, or <c>default</c> when this method returns <see langword="false"/>.</param>
    /// <returns><see langword="true"/> when a sample is available.</returns>
    public bool TryAcquireLatest(out VideoStreamSampleLease lease)
    {
        lock (gate)
        {
            if (disposed || latest is null)
            {
                lease = default;
                return false;
            }

            long ticket = ++nextTicket;
            latest.AddReader(ticket);
            lease = new VideoStreamSampleLease(this, latest, ticket);
            return true;
        }
    }

    /// <summary>
    /// Reads the latest sample without taking a reader lease.
    /// </summary>
    /// <param name="sample">The latest sample, or <see langword="null"/> when this method returns <see langword="false"/>.</param>
    /// <returns><see langword="true"/> when a sample is available.</returns>
    /// <remarks>
    /// The returned sample is valid only until the next <see cref="Publish"/> unless the caller
    /// also holds a <see cref="VideoStreamSampleLease"/> from <see cref="TryAcquireLatest"/>.
    /// </remarks>
    public bool TryReadLatest(out HostPresentationSample? sample)
    {
        lock (gate)
        {
            if (disposed || latest is null)
            {
                sample = null;
                return false;
            }

            sample = latest.Sample;
            return true;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        SlotEntry? previous;
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            previous = latest;
            latest = null;
            previous?.DropSlotHold();
        }

        previous?.ReleaseIfUnheld();
    }

    /// <summary>
    /// Reports whether <paramref name="ticket"/> still holds <paramref name="entry"/>.
    /// </summary>
    /// <param name="entry">The published entry.</param>
    /// <param name="ticket">The reader ticket.</param>
    /// <returns><see langword="true"/> when the hold is still live.</returns>
    internal bool IsReaderHeld(SlotEntry entry, long ticket)
    {
        lock (gate)
        {
            return entry.HasReader(ticket);
        }
    }

    /// <summary>
    /// Releases one reader hold.
    /// </summary>
    /// <param name="entry">The published entry, or <see langword="null"/>.</param>
    /// <param name="ticket">The reader ticket.</param>
    internal void ReleaseReader(SlotEntry? entry, long ticket)
    {
        if (entry is null)
        {
            return;
        }

        lock (gate)
        {
            entry.RemoveReader(ticket);
        }

        entry.ReleaseIfUnheld();
    }

    /// <summary>
    /// One published sample and the holds that keep its buffers alive.
    /// </summary>
    internal sealed class SlotEntry
    {
        private readonly Lock gate = new();
        private readonly IDisposable? sourceLease;
        private readonly IDisposable? ownedBuffers;
        private readonly List<long> readers = [];
        private int slotHolds = 1;
        private bool released;

        /// <summary>
        /// Initializes a new instance of the <see cref="SlotEntry"/> class.
        /// </summary>
        /// <param name="sample">The published sample.</param>
        /// <param name="sourceLease">The source lease, or <see langword="null"/>.</param>
        /// <param name="ownedBuffers">Owned packed buffers, or <see langword="null"/>.</param>
        internal SlotEntry(HostPresentationSample sample, IDisposable? sourceLease, IDisposable? ownedBuffers)
        {
            Sample = sample;
            this.sourceLease = sourceLease;
            this.ownedBuffers = ownedBuffers;
        }

        /// <summary>
        /// Gets the published sample.
        /// </summary>
        internal HostPresentationSample Sample { get; }

        /// <summary>
        /// Adds a reader hold.
        /// </summary>
        /// <param name="ticket">The reader ticket.</param>
        internal void AddReader(long ticket)
        {
            lock (gate)
            {
                readers.Add(ticket);
            }
        }

        /// <summary>
        /// Reports whether <paramref name="ticket"/> still holds this entry.
        /// </summary>
        /// <param name="ticket">The reader ticket.</param>
        /// <returns><see langword="true"/> when the hold is live.</returns>
        internal bool HasReader(long ticket)
        {
            lock (gate)
            {
                return readers.Contains(ticket);
            }
        }

        /// <summary>
        /// Removes a reader hold.
        /// </summary>
        /// <param name="ticket">The reader ticket.</param>
        internal void RemoveReader(long ticket)
        {
            lock (gate)
            {
                readers.Remove(ticket);
            }
        }

        /// <summary>
        /// Drops the slot's own hold on this entry.
        /// </summary>
        internal void DropSlotHold()
        {
            lock (gate)
            {
                if (slotHolds > 0)
                {
                    slotHolds--;
                }
            }
        }

        /// <summary>
        /// Releases the source lease and owned buffers when nothing still holds this entry.
        /// </summary>
        internal void ReleaseIfUnheld()
        {
            IDisposable? lease;
            IDisposable? buffers;
            lock (gate)
            {
                if (released || slotHolds > 0 || readers.Count > 0)
                {
                    return;
                }

                released = true;
                lease = sourceLease;
                buffers = ownedBuffers;
            }

            lease?.Dispose();
            buffers?.Dispose();
        }
    }
}