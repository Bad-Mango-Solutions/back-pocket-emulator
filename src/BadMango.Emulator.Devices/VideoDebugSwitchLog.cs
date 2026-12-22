// <copyright file="VideoDebugSwitchLog.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// A debugger-owned copy of one captured frame's switch log.
/// </summary>
/// <remarks>
/// A sealed class because it owns its copied event array. The copy stays valid after later
/// captures reuse the pipeline slot.
/// </remarks>
public sealed class VideoDebugSwitchLog
{
    /// <summary>
    /// Initializes a new instance of the <see cref="VideoDebugSwitchLog"/> class.
    /// </summary>
    /// <param name="sequence">The captured frame sequence. Published frames start at 1.</param>
    /// <param name="cycle">The cycle the frame was captured at.</param>
    /// <param name="startSwitches">The switch state at the frame-window start.</param>
    /// <param name="events">The copied switch events. This object owns the array.</param>
    /// <param name="logOverflowed"><see langword="true"/> when the log dropped events.</param>
    /// <param name="endSwitches">The live switch state at publish. Meaningful when <paramref name="logOverflowed"/> is set.</param>
    /// <param name="firstDroppedCycleInFrame">
    /// The cycle of the first dropped event. Meaningful when <paramref name="logOverflowed"/> is set.
    /// </param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="events"/> is <see langword="null"/>.</exception>
    public VideoDebugSwitchLog(
        ulong sequence,
        ulong cycle,
        DisplaySwitchState startSwitches,
        DisplaySwitchEvent[] events,
        bool logOverflowed,
        DisplaySwitchState endSwitches,
        uint firstDroppedCycleInFrame)
    {
        ArgumentNullException.ThrowIfNull(events);
        Sequence = sequence;
        Cycle = cycle;
        StartSwitches = startSwitches;
        Events = events;
        LogOverflowed = logOverflowed;
        EndSwitches = endSwitches;
        FirstDroppedCycleInFrame = firstDroppedCycleInFrame;
    }

    /// <summary>
    /// Gets the captured frame sequence.
    /// </summary>
    /// <value>Published frames start at 1.</value>
    public ulong Sequence { get; }

    /// <summary>
    /// Gets the cycle the frame was captured at.
    /// </summary>
    /// <value>The VBlank-start cycle, or the cycle of an explicit frame request.</value>
    public ulong Cycle { get; }

    /// <summary>
    /// Gets the switch state at the frame-window start.
    /// </summary>
    /// <value>The switches that were on when the window opened.</value>
    public DisplaySwitchState StartSwitches { get; }

    /// <summary>
    /// Gets the copied switch events.
    /// </summary>
    /// <value>Events owned by this object. Valid after later captures.</value>
    public ReadOnlyMemory<DisplaySwitchEvent> Events { get; }

    /// <summary>
    /// Gets a value indicating whether the switch log dropped events.
    /// </summary>
    /// <value><see langword="true"/> when further events were dropped.</value>
    public bool LogOverflowed { get; }

    /// <summary>
    /// Gets the switch state at the end of an overflowed frame.
    /// </summary>
    /// <value>Meaningful when <see cref="LogOverflowed"/> is set.</value>
    public DisplaySwitchState EndSwitches { get; }

    /// <summary>
    /// Gets the cycle of the first switch event the log could not store.
    /// </summary>
    /// <value>Meaningful when <see cref="LogOverflowed"/> is set; otherwise zero.</value>
    public uint FirstDroppedCycleInFrame { get; }
}