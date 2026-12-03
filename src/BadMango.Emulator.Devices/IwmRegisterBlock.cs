// <copyright file="IwmRegisterBlock.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;

using Serilog;
using Serilog.Events;

/// <summary>
/// Slot-agnostic IWM register block: the 16 Disk II soft switches, Q6/Q7 latch state,
/// and the mode register, wired to one or two <see cref="Drive525"/> mechanisms.
/// </summary>
/// <remarks>
/// <para>
/// The block is not a slot card. It has no <see cref="DeviceTypeAttribute"/>, no profile
/// type, and no <see cref="DeviceFactoryRegistry"/> entry, and it does not map IIgs
/// <c>$C031</c>. A host calls <see cref="IIwmHostBinding"/> to place the handlers on an
/// I/O page and to supply the drives. <see cref="DiskIIController"/> remains the classic
/// card and does not delegate to this type.
/// </para>
/// <para>
/// In <see cref="IwmMode.None"/> the phase lines, motor enable, and drive select follow
/// the Disk II card: one phase changes per access, the selected mechanism receives enable,
/// and a motor-off access arms the one-second hold when a clock is bound. The sense line
/// is the selected mechanism's <see cref="Drive525.Sense"/>. Q6 and Q7 update latches only.
/// Reads return <see cref="DataPathPlaceholder"/>; the nibble read path, write-load, and
/// the write-protect status read are later issues. At most two 5.25" drives are attached.
/// </para>
/// </remarks>
public sealed class IwmRegisterBlock : IIwmHostBinding, IResetReceiver
{
    /// <summary>At most two 5.25" mechanisms. There is no third unit and no daisy-chain tail.</summary>
    public const int DriveCountValue = 2;

    /// <summary>Soft switches in the block, offsets <c>$0</c> through <c>$F</c>.</summary>
    public const int RegisterCount = 16;

    /// <summary>
    /// Value returned for every soft-switch read until the nibble read path and the
    /// write-protect status read exist.
    /// </summary>
    /// <remarks>
    /// This is not a GCR nibble and not the write-protect flag (protected sense is <c>$80</c>
    /// on a Disk II). Bit 7 is clear so a poll loop does not treat the placeholder as a ready byte.
    /// </remarks>
    public const byte DataPathPlaceholder = 0x00;

    private readonly Drive525?[] mechanisms = new Drive525?[DriveCountValue];

    private readonly int motorSettleCycles;

    private readonly int trackStepSettleCycles;

    private readonly int motorOffDelayCycles;

    private readonly ILogger logger;

    private readonly Action<IEventContext> motorOffDue;

    private IEventContext? evtContext;

    private EventHandle motorOffHandle;

    private int currentDrive;

    private bool motorOn;

    private bool motorOffPending;

    private bool q6High;

    private bool q7High;

    private byte modeRegister;

    /// <summary>
    /// Initializes a new instance of the <see cref="IwmRegisterBlock"/> class in Disk II-compatible mode.
    /// </summary>
    /// <param name="logger">Logger for motor, step, and mode-register transitions. The caller owns it.</param>
    /// <param name="motorSettleCycles">
    /// Cycles of spin-up settle after a real motor-on. Defaults to the Disk II card's
    /// <see cref="DiskIIController.DefaultMotorSettleCycles"/>.
    /// </param>
    /// <param name="trackStepSettleCycles">
    /// Cycles of head settle after a quarter-track step. Defaults to
    /// <see cref="DiskIIController.DefaultTrackStepSettleCycles"/>.
    /// </param>
    /// <param name="motorOffDelayCycles">
    /// Cycles of the Disk II motor-off hold when the mode register's timer is enabled.
    /// Defaults to <see cref="DiskIIController.DefaultMotorOffDelayCycles"/>. Zero stops
    /// the motor on the access.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="logger"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A cycle count is negative.</exception>
    public IwmRegisterBlock(
        ILogger logger,
        int motorSettleCycles = DiskIIController.DefaultMotorSettleCycles,
        int trackStepSettleCycles = DiskIIController.DefaultTrackStepSettleCycles,
        int motorOffDelayCycles = DiskIIController.DefaultMotorOffDelayCycles)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentOutOfRangeException.ThrowIfNegative(motorSettleCycles);
        ArgumentOutOfRangeException.ThrowIfNegative(trackStepSettleCycles);
        ArgumentOutOfRangeException.ThrowIfNegative(motorOffDelayCycles);

        this.logger = logger.ForContext<IwmRegisterBlock>();
        this.motorSettleCycles = motorSettleCycles;
        this.trackStepSettleCycles = trackStepSettleCycles;
        this.motorOffDelayCycles = motorOffDelayCycles;
        motorOffDue = OnMotorOffDue;
    }

    /// <summary>
    /// Gets a value indicating whether the enable output is asserted, including during the motor-off hold.
    /// </summary>
    /// <value><see langword="true"/> while the selected mechanism is being held enabled.</value>
    public bool IsMotorOn => motorOn;

    /// <summary>
    /// Gets a value indicating whether the one-second motor-off hold is counting.
    /// </summary>
    /// <value><see langword="true"/> after a motor-off access until the hold expires or is cancelled.</value>
    public bool IsMotorOffPending => motorOffPending;

    /// <summary>
    /// Gets the selected drive. <c>0</c> is drive 1 and <c>1</c> is drive 2.
    /// </summary>
    /// <value>The latched drive index, even when that mechanism was not supplied.</value>
    public int SelectedDriveIndex => currentDrive;

    /// <summary>Gets a value indicating whether the Q6 latch is high.</summary>
    /// <value><see langword="true"/> after an access of offset <c>$D</c>.</value>
    public bool IsQ6High => q6High;

    /// <summary>
    /// Gets a value indicating whether the Q7 latch is high.
    /// </summary>
    /// <value><see langword="true"/> after an access of offset <c>$F</c>.</value>
    /// <remarks>
    /// The latch does not assert <see cref="IDriveLines.SetWriteRequest"/> and does not
    /// accept a write-load byte. Those belong to the write-path issue.
    /// </remarks>
    public bool IsQ7High => q7High;

    /// <summary>Gets the latched mode register.</summary>
    /// <value>The bits last written by a mode-register access, or <see cref="IwmMode.None"/> after reset.</value>
    public IwmMode Mode => (IwmMode)modeRegister;

    /// <summary>
    /// Gets a value indicating whether the mode register is the Disk II-compatible reset value.
    /// </summary>
    /// <value><see langword="true"/> when <see cref="Mode"/> is <see cref="IwmMode.None"/>.</value>
    public bool IsDiskIICompatible => modeRegister == (byte)IwmMode.None;

    /// <summary>
    /// Gets the sense line of the selected mechanism.
    /// </summary>
    /// <value>
    /// <see langword="true"/> when that drive's medium is write-protected.
    /// An empty selection senses as not protected. Soft-switch reads do not return this bit yet.
    /// </value>
    public bool Sense => mechanisms[currentDrive]?.Sense == true;

    private bool TimerDisabled => (modeRegister & (byte)IwmMode.TimerDisabled) != 0;

    private bool ModeRegisterWritable => !motorOn || (modeRegister & (byte)IwmMode.TestMode) != 0;

    /// <inheritdoc />
    public void AttachToIoPage(SlotIOHandlers handlers)
    {
        ArgumentNullException.ThrowIfNull(handlers);
        SoftSwitchReadHandler read = ReadSwitch;
        SoftSwitchWriteHandler write = WriteSwitch;
        for (var offset = 0; offset < RegisterCount; offset++)
        {
            handlers.Set((byte)offset, read, write);
        }
    }

    /// <inheritdoc />
    public void SupplyDrives(IReadOnlyList<Drive525> drives)
    {
        ArgumentNullException.ThrowIfNull(drives);
        ValidateSupply(drives);
        ReleaseSupplied();
        for (var i = 0; i < drives.Count; i++)
        {
            mechanisms[i] = drives[i];
        }

        if (motorOn)
        {
            mechanisms[currentDrive]?.SetDriveEnable(true);
        }
    }

    /// <inheritdoc />
    public void BindClock(IEventContext? context)
    {
        if (motorOffPending)
        {
            CancelPendingMotorOff();
            StopMotor();
        }

        evtContext = context;
    }

    /// <inheritdoc />
    public void Reset()
    {
        CancelPendingMotorOff();
        FlushSupplied();
        ClearLatches();
        for (var i = 0; i < mechanisms.Length; i++)
        {
            var mechanism = mechanisms[i];
            if (mechanism is null)
            {
                continue;
            }

            mechanism.SetDriveEnable(false);
            mechanism.ResetTransientState();
        }
    }

    /// <summary>
    /// Reads one soft switch. Only the low four bits of <paramref name="offset"/> are decoded.
    /// </summary>
    /// <param name="offset">A block offset <c>$0</c>–<c>$F</c>, or the host's <c>$C0xx</c> page offset.</param>
    /// <param name="context">The bus access. <see cref="BusAccess.IsSideEffectFree"/> skips the latch update.</param>
    /// <returns><see cref="DataPathPlaceholder"/>.</returns>
    public byte Read(byte offset, in BusAccess context) => ReadSwitch(offset, in context);

    /// <summary>
    /// Writes one soft switch. Only the low four bits of <paramref name="offset"/> are decoded.
    /// </summary>
    /// <param name="offset">A block offset <c>$0</c>–<c>$F</c>, or the host's <c>$C0xx</c> page offset.</param>
    /// <param name="value">
    /// The data bus. It is stored only when the access is a mode-register write.
    /// A write-load while enable is asserted is ignored.
    /// </param>
    /// <param name="context">The bus access. <see cref="BusAccess.IsSideEffectFree"/> skips the latch update.</param>
    public void Write(byte offset, byte value, in BusAccess context) => WriteSwitch(offset, value, in context);

    /// <summary>
    /// Selects drive 1 or drive 2. The soft switches at <c>$A</c> and <c>$B</c> call this with 0 and 1.
    /// </summary>
    /// <param name="driveIndex">Zero for drive 1, one for drive 2.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="driveIndex"/> is outside <c>0 .. <see cref="DriveCountValue"/> − 1</c>.
    /// The latch is left unchanged.
    /// </exception>
    /// <remarks>
    /// Selecting a drive that was not supplied still moves the latch and releases the
    /// previous mechanism. There is then no enable line to assert. Selecting the drive
    /// that is already selected does not flush and does not restart settle.
    /// </remarks>
    public void SelectDrive(int driveIndex)
    {
        if ((uint)driveIndex >= DriveCountValue)
        {
            throw new ArgumentOutOfRangeException(
                nameof(driveIndex),
                driveIndex,
                $"Drive index must be 0..{DriveCountValue - 1}. Offsets $0A and $0B select the only two 5.25\" drives.");
        }

        if (currentDrive == driveIndex)
        {
            return;
        }

        var oldDrive = currentDrive;
        var outgoing = mechanisms[oldDrive];
        outgoing?.Flush();
        outgoing?.SetDriveEnable(false);
        currentDrive = driveIndex;

        var incoming = mechanisms[currentDrive];
        incoming?.SetDriveEnable(motorOn);
        if (motorOn && evtContext is not null && incoming is not null)
        {
            incoming.LastUpdateCycle = evtContext.Now;
            if (motorOffPending)
            {
                incoming.SettleUntil = evtContext.Now + (Cycle)(ulong)motorSettleCycles;
            }
        }

        if (logger.IsEnabled(LogEventLevel.Verbose))
        {
            logger.Verbose(
                "IWM: drive select {OldDrive} to {NewDrive}.",
                oldDrive + 1,
                currentDrive + 1);
        }
    }

    /// <summary>
    /// Handles the RESET' line. Forces Disk II-compatible mode without moving the head.
    /// </summary>
    /// <param name="cycle">
    /// The cycle at which RESET' was asserted. The hold is cancelled on this call;
    /// the value is not a deadline.
    /// </param>
    /// <remarks>
    /// Sather describes RESET' as forcing the Disk II switches off immediately, not after
    /// the one-second timer. Phase lines drop, drive 1 is selected, and the mode register
    /// returns to <see cref="IwmMode.None"/>. Quarter-track and spin position stay.
    /// <see cref="Reset"/> is power-on and does rewind the head.
    /// </remarks>
    public void OnResetAsserted(Cycle cycle)
    {
        CancelPendingMotorOff();
        FlushSupplied();
        ClearLatches();
        for (var i = 0; i < mechanisms.Length; i++)
        {
            var mechanism = mechanisms[i];
            if (mechanism is null)
            {
                continue;
            }

            mechanism.SetDriveEnable(false);
            mechanism.SetPhaseLines(0);
        }
    }

    /// <summary>
    /// Handles RESET' being released. Latches were forced off when the line was asserted.
    /// </summary>
    /// <param name="cycle">The cycle at which the line was released. No latch changes on this edge.</param>
    public void OnResetReleased(Cycle cycle)
    {
        // Rising edge: OnResetAsserted already forced Disk II-compatible mode.
    }

    private static void ValidateSupply(IReadOnlyList<Drive525> drives)
    {
        if (drives.Count > DriveCountValue)
        {
            throw new ArgumentOutOfRangeException(
                nameof(drives),
                drives.Count,
                $"At most {DriveCountValue} 5.25\" drives can be supplied. There is no daisy-chain tail.");
        }

        for (var i = 0; i < drives.Count; i++)
        {
            ArgumentNullException.ThrowIfNull(drives[i]);
        }

        if (drives.Count == DriveCountValue && ReferenceEquals(drives[0], drives[1]))
        {
            throw new ArgumentException("The two drives must be distinct mechanisms.", nameof(drives));
        }
    }

    private byte ReadSwitch(byte offset, in BusAccess context)
    {
        if (!context.IsSideEffectFree)
        {
            ApplySwitch((byte)(offset & 0x0F), value: 0, isWrite: false);
        }

        return DataPathPlaceholder;
    }

    private void WriteSwitch(byte offset, byte value, in BusAccess context)
    {
        if (!context.IsSideEffectFree)
        {
            ApplySwitch((byte)(offset & 0x0F), value, isWrite: true);
        }
    }

    private void ApplySwitch(byte relative, byte value, bool isWrite)
    {
        if (relative <= 0x07)
        {
            UpdatePhase(relative);
            return;
        }

        switch (relative)
        {
            case 0x08:
                SetMotor(on: false);
                return;
            case 0x09:
                SetMotor(on: true);
                return;
            case 0x0A:
                SelectDrive(0);
                return;
            case 0x0B:
                SelectDrive(1);
                return;
            case 0x0C:
                SetQ6(high: false, value, isWrite);
                return;
            case 0x0D:
                SetQ6(high: true, value, isWrite);
                return;
            case 0x0E:
                SetQ7(high: false, value, isWrite);
                return;
            case 0x0F:
                SetQ7(high: true, value, isWrite);
                return;
            default:
                return;
        }
    }

    private void UpdatePhase(byte relativeOffset)
    {
        var drive = mechanisms[currentDrive];
        if (drive is null)
        {
            return;
        }

        int phase = relativeOffset >> 1;
        bool turnOn = (relativeOffset & 1) != 0;
        var newLatch = turnOn ? drive.PhaseLines | (1 << phase) : drive.PhaseLines & ~(1 << phase);
        var step = drive.SetPhaseLines(newLatch);
        if (step.Kind != DriveStepKind.Moved)
        {
            return;
        }

        ArmSettle(drive, trackStepSettleCycles);
        if (logger.IsEnabled(LogEventLevel.Verbose))
        {
            logger.Verbose(
                "IWM: drive {Drive} track step qt={OldQuarterTrack} to {NewQuarterTrack} (delta {Delta}).",
                currentDrive + 1,
                step.OldQuarterTrack,
                step.NewQuarterTrack,
                step.Delta);
        }
    }

    private void SetMotor(bool on)
    {
        if (on)
        {
            // A motor-on access during the hold cancels the stop. The platter never
            // stopped, so this is not a new spin-up and does not arm settle again.
            CancelPendingMotorOff();
            if (motorOn)
            {
                return;
            }

            motorOn = true;
            var drive = mechanisms[currentDrive];
            drive?.SetDriveEnable(true);
            if (drive is not null)
            {
                ArmSettle(drive, motorSettleCycles);
                if (evtContext is not null)
                {
                    drive.LastUpdateCycle = evtContext.Now;
                }
            }

            if (logger.IsEnabled(LogEventLevel.Verbose))
            {
                logger.Verbose(
                    "IWM: motor ON (drive {Drive}, settle={SettleCycles}).",
                    currentDrive + 1,
                    motorSettleCycles);
            }

            return;
        }

        if (!motorOn)
        {
            return;
        }

        // TimerDisabled, a zero hold, or no scheduler: enable drops on this access.
        // Disk II-compatible mode with a clock arms the one-second hold instead.
        if (TimerDisabled || motorOffDelayCycles == 0 || evtContext is null)
        {
            StopMotor();
            return;
        }

        ArmMotorOffDelay();
    }

    private void ArmMotorOffDelay()
    {
        if (evtContext is null)
        {
            StopMotor();
            return;
        }

        if (motorOffPending)
        {
            evtContext.Scheduler.Cancel(motorOffHandle);
        }

        motorOffHandle = evtContext.Scheduler.ScheduleAfter(
            (Cycle)(ulong)motorOffDelayCycles,
            ScheduledEventKind.DeviceTimer,
            priority: 0,
            callback: motorOffDue,
            tag: this);
        motorOffPending = true;
    }

    private void OnMotorOffDue(IEventContext context)
    {
        motorOffPending = false;
        if (!motorOn)
        {
            return;
        }

        StopMotor();
    }

    private void StopMotor()
    {
        mechanisms[currentDrive]?.Flush();
        motorOn = false;
        mechanisms[currentDrive]?.SetDriveEnable(false);
        if (logger.IsEnabled(LogEventLevel.Verbose))
        {
            logger.Verbose("IWM: motor OFF (drive {Drive}).", currentDrive + 1);
        }
    }

    private void CancelPendingMotorOff()
    {
        if (!motorOffPending)
        {
            return;
        }

        evtContext?.Scheduler.Cancel(motorOffHandle);
        motorOffPending = false;
    }

    private void SetQ6(bool high, byte value, bool isWrite)
    {
        var loadMode = isWrite && high && q7High && ModeRegisterWritable;
        q6High = high;
        if (loadMode)
        {
            SetMode(value);
        }
    }

    private void SetQ7(bool high, byte value, bool isWrite)
    {
        // A write that completes Q6=1, Q7=1 while the delayed enable is clear loads the
        // mode register. Enable still asserted, including the one-second hold, is the
        // write-data state, and this slice does not accept that byte.
        var loadMode = isWrite && high && q6High && ModeRegisterWritable;
        q7High = high;
        if (loadMode)
        {
            SetMode(value);
        }
    }

    private void SetMode(byte value)
    {
        modeRegister = value;
        if (TimerDisabled && motorOffPending)
        {
            CancelPendingMotorOff();
            StopMotor();
        }

        if (logger.IsEnabled(LogEventLevel.Debug))
        {
            logger.Debug(
                "IWM: mode {Mode:X2} (Disk II compatible: {DiskIICompatible}).",
                value,
                value == (byte)IwmMode.None);
        }
    }

    private void ArmSettle(Drive525 drive, int cycles)
    {
        // No scheduler: the window is a raw cycle count, matching DiskIIController
        // before Initialize has stored an event context.
        var window = (Cycle)(ulong)cycles;
        drive.SettleUntil = evtContext is null ? window : evtContext.Now + window;
    }

    private void ClearLatches()
    {
        modeRegister = (byte)IwmMode.None;
        currentDrive = 0;
        motorOn = false;
        q6High = false;
        q7High = false;
    }

    private void FlushSupplied()
    {
        for (var i = 0; i < mechanisms.Length; i++)
        {
            mechanisms[i]?.Flush();
        }
    }

    private void ReleaseSupplied()
    {
        for (var i = 0; i < mechanisms.Length; i++)
        {
            var mechanism = mechanisms[i];
            if (mechanism is null)
            {
                continue;
            }

            mechanism.Flush();
            mechanism.SetDriveEnable(false);
            mechanisms[i] = null;
        }
    }
}