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
    private static readonly TimeSpan SignalTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Verifies a re-entrant flush from <c>postNext</c> runs another pass.
    /// </summary>
    [Test]
    public void Flush_ReentrantRequestFromPostNext_RunsAnotherPass()
    {
        var gate = new Lock();
        using var backpressure = new SerialReceiveBackpressure(gate);
        int passes = 0;
        bool reentered = false;

        bool completed = backpressure.Flush(
            () =>
            {
                passes++;
                if (!reentered)
                {
                    reentered = true;
                    backpressure.Flush(() => false, () => false);
                }

                return false;
            },
            () => true);

        Assert.That(completed, Is.True);
        Assert.That(passes, Is.EqualTo(2));
    }

    /// <summary>
    /// Verifies a later flusher takes over after the first releases, and a third call does not overlap.
    /// </summary>
    [Test]
    public void Flush_SecondThreadTakesOver_ThirdCallDoesNotRunConcurrently()
    {
        var gate = new Lock();
        using var backpressure = new SerialReceiveBackpressure(gate);
        using var firstEntered = new ManualResetEventSlim(false);
        using var firstRelease = new ManualResetEventSlim(false);
        using var firstReleased = new ManualResetEventSlim(false);
        using var secondEntered = new ManualResetEventSlim(false);
        using var secondRelease = new ManualResetEventSlim(false);
        int active = 0;
        int maxActive = 0;
        int thirdPasses = 0;

        var first = new Thread(() =>
        {
            backpressure.Flush(
                () =>
                {
                    Enter(ref active, ref maxActive);
                    firstEntered.Set();
                    Assert.That(firstRelease.Wait(SignalTimeout), Is.True);
                    Exit(ref active);
                    return false;
                },
                () => false);
            firstReleased.Set();
        })
        {
            IsBackground = true,
            Name = "pocketserial-flush-first",
        };

        var second = new Thread(() =>
        {
            Assert.That(firstReleased.Wait(SignalTimeout), Is.True);
            backpressure.Flush(
                () =>
                {
                    Enter(ref active, ref maxActive);
                    secondEntered.Set();
                    Assert.That(secondRelease.Wait(SignalTimeout), Is.True);
                    Exit(ref active);
                    return false;
                },
                () => false);
        })
        {
            IsBackground = true,
            Name = "pocketserial-flush-second",
        };

        first.Start();
        Assert.That(firstEntered.Wait(SignalTimeout), Is.True);
        second.Start();
        firstRelease.Set();
        Assert.That(secondEntered.Wait(SignalTimeout), Is.True);

        backpressure.Flush(
            () =>
            {
                Enter(ref active, ref maxActive);
                thirdPasses++;
                Exit(ref active);
                return false;
            },
            () => false);

        Assert.That(thirdPasses, Is.EqualTo(0));
        Assert.That(maxActive, Is.EqualTo(1));
        secondRelease.Set();
        Assert.That(first.Join(SignalTimeout), Is.True);
        Assert.That(second.Join(SignalTimeout), Is.True);
        Assert.That(maxActive, Is.EqualTo(1));
    }

    private static void Enter(ref int active, ref int maxActive)
    {
        int now = Interlocked.Increment(ref active);
        int observed;
        do
        {
            observed = maxActive;
            if (now <= observed)
            {
                break;
            }
        }
        while (Interlocked.CompareExchange(ref maxActive, now, observed) != observed);
    }

    private static void Exit(ref int active) => Interlocked.Decrement(ref active);
}