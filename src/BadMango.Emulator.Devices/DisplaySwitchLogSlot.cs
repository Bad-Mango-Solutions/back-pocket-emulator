// <copyright file="DisplaySwitchLogSlot.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Mutable per-slot storage for one frame window's display-switch log.
/// </summary>
internal sealed class DisplaySwitchLogSlot
{
    /// <summary>
    /// Initializes a new instance of the <see cref="DisplaySwitchLogSlot"/> class.
    /// </summary>
    /// <param name="capacity">The preallocated number of switch events.</param>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="capacity"/> is less than 1.</exception>
    internal DisplaySwitchLogSlot(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        Events = new DisplaySwitchEvent[capacity];
        CapturedState = new Pocket2CapturedState(this);
        CapturedFrame = new CapturedFrame<Pocket2CapturedState>(
            0,
            0,
            0,
            CapturedState,
            Events,
            0,
            false);
    }

    /// <summary>
    /// Gets the preallocated event array for this slot.
    /// </summary>
    internal DisplaySwitchEvent[] Events { get; }

    /// <summary>
    /// Gets the captured memory state owned by this slot.
    /// </summary>
    internal Pocket2CapturedState CapturedState { get; }

    /// <summary>
    /// Gets the reusable captured-frame view over <see cref="CapturedState"/> and <see cref="Events"/>.
    /// </summary>
    /// <value>Refreshed in place when the consumer takes this slot. Valid only while the slot is held.</value>
    internal CapturedFrame<Pocket2CapturedState> CapturedFrame { get; }

    /// <summary>
    /// Gets or sets the number of live events in <see cref="Events"/>.
    /// </summary>
    internal int Count { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether writes overflowed this slot.
    /// </summary>
    internal bool LogOverflowed { get; set; }

    /// <summary>
    /// Gets or sets the switch state at the frame window start.
    /// </summary>
    internal DisplaySwitchState StartSwitches { get; set; }

    /// <summary>
    /// Gets or sets the live switch state when an overflowed slot is published.
    /// </summary>
    /// <value>All bits clear when the log did not overflow. Cleared by <see cref="Reset"/>.</value>
    internal DisplaySwitchState EndSwitches { get; set; }

    /// <summary>
    /// Gets or sets the cycle of the first switch event this slot could not store.
    /// </summary>
    /// <value>
    /// Counted from the frame-window start. Recorded on the first drop only. Zero when the
    /// log did not overflow. Cleared by <see cref="Reset"/>.
    /// </value>
    internal uint FirstDroppedCycleInFrame { get; set; }

    /// <summary>
    /// Gets or sets the published frame sequence.
    /// </summary>
    internal ulong Sequence { get; set; }

    /// <summary>
    /// Gets or sets the published frame cycle.
    /// </summary>
    internal ulong Cycle { get; set; }

    /// <summary>
    /// Resets this slot for a new frame window.
    /// </summary>
    /// <param name="startSwitches">The frame window start state.</param>
    internal void Reset(DisplaySwitchState startSwitches)
    {
        Count = 0;
        LogOverflowed = false;
        StartSwitches = startSwitches;
        EndSwitches = default;
        FirstDroppedCycleInFrame = 0;
        Sequence = 0;
        Cycle = 0;
    }

    /// <summary>
    /// Copies this frame window's switch history from <paramref name="source"/>.
    /// </summary>
    /// <param name="source">A slot the producer still owns. Captured memory is not copied.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="source"/> is <see langword="null"/>.</exception>
    internal void CopySwitchLogFrom(DisplaySwitchLogSlot source)
    {
        ArgumentNullException.ThrowIfNull(source);
        int count = source.Count;
        Array.Copy(source.Events, Events, count);
        Count = count;
        LogOverflowed = source.LogOverflowed;
        StartSwitches = source.StartSwitches;
        EndSwitches = source.EndSwitches;
        FirstDroppedCycleInFrame = source.FirstDroppedCycleInFrame;
    }
}