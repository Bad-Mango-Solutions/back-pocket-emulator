// <copyright file="ICyclePacerWaiter.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core;

/// <summary>
/// Waits until a <see cref="ICyclePacerClock"/> timestamp is reached.
/// </summary>
internal interface ICyclePacerWaiter
{
    /// <summary>
    /// Waits until <paramref name="clock"/> reaches <paramref name="targetTimestamp"/>.
    /// </summary>
    /// <param name="targetTimestamp">The timestamp to wait for, in <paramref name="clock"/> ticks.</param>
    /// <param name="clock">The clock that supplies the current timestamp.</param>
    /// <param name="shouldContinue">
    /// Returns <see langword="false"/> when the wait should abort early so pause and stop stay responsive.
    /// </param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>A task that completes when the target is reached or the wait is aborted.</returns>
    ValueTask WaitUntilAsync(
        long targetTimestamp,
        ICyclePacerClock clock,
        Func<bool> shouldContinue,
        CancellationToken cancellationToken);
}