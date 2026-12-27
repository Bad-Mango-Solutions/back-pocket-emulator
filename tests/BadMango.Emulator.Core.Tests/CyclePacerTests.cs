// <copyright file="CyclePacerTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Tests;

/// <summary>
/// Deterministic tests for <see cref="CyclePacer"/> and the hybrid waiter classification.
/// </summary>
[TestFixture]
public class CyclePacerTests
{
    private const long ClockHz = 1_000_000;
    private const long Frequency = 1_000_000;

    /// <summary>
    /// Unthrottled and stock rates produce the expected slice budgets.
    /// </summary>
    /// <param name="clockSpeedHz">The guest clock in hertz.</param>
    /// <param name="expectedBudget">The expected slice budget in cycles.</param>
    [TestCase(0, CyclePacer.UnthrottledSliceCycles)]
    [TestCase(-1, CyclePacer.UnthrottledSliceCycles)]
    [TestCase(500, 1)]
    [TestCase(1_020_484, 1020)]
    [TestCase(2_800_000, 2800)]
    [TestCase(50_000_000, CyclePacer.UnthrottledSliceCycles)]
    public void ComputeSliceCycleBudget_MatchesClockRate(long clockSpeedHz, int expectedBudget)
    {
        Assert.That(CyclePacer.ComputeSliceCycleBudget(clockSpeedHz), Is.EqualTo(expectedBudget));
    }

    /// <summary>
    /// Instant guest slices wait until the expected timestamp, so pacing stays on the clock.
    /// </summary>
    /// <returns>A task that represents the asynchronous test.</returns>
    [Test]
    public async Task PaceAsync_SteadySlices_WaitUntilExpectedTimestamps()
    {
        var clock = new FakeCyclePacerClock(Frequency);
        var waiter = new FakeCyclePacerWaiter(clock);
        var pacer = new CyclePacer(clock, waiter);
        const int sliceCycles = 1000;

        for (int i = 0; i < 10; i++)
        {
            bool waited = await pacer.PaceAsync(sliceCycles, ClockHz, AlwaysContinue, CancellationToken.None);
            Assert.That(waited, Is.True);
        }

        long expectedTicks = CyclePacer.CyclesToTimestampTicks(10 * sliceCycles, ClockHz, Frequency);
        Assert.Multiple(() =>
        {
            Assert.That(waiter.WaitCount, Is.EqualTo(10));
            Assert.That(clock.Timestamp, Is.EqualTo(expectedTicks));
            Assert.That(waiter.Targets[^1], Is.EqualTo(expectedTicks));
        });
    }

    /// <summary>
    /// Unthrottled pacing never waits and does not accumulate a window.
    /// </summary>
    /// <returns>A task that represents the asynchronous test.</returns>
    [Test]
    public async Task PaceAsync_Unthrottled_DoesNotWait()
    {
        var clock = new FakeCyclePacerClock(Frequency);
        var waiter = new FakeCyclePacerWaiter(clock);
        var pacer = new CyclePacer(clock, waiter);

        bool waited = await pacer.PaceAsync(1000, 0, AlwaysContinue, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(waited, Is.False);
            Assert.That(waiter.WaitCount, Is.EqualTo(0));
            Assert.That(pacer.WindowCycles, Is.EqualTo(0));
            Assert.That(clock.Timestamp, Is.EqualTo(0));
        });
    }

    /// <summary>
    /// Raising the guest clock rebases the window so the next wait uses the new rate.
    /// </summary>
    /// <returns>A task that represents the asynchronous test.</returns>
    [Test]
    public async Task PaceAsync_ClockSpeedIncrease_RebasesWithoutBurstOrStall()
    {
        var clock = new FakeCyclePacerClock(Frequency);
        var waiter = new FakeCyclePacerWaiter(clock);
        var pacer = new CyclePacer(clock, waiter);

        await pacer.PaceAsync(1000, ClockHz, AlwaysContinue, CancellationToken.None);
        long timestampAfterStock = clock.Timestamp;

        bool waited = await pacer.PaceAsync(1000, ClockHz * 2, AlwaysContinue, CancellationToken.None);
        long expectedTurboTicks = CyclePacer.CyclesToTimestampTicks(1000, ClockHz * 2, Frequency);

        Assert.Multiple(() =>
        {
            Assert.That(waited, Is.True);
            Assert.That(pacer.LastClockSpeedHz, Is.EqualTo(ClockHz * 2));
            Assert.That(clock.Timestamp, Is.EqualTo(timestampAfterStock + expectedTurboTicks));
            Assert.That(waiter.Targets[^1], Is.EqualTo(timestampAfterStock + expectedTurboTicks));
        });
    }

    /// <summary>
    /// Dropping to unthrottled execution rebases and stops waiting.
    /// </summary>
    /// <returns>A task that represents the asynchronous test.</returns>
    [Test]
    public async Task PaceAsync_SwitchToUnthrottled_StopsWaiting()
    {
        var clock = new FakeCyclePacerClock(Frequency);
        var waiter = new FakeCyclePacerWaiter(clock);
        var pacer = new CyclePacer(clock, waiter);

        await pacer.PaceAsync(1000, ClockHz, AlwaysContinue, CancellationToken.None);
        int waitsAfterThrottle = waiter.WaitCount;
        long timestampAfterThrottle = clock.Timestamp;

        bool waited = await pacer.PaceAsync(1000, 0, AlwaysContinue, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(waited, Is.False);
            Assert.That(waiter.WaitCount, Is.EqualTo(waitsAfterThrottle));
            Assert.That(clock.Timestamp, Is.EqualTo(timestampAfterThrottle));
            Assert.That(pacer.LastClockSpeedHz, Is.EqualTo(0));
            Assert.That(pacer.WindowCycles, Is.EqualTo(0));
        });
    }

    /// <summary>
    /// Falling more than 100 ms behind rebases instead of catching up in a burst.
    /// </summary>
    /// <returns>A task that represents the asynchronous test.</returns>
    [Test]
    public async Task PaceAsync_WhenFarBehind_RebasesWindow()
    {
        var clock = new FakeCyclePacerClock(Frequency);
        var waiter = new FakeCyclePacerWaiter(clock);
        var pacer = new CyclePacer(clock, waiter);

        await pacer.PaceAsync(1000, ClockHz, AlwaysContinue, CancellationToken.None);
        clock.AdvanceMilliseconds(150);

        bool waited = await pacer.PaceAsync(1000, ClockHz, AlwaysContinue, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(waited, Is.False);
            Assert.That(pacer.WindowCycles, Is.EqualTo(0));
        });
    }

    /// <summary>
    /// A canceled token aborts pacing before a wait is requested.
    /// </summary>
    [Test]
    public void PaceAsync_CanceledToken_ThrowsOperationCanceledException()
    {
        var clock = new FakeCyclePacerClock(Frequency);
        var waiter = new FakeCyclePacerWaiter(clock);
        var pacer = new CyclePacer(clock, waiter);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Func<Task> act = async () => await pacer.PaceAsync(1000, ClockHz, AlwaysContinue, cts.Token);
        Assert.That(act, Throws.InstanceOf<OperationCanceledException>());
        Assert.That(waiter.WaitCount, Is.EqualTo(0));
    }

    /// <summary>
    /// Pause or stop aborts an in-progress wait without requiring cancellation.
    /// </summary>
    /// <returns>A task that represents the asynchronous test.</returns>
    [Test]
    public async Task PaceAsync_ShouldContinueFalse_AbortsWait()
    {
        var clock = new FakeCyclePacerClock(Frequency);
        var waiter = new FakeCyclePacerWaiter(clock) { HonorShouldContinue = true };
        var pacer = new CyclePacer(clock, waiter);

        bool waited = await pacer.PaceAsync(1000, ClockHz, NeverContinue, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(waited, Is.True);
            Assert.That(waiter.WaitCount, Is.EqualTo(1));
            Assert.That(clock.Timestamp, Is.EqualTo(0));
        });
    }

    /// <summary>
    /// Windows remainders above the 15.6 ms quantum coarse-sleep; shorter waits yield or spin.
    /// </summary>
    /// <param name="remainingMilliseconds">The remaining wait.</param>
    /// <param name="expected">The expected wait strategy.</param>
    [TestCase(0, (int)CyclePacerWaitKind.Done)]
    [TestCase(0.1, (int)CyclePacerWaitKind.Spin)]
    [TestCase(1.0, (int)CyclePacerWaitKind.Yield)]
    [TestCase(15.6, (int)CyclePacerWaitKind.Yield)]
    [TestCase(20.0, (int)CyclePacerWaitKind.Yield)]
    [TestCase(20.1, (int)CyclePacerWaitKind.CoarseSleep)]
    public void ClassifyWait_WindowsThresholds_MatchTimerGranularity(
        double remainingMilliseconds,
        int expected)
    {
        CyclePacerWaitKind kind = HybridCyclePacerWaiter.ClassifyWait(
            remainingMilliseconds,
            HybridCyclePacerWaiter.WindowsCoarseSleepThresholdMilliseconds);
        Assert.That((int)kind, Is.EqualTo(expected));
    }

    /// <summary>
    /// Linux remainders above 2 ms coarse-sleep; 1 ms slices stay on the yield/spin tail.
    /// </summary>
    /// <param name="remainingMilliseconds">The remaining wait.</param>
    /// <param name="expected">The expected wait strategy.</param>
    [TestCase(1.0, (int)CyclePacerWaitKind.Yield)]
    [TestCase(2.0, (int)CyclePacerWaitKind.Yield)]
    [TestCase(2.1, (int)CyclePacerWaitKind.CoarseSleep)]
    public void ClassifyWait_LinuxThresholds_KeepShortSlicesOffCoarseSleep(
        double remainingMilliseconds,
        int expected)
    {
        CyclePacerWaitKind kind = HybridCyclePacerWaiter.ClassifyWait(
            remainingMilliseconds,
            HybridCyclePacerWaiter.FineCoarseSleepThresholdMilliseconds);
        Assert.That((int)kind, Is.EqualTo(expected));
    }

    /// <summary>
    /// Coarse sleeps leave a safety margin so timer overshoot still wakes before the target.
    /// </summary>
    [Test]
    public void ComputeCoarseSleepMilliseconds_LeavesSafetyMargin()
    {
        Assert.Multiple(() =>
        {
            Assert.That(
                HybridCyclePacerWaiter.ComputeCoarseSleepMilliseconds(
                    25.0,
                    HybridCyclePacerWaiter.WindowsCoarseSleepSafetyMilliseconds),
                Is.EqualTo(9));
            Assert.That(
                HybridCyclePacerWaiter.ComputeCoarseSleepMilliseconds(
                    16.5,
                    HybridCyclePacerWaiter.WindowsCoarseSleepSafetyMilliseconds),
                Is.EqualTo(0));
            Assert.That(
                HybridCyclePacerWaiter.ComputeCoarseSleepMilliseconds(
                    5.0,
                    HybridCyclePacerWaiter.FineCoarseSleepSafetyMilliseconds),
                Is.EqualTo(4));
            Assert.That(
                HybridCyclePacerWaiter.ClampCoarseSleepMilliseconds(999),
                Is.EqualTo(HybridCyclePacerWaiter.MaxCoarseSleepChunkMilliseconds));
            Assert.That(HybridCyclePacerWaiter.ClampCoarseSleepMilliseconds(4), Is.EqualTo(4));
        });
    }

    private static bool AlwaysContinue() => true;

    private static bool NeverContinue() => false;

    private sealed class FakeCyclePacerClock : ICyclePacerClock
    {
        public FakeCyclePacerClock(long frequency)
        {
            Frequency = frequency;
        }

        public long Timestamp { get; private set; }

        public long Frequency { get; }

        public void AdvanceTo(long timestamp)
        {
            if (timestamp > Timestamp)
            {
                Timestamp = timestamp;
            }
        }

        public void AdvanceMilliseconds(double milliseconds)
        {
            Timestamp += (long)(milliseconds * Frequency / 1000.0);
        }
    }

    private sealed class FakeCyclePacerWaiter : ICyclePacerWaiter
    {
        private readonly FakeCyclePacerClock clock;

        public FakeCyclePacerWaiter(FakeCyclePacerClock clock)
        {
            this.clock = clock;
        }

        public int WaitCount { get; private set; }

        public List<long> Targets { get; } = [];

        public bool HonorShouldContinue { get; set; }

        public ValueTask WaitUntilAsync(
            long targetTimestamp,
            ICyclePacerClock clock,
            Func<bool> shouldContinue,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(clock);
            WaitCount++;
            Targets.Add(targetTimestamp);
            if (HonorShouldContinue && !shouldContinue())
            {
                return ValueTask.CompletedTask;
            }

            this.clock.AdvanceTo(targetTimestamp);
            return ValueTask.CompletedTask;
        }
    }
}