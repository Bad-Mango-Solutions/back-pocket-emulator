// <copyright file="PocketSerialLinePolicy.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;

/// <summary>
/// Per-card modem-side line-state policy for PocketSerial.
/// </summary>
/// <remarks>
/// Policies follow the serial-port specification §9.3. Pulse timing uses emulated cycles on
/// <see cref="IScheduler"/>. Debug overrides sit on top of the policy until they are released.
/// </remarks>
internal sealed class PocketSerialLinePolicy
{
    /// <summary>
    /// Default inbound ring pulse in milliseconds of emulated time.
    /// </summary>
    public const int DefaultRingPulseMs = 250;

    /// <summary>
    /// Policy name that holds modem DSR, DCD, and CTS asserted.
    /// </summary>
    public const string HoldCarrier = "hold-carrier";

    /// <summary>
    /// Policy name that asserts modem DSR and DCD only while a session is up.
    /// </summary>
    public const string FollowSession = "follow-session";

    /// <summary>
    /// Policy name that holds carrier while idle and pulses it on inbound arrival.
    /// </summary>
    public const string PulseCarrier = "pulse-carrier";

    /// <summary>
    /// Policy name that selects the transport default from §9.3.
    /// </summary>
    public const string TransportDefault = "transport-default";

    /// <summary>
    /// Resolved policy name for the disconnected <c>null</c> transport.
    /// </summary>
    public const string AllLinesDown = "null";

    private const string PulseTimerTag = "pocketserial-line-pulse";
    private const string DebugPulseTimerTag = "pocketserial-debug-line-pulse";

    private readonly Action linesChanged;
    private readonly int ringPulseMs;
    private IScheduler? scheduler;
    private EventHandle? pulseTimer;
    private EventHandle? debugPulseTimer;
    private double cpuClockHz;
    private PocketSerialLinePhase phase = PocketSerialLinePhase.Idle;
    private bool arrivalPulseActive;
    private bool disconnectPulseActive;
    private bool riPulseActive;
    private bool? dsrOverride;
    private bool? dcdOverride;
    private bool? ctsOverride;
    private bool? riOverride;
    private PocketSerialModemLine? debugPulseLine;
    private bool? debugPulsePreviousOverride;

    /// <summary>
    /// Initializes a new instance of the <see cref="PocketSerialLinePolicy"/> class.
    /// </summary>
    /// <param name="linePolicy">Configured <c>linePolicy</c>, or <c>transport-default</c>.</param>
    /// <param name="transportKind">Configured transport kind used when the policy is the transport default.</param>
    /// <param name="ringPulseMs">Inbound pulse length in emulated milliseconds.</param>
    /// <param name="cpuClockHz">CPU clock used to convert pulse milliseconds into cycles.</param>
    /// <param name="linesChanged">Callback invoked when effective modem-side lines change.</param>
    public PocketSerialLinePolicy(
        string? linePolicy,
        string? transportKind,
        int ringPulseMs,
        double cpuClockHz,
        Action linesChanged)
    {
        ArgumentNullException.ThrowIfNull(linesChanged);
        this.linesChanged = linesChanged;
        ResolvedPolicy = Resolve(linePolicy, transportKind);
        this.ringPulseMs = ringPulseMs < 1 ? DefaultRingPulseMs : ringPulseMs;
        this.cpuClockHz = cpuClockHz > 0 && double.IsFinite(cpuClockHz)
            ? cpuClockHz
            : PocketSerialCard.DefaultCpuClockHz;
    }

    /// <summary>
    /// Gets the resolved policy name after applying the §9.3 transport default.
    /// </summary>
    public string ResolvedPolicy { get; }

    /// <summary>
    /// Gets the current session phase.
    /// </summary>
    public PocketSerialLinePhase Phase => phase;

    /// <summary>
    /// Gets the pulse length in emulated milliseconds.
    /// </summary>
    public int RingPulseMs => ringPulseMs;

    /// <summary>
    /// Gets a value indicating whether unread FIFO bytes are discarded on modem-side DCD loss.
    /// </summary>
    public bool DiscardsFifoOnCarrierLoss
        => string.Equals(ResolvedPolicy, FollowSession, StringComparison.Ordinal)
            || string.Equals(ResolvedPolicy, PulseCarrier, StringComparison.Ordinal);

    /// <summary>
    /// Gets the effective modem-side lines after policy and debug overrides.
    /// </summary>
    public PocketSerialPolicyLines EffectiveLines => ApplyOverrides(PolicyLines());

    /// <summary>
    /// Gets the pulse length in CPU cycles for the current clock.
    /// </summary>
    public ulong PulseCycles => CyclesForMilliseconds(ringPulseMs);

    /// <summary>
    /// Resolves <paramref name="linePolicy"/> against the §9.3 transport default table.
    /// </summary>
    /// <param name="linePolicy">Configured policy name.</param>
    /// <param name="transportKind">Configured transport kind.</param>
    /// <returns>A resolved policy name.</returns>
    public static string Resolve(string? linePolicy, string? transportKind)
    {
        if (string.Equals(linePolicy, HoldCarrier, StringComparison.OrdinalIgnoreCase))
        {
            return HoldCarrier;
        }

        if (string.Equals(linePolicy, FollowSession, StringComparison.OrdinalIgnoreCase))
        {
            return FollowSession;
        }

        if (string.Equals(linePolicy, PulseCarrier, StringComparison.OrdinalIgnoreCase))
        {
            return PulseCarrier;
        }

        return DefaultForTransport(transportKind);
    }

    /// <summary>
    /// Returns the §9.3 default policy for a transport kind.
    /// </summary>
    /// <param name="transportKind">The transport <c>kind</c>.</param>
    /// <returns>The default policy name.</returns>
    public static string DefaultForTransport(string? transportKind)
    {
        if (string.Equals(transportKind, "null", StringComparison.OrdinalIgnoreCase))
        {
            return AllLinesDown;
        }

        if (string.Equals(transportKind, "tcp-listener", StringComparison.OrdinalIgnoreCase))
        {
            return PulseCarrier;
        }

        if (string.Equals(transportKind, "tcp-client", StringComparison.OrdinalIgnoreCase)
            || string.Equals(transportKind, "hayes", StringComparison.OrdinalIgnoreCase)
            || string.Equals(transportKind, "host-serial", StringComparison.OrdinalIgnoreCase))
        {
            return FollowSession;
        }

        return HoldCarrier;
    }

    /// <summary>
    /// Overlays stored debug overrides onto posted modem-side lines.
    /// </summary>
    /// <param name="lines">The posted modem-side lines.</param>
    /// <returns>The lines after debug overrides.</returns>
    public PocketSerialPolicyLines MergeOverrides(PocketSerialPolicyLines lines)
        => ApplyOverrides(lines);

    /// <summary>
    /// Binds the policy to a machine scheduler.
    /// </summary>
    /// <param name="machineScheduler">The machine scheduler.</param>
    /// <param name="clockHz">CPU clock in hertz.</param>
    public void Attach(IScheduler machineScheduler, double clockHz)
    {
        ArgumentNullException.ThrowIfNull(machineScheduler);
        scheduler = machineScheduler;
        SetCpuClockHz(clockHz);
        if (arrivalPulseActive || disconnectPulseActive || riPulseActive)
        {
            SchedulePolicyPulse();
        }
    }

    /// <summary>
    /// Updates the CPU clock used for pulse timing and reschedules an active pulse.
    /// </summary>
    /// <param name="clockHz">CPU clock in hertz.</param>
    public void SetCpuClockHz(double clockHz)
    {
        cpuClockHz = clockHz > 0 && double.IsFinite(clockHz)
            ? clockHz
            : PocketSerialCard.DefaultCpuClockHz;
        if (pulseTimer is not null)
        {
            CancelTimer(ref pulseTimer);
            SchedulePolicyPulse();
        }

        if (debugPulseTimer is not null && debugPulseLine is { } line)
        {
            CancelTimer(ref debugPulseTimer);
            ScheduleDebugPulse(line, ringPulseMs);
        }
    }

    /// <summary>
    /// Returns the policy to idle and cancels pulse timers.
    /// </summary>
    /// <param name="clearOverrides">Whether to drop debug line overrides.</param>
    public void ResetToIdle(bool clearOverrides)
    {
        CancelTimer(ref pulseTimer);
        if (!clearOverrides && debugPulseLine is { } pulsed)
        {
            RestoreOverride(pulsed, debugPulsePreviousOverride);
        }

        CancelTimer(ref debugPulseTimer);
        phase = PocketSerialLinePhase.Idle;
        arrivalPulseActive = false;
        disconnectPulseActive = false;
        riPulseActive = false;
        debugPulseLine = null;
        debugPulsePreviousOverride = null;
        if (clearOverrides)
        {
            dsrOverride = null;
            dcdOverride = null;
            ctsOverride = null;
            riOverride = null;
        }

        linesChanged();
    }

    /// <summary>
    /// Starts the inbound arrival sequence for the resolved policy.
    /// </summary>
    public void NotifyInboundArrival()
    {
        if (IsHoldCarrier() || IsAllLinesDown())
        {
            return;
        }

        CancelTimer(ref pulseTimer);
        disconnectPulseActive = false;
        phase = PocketSerialLinePhase.Arrival;
        if (string.Equals(ResolvedPolicy, PulseCarrier, StringComparison.Ordinal))
        {
            arrivalPulseActive = true;
            riPulseActive = true;
            BeginPolicyPulse();
            return;
        }

        arrivalPulseActive = false;
        riPulseActive = true;
        BeginPolicyPulse();
    }

    /// <summary>
    /// Marks the remote session as up and asserts the session line state.
    /// </summary>
    public void NotifySessionUp()
    {
        if (IsHoldCarrier() || IsAllLinesDown())
        {
            return;
        }

        phase = PocketSerialLinePhase.Session;
        if (arrivalPulseActive && string.Equals(ResolvedPolicy, PulseCarrier, StringComparison.Ordinal))
        {
            return;
        }

        CancelTimer(ref pulseTimer);
        arrivalPulseActive = false;
        disconnectPulseActive = false;
        riPulseActive = false;
        linesChanged();
    }

    /// <summary>
    /// Applies the remote-disconnect line state for the resolved policy.
    /// </summary>
    public void NotifyRemoteDisconnect()
    {
        if (IsHoldCarrier() || IsAllLinesDown())
        {
            return;
        }

        CancelTimer(ref pulseTimer);
        arrivalPulseActive = false;
        riPulseActive = false;
        phase = PocketSerialLinePhase.Disconnect;
        if (string.Equals(ResolvedPolicy, PulseCarrier, StringComparison.Ordinal))
        {
            disconnectPulseActive = true;
            BeginPolicyPulse();
            return;
        }

        disconnectPulseActive = false;
        linesChanged();
    }

    /// <summary>
    /// Forces one modem-side line until <see cref="ReleaseOverrides"/>.
    /// </summary>
    /// <param name="line">The modem-side line to force.</param>
    /// <param name="asserted">Whether the line is asserted.</param>
    public void OverrideLine(PocketSerialModemLine line, bool asserted)
    {
        if (debugPulseLine == line)
        {
            CancelTimer(ref debugPulseTimer);
            debugPulseLine = null;
            debugPulsePreviousOverride = null;
        }

        SetOverride(line, asserted);
        linesChanged();
    }

    /// <summary>
    /// Pulses one modem-side line for <paramref name="milliseconds"/> of emulated time.
    /// </summary>
    /// <param name="line">The modem-side line to pulse.</param>
    /// <param name="milliseconds">Pulse length. Non-positive values use <see cref="RingPulseMs"/>.</param>
    public void PulseLine(PocketSerialModemLine line, int milliseconds)
        => PulseLine(line, milliseconds, currentAsserted: null);

    /// <summary>
    /// Restores an in-progress debug pulse so a new pulse starts from the restored line state.
    /// </summary>
    public void RestoreActiveDebugPulse()
    {
        if (debugPulseLine is not { } previous)
        {
            return;
        }

        CancelTimer(ref debugPulseTimer);
        RestoreOverride(previous, debugPulsePreviousOverride);
        debugPulseLine = null;
        debugPulsePreviousOverride = null;
        linesChanged();
    }

    /// <summary>
    /// Pulses one modem-side line from an explicit current state.
    /// </summary>
    /// <param name="line">The modem-side line to pulse.</param>
    /// <param name="milliseconds">Pulse length. Non-positive values use <see cref="RingPulseMs"/>.</param>
    /// <param name="currentAsserted">
    /// Current line state to invert. <see langword="null"/> uses the policy effective state.
    /// </param>
    public void PulseLine(PocketSerialModemLine line, int milliseconds, bool? currentAsserted)
    {
        int durationMs = milliseconds < 1 ? ringPulseMs : milliseconds;
        if (debugPulseLine is { } previous)
        {
            CancelTimer(ref debugPulseTimer);
            RestoreOverride(previous, debugPulsePreviousOverride);
        }

        debugPulsePreviousOverride = GetOverride(line);
        debugPulseLine = line;
        bool asserted = currentAsserted ?? LineAsserted(EffectiveLines, line);
        SetOverride(line, !asserted);
        linesChanged();
        ScheduleDebugPulse(line, durationMs);
    }

    /// <summary>
    /// Drops debug overrides and returns line control to the policy.
    /// </summary>
    public void ReleaseOverrides()
    {
        CancelTimer(ref debugPulseTimer);
        debugPulseLine = null;
        debugPulsePreviousOverride = null;
        dsrOverride = null;
        dcdOverride = null;
        ctsOverride = null;
        riOverride = null;
        linesChanged();
    }

    /// <summary>
    /// Cancels pulse timers owned by this policy.
    /// </summary>
    public void CancelTimers()
    {
        CancelTimer(ref pulseTimer);
        CancelTimer(ref debugPulseTimer);
    }

    private static bool LineAsserted(PocketSerialPolicyLines lines, PocketSerialModemLine line)
        => line switch
        {
            PocketSerialModemLine.Dsr => lines.Dsr,
            PocketSerialModemLine.Dcd => lines.Dcd,
            PocketSerialModemLine.Cts => lines.Cts,
            _ => lines.Ri,
        };

    private PocketSerialPolicyLines PolicyLines()
    {
        if (IsAllLinesDown())
        {
            return PocketSerialPolicyLines.None;
        }

        if (IsHoldCarrier())
        {
            return PocketSerialPolicyLines.HoldCarrier;
        }

        if (string.Equals(ResolvedPolicy, FollowSession, StringComparison.Ordinal))
        {
            return FollowSessionLines();
        }

        return PulseCarrierLines();
    }

    private PocketSerialPolicyLines FollowSessionLines()
    {
        bool sessionCarrier = phase is PocketSerialLinePhase.Arrival or PocketSerialLinePhase.Session;
        return new PocketSerialPolicyLines(
            Dsr: sessionCarrier,
            Dcd: sessionCarrier,
            Cts: true,
            Ri: riPulseActive);
    }

    private PocketSerialPolicyLines PulseCarrierLines()
    {
        bool dropCarrier = arrivalPulseActive || disconnectPulseActive;
        return new PocketSerialPolicyLines(
            Dsr: !dropCarrier,
            Dcd: !dropCarrier,
            Cts: true,
            Ri: arrivalPulseActive);
    }

    private PocketSerialPolicyLines ApplyOverrides(PocketSerialPolicyLines lines)
        => new(
            Dsr: dsrOverride ?? lines.Dsr,
            Dcd: dcdOverride ?? lines.Dcd,
            Cts: ctsOverride ?? lines.Cts,
            Ri: riOverride ?? lines.Ri);

    private void BeginPolicyPulse()
    {
        linesChanged();
        if (scheduler is null)
        {
            return;
        }

        SchedulePolicyPulse();
    }

    private void SchedulePolicyPulse()
    {
        if (scheduler is null)
        {
            return;
        }

        CancelTimer(ref pulseTimer);
        pulseTimer = scheduler.ScheduleAfter(
            PulseCycles,
            ScheduledEventKind.DeviceTimer,
            0,
            _ => OnPolicyPulseElapsed(),
            PulseTimerTag);
    }

    private void OnPolicyPulseElapsed()
    {
        pulseTimer = null;
        arrivalPulseActive = false;
        riPulseActive = false;
        if (disconnectPulseActive)
        {
            disconnectPulseActive = false;
            phase = PocketSerialLinePhase.Idle;
        }
        else if (phase == PocketSerialLinePhase.Arrival
            && string.Equals(ResolvedPolicy, PulseCarrier, StringComparison.Ordinal))
        {
            phase = PocketSerialLinePhase.Session;
        }

        linesChanged();
    }

    private void ScheduleDebugPulse(PocketSerialModemLine line, int milliseconds)
    {
        if (scheduler is null)
        {
            RestoreOverride(line, debugPulsePreviousOverride);
            debugPulseLine = null;
            debugPulsePreviousOverride = null;
            linesChanged();
            return;
        }

        CancelTimer(ref debugPulseTimer);
        debugPulseTimer = scheduler.ScheduleAfter(
            CyclesForMilliseconds(milliseconds),
            ScheduledEventKind.DeviceTimer,
            0,
            _ => OnDebugPulseElapsed(line),
            DebugPulseTimerTag);
    }

    private void OnDebugPulseElapsed(PocketSerialModemLine line)
    {
        debugPulseTimer = null;
        debugPulseLine = null;
        RestoreOverride(line, debugPulsePreviousOverride);
        debugPulsePreviousOverride = null;
        linesChanged();
    }

    private bool? GetOverride(PocketSerialModemLine line)
        => line switch
        {
            PocketSerialModemLine.Dsr => dsrOverride,
            PocketSerialModemLine.Dcd => dcdOverride,
            PocketSerialModemLine.Cts => ctsOverride,
            _ => riOverride,
        };

    private void RestoreOverride(PocketSerialModemLine line, bool? previous)
    {
        switch (line)
        {
            case PocketSerialModemLine.Dsr:
                dsrOverride = previous;
                break;
            case PocketSerialModemLine.Dcd:
                dcdOverride = previous;
                break;
            case PocketSerialModemLine.Cts:
                ctsOverride = previous;
                break;
            default:
                riOverride = previous;
                break;
        }
    }

    private void SetOverride(PocketSerialModemLine line, bool asserted)
    {
        switch (line)
        {
            case PocketSerialModemLine.Dsr:
                dsrOverride = asserted;
                break;
            case PocketSerialModemLine.Dcd:
                dcdOverride = asserted;
                break;
            case PocketSerialModemLine.Cts:
                ctsOverride = asserted;
                break;
            default:
                riOverride = asserted;
                break;
        }
    }

    private ulong CyclesForMilliseconds(int milliseconds)
    {
        double cycles = cpuClockHz * milliseconds / 1000.0;
        return (ulong)Math.Max(1, Math.Round(cycles, MidpointRounding.AwayFromZero));
    }

    private bool IsHoldCarrier()
        => string.Equals(ResolvedPolicy, HoldCarrier, StringComparison.Ordinal);

    private bool IsAllLinesDown()
        => string.Equals(ResolvedPolicy, AllLinesDown, StringComparison.Ordinal);

    private void CancelTimer(ref EventHandle? handle)
    {
        if (handle is not { } pending)
        {
            return;
        }

        scheduler?.Cancel(pending);
        handle = null;
    }
}