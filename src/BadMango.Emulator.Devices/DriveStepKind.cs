// <copyright file="DriveStepKind.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// How a phase-line update affected the head.
/// </summary>
public enum DriveStepKind
{
    /// <summary>
    /// The latch changed by releasing phases, or the energized mask did not gain a phase.
    /// The head did not move, and the host does not count a step pulse.
    /// </summary>
    Ignored,

    /// <summary>
    /// A new phase was energized, but the head stayed on the same quarter-track
    /// (same phase, opposite phase, or the travel clamp).
    /// </summary>
    NoMovement,

    /// <summary>
    /// The head moved to a new quarter-track.
    /// </summary>
    Moved,
}