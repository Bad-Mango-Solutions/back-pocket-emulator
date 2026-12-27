// <copyright file="CyclePacer.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core;

/// <summary>
/// Paces emulated CPU cycles against wall-clock time at a configurable guest clock rate.
/// </summary>
/// <remarks>
/// <para>
/// The pacer tracks cycles and timestamps from a window origin. After each run-loop slice it
/// waits when the guest is ahead of real time, and it rebases the window when the guest falls
/// more than <see cref="BehindRebaseMilliseconds"/> behind so a stall does not become a
/// catch-up burst.
/// </para>
/// <para>
/// A change to the guest clock rate, including a transition to or from unthrottled execution
/// (<c>0</c> Hz), rebases the window before the new rate is applied. That keeps a turbo or
/// stock-speed switch from inheriting a stale expected-time baseline.
/// </para>
/// </remarks>
internal sealed class CyclePacer
{
    /// <summary>
    /// Slice size used when throttling is disabled.
    /// </summary>
    internal const int UnthrottledSliceCycles = 10000;

    /// <summary>
    /// Target guest-time duration of one throttled slice, in hertz (1 ms).
    /// </summary>
    internal const int TargetSliceHz = 1000;

    /// <summary>
    /// How far the guest may fall behind wall-clock time before the pacing window is rebased.
    /// </summary>
    internal const double BehindRebaseMilliseconds = 100.0;

    private readonly ICyclePacerClock clock;
    private readonly ICyclePacerWaiter waiter;

    private long lastClockSpeedHz = long.MinValue;
    private long windowStartTimestamp;
    private long windowCycles;

    /// <summary>
    /// Initializes a new instance of the <see cref="CyclePacer"/> class with production
    /// clock and waiter implementations.
    /// </summary>
    public CyclePacer()
        : this(new StopwatchCyclePacerClock(), new HybridCyclePacerWaiter())
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="CyclePacer"/> class.
    /// </summary>
    /// <param name="clock">The timestamp source.</param>
    /// <param name="waiter">The waiter used when the guest is ahead of real time.</param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="clock"/> or <paramref name="waiter"/> is <see langword="null"/>.
    /// </exception>
    internal CyclePacer(ICyclePacerClock clock, ICyclePacerWaiter waiter)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(waiter);
        this.clock = clock;
        this.waiter = waiter;
        windowStartTimestamp = clock.Timestamp;
    }

    /// <summary>
    /// Gets the number of guest cycles accumulated in the current pacing window.
    /// </summary>
    internal long WindowCycles => windowCycles;

    /// <summary>
    /// Gets the clock rate the current pacing window is based on, or
    /// <see cref="long.MinValue"/> before the first slice.
    /// </summary>
    internal long LastClockSpeedHz => lastClockSpeedHz;

    /// <summary>
    /// Computes the run-loop slice budget for the given guest clock rate.
    /// </summary>
    /// <param name="clockSpeedHz">The guest clock in hertz. Zero or negative means unthrottled.</param>
    /// <returns>
    /// About 1 ms of guest cycles when throttled, clamped to
    /// <see cref="UnthrottledSliceCycles"/>; otherwise <see cref="UnthrottledSliceCycles"/>.
    /// </returns>
    internal static int ComputeSliceCycleBudget(long clockSpeedHz)
    {
        if (clockSpeedHz <= 0)
        {
            return UnthrottledSliceCycles;
        }

        long budget = clockSpeedHz / TargetSliceHz;
        if (budget < 1)
        {
            budget = 1;
        }

        return budget > UnthrottledSliceCycles ? UnthrottledSliceCycles : (int)budget;
    }

    /// <summary>
    /// Converts a guest cycle count to clock ticks at the given rate.
    /// </summary>
    /// <param name="cycles">The guest cycle count.</param>
    /// <param name="clockSpeedHz">The guest clock in hertz.</param>
    /// <param name="frequency">The timestamp frequency in ticks per second.</param>
    /// <returns>The equivalent timestamp tick count.</returns>
    internal static long CyclesToTimestampTicks(long cycles, long clockSpeedHz, long frequency)
    {
        return clockSpeedHz <= 0
            ? 0
            : (long)((cycles * (double)frequency) / clockSpeedHz);
    }

    /// <summary>
    /// Paces one completed run-loop slice.
    /// </summary>
    /// <param name="sliceCycles">The guest cycles consumed by the slice.</param>
    /// <param name="clockSpeedHz">The current guest clock in hertz. Zero disables throttling.</param>
    /// <param name="shouldContinue">
    /// Returns <see langword="false"/> when pause or stop should abort an in-progress wait.
    /// </param>
    /// <param name="cancellationToken">Cancels an in-progress wait.</param>
    /// <returns>
    /// <see langword="true"/> when the pacer waited because the guest was ahead of real time.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="shouldContinue"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Thrown when <paramref name="cancellationToken"/> is canceled during a wait.
    /// </exception>
    internal async ValueTask<bool> PaceAsync(
        long sliceCycles,
        long clockSpeedHz,
        Func<bool> shouldContinue,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(shouldContinue);
        cancellationToken.ThrowIfCancellationRequested();

        if (clockSpeedHz != lastClockSpeedHz)
        {
            lastClockSpeedHz = clockSpeedHz;
            Rebase();
        }

        if (clockSpeedHz <= 0 || sliceCycles <= 0)
        {
            return false;
        }

        windowCycles += sliceCycles;
        long expectedTicks = CyclesToTimestampTicks(windowCycles, clockSpeedHz, clock.Frequency);
        long elapsedTicks = clock.Timestamp - windowStartTimestamp;
        long aheadTicks = expectedTicks - elapsedTicks;

        if (aheadTicks > 0)
        {
            await waiter.WaitUntilAsync(
                windowStartTimestamp + expectedTicks,
                clock,
                shouldContinue,
                cancellationToken).ConfigureAwait(false);
            return true;
        }

        long behindLimitTicks = CyclesToTimestampTicks(
            (long)BehindRebaseMilliseconds,
            TargetSliceHz,
            clock.Frequency);
        if (-aheadTicks > behindLimitTicks)
        {
            Rebase();
        }

        return false;
    }

    private void Rebase()
    {
        windowStartTimestamp = clock.Timestamp;
        windowCycles = 0;
    }
}