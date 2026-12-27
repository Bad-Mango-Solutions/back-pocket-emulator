// <copyright file="CyclePacerWaitKind.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core;

/// <summary>
/// Strategy used by <see cref="HybridCyclePacerWaiter"/> for a remaining wait.
/// </summary>
internal enum CyclePacerWaitKind
{
    /// <summary>The target timestamp has already been reached.</summary>
    Done,

    /// <summary>Sleep with the OS timer, leaving a safety margin for overshoot.</summary>
    CoarseSleep,

    /// <summary>Yield the timeslice while the remainder is still above the spin tail.</summary>
    Yield,

    /// <summary>Spin on the high-resolution clock for the final fraction of a millisecond.</summary>
    Spin,
}