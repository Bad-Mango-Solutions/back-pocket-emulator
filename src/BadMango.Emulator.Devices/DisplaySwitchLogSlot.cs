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
    }

    /// <summary>
    /// Gets the preallocated event array for this slot.
    /// </summary>
    internal DisplaySwitchEvent[] Events { get; }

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
    /// Resets this slot for a new frame window.
    /// </summary>
    /// <param name="startSwitches">The frame window start state.</param>
    internal void Reset(DisplaySwitchState startSwitches)
    {
        Count = 0;
        LogOverflowed = false;
        StartSwitches = startSwitches;
    }
}