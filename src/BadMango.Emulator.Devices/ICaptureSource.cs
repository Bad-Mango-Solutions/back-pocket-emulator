// <copyright file="ICaptureSource.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// The producer side of one machine's capture buffer, as the hub consumes it.
/// </summary>
/// <typeparam name="TState">The machine-specific snapshot stored on each captured frame.</typeparam>
/// <remarks>
/// The emulator thread publishes into the buffer and never calls
/// <see cref="TryConsumeFront"/>. The hub calls that method under its own lock.
/// </remarks>
internal interface ICaptureSource<TState>
    where TState : class
{
    /// <summary>
    /// Gets the newest published capture sequence.
    /// </summary>
    /// <value>0 until the first frame is published. Published frames start at 1.</value>
    ulong PublishedSequence { get; }

    /// <summary>
    /// Gets how many display-switch changes were appended.
    /// </summary>
    /// <value>The switch-event counter.</value>
    long SwitchEvents { get; }

    /// <summary>
    /// Gets how many frame logs dropped events.
    /// </summary>
    /// <value>The overflow counter.</value>
    long SwitchLogOverflows { get; }

    /// <summary>
    /// Gets how many captures failed on the emulator thread.
    /// </summary>
    /// <value>The capture-error counter.</value>
    long CaptureErrors { get; }

    /// <summary>
    /// Takes the latest published slot, or reuses the slot already held when nothing newer was published.
    /// </summary>
    /// <param name="frame">The slot's captured frame when this method returns <see langword="true"/>.</param>
    /// <returns>
    /// <see langword="false"/> when no frame has been published. The front slot is still reserved
    /// so the producer cannot overwrite it.
    /// </returns>
    /// <remarks>Does not take a lock. The caller serializes consumers.</remarks>
    bool TryConsumeFront(out CapturedFrame<TState> frame);
}