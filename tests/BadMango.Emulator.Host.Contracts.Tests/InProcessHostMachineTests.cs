// <copyright file="InProcessHostMachineTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Contracts.Tests;

using System.Collections.Concurrent;
using System.Diagnostics;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Cpu;
using BadMango.Emulator.Core.Signaling;
using BadMango.Emulator.Host;

/// <summary>
/// Proves the in-process host drives a live <c>boot.rom</c> machine.
/// </summary>
/// <remarks>
/// <c>boot.rom</c> clears the decimal flag, sets the stack, enables interrupts, then waits.
/// Its loop is <c>WAI</c> / <c>JMP</c> back, with <c>RTI</c> at the IRQ vector. Holding IRQ,
/// the way a device would, is what makes that loop retire instructions.
/// </remarks>
[TestFixture]
[CancelAfter(20000)]
public class InProcessHostMachineTests
{
    /// <summary>
    /// After Power On the CPU retires instructions, so the cycle count advances.
    /// </summary>
    /// <returns>The test task.</returns>
    [Test]
    public async Task PowerOn_ExecutesBootRom()
    {
        using InProcessHostSession session = Open();
        MachineId id = Add(session, "Workshop");
        await session.Control.PowerOnAsync(id);
        HoldIrq(session, id);

        ulong before = session.ReadSchedulerCycles(id);
        ulong after = await WaitForAdvanceAsync(session, id, before);

        Assert.Multiple(() =>
        {
            Assert.That(session.Control.GetMachineInfo(id).State, Is.EqualTo(HostRunState.Running));
            Assert.That(session.ReadMachineState(id), Is.EqualTo(MachineState.Running));
            Assert.That(after, Is.GreaterThan(before));
            Assert.That(session.LiveRunLoops, Is.EqualTo(1));
        });
    }

    /// <summary>
    /// Pause stops the cycle counter. Resume starts it again.
    /// </summary>
    /// <returns>The test task.</returns>
    [Test]
    public async Task Pause_StopsAdvancement_AndResumeContinues()
    {
        using InProcessHostSession session = Open();
        MachineId id = Add(session, "Workshop");
        await session.Control.PowerOnAsync(id);
        HoldIrq(session, id);
        _ = await WaitForAdvanceAsync(session, id, session.ReadSchedulerCycles(id));

        await session.Control.PauseAsync(id);
        ulong paused = session.ReadSchedulerCycles(id);
        uint pausedPc = session.ReadProgramCounter(id);
        await Task.Delay(250);

        Assert.Multiple(() =>
        {
            Assert.That(session.Control.GetMachineInfo(id).State, Is.EqualTo(HostRunState.Paused));
            Assert.That(session.ReadMachineState(id), Is.EqualTo(MachineState.Paused));
            Assert.That(session.ReadSchedulerCycles(id), Is.EqualTo(paused));
            Assert.That(session.ReadProgramCounter(id), Is.EqualTo(pausedPc));
            Assert.That(session.LiveRunLoops, Is.Zero);
        });

        await session.Control.ResumeAsync(id);
        ulong resumed = await WaitForAdvanceAsync(session, id, paused);
        Assert.Multiple(() =>
        {
            Assert.That(session.Control.GetMachineInfo(id).State, Is.EqualTo(HostRunState.Running));
            Assert.That(resumed, Is.GreaterThan(paused));
            Assert.That(session.LiveRunLoops, Is.EqualTo(1));
        });
    }

    /// <summary>
    /// Start paused powers the machine on and does not run the loop until Resume.
    /// </summary>
    /// <returns>The test task.</returns>
    [Test]
    public async Task StartPaused_PowersOnWithoutExecuting()
    {
        using InProcessHostSession session = Open();
        MachineId id = Add(session, "Workshop", startPaused: true);
        await session.Control.PowerOnAsync(id);

        ulong paused = session.ReadSchedulerCycles(id);
        uint pausedPc = session.ReadProgramCounter(id);
        await Task.Delay(250);

        Assert.Multiple(() =>
        {
            Assert.That(session.Control.GetMachineInfo(id).State, Is.EqualTo(HostRunState.Paused));
            Assert.That(session.ReadMachineState(id), Is.EqualTo(MachineState.Paused));
            Assert.That(session.ReadSchedulerCycles(id), Is.EqualTo(paused));
            Assert.That(session.ReadProgramCounter(id), Is.EqualTo(pausedPc));
            Assert.That(session.LiveRunLoops, Is.Zero);
        });

        HoldIrq(session, id);
        await Task.Delay(200);
        Assert.That(session.ReadSchedulerCycles(id), Is.EqualTo(paused));

        await session.Control.ResumeAsync(id);
        ulong resumed = await WaitForAdvanceAsync(session, id, paused);
        Assert.That(resumed, Is.GreaterThan(paused));
    }

    /// <summary>
    /// Sleep stops execution the way Pause does and reports Sleeping. Resume runs again.
    /// </summary>
    /// <returns>The test task.</returns>
    [Test]
    public async Task Sleep_StopsExecution_AndResumeContinues()
    {
        using InProcessHostSession session = Open();
        MachineId id = Add(session, "Workshop", new PowerCapabilities(SoftPower: false, Sleep: true, HardReset: true));
        await session.Control.PowerOnAsync(id);
        HoldIrq(session, id);
        _ = await WaitForAdvanceAsync(session, id, session.ReadSchedulerCycles(id));

        await session.Control.SleepAsync(id);
        ulong sleeping = session.ReadSchedulerCycles(id);
        await Task.Delay(250);

        Assert.Multiple(() =>
        {
            Assert.That(session.Control.GetMachineInfo(id).State, Is.EqualTo(HostRunState.Sleeping));
            Assert.That(session.ReadMachineState(id), Is.EqualTo(MachineState.Paused));
            Assert.That(session.ReadSchedulerCycles(id), Is.EqualTo(sleeping));
            Assert.That(session.LiveRunLoops, Is.Zero);
        });

        await session.Control.ResumeAsync(id);
        ulong resumed = await WaitForAdvanceAsync(session, id, sleeping);
        Assert.Multiple(() =>
        {
            Assert.That(session.Control.GetMachineInfo(id).State, Is.EqualTo(HostRunState.Running));
            Assert.That(resumed, Is.GreaterThan(sleeping));
        });
    }

    /// <summary>
    /// Power Off stops the run loop and leaves the machine off.
    /// </summary>
    /// <returns>The test task.</returns>
    [Test]
    public async Task PowerOff_StopsTheLoopAndReportsOff()
    {
        using InProcessHostSession session = Open();
        MachineId id = Add(session, "Workshop");
        await session.Control.PowerOnAsync(id);
        HoldIrq(session, id);
        _ = await WaitForAdvanceAsync(session, id, session.ReadSchedulerCycles(id));
        Assert.That(session.LiveRunLoops, Is.EqualTo(1));

        await session.Control.PowerOffAsync(id);
        ulong off = session.ReadSchedulerCycles(id);
        await Task.Delay(200);

        Assert.Multiple(() =>
        {
            Assert.That(session.Control.GetMachineInfo(id).State, Is.EqualTo(HostRunState.Off));
            Assert.That(session.ReadMachineState(id), Is.EqualTo(MachineState.Off));
            Assert.That(session.ReadSchedulerCycles(id), Is.EqualTo(off));
            Assert.That(session.LiveRunLoops, Is.Zero);
        });
    }

    /// <summary>
    /// Reset and Hard Reset leave the machine running, and it keeps retiring instructions.
    /// </summary>
    /// <returns>The test task.</returns>
    [Test]
    public async Task ResetAndHardReset_KeepTheMachineRunning()
    {
        using InProcessHostSession session = Open();
        MachineId id = Add(session, "Workshop");
        await session.Control.PowerOnAsync(id);
        HoldIrq(session, id);
        _ = await WaitForAdvanceAsync(session, id, session.ReadSchedulerCycles(id));

        await session.Control.ResetAsync(id);
        HoldIrq(session, id);
        ulong afterReset = session.ReadSchedulerCycles(id);
        ulong resetAdvanced = await WaitForAdvanceAsync(session, id, afterReset);
        Assert.Multiple(() =>
        {
            Assert.That(session.Control.GetMachineInfo(id).State, Is.EqualTo(HostRunState.Running));
            Assert.That(session.ReadMachineState(id), Is.EqualTo(MachineState.Running));
            Assert.That(resetAdvanced, Is.GreaterThan(afterReset));
        });

        await session.Control.HardResetAsync(id);
        HoldIrq(session, id);
        ulong afterHard = session.ReadSchedulerCycles(id);
        ulong hardAdvanced = await WaitForAdvanceAsync(session, id, afterHard);
        Assert.Multiple(() =>
        {
            Assert.That(session.Control.GetMachineInfo(id).State, Is.EqualTo(HostRunState.Running));
            Assert.That(session.ReadMachineState(id), Is.EqualTo(MachineState.Running));
            Assert.That(hardAdvanced, Is.GreaterThan(afterHard));
            Assert.That(session.LiveRunLoops, Is.EqualTo(1));
        });
    }

    /// <summary>
    /// Throttle changes keep stable effective clock behavior and keep Max unthrottled while running.
    /// </summary>
    /// <returns>The test task.</returns>
    [Test]
    public async Task Throttle_DoubleSetsClockAndMaxRunsUnthrottledAndAdvancesCycles()
    {
        using InProcessHostSession session = Open();
        MachineId id = Add(session, "Workshop");

        await session.Control.SetThrottleAsync(id, HostThrottle.Max);
        HostMachineInfo off = session.Control.GetMachineInfo(id);
        Assert.Multiple(() =>
        {
            Assert.That(off.State, Is.EqualTo(HostRunState.Off));
            Assert.That(off.EffectiveClockHz, Is.Zero);
            Assert.That(off.MeasuredSpeed, Is.Null);
        });

        await session.Control.SetThrottleAsync(id, HostThrottle.Normal);
        await session.Control.PowerOnAsync(id);
        HoldIrq(session, id);

        await session.Control.SetThrottleAsync(id, HostThrottle.Double);
        Assert.That(session.Control.GetMachineInfo(id).EffectiveClockHz, Is.EqualTo(2_040_968));

        await session.Control.SetThrottleAsync(id, HostThrottle.Max);
        ulong beforeMax = session.ReadSchedulerCycles(id);
        ulong afterMax = await WaitForAdvanceAsync(session, id, beforeMax, TimeSpan.FromSeconds(5));
        Assert.Multiple(() =>
        {
            Assert.That(session.Control.GetMachineInfo(id).EffectiveClockHz, Is.Zero);
            Assert.That(afterMax, Is.GreaterThan(beforeMax));
        });
    }

    /// <summary>
    /// Measured speed is computed as cycle delta divided by elapsed time divided by nominal clock.
    /// </summary>
    [Test]
    public void ReadMeasuredSpeed_UsesCycleDeltaOverElapsedOverNominal()
    {
        long nominalClockHz = 1_020_484;
        ulong startCycles = 1_000;
        ulong endCycles = startCycles + (ulong)nominalClockHz;
        long startTimestamp = 4;
        long endTimestamp = startTimestamp + 10;

        double? measured = InProcessHostSession.CalculateMeasuredSpeed(
            startCycles,
            startTimestamp,
            endCycles,
            endTimestamp,
            nominalClockHz,
            TimeSpan.FromMilliseconds(100),
            static (from, to) => TimeSpan.FromSeconds((to - from) / 20.0d));

        Assert.That(measured, Is.EqualTo(2.0d));
    }

    /// <summary>
    /// Invalid windows produce no ratio: a rewound counter, a non-positive clock, zero or negative elapsed time,
    /// and a sample shorter than the minimum.
    /// </summary>
    [Test]
    public void CalculateMeasuredSpeed_RejectsInvalidSamples()
    {
        const long Nominal = 1_020_484;
        static TimeSpan Unused(long start, long end)
            => throw new InvalidOperationException($"Elapsed time is not used for {start} to {end}.");

        double? rewound = InProcessHostSession.CalculateMeasuredSpeed(10, 0, 9, 5, Nominal, TimeSpan.Zero, Unused);
        double? nonPositiveClock = InProcessHostSession.CalculateMeasuredSpeed(0, 0, 10, 5, 0, TimeSpan.Zero, Unused);
        double? zeroElapsed = InProcessHostSession.CalculateMeasuredSpeed(
            0,
            0,
            Nominal,
            1,
            Nominal,
            TimeSpan.Zero,
            static (long _, long _) => TimeSpan.Zero);
        double? negativeElapsed = InProcessHostSession.CalculateMeasuredSpeed(
            0,
            5,
            Nominal,
            0,
            Nominal,
            TimeSpan.FromSeconds(-10),
            static (long from, long to) => TimeSpan.FromMilliseconds(to - from));
        double? shortSample = InProcessHostSession.CalculateMeasuredSpeed(
            0,
            0,
            Nominal,
            1,
            Nominal,
            TimeSpan.FromMilliseconds(100),
            static (long _, long _) => TimeSpan.FromMilliseconds(99));
        double? boundary = InProcessHostSession.CalculateMeasuredSpeed(
            1_000,
            0,
            1_000 + Nominal,
            1,
            Nominal,
            TimeSpan.FromSeconds(1),
            static (from, to) => TimeSpan.FromSeconds(to - from));

        Assert.Multiple(() =>
        {
            Assert.That(rewound, Is.Null);
            Assert.That(nonPositiveClock, Is.Null);
            Assert.That(zeroElapsed, Is.Null);
            Assert.That(negativeElapsed, Is.Null);
            Assert.That(shortSample, Is.Null);
            Assert.That(boundary, Is.EqualTo(1.0d));
        });
    }

    /// <summary>
    /// Speed sampling starts on <see cref="Stopwatch"/> and stays off the run loop until a test replaces it.
    /// </summary>
    [Test]
    public void SpeedSampling_DefaultsToStopwatch()
    {
        using InProcessHostSession session = Open();
        Func<long> timestamp = Stopwatch.GetTimestamp;
        Func<long, long, TimeSpan> elapsed = Stopwatch.GetElapsedTime;

        Assert.Multiple(() =>
        {
            Assert.That(session.ReadSpeedTimestamp.Method, Is.SameAs(timestamp.Method));
            Assert.That(session.ReadSpeedTimestamp.Target, Is.Null);
            Assert.That(session.GetSpeedElapsedTime.Method, Is.SameAs(elapsed.Method));
            Assert.That(session.GetSpeedElapsedTime.Target, Is.Null);
        });
    }

    /// <summary>
    /// The first sample and a throttle change mid-window publish nothing, then the next window matches the cycle delta.
    /// </summary>
    /// <returns>The test task.</returns>
    [Test]
    public async Task MeasuredSpeed_MatchesCycleDeltaAndResetsWhenThrottleChanges()
    {
        // Declared before the session so the session is disposed first and its run loop is never left waiting on a disposed gate.
        using ManualResetEventSlim running = new(true);
        using InProcessHostSession session = Open();
        try
        {
            long timestamp = 0;
            session.ReadSpeedTimestamp = () => timestamp;
            session.GetSpeedElapsedTime = static (start, end) => TimeSpan.FromMilliseconds(end - start);

            MachineId id = Add(session, "Workshop");
            await session.Control.PowerOnAsync(id);
            HoldIrq(session, id);
            _ = await WaitForAdvanceAsync(session, id, session.ReadSchedulerCycles(id), TimeSpan.FromSeconds(5));
            await FreezeMachineAsync(session, id, running);

            Assert.That(session.Control.GetMachineInfo(id).MeasuredSpeed, Is.Null, "Zero elapsed is not a sample.");

            timestamp = 99;
            Assert.That(session.Control.GetMachineInfo(id).MeasuredSpeed, Is.Null, "The first window is shorter than the minimum.");

            timestamp = 1_000;
            ulong windowStart = session.ReadSchedulerCycles(id);
            await session.Control.SetThrottleAsync(id, HostThrottle.Double);
            HostMachineInfo doubled = session.Control.GetMachineInfo(id);
            long nominal = doubled.NominalClockHz;
            Assert.Multiple(() =>
            {
                Assert.That(session.ReadSchedulerCycles(id), Is.EqualTo(windowStart));
                Assert.That(doubled.EffectiveClockHz, Is.EqualTo(nominal * 2));
                Assert.That(doubled.EffectiveClockHz, Is.EqualTo(2_040_968));
                Assert.That(doubled.MeasuredSpeed, Is.Null, "Changing throttle discards the open sample.");
            });

            running.Set();
            _ = await WaitForAdvanceAsync(session, id, windowStart, TimeSpan.FromSeconds(5));
            await FreezeMachineAsync(session, id, running);

            ulong windowEnd = session.ReadSchedulerCycles(id);
            timestamp = 2_000;
            double? measured = session.Control.GetMachineInfo(id).MeasuredSpeed;
            double expected = (windowEnd - windowStart) / TimeSpan.FromMilliseconds(1_000).TotalSeconds / nominal;
            Assert.Multiple(() =>
            {
                Assert.That(windowEnd, Is.GreaterThan(windowStart));
                Assert.That(measured, Is.EqualTo(expected));
            });
        }
        finally
        {
            running.Set();
        }
    }

    /// <summary>
    /// Manual smoke check for loaded-host behavior; excluded from CI because wall-clock throughput is runner dependent.
    /// </summary>
    /// <returns>The test task.</returns>
    [Test]
    [Explicit("Wall-clock throughput is runner dependent and not CI-gated.")]
    public async Task Throttle_DoubleRoughlyDoublesMeasuredSpeed()
    {
        using InProcessHostSession session = Open();
        MachineId id = Add(session, "Workshop");

        await session.Control.SetThrottleAsync(id, HostThrottle.Normal);
        await session.Control.PowerOnAsync(id);
        HoldIrq(session, id);

        await Task.Delay(400);
        _ = session.Control.GetMachineInfo(id).MeasuredSpeed;
        await Task.Delay(500);
        double? normal = session.Control.GetMachineInfo(id).MeasuredSpeed;

        await session.Control.SetThrottleAsync(id, HostThrottle.Double);
        await Task.Delay(500);
        double? doubled = session.Control.GetMachineInfo(id).MeasuredSpeed;

        Assert.Multiple(() =>
        {
            Assert.That(normal, Is.Not.Null);
            Assert.That(doubled, Is.Not.Null);
            Assert.That(normal!.Value, Is.GreaterThan(0.25));
            Assert.That(doubled!.Value, Is.GreaterThan(normal.Value * 1.5), $"normal {normal} doubled {doubled}");
            Assert.That(doubled.Value, Is.LessThan(normal.Value * 3.0), $"normal {normal} doubled {doubled}");
        });
    }

    /// <summary>
    /// Two machines run on one host. Pausing one does not stop the other.
    /// </summary>
    /// <returns>The test task.</returns>
    [Test]
    public async Task SeveralInstances_RunIndependently()
    {
        using InProcessHostSession session = Open();
        MachineId first = Add(session, "One");
        MachineId second = Add(session, "Two");
        await session.Control.PowerOnAsync(first);
        await session.Control.PowerOnAsync(second);
        HoldIrq(session, first);
        HoldIrq(session, second);

        ulong firstBefore = session.ReadSchedulerCycles(first);
        ulong secondBefore = session.ReadSchedulerCycles(second);
        _ = await WaitForAdvanceAsync(session, first, firstBefore);
        _ = await WaitForAdvanceAsync(session, second, secondBefore);

        await session.Control.PauseAsync(first);
        ulong firstPaused = session.ReadSchedulerCycles(first);
        ulong secondRunning = session.ReadSchedulerCycles(second);
        ulong secondLater = await WaitForAdvanceAsync(session, second, secondRunning, TimeSpan.FromSeconds(5));
        await Task.Delay(250);

        Assert.Multiple(() =>
        {
            Assert.That(session.Control.ListInstances(), Has.Count.EqualTo(2));
            Assert.That(first, Is.Not.EqualTo(second));
            Assert.That(session.Control.GetMachineInfo(first).State, Is.EqualTo(HostRunState.Paused));
            Assert.That(session.Control.GetMachineInfo(second).State, Is.EqualTo(HostRunState.Running));
            Assert.That(session.ReadSchedulerCycles(first), Is.EqualTo(firstPaused));
            Assert.That(secondLater, Is.GreaterThan(secondRunning));
            Assert.That(session.LiveRunLoops, Is.EqualTo(1));
        });
    }

    /// <summary>
    /// One throwing sink is recorded and does not stop later notices from reaching another sink.
    /// </summary>
    /// <returns>The test task.</returns>
    [Test]
    public async Task NoticePump_IsolatesAThrowingSink()
    {
        using InProcessHostSession session = Open();
        ThrowingSink failing = new();
        StateSink healthy = new();
        using IDisposable failingSubscription = session.Control.Subscribe(failing);
        using IDisposable healthySubscription = session.Control.Subscribe(healthy);
        MachineId id = Add(session, "Notices", startPaused: true);

        await session.Control.PowerOnAsync(id);
        await WaitForSinkAsync(healthy, HostRunState.Paused);
        await session.Control.PowerOffAsync(id);
        await WaitForSinkAsync(healthy, HostRunState.Off);

        Assert.Multiple(() =>
        {
            Assert.That(healthy.States(), Does.Contain(HostRunState.Paused));
            Assert.That(healthy.States(), Does.Contain(HostRunState.Off));
            Assert.That(session.ReadNoticeFailure(), Is.InstanceOf<InvalidOperationException>());
            Assert.That(failing.Calls, Is.GreaterThanOrEqualTo(2));
        });
    }

    /// <summary>
    /// A posted host-request failure is isolated: the run loop keeps running and no run fault is surfaced.
    /// </summary>
    /// <returns>The test task.</returns>
    [Test]
    public async Task PostedRequestFault_IsolatedAndRunLoopKeepsRunning()
    {
        using InProcessHostSession session = Open();
        StateSink sink = new();
        using IDisposable subscription = session.Control.Subscribe(sink);
        MachineId id = Add(session, "Fault");
        await session.Control.PowerOnAsync(id);
        HoldIrq(session, id);
        _ = await WaitForAdvanceAsync(session, id, session.ReadSchedulerCycles(id));

        session.GetMachine(id).Post(() => throw new InvalidOperationException("injected fault"));
        _ = await WaitForAdvanceAsync(session, id, session.ReadSchedulerCycles(id));

        Assert.Multiple(() =>
        {
            Assert.That(session.Control.GetMachineInfo(id).State, Is.EqualTo(HostRunState.Running));
            Assert.That(session.ReadRunFault(id), Is.Null);
            Assert.That(sink.States(), Does.Not.Contain(HostRunState.Stopped));
            Assert.That(session.LiveRunLoops, Is.EqualTo(1));
        });
    }

    /// <summary>
    /// STP stops the guest. Resume warm-resets and runs again. Hard Reset from Stopped does the same.
    /// A pause that lands in the boot ROM's WAI still reaches Stopped once STP is planted.
    /// </summary>
    /// <returns>The test task.</returns>
    [Test]
    public async Task Stp_ReportsStopped_AndResumeOrResetRestartsTheLoop()
    {
        using InProcessHostSession session = Open();
        StateSink sink = new();
        using IDisposable subscription = session.Control.Subscribe(sink);
        MachineId id = Add(session, "Halt", startPaused: true);
        await session.Control.PowerOnAsync(id);

        // STP, then a NOP and a jump that must not run until the halt is cleared.
        byte[] program = [0xDB, 0xEA, 0x4C, 0x01, 0x08];
        WriteProgram(session, id, 0x0800, program);
        await session.Control.ResumeAsync(id);
        await WaitForStateAsync(session, id, HostRunState.Stopped);

        ulong halted = session.ReadSchedulerCycles(id);
        await Task.Delay(200);
        Assert.Multiple(() =>
        {
            Assert.That(session.ReadSchedulerCycles(id), Is.EqualTo(halted));
            Assert.That(session.ReadMachineState(id), Is.EqualTo(MachineState.Stopped));
            Assert.That(session.LiveRunLoops, Is.Zero);
            Assert.That(sink.States(), Does.Contain(HostRunState.Stopped));
        });

        await session.Control.ResumeAsync(id);
        HoldIrq(session, id);
        Assert.That(session.Control.GetMachineInfo(id).State, Is.EqualTo(HostRunState.Running));
        _ = await WaitForAdvanceAsync(session, id, session.ReadSchedulerCycles(id));

        await session.Control.PauseAsync(id);
        ReleaseIrq(session, id);

        // Same boundary as a pause during boot.rom's WAI: the halt is still set, and IRQ is gone.
        session.GetMachine(id).Cpu.HaltReason = HaltState.Wai;
        WriteProgram(session, id, 0x0800, program);
        Assert.That(session.GetMachine(id).Cpu.HaltReason, Is.EqualTo(HaltState.None));
        await session.Control.ResumeAsync(id);
        await WaitForStateAsync(session, id, HostRunState.Stopped);

        await session.Control.HardResetAsync(id);
        HoldIrq(session, id);
        Assert.That(session.Control.GetMachineInfo(id).State, Is.EqualTo(HostRunState.Running));
        _ = await WaitForAdvanceAsync(session, id, session.ReadSchedulerCycles(id));
    }

    /// <summary>
    /// A pending overlay is merged into the profile on the next power-on, and clearing it restores the template.
    /// </summary>
    /// <returns>The test task.</returns>
    [Test]
    public async Task Overlay_IsAppliedOnTheNextPowerOn()
    {
        using InProcessHostSession session = Open();
        MachineId id = Add(session, "Overlay", startPaused: true);
        await session.Control.PowerOnAsync(id);
        Assert.That(ReadByte(session, id, 0x2000), Is.EqualTo(0xFF));

        await session.Control.PowerOffAsync(id);
        session.Control.SetInstanceOverlay(id, """{"boot":{"powerOnMemory":{"pattern":"zero","seed":1}}}""");
        await session.Control.PowerOnAsync(id);
        Assert.That(ReadByte(session, id, 0x2000), Is.EqualTo(0));

        await session.Control.PowerOffAsync(id);
        session.Control.SetInstanceOverlay(id, null);
        await session.Control.PowerOnAsync(id);
        Assert.That(ReadByte(session, id, 0x2000), Is.EqualTo(0xFF));
    }

    /// <summary>
    /// A replaced template is built on the next power-on and leaves the machine that is already off unchanged until then.
    /// </summary>
    /// <returns>The test task.</returns>
    [Test]
    public async Task ReplacedTemplate_IsAppliedOnTheNextPowerOn()
    {
        using InProcessHostSession session = Open();
        MachineId id = Add(session, "Template", startPaused: true);
        await session.Control.PowerOnAsync(id);
        Assert.That(ReadByte(session, id, 0x2000), Is.EqualTo(0xFF));

        await session.Control.PowerOffAsync(id);
        session.Control.UpsertProfile(new HostProfileDocument(
            BootProfile.Id,
            "Boot ROM Test",
            BootProfile.WithExtra("\"boot\": { \"powerOnMemory\": { \"pattern\": \"zero\", \"seed\": 1 } }")));
        Assert.That(ReadByte(session, id, 0x2000), Is.EqualTo(0xFF));

        await session.Control.PowerOnAsync(id);
        Assert.That(ReadByte(session, id, 0x2000), Is.EqualTo(0));
    }

    /// <summary>
    /// Power-on refuses a profile that does not match the machine profile schema, and leaves the machine off.
    /// </summary>
    /// <returns>The test task.</returns>
    [Test]
    public async Task PowerOn_RejectsAProfileThatFailsTheSchema()
    {
        using InProcessHostSession session = Open();
        const string BadId = "bad-call-log";
        session.Control.UpsertProfile(new HostProfileDocument(
            BadId,
            "Bad call log",
            BootProfile.WithExtra("\"guestOs\": { \"callLog\": \"nope\" }")));
        MachineId id = session.Control.CreateInstance(new HostInstanceSpec(Name: "Bad", ProfileId: BadId, CpuSummary: "65C02"));

        InvalidOperationException? error = await Assert.ThrowsAsync<InvalidOperationException>(async () => await session.Control.PowerOnAsync(id));

        Assert.Multiple(() =>
        {
            Assert.That(error!.Message, Does.Contain("schemas/machine-profile.schema.json"));
            Assert.That(error.Message, Does.Contain("callLog"));
            Assert.That(session.Control.GetMachineInfo(id).State, Is.EqualTo(HostRunState.Off));
        });
    }

    /// <summary>
    /// An overlay that makes the merged profile fail the schema is refused at power-on, and the machine stays off.
    /// </summary>
    /// <returns>The test task.</returns>
    [Test]
    public async Task PowerOn_RejectsAnOverlayThatBreaksTheSchema()
    {
        using InProcessHostSession session = Open();
        MachineId id = Add(session, "Broken overlay");
        session.Control.SetInstanceOverlay(id, """{"cpu":{"type":"z80"}}""");

        InvalidOperationException? error = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await session.Control.PowerOnAsync(id));

        Assert.Multiple(() =>
        {
            Assert.That(error!.Message, Does.Contain("schemas/machine-profile.schema.json"));
            Assert.That(error.Message, Does.Contain("$.cpu.type"));
            Assert.That(session.Control.GetMachineInfo(id).State, Is.EqualTo(HostRunState.Off));
        });
    }

    /// <summary>
    /// Remove drops an off machine, and Dispose joins every run loop.
    /// </summary>
    /// <returns>The test task.</returns>
    [Test]
    public async Task RemoveAndDispose_LeaveNoRunningLoops()
    {
        InProcessHostSession session = Open();
        try
        {
            MachineId kept = Add(session, "Kept");
            MachineId removed = Add(session, "Removed");
            await session.Control.PowerOnAsync(kept);
            await session.Control.PowerOnAsync(removed);
            HoldIrq(session, kept);
            HoldIrq(session, removed);
            _ = await WaitForAdvanceAsync(session, kept, session.ReadSchedulerCycles(kept));
            Assert.That(session.LiveRunLoops, Is.EqualTo(2));

            await session.Control.PowerOffAsync(removed);
            Assert.That(session.LiveRunLoops, Is.EqualTo(1));
            session.Control.RemoveInstance(removed);
            Assert.Multiple(() =>
            {
                Assert.That(session.LiveRunLoops, Is.EqualTo(1));
                Assert.That(session.Control.ListInstances(), Has.Count.EqualTo(1));
                Assert.Throws<InvalidOperationException>(() => session.Control.GetMachineInfo(removed));
            });

            Task dispose = Task.Run(session.Dispose);
            Assert.That(dispose.Wait(TimeSpan.FromSeconds(10)), Is.True, "Dispose did not join the run loop.");
            Assert.That(session.LiveRunLoops, Is.Zero);
        }
        finally
        {
            session.Dispose();
        }
    }

    private static async Task WaitForSinkAsync(StateSink sink, HostRunState state)
    {
        TimeSpan budget = TimeSpan.FromSeconds(5);
        Stopwatch watch = Stopwatch.StartNew();
        while (watch.Elapsed < budget)
        {
            if (sink.States().Contains(state))
            {
                return;
            }

            await Task.Delay(20);
        }

        Assert.Fail($"Sink did not receive {state} after {budget.TotalSeconds:0.#}s. Saw [{string.Join(", ", sink.States())}].");
    }

    private static async Task WaitForStateAsync(InProcessHostSession session, MachineId id, HostRunState state)
    {
        TimeSpan budget = TimeSpan.FromSeconds(5);
        Stopwatch watch = Stopwatch.StartNew();
        while (watch.Elapsed < budget)
        {
            if (session.Control.GetMachineInfo(id).State == state)
            {
                return;
            }

            await Task.Delay(20);
        }

        Assert.Fail(
            $"State stayed {session.Control.GetMachineInfo(id).State} after {budget.TotalSeconds:0.#}s; expected {state}. PC=${session.ReadProgramCounter(id):X4}, halt={session.GetMachine(id).Cpu.HaltReason}.");
    }

    private static byte ReadByte(InProcessHostSession session, MachineId id, uint address)
    {
        IMachine machine = session.GetMachine(id);
        BusResult<byte> read = machine.Bus.TryRead8(Access(address, AccessIntent.DataRead));
        Assert.That(read.Ok, Is.True, $"Read of ${address:X4} faulted with {read.Fault.Kind}.");
        return read.Value;
    }

    private static void WriteProgram(InProcessHostSession session, MachineId id, uint address, byte[] program)
    {
        IMachine machine = session.GetMachine(id);
        for (int index = 0; index < program.Length; index++)
        {
            BusResult written = machine.Bus.TryWrite8(Access((uint)(address + index), AccessIntent.DataWrite), program[index]);
            Assert.That(written.Fault.Kind, Is.EqualTo(FaultKind.None), $"Write of ${address + index:X4} faulted.");
        }

        machine.Cpu.SetPC(address);
    }

    private static BusAccess Access(uint address, AccessIntent intent)
    {
        return new(address, 0, 8, BusAccessMode.Atomic, true, intent, 0, 0, AccessFlags.NoSideEffects);
    }

    private static void HoldIrq(InProcessHostSession session, MachineId id)
    {
        IMachine machine = session.GetMachine(id);
        machine.Post(() => machine.Signals.Assert(SignalLine.IRQ, deviceId: 1, machine.Now));
    }

    private static void ReleaseIrq(InProcessHostSession session, MachineId id)
    {
        IMachine machine = session.GetMachine(id);
        machine.Post(() => machine.Signals.Deassert(SignalLine.IRQ, deviceId: 1, machine.Now));
    }

    private static async Task<ulong> WaitForAdvanceAsync(
        InProcessHostSession session,
        MachineId id,
        ulong previous,
        TimeSpan? timeout = null)
    {
        TimeSpan budget = timeout ?? TimeSpan.FromSeconds(5);
        Stopwatch watch = Stopwatch.StartNew();
        while (watch.Elapsed <= budget)
        {
            ulong cycles = session.ReadSchedulerCycles(id);
            if (cycles > previous)
            {
                return cycles;
            }

            await Task.Delay(20);
        }

        Assert.Fail($"Scheduler cycles stayed at {previous} after {budget.TotalSeconds:0.#}s.");
        return previous;
    }

    private static async Task FreezeMachineAsync(InProcessHostSession session, MachineId id, ManualResetEventSlim running)
    {
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        running.Reset();
        session.GetMachine(id).Post(() =>
        {
            entered.TrySetResult();
            running.Wait();
        });

        Task winner = await Task.WhenAny(entered.Task, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.That(winner, Is.SameAs(entered.Task), "The machine thread did not reach the speed-sample freeze.");
        await entered.Task;
    }

    private static InProcessHostSession Open()
    {
        return new InProcessHostTransport().Connect(HostApi.Version);
    }

    private static MachineId Add(InProcessHostSession session, string name, PowerCapabilities? power = null, bool startPaused = false)
    {
        BootProfile.Ensure(session.Control);
        return session.Control.CreateInstance(new HostInstanceSpec(name, BootProfile.Id, startPaused, power));
    }

    private sealed class ThrowingSink : IHostNotificationSink
    {
        private int calls;

        /// <summary>
        /// Gets how many notices this sink received before throwing.
        /// </summary>
        public int Calls => Volatile.Read(ref calls);

        /// <inheritdoc />
        public void OnStateChanged(HostStateNotice notice)
        {
            Interlocked.Increment(ref calls);
            throw new InvalidOperationException("sink failed");
        }
    }

    private sealed class StateSink : IHostNotificationSink
    {
        private readonly ConcurrentQueue<HostRunState> states = new();

        /// <inheritdoc />
        public void OnStateChanged(HostStateNotice notice)
        {
            states.Enqueue(notice.State);
        }

        internal HostRunState[] States()
        {
            return states.ToArray();
        }
    }
}