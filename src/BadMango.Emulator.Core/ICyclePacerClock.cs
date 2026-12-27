// <copyright file="ICyclePacerClock.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core;

/// <summary>
/// High-resolution timestamp source used by <see cref="CyclePacer"/>.
/// </summary>
internal interface ICyclePacerClock
{
    /// <summary>
    /// Gets the current timestamp in <see cref="Frequency"/> ticks.
    /// </summary>
    long Timestamp { get; }

    /// <summary>
    /// Gets the number of timestamp ticks per second.
    /// </summary>
    long Frequency { get; }
}