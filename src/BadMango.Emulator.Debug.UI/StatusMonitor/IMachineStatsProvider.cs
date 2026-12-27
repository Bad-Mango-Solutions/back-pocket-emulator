// <copyright file="IMachineStatsProvider.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.UI.StatusMonitor;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Cpu;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.GuestOs;

/// <summary>
/// Provides statistics and metrics about machine performance and state.
/// </summary>
/// <remarks>
/// <para>
/// This interface abstracts the collection of machine statistics for display
/// in the status monitor window. Implementations calculate metrics like
/// instructions per second, CPU utilization, and cycle counts.
/// </para>
/// </remarks>
public interface IMachineStatsProvider
{
    /// <summary>
    /// Gets the associated machine instance.
    /// </summary>
    /// <value>The machine being monitored.</value>
    IMachine Machine { get; }

    /// <summary>
    /// Gets the current machine state.
    /// </summary>
    /// <value>The current lifecycle state of the machine.</value>
    MachineState State { get; }

    /// <summary>
    /// Gets a value indicating whether the CPU is in WAI (Wait for Interrupt) state.
    /// </summary>
    /// <value><see langword="true"/> if the CPU is waiting for an interrupt; otherwise, <see langword="false"/>.</value>
    bool IsWaitingForInterrupt { get; }

    /// <summary>
    /// Gets the duration the CPU has been in WAI state.
    /// </summary>
    /// <value>The elapsed time since WAI was entered, or <see cref="TimeSpan.Zero"/> if not in WAI state.</value>
    TimeSpan WaiDuration { get; }

    /// <summary>
    /// Gets the detected guest operating system.
    /// </summary>
    /// <value>
    /// The value from <see cref="IGuestOsDetector"/> when the machine has one.
    /// <see langword="null"/> when detection is off, which the status row shows as "(detection off)".
    /// </value>
    GuestOsInfo? GuestOs { get; }

    /// <summary>
    /// Gets the current guest boot stage.
    /// </summary>
    /// <value>
    /// An injected stage source when one was supplied; otherwise the machine's
    /// <see cref="IBootSequenceMonitor.Stage"/> when that monitor is present.
    /// When neither is present and <see cref="GuestOs"/> names an operating system, the value is
    /// <see cref="GuestOsBootStage.Ready"/> (detection with no boot observed).
    /// Otherwise the value is <see cref="GuestOsBootStage.None"/>.
    /// </value>
    GuestOsBootStage BootStage { get; }

    /// <summary>
    /// Gets a copy of the current CPU registers.
    /// </summary>
    /// <value>A snapshot of the CPU register state.</value>
    Registers Registers { get; }

    /// <summary>
    /// Gets the total number of cycles executed.
    /// </summary>
    /// <value>The cumulative cycle count since machine reset.</value>
    ulong TotalCycles { get; }

    /// <summary>
    /// Gets the total number of instructions executed.
    /// </summary>
    /// <value>The cumulative instruction count since last statistics reset.</value>
    ulong TotalInstructions { get; }

    /// <summary>
    /// Gets the calculated instructions per second.
    /// </summary>
    /// <value>The current IPS rate.</value>
    double InstructionsPerSecond { get; }

    /// <summary>
    /// Gets the average cycles per instruction.
    /// </summary>
    /// <value>The average CPI calculated over the measurement window.</value>
    double AverageCyclesPerInstruction { get; }

    /// <summary>
    /// Gets the estimated MHz based on actual execution rate.
    /// </summary>
    /// <value>
    /// The actual MHz being achieved, smoothed over a short rolling window so a single
    /// delayed slice does not swing the readout.
    /// </value>
    double ActualMHz { get; }

    /// <summary>
    /// Gets the target MHz for the emulated system.
    /// </summary>
    /// <value>
    /// <see cref="IMachine.ClockSpeedHz"/> converted to MHz. Zero when the machine is
    /// unthrottled (<see cref="IMachine.ClockSpeedHz"/> is 0).
    /// </value>
    double TargetMHz { get; }

    /// <summary>
    /// Gets the CPU utilization as a percentage.
    /// </summary>
    /// <value>A value from 0 to 100 representing CPU utilization.</value>
    double CpuUtilization { get; }

    /// <summary>
    /// Gets the scheduler queue depth.
    /// </summary>
    /// <value>The number of pending scheduler events.</value>
    int SchedulerQueueDepth { get; }

    /// <summary>
    /// Gets the time until the next scheduled event.
    /// </summary>
    /// <value>The cycle count until the next event fires, or null if no events are scheduled.</value>
    ulong? NextEventCycles { get; }

    /// <summary>
    /// Gets the current annunciator states.
    /// </summary>
    /// <value>An array of 4 boolean values representing annunciator 0-3 states.</value>
    IReadOnlyList<bool> AnnunciatorStates { get; }

    /// <summary>
    /// Gets the video pipeline counters, or <see langword="null"/> when the machine has no video output.
    /// </summary>
    /// <value>The same counters <c>video stats</c> prints.</value>
    VideoPipelineStats? VideoPipelineStats { get; }

    /// <summary>
    /// Gets the status window extensions registered with this provider.
    /// </summary>
    /// <value>A collection of registered status window extensions.</value>
    IReadOnlyList<IStatusWindowExtension> Extensions { get; }

    /// <summary>
    /// Updates statistics by sampling current machine state.
    /// </summary>
    /// <remarks>
    /// This method should be called periodically to refresh calculated metrics
    /// like IPS, MHz, and utilization.
    /// </remarks>
    void Sample();

    /// <summary>
    /// Resets all statistical counters and measurements.
    /// </summary>
    void ResetStats();

    /// <summary>
    /// Registers a status window extension.
    /// </summary>
    /// <param name="extension">The extension to register.</param>
    void RegisterExtension(IStatusWindowExtension extension);
}