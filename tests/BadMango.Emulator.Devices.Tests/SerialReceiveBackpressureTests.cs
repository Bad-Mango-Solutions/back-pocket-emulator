// <copyright file="SerialReceiveBackpressureTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

/// <summary>
/// Unit coverage for <see cref="SerialReceiveBackpressure"/> flush retries.
/// </summary>
[TestFixture]
public sealed class SerialReceiveBackpressureTests
{
    /// <summary>
    /// Verifies a concurrent flush started from <c>canRetry</c> is not lost.
    /// </summary>
    [Test]
    public void Flush_ConcurrentRequestFromCanRetry_RunsAnotherPass()
    {
        var gate = new Lock();
        using var backpressure = new SerialReceiveBackpressure(gate);
        int firstPasses = 0;
        int concurrentPasses = 0;
        bool primed = false;
        Thread? concurrent = null;

        bool completed = backpressure.Flush(
            () =>
            {
                if (!primed)
                {
                    primed = true;
                    backpressure.Flush(() => false, () => false);
                }

                firstPasses++;
                return false;
            },
            () =>
            {
                concurrent = new Thread(() =>
                {
                    backpressure.Flush(
                        () =>
                        {
                            concurrentPasses++;
                            return false;
                        },
                        () => false);
                })
                {
                    IsBackground = true,
                    Name = "pocketserial-flush-concurrent",
                };
                concurrent.Start();
                while ((concurrent.ThreadState & (ThreadState.WaitSleepJoin | ThreadState.Stopped)) == 0)
                {
                    // Wait until the concurrent flush blocks on gate or finishes.
                }

                return false;
            });

        Assert.That(completed, Is.True);
        Assert.That(concurrent, Is.Not.Null);
        Assert.That(concurrent!.Join(TimeSpan.FromSeconds(5)), Is.True);
        Assert.That(firstPasses, Is.GreaterThanOrEqualTo(1));
        Assert.That(concurrentPasses, Is.EqualTo(1));
    }
}