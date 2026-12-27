// <copyright file="VideoStreamSampleLease.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

using BadMango.Emulator.Host.Contracts;

/// <summary>
/// A reader hold on one published presentation sample. Disposing the lease releases the hold.
/// </summary>
/// <remarks>
/// A readonly struct so a copy shares the slot entry. Disposing twice, disposing a copy, or
/// disposing <c>default</c> releases that hold at most once. The sample stays valid only while
/// this lease is held.
/// </remarks>
public readonly struct VideoStreamSampleLease : IDisposable
{
    private readonly VideoStreamLatestSlot? slot;
    private readonly VideoStreamLatestSlot.SlotEntry? entry;
    private readonly long ticket;

    /// <summary>
    /// Initializes a new instance of the <see cref="VideoStreamSampleLease"/> struct.
    /// </summary>
    /// <param name="slot">The owning slot.</param>
    /// <param name="entry">The published entry.</param>
    /// <param name="ticket">The unique reader ticket.</param>
    internal VideoStreamSampleLease(VideoStreamLatestSlot slot, VideoStreamLatestSlot.SlotEntry entry, long ticket)
    {
        this.slot = slot;
        this.entry = entry;
        this.ticket = ticket;
    }

    /// <summary>
    /// Gets the leased sample.
    /// </summary>
    /// <value>The sample captured when the lease was taken.</value>
    /// <exception cref="ObjectDisposedException">Thrown when this lease was released or is <c>default</c>.</exception>
    public HostPresentationSample Sample =>
        IsHeld
            ? entry!.Sample
            : throw new ObjectDisposedException(nameof(VideoStreamSampleLease));

    /// <summary>
    /// Gets a value indicating whether this lease still holds the sample.
    /// </summary>
    public bool IsHeld => slot is not null && entry is not null && slot.IsReaderHeld(entry, ticket);

    /// <inheritdoc />
    public void Dispose() => slot?.ReleaseReader(entry, ticket);
}