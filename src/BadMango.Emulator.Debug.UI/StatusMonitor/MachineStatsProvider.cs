// <copyright file="MachineStatsProvider.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.UI.StatusMonitor;

using System.Diagnostics;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Cpu;
using BadMango.Emulator.Debug.Infrastructure.Status;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.GuestOs;
using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Provides machine statistics and performance metrics by sampling machine state.
/// </summary>
/// <remarks>
/// <para>
/// This class implements <see cref="IMachineStatsProvider"/> to collect and calculate
/// machine performance metrics. It uses time-based sampling to compute rates like
/// instructions per second and CPU utilization.
/// </para>
/// <para>
/// The provider should be sampled periodically (e.g., 60Hz) to maintain accurate
/// rolling statistics for display in the status monitor window.
/// </para>
/// <para>
/// This class implements <see cref="IDisposable"/> to properly unsubscribe from
/// machine state change events when no longer needed.
/// </para>
/// </remarks>
public sealed class MachineStatsProvider : IMachineStatsProvider, IDisposable
{
    /// <summary>
    /// Minimum sampling interval in seconds to avoid division by very small numbers.
    /// </summary>
    private const double MinSampleIntervalSeconds = 0.001;

    /// <summary>
    /// Rolling window used to smooth <see cref="ActualMHz"/>, in seconds.
    /// </summary>
    private const double ActualMHzWindowSeconds = 0.350;

    /// <summary>
    /// Capacity of the rolling sample ring. Sized for ~60 Hz sampling across the window
    /// with headroom for faster callers.
    /// </summary>
    private const int SampleCapacity = 128;

    /// <summary>
    /// Estimated average cycles per instruction for 65C02 processor.
    /// This is an approximation as actual CPI varies by instruction type
    /// (e.g., branches 2-4, loads 2-5, stores 3-4, arithmetic 2-7).
    /// </summary>
    private const double EstimatedAverageCpi = 3.0;

    private readonly IMachine machine;
    private readonly IGuestOsStageSource? stageSource;
    private readonly IVideoDevice? videoDevice;
    private readonly Func<long> timestampProvider;
    private readonly long timestampFrequency;
    private readonly List<IStatusWindowExtension> extensions = [];
    private readonly long[] sampleTimestamps = new long[SampleCapacity];
    private readonly ulong[] sampleCycleCounts = new ulong[SampleCapacity];

    private int sampleCount;
    private int sampleStart;
    private ulong lastInstructionCycles;
    private long lastInstructionTicks;
    private double instructionsPerSecond;
    private double averageCyclesPerInstruction;
    private double actualMHz;
    private double cpuUtilization;
    private DateTime? waiStartTime;
    private bool disposed;
    private GuestOsInfo? guestOsSnapshot;
    private bool guestOsCached;

    /// <summary>
    /// Initializes a new instance of the <see cref="MachineStatsProvider"/> class.
    /// </summary>
    /// <param name="machine">The machine to monitor.</param>
    /// <param name="stageSource">
    /// Boot stage to display. When not <see langword="null"/>, this value is used as given.
    /// When <see langword="null"/>, the machine's <see cref="T:BadMango.Emulator.Devices.GuestOs.IBootSequenceMonitor"/>
    /// is used when present. With no monitor, a detected operating system is
    /// <see cref="GuestOsBootStage.Ready"/>; otherwise the stage is
    /// <see cref="NoneGuestOsStageSource"/> (<see cref="GuestOsBootStage.None"/>).
    /// </param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="machine"/> is null.</exception>
    public MachineStatsProvider(IMachine machine, IGuestOsStageSource? stageSource = null)
        : this(machine, stageSource, Stopwatch.GetTimestamp, Stopwatch.Frequency)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="MachineStatsProvider"/> class
    /// with an explicit timestamp source.
    /// </summary>
    /// <param name="machine">The machine to monitor.</param>
    /// <param name="stageSource">
    /// Boot stage to display. When not <see langword="null"/>, this value is used as given.
    /// When <see langword="null"/>, the machine's boot monitor is used when present.
    /// </param>
    /// <param name="timestampProvider">Returns the current timestamp in <paramref name="timestampFrequency"/> ticks.</param>
    /// <param name="timestampFrequency">The number of timestamp ticks per second.</param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="machine"/> or <paramref name="timestampProvider"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when <paramref name="timestampFrequency"/> is not positive.
    /// </exception>
    internal MachineStatsProvider(
        IMachine machine,
        IGuestOsStageSource? stageSource,
        Func<long> timestampProvider,
        long timestampFrequency)
    {
        ArgumentNullException.ThrowIfNull(machine);
        ArgumentNullException.ThrowIfNull(timestampProvider);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timestampFrequency);

        this.machine = machine;
        this.stageSource = stageSource;
        this.timestampProvider = timestampProvider;
        this.timestampFrequency = timestampFrequency;
        videoDevice = machine.GetComponent<IVideoDevice>();

        // Subscribe to state changes to track WAI state
        machine.StateChanged += OnMachineStateChanged;

        // Initialize tracking
        ResetStats();
    }

    /// <inheritdoc/>
    public IMachine Machine => machine;

    /// <inheritdoc/>
    public MachineState State => machine.State;

    /// <inheritdoc/>
    public bool IsWaitingForInterrupt =>
        machine.State == MachineState.Running && machine.Cpu.IsWaitingForInterrupt;

    /// <inheritdoc/>
    public TimeSpan WaiDuration
    {
        get
        {
            if (!IsWaitingForInterrupt || waiStartTime == null)
            {
                return TimeSpan.Zero;
            }

            return DateTime.UtcNow - waiStartTime.Value;
        }
    }

    /// <inheritdoc/>
    public GuestOsInfo? GuestOs
    {
        get
        {
            if (guestOsCached)
            {
                return guestOsSnapshot;
            }

            guestOsSnapshot = GuestOsStatusText.ReadGuestOs(machine);
            guestOsCached = true;
            return guestOsSnapshot;
        }
    }

    /// <inheritdoc/>
    public GuestOsBootStage BootStage => GuestOsStatusText.ReadBootStage(machine, stageSource, GuestOs);

    /// <inheritdoc/>
    public Registers Registers => machine.Cpu.GetRegisters();

    /// <inheritdoc/>
    public ulong TotalCycles => machine.Cpu.GetCycles();

    /// <inheritdoc/>
    public ulong TotalInstructions { get; private set; }

    /// <inheritdoc/>
    public double InstructionsPerSecond =>
        State == MachineState.Off ? 0 : instructionsPerSecond;

    /// <inheritdoc/>
    public double AverageCyclesPerInstruction => averageCyclesPerInstruction;

    /// <inheritdoc/>
    public double ActualMHz =>
        State == MachineState.Off ? 0 : actualMHz;

    /// <inheritdoc/>
    public double TargetMHz
    {
        get
        {
            long clockSpeedHz = machine.ClockSpeedHz;
            return clockSpeedHz > 0 ? clockSpeedHz / 1_000_000.0 : 0;
        }
    }

    /// <inheritdoc/>
    public double CpuUtilization => cpuUtilization;

    /// <inheritdoc/>
    public int SchedulerQueueDepth => machine.Scheduler.PendingEventCount;

    /// <inheritdoc/>
    public ulong? NextEventCycles
    {
        get
        {
            var nextEvent = machine.Scheduler.PeekNextDue();
            if (!nextEvent.HasValue)
            {
                return null;
            }

            var currentTime = machine.Now.Value;

            if (nextEvent.Value.Value > currentTime)
            {
                return nextEvent.Value.Value - currentTime;
            }

            return 0;
        }
    }

    /// <inheritdoc/>
    public IReadOnlyList<bool> AnnunciatorStates
    {
        get
        {
            if (videoDevice == null)
            {
                return [false, false, false, false];
            }

            return videoDevice.Annunciators;
        }
    }

    /// <inheritdoc/>
    public VideoPipelineStats? VideoPipelineStats
    {
        get
        {
            IVideoOutput? output = machine.GetComponents<IVideoOutput>()?.FirstOrDefault();
            return output?.GetStats();
        }
    }

    /// <inheritdoc/>
    public IReadOnlyList<IStatusWindowExtension> Extensions => extensions;

    /// <inheritdoc/>
    public void Sample()
    {
        guestOsCached = false;

        long currentTicks = timestampProvider();
        ulong currentCycles = TotalCycles;

        if (sampleCount > 0)
        {
            int lastIndex = (sampleStart + sampleCount - 1) % SampleCapacity;
            if (currentCycles < sampleCycleCounts[lastIndex])
            {
                ClearSampleRing();
                lastInstructionCycles = currentCycles;
                lastInstructionTicks = currentTicks;
            }
        }

        AppendSample(currentTicks, currentCycles);
        TrimSampleWindow(currentTicks);

        if (sampleCount < 2)
        {
            return;
        }

        int oldestIndex = sampleStart;
        int newestIndex = (sampleStart + sampleCount - 1) % SampleCapacity;
        long elapsedTicks = sampleTimestamps[newestIndex] - sampleTimestamps[oldestIndex];
        double elapsedSeconds = elapsedTicks / (double)timestampFrequency;
        if (elapsedSeconds <= MinSampleIntervalSeconds)
        {
            return;
        }

        ulong deltaCycles = sampleCycleCounts[newestIndex] - sampleCycleCounts[oldestIndex];
        double cyclesPerSecond = deltaCycles / elapsedSeconds;
        actualMHz = cyclesPerSecond / 1_000_000.0;

        double targetMHz = TargetMHz;
        cpuUtilization = targetMHz > 0
            ? Math.Min(100.0, (actualMHz / targetMHz) * 100.0)
            : (actualMHz > 0 ? 100.0 : 0);

        if (IsWaitingForInterrupt)
        {
            if (waiStartTime == null)
            {
                waiStartTime = DateTime.UtcNow;
            }

            cpuUtilization = 0;
        }
        else
        {
            waiStartTime = null;
        }

        instructionsPerSecond = cyclesPerSecond / EstimatedAverageCpi;

        long instructionDeltaTicks = currentTicks - lastInstructionTicks;
        double instructionDeltaSeconds = instructionDeltaTicks / (double)timestampFrequency;
        if (instructionDeltaSeconds > MinSampleIntervalSeconds && currentCycles >= lastInstructionCycles)
        {
            ulong instructionDeltaCycles = currentCycles - lastInstructionCycles;
            TotalInstructions += (ulong)(instructionDeltaCycles / EstimatedAverageCpi);
            lastInstructionCycles = currentCycles;
            lastInstructionTicks = currentTicks;
        }

        if (instructionsPerSecond > 0)
        {
            averageCyclesPerInstruction = cyclesPerSecond / instructionsPerSecond;
        }
    }

    /// <inheritdoc/>
    public void ResetStats()
    {
        ClearSampleRing();
        instructionsPerSecond = 0;
        averageCyclesPerInstruction = 0;
        actualMHz = 0;
        cpuUtilization = 0;
        TotalInstructions = 0;
        waiStartTime = null;
        lastInstructionCycles = TotalCycles;
        lastInstructionTicks = timestampProvider();
        AppendSample(lastInstructionTicks, lastInstructionCycles);
    }

    /// <inheritdoc/>
    public void RegisterExtension(IStatusWindowExtension extension)
    {
        ArgumentNullException.ThrowIfNull(extension);
        extensions.Add(extension);
        extensions.Sort((a, b) => a.Order.CompareTo(b.Order));
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        machine.StateChanged -= OnMachineStateChanged;
        disposed = true;
    }

    private void OnMachineStateChanged(MachineState newState)
    {
        // Reset WAI tracking when machine state changes
        if (newState != MachineState.Running)
        {
            waiStartTime = null;
        }
    }

    private void AppendSample(long timestamp, ulong cycles)
    {
        if (sampleCount < SampleCapacity)
        {
            int index = (sampleStart + sampleCount) % SampleCapacity;
            sampleTimestamps[index] = timestamp;
            sampleCycleCounts[index] = cycles;
            sampleCount++;
            return;
        }

        sampleTimestamps[sampleStart] = timestamp;
        sampleCycleCounts[sampleStart] = cycles;
        sampleStart = (sampleStart + 1) % SampleCapacity;
    }

    private void TrimSampleWindow(long currentTicks)
    {
        long windowTicks = (long)(ActualMHzWindowSeconds * timestampFrequency);
        while (sampleCount > 2)
        {
            long oldestTicks = sampleTimestamps[sampleStart];
            if (currentTicks - oldestTicks <= windowTicks)
            {
                break;
            }

            sampleStart = (sampleStart + 1) % SampleCapacity;
            sampleCount--;
        }
    }

    private void ClearSampleRing()
    {
        sampleCount = 0;
        sampleStart = 0;
    }
}