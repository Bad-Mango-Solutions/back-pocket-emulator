// <copyright file="MachineStatsProviderTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.UI.Tests;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Cpu;
using BadMango.Emulator.Core.Interfaces.Cpu;
using BadMango.Emulator.Debug.Infrastructure.Status;
using BadMango.Emulator.Debug.UI.StatusMonitor;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.GuestOs;
using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Unit tests for the <see cref="MachineStatsProvider"/> class.
/// </summary>
[TestFixture]
public class MachineStatsProviderTests
{
    /// <summary>
    /// Verifies that the constructor throws when machine is null.
    /// </summary>
    [Test]
    public void Constructor_NullMachine_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => new MachineStatsProvider(null!));
    }

    /// <summary>
    /// Verifies that Machine property returns the machine passed to constructor.
    /// </summary>
    [Test]
    public void Machine_ReturnsMachineFromConstructor()
    {
        var machine = CreateMockMachine();

        var provider = new MachineStatsProvider(machine.Object);

        Assert.That(provider.Machine, Is.SameAs(machine.Object));
    }

    /// <summary>
    /// Verifies that State returns the machine state.
    /// </summary>
    [Test]
    public void State_ReturnsMachineState()
    {
        var machine = CreateMockMachine();
        machine.Setup(m => m.State).Returns(MachineState.Running);

        var provider = new MachineStatsProvider(machine.Object);

        Assert.That(provider.State, Is.EqualTo(MachineState.Running));
    }

    /// <summary>
    /// Verifies that IsWaitingForInterrupt returns CPU WAI state when machine is running.
    /// </summary>
    [Test]
    public void IsWaitingForInterrupt_WhenRunningAndInWai_ReturnsTrue()
    {
        var machine = CreateMockMachine(state: MachineState.Running, isWai: true);

        var provider = new MachineStatsProvider(machine.Object);

        Assert.That(provider.IsWaitingForInterrupt, Is.True);
    }

    /// <summary>
    /// Verifies that IsWaitingForInterrupt returns false when machine is stopped even if CPU is in WAI.
    /// </summary>
    [Test]
    public void IsWaitingForInterrupt_WhenStoppedAndInWai_ReturnsFalse()
    {
        var machine = CreateMockMachine(state: MachineState.Stopped, isWai: true);

        var provider = new MachineStatsProvider(machine.Object);

        Assert.That(provider.IsWaitingForInterrupt, Is.False);
    }

    /// <summary>
    /// Verifies that IsWaitingForInterrupt returns false when machine is paused even if CPU is in WAI.
    /// </summary>
    [Test]
    public void IsWaitingForInterrupt_WhenPausedAndInWai_ReturnsFalse()
    {
        var machine = CreateMockMachine(state: MachineState.Paused, isWai: true);

        var provider = new MachineStatsProvider(machine.Object);

        Assert.That(provider.IsWaitingForInterrupt, Is.False);
    }

    /// <summary>
    /// Verifies that Registers returns CPU registers.
    /// </summary>
    [Test]
    public void Registers_ReturnsCpuRegisters()
    {
        var machine = CreateMockMachine();
        var expectedRegs = new Registers();

        var provider = new MachineStatsProvider(machine.Object);
        var result = provider.Registers;

        Assert.That(result.A.GetByte(), Is.EqualTo(expectedRegs.A.GetByte()));
    }

    /// <summary>
    /// Verifies that TotalCycles returns CPU cycle count.
    /// </summary>
    [Test]
    public void TotalCycles_ReturnsCpuCycles()
    {
        const ulong expectedCycles = 12345;
        var machine = CreateMockMachine(cycles: expectedCycles);

        var provider = new MachineStatsProvider(machine.Object);

        Assert.That(provider.TotalCycles, Is.EqualTo(expectedCycles));
    }

    /// <summary>
    /// Verifies that TargetMHz is derived from the machine clock speed.
    /// </summary>
    [Test]
    public void TargetMHz_ReturnsMachineClockSpeed()
    {
        var machine = CreateMockMachine(clockSpeedHz: 1_020_484);

        var provider = new MachineStatsProvider(machine.Object);

        Assert.That(provider.TargetMHz, Is.EqualTo(1.020484).Within(0.0000001));
    }

    /// <summary>
    /// Unthrottled machines report a zero target rather than a hardcoded stock clock.
    /// </summary>
    [Test]
    public void TargetMHz_WhenClockSpeedIsZero_ReturnsZero()
    {
        var machine = CreateMockMachine(clockSpeedHz: 0);

        var provider = new MachineStatsProvider(machine.Object);

        Assert.That(provider.TargetMHz, Is.EqualTo(0));
    }

    /// <summary>
    /// TargetMHz tracks runtime clock-speed changes.
    /// </summary>
    [Test]
    public void TargetMHz_FollowsRuntimeClockSpeedChanges()
    {
        var machine = CreateMockMachine(clockSpeedHz: 1_020_484);
        var provider = new MachineStatsProvider(machine.Object);

        Assert.That(provider.TargetMHz, Is.EqualTo(1.020484).Within(0.0000001));

        machine.Setup(m => m.ClockSpeedHz).Returns(2_800_000);
        Assert.That(provider.TargetMHz, Is.EqualTo(2.8).Within(0.0000001));
    }

    /// <summary>
    /// Verifies that SchedulerQueueDepth returns scheduler pending event count.
    /// </summary>
    [Test]
    public void SchedulerQueueDepth_ReturnsSchedulerPendingEventCount()
    {
        const int expectedCount = 5;
        var scheduler = new Mock<IScheduler>();
        scheduler.Setup(s => s.PendingEventCount).Returns(expectedCount);

        var machine = CreateMockMachine(scheduler: scheduler.Object);

        var provider = new MachineStatsProvider(machine.Object);

        Assert.That(provider.SchedulerQueueDepth, Is.EqualTo(expectedCount));
    }

    /// <summary>
    /// Verifies that AnnunciatorStates returns video device annunciators.
    /// </summary>
    [Test]
    public void AnnunciatorStates_ReturnsVideoDeviceAnnunciators()
    {
        var videoDevice = new Mock<IVideoDevice>();
        videoDevice.Setup(v => v.Annunciators).Returns([true, false, true, false]);

        var machine = CreateMockMachine(videoDevice: videoDevice.Object);

        var provider = new MachineStatsProvider(machine.Object);

        Assert.Multiple(() =>
        {
            Assert.That(provider.AnnunciatorStates[0], Is.True);
            Assert.That(provider.AnnunciatorStates[1], Is.False);
            Assert.That(provider.AnnunciatorStates[2], Is.True);
            Assert.That(provider.AnnunciatorStates[3], Is.False);
        });
    }

    /// <summary>
    /// Verifies that AnnunciatorStates returns all false when no video device.
    /// </summary>
    [Test]
    public void AnnunciatorStates_NoVideoDevice_ReturnsAllFalse()
    {
        var machine = CreateMockMachine();

        var provider = new MachineStatsProvider(machine.Object);

        Assert.Multiple(() =>
        {
            Assert.That(provider.AnnunciatorStates, Has.Count.EqualTo(4));
            Assert.That(provider.AnnunciatorStates.All(a => !a), Is.True);
        });
    }

    /// <summary>
    /// The status provider exposes the same video pipeline counters as <c>video stats</c>.
    /// </summary>
    [Test]
    public void VideoPipelineStats_MatchOutputCounters()
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        IMachine machine = fixture.Machine;
        Pocket2eVideoMachine.PowerOn(machine);
        IVideoOutput output = machine.GetComponents<IVideoOutput>().Single();
        output.RequestFrame();
        var provider = new MachineStatsProvider(machine);
        VideoPipelineStats? providerStats = provider.VideoPipelineStats;
        Assert.That(providerStats, Is.Not.Null);
        VideoPipelineStats stats = providerStats.GetValueOrDefault();
        IReadOnlyList<string> lines = BadMango.Emulator.Debug.Infrastructure.VideoPipelineStatsText.Format(stats);
        Assert.Multiple(() =>
        {
            Assert.That(stats, Is.EqualTo(output.GetStats()));
            Assert.That(stats.LatestSequence, Is.GreaterThan(0ul));
            Assert.That(lines, Has.Some.StartsWith("FramesCaptured:"));
            Assert.That(lines, Has.Some.StartsWith("RecorderDroppedFrames:"));
            Assert.That(lines, Has.Some.StartsWith("LatestSequence:"));
            Assert.That(lines.Count, Is.EqualTo(16));
        });
    }

    /// <summary>
    /// Verifies that RegisterExtension adds extension to list.
    /// </summary>
    [Test]
    public void RegisterExtension_AddsToExtensionsList()
    {
        var machine = CreateMockMachine();
        var extension = new Mock<IStatusWindowExtension>();
        extension.Setup(e => e.Order).Returns(100);

        var provider = new MachineStatsProvider(machine.Object);
        provider.RegisterExtension(extension.Object);

        Assert.That(provider.Extensions, Does.Contain(extension.Object));
    }

    /// <summary>
    /// Verifies that RegisterExtension throws when extension is null.
    /// </summary>
    [Test]
    public void RegisterExtension_NullExtension_ThrowsArgumentNullException()
    {
        var machine = CreateMockMachine();
        var provider = new MachineStatsProvider(machine.Object);

        Assert.Throws<ArgumentNullException>(() => provider.RegisterExtension(null!));
    }

    /// <summary>
    /// Verifies that extensions are sorted by order.
    /// </summary>
    [Test]
    public void RegisterExtension_ExtensionsSortedByOrder()
    {
        var machine = CreateMockMachine();

        var ext1 = new Mock<IStatusWindowExtension>();
        ext1.Setup(e => e.Name).Returns("Ext1");
        ext1.Setup(e => e.Order).Returns(200);

        var ext2 = new Mock<IStatusWindowExtension>();
        ext2.Setup(e => e.Name).Returns("Ext2");
        ext2.Setup(e => e.Order).Returns(50);

        var provider = new MachineStatsProvider(machine.Object);
        provider.RegisterExtension(ext1.Object);
        provider.RegisterExtension(ext2.Object);

        Assert.That(provider.Extensions[0].Name, Is.EqualTo("Ext2"));
        Assert.That(provider.Extensions[1].Name, Is.EqualTo("Ext1"));
    }

    /// <summary>
    /// Verifies that Sample updates metrics without throwing.
    /// </summary>
    [Test]
    public void Sample_DoesNotThrow()
    {
        var machine = CreateMockMachine();
        var provider = new MachineStatsProvider(machine.Object);

        Assert.DoesNotThrow(() => provider.Sample());
    }

    /// <summary>
    /// Verifies that ResetStats clears metrics.
    /// </summary>
    [Test]
    public void ResetStats_ClearsMetrics()
    {
        var machine = CreateMockMachine();
        var provider = new MachineStatsProvider(machine.Object);

        provider.ResetStats();

        Assert.Multiple(() =>
        {
            Assert.That(provider.InstructionsPerSecond, Is.EqualTo(0));
            Assert.That(provider.ActualMHz, Is.EqualTo(0));
            Assert.That(provider.CpuUtilization, Is.EqualTo(0));
            Assert.That(provider.TotalInstructions, Is.EqualTo(0UL));
        });
    }

    /// <summary>
    /// Verifies that WaiDuration returns zero when not in WAI state.
    /// </summary>
    [Test]
    public void WaiDuration_NotInWaiState_ReturnsZero()
    {
        var machine = CreateMockMachine(isWai: false);

        var provider = new MachineStatsProvider(machine.Object);

        Assert.That(provider.WaiDuration, Is.EqualTo(TimeSpan.Zero));
    }

    /// <summary>
    /// Verifies that NextEventCycles returns null when no events pending.
    /// </summary>
    [Test]
    public void NextEventCycles_NoEventsPending_ReturnsNull()
    {
        var scheduler = new Mock<IScheduler>();
        scheduler.Setup(s => s.PeekNextDue()).Returns((Core.Cycle?)null);

        var machine = CreateMockMachine(scheduler: scheduler.Object);

        var provider = new MachineStatsProvider(machine.Object);

        Assert.That(provider.NextEventCycles, Is.Null);
    }

    /// <summary>
    /// Verifies that Dispose does not throw.
    /// </summary>
    [Test]
    public void Dispose_DoesNotThrow()
    {
        var machine = CreateMockMachine();
        var provider = new MachineStatsProvider(machine.Object);

        Assert.DoesNotThrow(() => provider.Dispose());
    }

    /// <summary>
    /// Verifies that Dispose can be called multiple times without error.
    /// </summary>
    [Test]
    public void Dispose_CalledMultipleTimes_DoesNotThrow()
    {
        var machine = CreateMockMachine();
        var provider = new MachineStatsProvider(machine.Object);

        Assert.DoesNotThrow(() =>
        {
            provider.Dispose();
            provider.Dispose();
        });
    }

    /// <summary>
    /// Missing guest-OS components leave the row off and do not throw.
    /// </summary>
    [Test]
    public void GuestOs_WhenComponentsMissing_IsDetectionOff()
    {
        var machine = CreateMockMachine();
        var provider = new MachineStatsProvider(machine.Object);

        GuestOsInfo? guestOs = null;
        var bootStage = GuestOsBootStage.Ready;
        Assert.DoesNotThrow(() =>
        {
            guestOs = provider.GuestOs;
            bootStage = provider.BootStage;
            provider.Sample();
        });

        Assert.Multiple(() =>
        {
            Assert.That(guestOs, Is.Null);
            Assert.That(bootStage, Is.EqualTo(GuestOsBootStage.None));
            Assert.That(GuestOsStatusText.FormatOperatingSystem(guestOs, bootStage), Is.EqualTo("(detection off)"));
        });
    }

    /// <summary>
    /// Each monitor stage is reported as-is, including None while an OS is already in memory.
    /// </summary>
    /// <param name="bootStage">The stage the fake monitor reports.</param>
    [TestCase(GuestOsBootStage.None)]
    [TestCase(GuestOsBootStage.Init)]
    [TestCase(GuestOsBootStage.BootDeviceSelected)]
    [TestCase(GuestOsBootStage.BootRom)]
    [TestCase(GuestOsBootStage.Boot1)]
    [TestCase(GuestOsBootStage.Loader)]
    [TestCase(GuestOsBootStage.Ready)]
    [TestCase(GuestOsBootStage.Unknown)]
    [TestCase(GuestOsBootStage.CustomBoot)]
    [TestCase(GuestOsBootStage.NoBootDevice)]
    public void BootStage_ReadsEachMonitorStage(GuestOsBootStage bootStage)
    {
        var guestOs = new GuestOsInfo(GuestOsId.ProDos8, "ProDOS 8", "ProDOS 8 2.4.x", "kversion", null);
        var provider = CreateGuestOsProvider(guestOs, bootStage);

        Assert.Multiple(() =>
        {
            Assert.That(provider.BootStage, Is.EqualTo(bootStage));
            Assert.That(provider.GuestOs, Is.EqualTo(guestOs));
        });
    }

    /// <summary>
    /// A detected OS with no boot monitor means the stage is Ready.
    /// </summary>
    [Test]
    public void BootStage_DetectedOsWithoutMonitor_IsReady()
    {
        var guestOs = new GuestOsInfo(GuestOsId.Dos33, "DOS 3.3", "DOS 3.3", "vectors", null);
        var detector = CreateDetector(guestOs);
        var machine = CreateMockMachine(guestOsDetector: detector.Object);
        var provider = new MachineStatsProvider(machine.Object);

        Assert.Multiple(() =>
        {
            Assert.That(provider.BootStage, Is.EqualTo(GuestOsBootStage.Ready));
            Assert.That(
                GuestOsStatusText.FormatOperatingSystem(provider.GuestOs, provider.BootStage),
                Is.EqualTo("DOS 3.3"));
        });
    }

    /// <summary>
    /// No signature and no monitor stays at None, shown as an em dash.
    /// </summary>
    [Test]
    public void BootStage_NoSignatureWithoutMonitor_IsNone()
    {
        var guestOs = new GuestOsInfo(GuestOsId.None, "None", string.Empty, "no signature", null);
        var detector = CreateDetector(guestOs);
        var machine = CreateMockMachine(guestOsDetector: detector.Object);
        var provider = new MachineStatsProvider(machine.Object);

        Assert.Multiple(() =>
        {
            Assert.That(provider.BootStage, Is.EqualTo(GuestOsBootStage.None));
            Assert.That(
                GuestOsStatusText.FormatLine(provider.GuestOs, provider.BootStage),
                Is.EqualTo($"OS: {GuestOsStatusText.NotEntered}     Stage: {GuestOsStatusText.NotEntered}"));
        });
    }

    /// <summary>
    /// Custom boot shows the custom-loader OS text and the stage words, with no media name.
    /// </summary>
    [Test]
    public void CustomBoot_FormatsCustomLoader()
    {
        var guestOs = new GuestOsInfo(GuestOsId.None, "None", string.Empty, "unrecognized loader", null);
        var provider = CreateGuestOsProvider(guestOs, GuestOsBootStage.CustomBoot);
        var line = GuestOsStatusText.FormatLine(provider.GuestOs, provider.BootStage);

        Assert.Multiple(() =>
        {
            Assert.That(line, Is.EqualTo("OS: None (custom loader)     Stage: Custom boot"));
            Assert.That(line, Does.Not.Contain("Disk"));
            Assert.That(line, Does.Not.Contain("slot"));
        });
    }

    /// <summary>
    /// The OS row is the display name plus the version label.
    /// </summary>
    [Test]
    public void GuestOs_FormatsDisplayNamePlusVersionLabel()
    {
        var guestOs = new GuestOsInfo(new GuestOsId("geos"), "GEOS", "2.1", "matched", null);
        var provider = CreateGuestOsProvider(guestOs, GuestOsBootStage.Ready);

        Assert.That(
            GuestOsStatusText.FormatOperatingSystem(provider.GuestOs, provider.BootStage),
            Is.EqualTo("GEOS 2.1"));
    }

    /// <summary>
    /// An injected stage source wins over the machine's boot monitor.
    /// </summary>
    [Test]
    public void BootStage_InjectedSource_OverridesMonitor()
    {
        var guestOs = new GuestOsInfo(GuestOsId.Dos33, "DOS 3.3", "DOS 3.3", "vectors", null);
        var detector = CreateDetector(guestOs);
        var monitor = CreateMonitor(GuestOsBootStage.Ready);
        var machine = CreateMockMachine(guestOsDetector: detector.Object, bootMonitor: monitor.Object);
        var injected = new Mock<IGuestOsStageSource>();
        injected.Setup(source => source.Stage).Returns(GuestOsBootStage.Loader);

        var provider = new MachineStatsProvider(machine.Object, injected.Object);

        Assert.That(provider.BootStage, Is.EqualTo(GuestOsBootStage.Loader));
    }

    /// <summary>
    /// The no-op source forces None even when a monitor and a detected OS are present.
    /// </summary>
    [Test]
    public void BootStage_NoneStageSource_StaysNone()
    {
        var guestOs = new GuestOsInfo(GuestOsId.ProDos8, "ProDOS 8", "ProDOS 8 2.4.x", "kversion", null);
        var detector = CreateDetector(guestOs);
        var monitor = CreateMonitor(GuestOsBootStage.Boot1);
        var machine = CreateMockMachine(guestOsDetector: detector.Object, bootMonitor: monitor.Object);
        var provider = new MachineStatsProvider(machine.Object, NoneGuestOsStageSource.Instance);

        Assert.That(provider.BootStage, Is.EqualTo(GuestOsBootStage.None));
    }

    /// <summary>
    /// Sample drops the cached detection so the next read calls the detector again.
    /// </summary>
    [Test]
    public void Sample_RefreshesGuestOsDetection()
    {
        var guestOs = new GuestOsInfo(GuestOsId.Dos33, "DOS 3.3", "DOS 3.3", "vectors", null);
        var detector = CreateDetector(guestOs);
        var machine = CreateMockMachine(guestOsDetector: detector.Object);
        var provider = new MachineStatsProvider(machine.Object);

        _ = provider.GuestOs;
        provider.Sample();
        _ = provider.GuestOs;

        detector.Verify(d => d.Detect(), Times.Exactly(2));
    }

    /// <summary>
    /// Steady cycle progress over the rolling window reports a stable ActualMHz near the guest rate.
    /// </summary>
    [Test]
    public void Sample_SteadyProgress_ActualMHzSettlesOnRollingWindow()
    {
        const long frequency = 1_000_000;
        const long clockHz = 1_020_484;
        long now = 0;
        ulong cycles = 0;
        var machine = CreateMutableCycleMachine(() => cycles, clockHz);
        var provider = new MachineStatsProvider(machine.Object, null, () => now, frequency);

        const long sampleTicks = 16_667;
        for (int i = 0; i < 30; i++)
        {
            now += sampleTicks;
            cycles += (ulong)(clockHz * sampleTicks / frequency);
            provider.Sample();
        }

        Assert.That(provider.ActualMHz, Is.EqualTo(1.020484).Within(0.01));
    }

    /// <summary>
    /// A single burst sample does not yank ActualMHz to the instantaneous rate.
    /// </summary>
    [Test]
    public void Sample_SingleBurst_DoesNotSwingActualMHzToInstantaneousRate()
    {
        const long frequency = 1_000_000;
        const long clockHz = 1_020_484;
        long now = 0;
        ulong cycles = 0;
        var machine = CreateMutableCycleMachine(() => cycles, clockHz);
        var provider = new MachineStatsProvider(machine.Object, null, () => now, frequency);

        const long sampleTicks = 16_667;
        for (int i = 0; i < 24; i++)
        {
            now += sampleTicks;
            cycles += (ulong)(clockHz * sampleTicks / frequency);
            provider.Sample();
        }

        double settled = provider.ActualMHz;
        now += sampleTicks;
        cycles += (ulong)(clockHz * sampleTicks / frequency) * 4;
        provider.Sample();

        double instantaneousBurstMHz = 1.020484 * 4;
        Assert.Multiple(() =>
        {
            Assert.That(settled, Is.EqualTo(1.020484).Within(0.01));
            Assert.That(provider.ActualMHz, Is.GreaterThan(settled));
            Assert.That(provider.ActualMHz, Is.LessThan(instantaneousBurstMHz * 0.75));
        });
    }

    /// <summary>
    /// When cycles stop, the rolling window pulls ActualMHz down instead of holding the last spike.
    /// </summary>
    [Test]
    public void Sample_WhenCyclesPause_ActualMHzFallsAcrossTheWindow()
    {
        const long frequency = 1_000_000;
        const long clockHz = 1_020_484;
        long now = 0;
        ulong cycles = 0;
        var machine = CreateMutableCycleMachine(() => cycles, clockHz);
        var provider = new MachineStatsProvider(machine.Object, null, () => now, frequency);

        const long sampleTicks = 16_667;
        for (int i = 0; i < 24; i++)
        {
            now += sampleTicks;
            cycles += (ulong)(clockHz * sampleTicks / frequency);
            provider.Sample();
        }

        double running = provider.ActualMHz;
        for (int i = 0; i < 24; i++)
        {
            now += sampleTicks;
            provider.Sample();
        }

        Assert.Multiple(() =>
        {
            Assert.That(running, Is.EqualTo(1.020484).Within(0.01));
            Assert.That(provider.ActualMHz, Is.LessThan(0.05));
        });
    }

    /// <summary>
    /// Unthrottled execution reports utilization without dividing by a zero target.
    /// </summary>
    [Test]
    public void Sample_UnthrottledTarget_DoesNotDivideByZero()
    {
        const long frequency = 1_000_000;
        long now = 0;
        ulong cycles = 0;
        var machine = CreateMutableCycleMachine(() => cycles, clockSpeedHz: 0);
        machine.Setup(m => m.State).Returns(MachineState.Running);
        var provider = new MachineStatsProvider(machine.Object, null, () => now, frequency);

        now += 20_000;
        cycles += 40_000;
        provider.Sample();

        Assert.Multiple(() =>
        {
            Assert.That(provider.TargetMHz, Is.EqualTo(0));
            Assert.That(provider.ActualMHz, Is.GreaterThan(0));
            Assert.That(provider.CpuUtilization, Is.EqualTo(100.0));
        });
    }

    /// <summary>
    /// A cycle-counter reset rebases instruction accounting so TotalInstructions keeps advancing.
    /// </summary>
    [Test]
    public void Sample_WhenCyclesDecrease_RebasesInstructionBaseline()
    {
        const long frequency = 1_000_000;
        long now = 0;
        ulong cycles = 0;
        var machine = CreateMutableCycleMachine(() => cycles, clockSpeedHz: 1_020_484);
        var provider = new MachineStatsProvider(machine.Object, null, () => now, frequency);

        now += 20_000;
        cycles = 60_000;
        provider.Sample();
        ulong instructionsBeforeReset = provider.TotalInstructions;

        now += 20_000;
        cycles = 3_000;
        provider.Sample();

        now += 20_000;
        cycles = 9_000;
        provider.Sample();

        Assert.Multiple(() =>
        {
            Assert.That(instructionsBeforeReset, Is.GreaterThan(0UL));
            Assert.That(provider.TotalInstructions, Is.GreaterThan(instructionsBeforeReset));
        });
    }

    private static Mock<IMachine> CreateMutableCycleMachine(Func<ulong> cycles, long clockSpeedHz)
    {
        var mockCpu = new Mock<ICpu>();
        mockCpu.Setup(c => c.GetRegisters()).Returns(new Registers());
        mockCpu.Setup(c => c.IsWaitingForInterrupt).Returns(false);
        mockCpu.Setup(c => c.GetCycles()).Returns(cycles);

        var scheduler = new Mock<IScheduler>();
        scheduler.Setup(s => s.PendingEventCount).Returns(0);

        var machine = new Mock<IMachine>();
        machine.Setup(m => m.Cpu).Returns(mockCpu.Object);
        machine.Setup(m => m.Scheduler).Returns(scheduler.Object);
        machine.Setup(m => m.State).Returns(MachineState.Running);
        machine.Setup(m => m.ClockSpeedHz).Returns(clockSpeedHz);
        machine.Setup(m => m.Now).Returns(() => new Core.Cycle(cycles()));
        return machine;
    }

    private static Mock<IMachine> CreateMockMachine(
        MachineState state = MachineState.Stopped,
        bool isWai = false,
        ulong cycles = 0,
        IScheduler? scheduler = null,
        IVideoDevice? videoDevice = null,
        IGuestOsDetector? guestOsDetector = null,
        IBootSequenceMonitor? bootMonitor = null,
        long clockSpeedHz = 1_020_484)
    {
        var mockCpu = new Mock<ICpu>();
        mockCpu.Setup(c => c.GetRegisters()).Returns(new Registers());
        mockCpu.Setup(c => c.IsWaitingForInterrupt).Returns(isWai);
        mockCpu.Setup(c => c.GetCycles()).Returns(cycles);

        Mock<IScheduler> mockScheduler;
        if (scheduler != null)
        {
            mockScheduler = Mock.Get(scheduler);
        }
        else
        {
            mockScheduler = new Mock<IScheduler>();
            mockScheduler.Setup(s => s.PendingEventCount).Returns(0);
        }

        var machine = new Mock<IMachine>();
        machine.Setup(m => m.Cpu).Returns(mockCpu.Object);
        machine.Setup(m => m.Scheduler).Returns(mockScheduler.Object);
        machine.Setup(m => m.State).Returns(state);
        machine.Setup(m => m.Now).Returns(new Core.Cycle(cycles));
        machine.Setup(m => m.ClockSpeedHz).Returns(clockSpeedHz);

        if (videoDevice != null)
        {
            machine.Setup(m => m.GetComponent<IVideoDevice>()).Returns(videoDevice);
        }

        if (guestOsDetector != null)
        {
            machine.Setup(m => m.GetComponent<IGuestOsDetector>()).Returns(guestOsDetector);
        }

        if (bootMonitor != null)
        {
            machine.Setup(m => m.GetComponent<IBootSequenceMonitor>()).Returns(bootMonitor);
        }

        return machine;
    }

    private static MachineStatsProvider CreateGuestOsProvider(GuestOsInfo guestOs, GuestOsBootStage bootStage)
    {
        var detector = CreateDetector(guestOs);
        var monitor = CreateMonitor(bootStage);
        var machine = CreateMockMachine(guestOsDetector: detector.Object, bootMonitor: monitor.Object);
        return new MachineStatsProvider(machine.Object);
    }

    private static Mock<IGuestOsDetector> CreateDetector(GuestOsInfo guestOs)
    {
        var detector = new Mock<IGuestOsDetector>();
        detector.Setup(d => d.Detect()).Returns(guestOs);
        detector.Setup(d => d.Current).Returns(guestOs);
        return detector;
    }

    private static Mock<IBootSequenceMonitor> CreateMonitor(GuestOsBootStage bootStage)
    {
        var monitor = new Mock<IBootSequenceMonitor>();
        monitor.Setup(m => m.Stage).Returns(bootStage);
        monitor.Setup(m => m.Milestones).Returns([]);
        return monitor;
    }
}