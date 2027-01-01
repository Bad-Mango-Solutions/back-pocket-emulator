// <copyright file="D64HypervisorCheckTimersTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Tests;

using BadMango.Emulator.Emulation.Cpu;
using BadMango.Emulator.Tests.TestHelpers;

using static BadMango.Emulator.Tests.TestHelpers.CpuD64HvCallSupport;

/// <summary>
/// <see cref="D64Hypervisor.CheckTimers"/> skips the timebase and lock when no timer is armed.
/// </summary>
[TestFixture]
public sealed class D64HypervisorCheckTimersTests
{
    /// <summary>
    /// With an attached CPU and no armed timers, <c>CheckTimers</c> reads no root time and returns while another thread holds the hypervisor lock.
    /// </summary>
    [Test]
    public void CheckTimers_NoArmedTimers_SkipsTimebaseAndReturnsWhileLockHeld()
    {
        var timebase = new CountingRootTimebase(new D64ManualRootTimebase());
        using D64Hypervisor hypervisor = new(timebase);
        using var context = CreateHvCallContext(hypervisor);
        using var held = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        var holder = new Thread(() =>
        {
            hypervisor.HypervisorLock.Enter();
            try
            {
                held.Set();
                release.Wait();
            }
            finally
            {
                hypervisor.HypervisorLock.Exit();
            }
        });
        holder.Start();
        Assert.That(held.Wait(TimeSpan.FromSeconds(5)), Is.True);

        int readsBefore = timebase.NowReadCount;
        using var returned = new ManualResetEventSlim(false);
        var checker = new Thread(() =>
        {
            try
            {
                hypervisor.CheckTimers();
            }
            finally
            {
                returned.Set();
            }
        });
        checker.Start();
        try
        {
            Assert.That(returned.Wait(TimeSpan.FromSeconds(5)), Is.True, "CheckTimers blocked while HypervisorLock was held.");
            Assert.That(timebase.NowReadCount, Is.EqualTo(readsBefore));
            Assert.That(context.Cpu.HypervisorLock, Is.SameAs(hypervisor.HypervisorLock));
        }
        finally
        {
            release.Set();
            checker.Join();
            holder.Join();
        }
    }

    /// <summary>
    /// <c>CheckTimers</c> still requires an attached CPU.
    /// </summary>
    [Test]
    public void CheckTimers_WithoutCpu_ThrowsInvalidOperationException()
    {
        using D64Hypervisor hypervisor = new(new D64ManualRootTimebase());
        Assert.Throws<InvalidOperationException>(() => hypervisor.CheckTimers());
    }

    /// <summary>
    /// Arming through service 12 operation 2 makes the next check read the timebase, and the timer fires once at its deadline.
    /// </summary>
    [Test]
    public void CheckTimers_AfterArmTimer_ReadsTimebaseAndFiresOnceAtDeadline()
    {
        var manual = new D64ManualRootTimebase();
        var timebase = new CountingRootTimebase(manual);
        using D64Hypervisor hypervisor = new(timebase);
        using var context = CreateHvCallContext(hypervisor);
        manual.SetNow(10);
        Call(context, 12, 2, 1, 20);

        int readsBefore = timebase.NowReadCount;
        hypervisor.CheckTimers();
        Assert.That(timebase.NowReadCount, Is.GreaterThan(readsBefore));
        Assert.That(context.Cpu.EventContext.TimerId, Is.Zero);

        manual.SetNow(20);
        hypervisor.CheckTimers();
        context.Cpu.Step();
        Assert.That(context.Cpu.EventContext.TimerId, Is.EqualTo(1));

        context.Cpu.EventContext = default;
        hypervisor.CheckTimers();
        context.Cpu.Step();
        Assert.That(context.Cpu.EventContext.TimerId, Is.Zero);
    }

    /// <summary>
    /// After the last timer is cancelled, the next check uses the fast path.
    /// </summary>
    [Test]
    public void CheckTimers_AfterLastTimerCancelled_UsesFastPath()
    {
        var timebase = new CountingRootTimebase(new D64ManualRootTimebase());
        using D64Hypervisor hypervisor = new(timebase);
        using var context = CreateHvCallContext(hypervisor);
        Call(context, 12, 2, 1, 20);
        Call(context, 12, 3, 1);
        AssertFastPath(hypervisor, timebase);
    }

    /// <summary>
    /// After the last timer fires, the next check uses the fast path.
    /// </summary>
    [Test]
    public void CheckTimers_AfterLastTimerFired_UsesFastPath()
    {
        var manual = new D64ManualRootTimebase();
        var timebase = new CountingRootTimebase(manual);
        using D64Hypervisor hypervisor = new(timebase);
        using var context = CreateHvCallContext(hypervisor);
        Call(context, 12, 2, 1, 20);
        manual.SetNow(20);
        hypervisor.CheckTimers();
        context.Cpu.Step();
        Assert.That(context.Cpu.EventContext.TimerId, Is.EqualTo(1));
        AssertFastPath(hypervisor, timebase);
    }

    /// <summary>
    /// After <c>ResetHost</c> clears armed timers, the next check uses the fast path.
    /// </summary>
    [Test]
    public void CheckTimers_AfterResetHost_UsesFastPath()
    {
        var timebase = new CountingRootTimebase(new D64ManualRootTimebase());
        using D64Hypervisor hypervisor = new(timebase);
        using var context = CreateHvCallContext(hypervisor);
        Call(context, 12, 2, 1, 20);
        hypervisor.ResetHost();
        AssertFastPath(hypervisor, timebase);
    }

    /// <summary>
    /// After <c>Dispose</c> clears armed timers, the next check uses the fast path.
    /// </summary>
    [Test]
    public void CheckTimers_AfterDispose_UsesFastPath()
    {
        var timebase = new CountingRootTimebase(new D64ManualRootTimebase());
        using D64Hypervisor hypervisor = new(timebase);
        using var context = CreateHvCallContext(hypervisor);
        Call(context, 12, 2, 1, 20);
        hypervisor.Dispose();
        AssertFastPath(hypervisor, timebase);
    }

    /// <summary>
    /// Cancelling one of two timers leaves the remaining timer able to fire.
    /// </summary>
    [Test]
    public void CheckTimers_CancelOneOfTwoTimers_LeavesTheOtherWorking()
    {
        var manual = new D64ManualRootTimebase();
        var timebase = new CountingRootTimebase(manual);
        using D64Hypervisor hypervisor = new(timebase);
        using var context = CreateHvCallContext(hypervisor);
        Call(context, 12, 2, 1, 20);
        Call(context, 12, 2, 2, 30);
        Call(context, 12, 3, 1);

        int readsBefore = timebase.NowReadCount;
        manual.SetNow(20);
        hypervisor.CheckTimers();
        Assert.That(timebase.NowReadCount, Is.GreaterThan(readsBefore));
        context.Cpu.Step();
        Assert.That(context.Cpu.EventContext.TimerId, Is.Zero);

        manual.SetNow(30);
        hypervisor.CheckTimers();
        context.Cpu.Step();
        Assert.That(context.Cpu.EventContext.TimerId, Is.EqualTo(2));
        AssertFastPath(hypervisor, timebase);
    }

    private static void AssertFastPath(D64Hypervisor hypervisor, CountingRootTimebase timebase)
    {
        int readsBefore = timebase.NowReadCount;
        hypervisor.CheckTimers();
        Assert.That(timebase.NowReadCount, Is.EqualTo(readsBefore));
    }

    private sealed class CountingRootTimebase : ID64RootTimebase
    {
        private readonly D64ManualRootTimebase manualTimebase;
        private int nowReadCount;

        public CountingRootTimebase(D64ManualRootTimebase manualTimebase)
        {
            this.manualTimebase = manualTimebase;
        }

        public int NowReadCount => Volatile.Read(ref nowReadCount);

        public ulong NowNanoseconds
        {
            get
            {
                Interlocked.Increment(ref nowReadCount);
                return manualTimebase.NowNanoseconds;
            }
        }
    }
}