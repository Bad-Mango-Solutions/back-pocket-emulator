// <copyright file="HybridCyclePacerWaiter.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core;

using System.Diagnostics;

/// <summary>
/// Hybrid waiter that coarse-sleeps only when the remaining time exceeds OS timer
/// granularity, then finishes with a yield/spin tail against the high-resolution clock.
/// </summary>
/// <remarks>
/// <para>
/// Windows timer interrupts are typically 15.6 ms, so <see cref="Task.Delay(int)"/> is used
/// only when the remaining wait is long enough that a full quantum of overshoot still lands
/// before the target. Shorter waits yield the timeslice and then spin on
/// <see cref="Stopwatch"/>-resolution timestamps so slice-to-slice pacing does not stall
/// and then catch up in a burst.
/// </para>
/// <para>
/// Short waits stay on the calling thread and do not allocate. A coarse
/// <see cref="Task.Delay(int, CancellationToken)"/> is reserved for waits longer than the
/// OS timer quantum.
/// </para>
/// </remarks>
internal sealed class HybridCyclePacerWaiter : ICyclePacerWaiter
{
    /// <summary>
    /// Remaining time, in milliseconds, below which the waiter spins instead of yielding.
    /// </summary>
    internal const double SpinTailMilliseconds = 0.25;

    /// <summary>
    /// Coarse-sleep threshold on Windows, where the default timer quantum is about 15.6 ms.
    /// </summary>
    internal const double WindowsCoarseSleepThresholdMilliseconds = 20.0;

    /// <summary>
    /// Safety margin subtracted from a Windows coarse sleep so a 15.6 ms overshoot still
    /// wakes before the target.
    /// </summary>
    internal const double WindowsCoarseSleepSafetyMilliseconds = 16.0;

    /// <summary>
    /// Coarse-sleep threshold on platforms whose timers are typically near 1 ms.
    /// </summary>
    internal const double FineCoarseSleepThresholdMilliseconds = 2.0;

    /// <summary>
    /// Safety margin subtracted from a fine-grained coarse sleep.
    /// </summary>
    internal const double FineCoarseSleepSafetyMilliseconds = 1.0;

    /// <summary>
    /// Maximum coarse-sleep chunk, in milliseconds, so pause, stop, and clock-speed changes
    /// are observed without waiting out a long <see cref="Task.Delay(int)"/>.
    /// </summary>
    internal const int MaxCoarseSleepChunkMilliseconds = 8;

    private readonly double coarseSleepThresholdMilliseconds;
    private readonly double coarseSleepSafetyMilliseconds;

    /// <summary>
    /// Initializes a new instance of the <see cref="HybridCyclePacerWaiter"/> class
    /// using OS-specific coarse-sleep thresholds.
    /// </summary>
    public HybridCyclePacerWaiter()
    {
        coarseSleepThresholdMilliseconds = OperatingSystem.IsWindows()
            ? WindowsCoarseSleepThresholdMilliseconds
            : FineCoarseSleepThresholdMilliseconds;
        coarseSleepSafetyMilliseconds = OperatingSystem.IsWindows()
            ? WindowsCoarseSleepSafetyMilliseconds
            : FineCoarseSleepSafetyMilliseconds;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="HybridCyclePacerWaiter"/> class
    /// with explicit coarse-sleep thresholds.
    /// </summary>
    /// <param name="coarseSleepThresholdMilliseconds">
    /// Remaining wait, in milliseconds, above which a coarse sleep is attempted.
    /// </param>
    /// <param name="coarseSleepSafetyMilliseconds">
    /// Milliseconds reserved after a coarse sleep so timer overshoot does not pass the target.
    /// </param>
    internal HybridCyclePacerWaiter(
        double coarseSleepThresholdMilliseconds,
        double coarseSleepSafetyMilliseconds)
    {
        this.coarseSleepThresholdMilliseconds = coarseSleepThresholdMilliseconds;
        this.coarseSleepSafetyMilliseconds = coarseSleepSafetyMilliseconds;
    }

    /// <inheritdoc />
    public async ValueTask WaitUntilAsync(
        long targetTimestamp,
        ICyclePacerClock clock,
        Func<bool> shouldContinue,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(shouldContinue);

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!shouldContinue())
            {
                return;
            }

            long remainingTicks = targetTimestamp - clock.Timestamp;
            if (remainingTicks <= 0)
            {
                return;
            }

            double remainingMilliseconds = remainingTicks * 1000.0 / clock.Frequency;
            CyclePacerWaitKind kind = ClassifyWait(remainingMilliseconds, coarseSleepThresholdMilliseconds);
            if (kind == CyclePacerWaitKind.CoarseSleep)
            {
                int sleepMs = ClampCoarseSleepMilliseconds(
                    ComputeCoarseSleepMilliseconds(
                        remainingMilliseconds,
                        coarseSleepSafetyMilliseconds));
                if (sleepMs >= 1)
                {
                    await Task.Delay(sleepMs, cancellationToken).ConfigureAwait(false);
                    continue;
                }
            }

            if (kind == CyclePacerWaitKind.Yield || kind == CyclePacerWaitKind.CoarseSleep)
            {
                Thread.Sleep(0);
                continue;
            }

            Thread.SpinWait(32);
        }
    }

    /// <summary>
    /// Classifies how a remaining wait should be spent.
    /// </summary>
    /// <param name="remainingMilliseconds">The remaining wait in milliseconds.</param>
    /// <param name="coarseSleepThresholdMilliseconds">The coarse-sleep threshold.</param>
    /// <returns>The wait strategy for this remainder.</returns>
    internal static CyclePacerWaitKind ClassifyWait(
        double remainingMilliseconds,
        double coarseSleepThresholdMilliseconds)
    {
        if (remainingMilliseconds <= 0)
        {
            return CyclePacerWaitKind.Done;
        }

        if (remainingMilliseconds > coarseSleepThresholdMilliseconds)
        {
            return CyclePacerWaitKind.CoarseSleep;
        }

        return remainingMilliseconds > SpinTailMilliseconds
            ? CyclePacerWaitKind.Yield
            : CyclePacerWaitKind.Spin;
    }

    /// <summary>
    /// Computes the coarse-sleep request, in whole milliseconds, that should wake before the target.
    /// </summary>
    /// <param name="remainingMilliseconds">The remaining wait in milliseconds.</param>
    /// <param name="coarseSleepSafetyMilliseconds">The overshoot safety margin.</param>
    /// <returns>The delay to request, or 0 when a coarse sleep should be skipped.</returns>
    internal static int ComputeCoarseSleepMilliseconds(
        double remainingMilliseconds,
        double coarseSleepSafetyMilliseconds)
    {
        int sleepMs = (int)(remainingMilliseconds - coarseSleepSafetyMilliseconds);
        return sleepMs >= 1 ? sleepMs : 0;
    }

    /// <summary>
    /// Caps a coarse-sleep request so abort checks run at least every
    /// <see cref="MaxCoarseSleepChunkMilliseconds"/>.
    /// </summary>
    /// <param name="sleepMilliseconds">The uncapped coarse-sleep request.</param>
    /// <returns>The bounded sleep duration.</returns>
    internal static int ClampCoarseSleepMilliseconds(int sleepMilliseconds)
    {
        return sleepMilliseconds > MaxCoarseSleepChunkMilliseconds
            ? MaxCoarseSleepChunkMilliseconds
            : sleepMilliseconds;
    }
}