// <copyright file="IwmRegisterBlock.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Storage.Gcr;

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
/// I/O page and to supply the drives. <see cref="DrivePortCard"/> hosts an unlocked block.
/// <see cref="DiskIIController"/> hosts one that is locked in Disk II mode
/// (<see cref="IsDiskIILocked"/>).
/// </para>
/// <para>
/// In <see cref="IwmMode.None"/> the phase lines, motor enable, and drive select follow
/// the Disk II card: one phase changes per access, the selected mechanism receives enable,
/// and a motor-off access arms the one-second hold when a clock is bound. The sense line
/// is the selected mechanism's <see cref="Drive525.Sense"/>. A read with Q6 and Q7 low
/// returns the selected mechanism's nibble stream. Offset <c>$C</c> advances the platter
/// through <see cref="IDriveLines.ReadData"/> and latches the nibble; every read in that
/// mode serves the latch with the Disk II settle window, floating bus, and byte-ready
/// gating. Q7 high asserts the selected mechanism's write-request line. A Q6-high write
/// in that state loads the write latch when enable is asserted and test mode is clear,
/// and a Q6-low access shifts that latch onto the track through <see cref="IDriveLines.WriteData"/>,
/// including the Disk II self-sync and gap rules inside <see cref="Drive525"/>. A read with
/// Q6 high and Q7 low returns write-protect status in bit 7. Reads with Q7 high return the
/// data latch, or the floating bus when the motor is off. Latch mode, the asynchronous
/// handshake, and fast bit cells are stored and do not change this strobe. At most two
/// 5.25" drives are attached.
/// </para>
/// <para>
/// Disk II-locked mode keeps the mode register at <see cref="IwmMode.None"/>. A Q6=1, Q7=1
/// access always loads the write latch, and the one-second motor timer cannot be disabled.
/// While the motor is on, one rescheduling event advances the platter if the CPU does not
/// strobe offset <c>$C</c>, matching the Disk II card. The unlocked block does not arm that
/// event and still accepts mode-register writes.
/// </para>
/// </remarks>
public sealed class IwmRegisterBlock : IIwmHostBinding, IResetReceiver
{
    /// <summary>At most two 5.25" mechanisms. There is no third unit and no daisy-chain tail.</summary>
    public const int DriveCountValue = 2;

    /// <summary>Soft switches in the block, offsets <c>$0</c> through <c>$F</c>.</summary>
    public const int RegisterCount = 16;

    /// <summary>
    /// Historical stand-in returned before the write path and write-protect sense existed.
    /// </summary>
    /// <remarks>
    /// The read path, write-mode reads, and write-protect sense do not return this value.
    /// An undriven read is <c>$FF</c>. Protected sense is <c>$80</c> and a writable or empty
    /// drive senses as <c>$00</c>. That writable sense byte has the same bit pattern as this
    /// constant, because the Disk II flag lives in bit 7.
    /// </remarks>
    public const byte DataPathPlaceholder = 0x00;

    // Undriven data bus. DiskIIController returns the same value when the motor is off
    // or the latch has not been produced.
    private const byte FloatingByte = 0xFF;

    private readonly Drive525?[] mechanisms = new Drive525?[DriveCountValue];

    private readonly int motorSettleCycles;

    private readonly int trackStepSettleCycles;

    private readonly int motorOffDelayCycles;

    private readonly ILogger logger;

    private readonly Action<IEventContext> motorOffDue;

    private readonly Action<IEventContext> driftDue;

    private readonly bool diskIILocked;

    private readonly Action<Drive525, byte>? freshByteObserver;

    private IEventContext? evtContext;
    private IFloatingBusSource? floatingBusSource;

    private EventHandle motorOffHandle;

    private int currentDrive;

    private bool motorOn;

    private bool motorOffPending;

    private bool q6High;

    private bool q7High;

    private byte dataLatch;

    private bool dataLatchValid;

    // Nibble loaded by a Q6=1, Q7=1 write while enable is asserted. A later $C
    // access with Q7 still high shifts this byte. The bus value of that access is ignored.
    private byte writeShift;

    // Spin position observed at the previous data-path read. -1 means the next
    // Q6-low / Q7-low read is fresh. Drive select, a real motor on or off, and
    // Q7 falling all invalidate it, matching DiskIIController.
    private int lastReadSpinPosition = -1;

    private byte modeRegister;

    private int diagnosticSlot;

    private EventHandle driftHandle;

    private bool driftScheduled;

    // Disk II card diagnostics. They stay at zero on an unlocked block, so the
    // DrivePort path does not publish them.
    private long dataReadCount;

    private long freshByteCount;

    private long settleSuppressedReadCount;

    private long staleByteCount;

    private long dataWriteCount;

    private long phasePulseCount;

    private long phaseNoOpCount;

    private long trackChangeCount;

    private long motorOnCount;

    private long motorOffCount;

    private long driveSelectCount;

    private long cacheLoadCount;

    private long cacheFlushCount;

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
    /// <remarks>
    /// This constructor leaves the block unlocked. <see cref="DiskIIController"/> uses the
    /// internal overload that locks Disk II mode.
    /// </remarks>
    public IwmRegisterBlock(
        ILogger logger,
        int motorSettleCycles = DiskIIController.DefaultMotorSettleCycles,
        int trackStepSettleCycles = DiskIIController.DefaultTrackStepSettleCycles,
        int motorOffDelayCycles = DiskIIController.DefaultMotorOffDelayCycles)
        : this(logger, motorSettleCycles, trackStepSettleCycles, motorOffDelayCycles, diskIILocked: false, freshByteObserver: null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="IwmRegisterBlock"/> class.
    /// </summary>
    /// <param name="logger">Logger for motor, step, and mode-register transitions. The caller owns it.</param>
    /// <param name="motorSettleCycles">Cycles of spin-up settle after a real motor-on.</param>
    /// <param name="trackStepSettleCycles">Cycles of head settle after a quarter-track step.</param>
    /// <param name="motorOffDelayCycles">Cycles of the motor-off hold. Zero stops the motor on the access.</param>
    /// <param name="diskIILocked">
    /// <see langword="true"/> to keep the mode register at <see cref="IwmMode.None"/>, arm the Disk II
    /// drift event, and count Disk II diagnostics. <see langword="false"/> is the DrivePort block.
    /// </param>
    /// <param name="freshByteObserver">
    /// Called with the drive and the nibble when a locked read serves a fresh byte.
    /// Ignored when <paramref name="diskIILocked"/> is <see langword="false"/>.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="logger"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A cycle count is negative.</exception>
    internal IwmRegisterBlock(
        ILogger logger,
        int motorSettleCycles,
        int trackStepSettleCycles,
        int motorOffDelayCycles,
        bool diskIILocked,
        Action<Drive525, byte>? freshByteObserver)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentOutOfRangeException.ThrowIfNegative(motorSettleCycles);
        ArgumentOutOfRangeException.ThrowIfNegative(trackStepSettleCycles);
        ArgumentOutOfRangeException.ThrowIfNegative(motorOffDelayCycles);

        // Locked mode keeps the caller's source context so Disk II traces stay on DiskIIController.
        this.logger = diskIILocked ? logger : logger.ForContext<IwmRegisterBlock>();
        this.motorSettleCycles = motorSettleCycles;
        this.trackStepSettleCycles = trackStepSettleCycles;
        this.motorOffDelayCycles = motorOffDelayCycles;
        this.diskIILocked = diskIILocked;
        this.freshByteObserver = freshByteObserver;
        motorOffDue = OnMotorOffDue;
        driftDue = DriftRecompute;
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
    /// While the latch is high, the selected mechanism's <see cref="IDriveLines.SetWriteRequest"/>
    /// line is asserted. A Q6-high write then loads the write latch when enable is asserted
    /// and test mode is clear. A Q6-low access shifts that latch.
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
    /// Gets a value indicating whether this block is locked in Disk II mode.
    /// </summary>
    /// <value>
    /// <see langword="true"/> when the mode register cannot be written, the motor-off timer
    /// cannot be disabled, and the Disk II drift event is armed while the motor is on.
    /// </value>
    public bool IsDiskIILocked => diskIILocked;

    /// <summary>
    /// Gets the sense line of the selected mechanism.
    /// </summary>
    /// <value>
    /// <see langword="true"/> when that drive's medium is write-protected.
    /// An empty selection senses as not protected.
    /// </value>
    /// <remarks>
    /// A soft-switch read with Q6 high and Q7 low returns this flag in bit 7:
    /// <c>$80</c> when the medium is write-protected, and <c>$00</c> when it is writable or absent.
    /// </remarks>
    public bool Sense => mechanisms[currentDrive]?.Sense == true;

    /// <summary>
    /// Gets or sets the slot number included in Disk II-locked diagnostic traces.
    /// </summary>
    /// <value>The host slot, or <c>0</c> before the card is placed.</value>
    /// <remarks>Unlocked traces do not read this value.</remarks>
    internal int DiagnosticSlot
    {
        get => diagnosticSlot;
        set => diagnosticSlot = value;
    }

    /// <summary>
    /// Gets the Disk II diagnostic counters. They stay at zero when <see cref="IsDiskIILocked"/> is false.
    /// </summary>
    /// <value>The counters accumulated since construction.</value>
    internal LatchCountSnapshot LatchCounts => new(
        dataReadCount,
        freshByteCount,
        settleSuppressedReadCount,
        staleByteCount,
        dataWriteCount,
        phasePulseCount,
        phaseNoOpCount,
        trackChangeCount,
        motorOnCount,
        motorOffCount,
        driveSelectCount,
        cacheLoadCount,
        cacheFlushCount);

    private bool TimerDisabled => (modeRegister & (byte)IwmMode.TimerDisabled) != 0;

    private bool ModeRegisterWritable => !diskIILocked && (!motorOn || (modeRegister & (byte)IwmMode.TestMode) != 0);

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
        var previous = mechanisms[currentDrive];
        ReleaseSupplied();
        for (var i = 0; i < drives.Count; i++)
        {
            mechanisms[i] = drives[i];
        }

        // The new mechanism's spin position has no relationship to the byte-ready record.
        if (!ReferenceEquals(previous, mechanisms[currentDrive]))
        {
            lastReadSpinPosition = -1;
        }

        if (motorOn)
        {
            mechanisms[currentDrive]?.SetDriveEnable(true);
        }

        mechanisms[currentDrive]?.SetWriteRequest(q7High);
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
        floatingBusSource = context?.GetComponent<IFloatingBusSource>();
    }

    /// <inheritdoc />
    public void Reset()
    {
        CancelPendingMotorOff();
        CancelDriftEvent();
        FlushSupplied();
        ClearLatches();
        ClearReadLatch();
        writeShift = 0;
        for (var i = 0; i < mechanisms.Length; i++)
        {
            var mechanism = mechanisms[i];
            if (mechanism is null)
            {
                continue;
            }

            mechanism.SetDriveEnable(false);
            mechanism.SetWriteRequest(false);
            if (mechanism.IsTrackDirty)
            {
                mechanism.ResetTransientStatePreservingDirtyTrack();
            }
            else
            {
                mechanism.ResetTransientState();
            }
        }
    }

    /// <summary>
    /// Reads one soft switch. Only the low four bits of <paramref name="offset"/> are decoded.
    /// </summary>
    /// <param name="offset">A block offset <c>$0</c>–<c>$F</c>, or the host's <c>$C0xx</c> page offset.</param>
    /// <param name="context">The bus access. <see cref="BusAccess.IsSideEffectFree"/> skips the latch update.</param>
    /// <returns>
    /// When Q6 and Q7 are low, the Disk II data register: the latched nibble, that nibble
    /// with bit 7 clear during settle or a same-position poll, or <c>$FF</c> when the
    /// motor is off or the latch is empty. When Q6 is high and Q7 is low, <c>$80</c> if the
    /// selected medium is write-protected and <c>$00</c> when it is writable or absent.
    /// When Q7 is high, the latched nibble, or <c>$FF</c> when the motor is off.
    /// </returns>
    /// <remarks>
    /// Offset <c>$C</c> is the strobe. With Q7 low it advances the selected <see cref="Drive525"/>
    /// through <see cref="IDriveLines.ReadData"/>. With Q7 high it shifts the write latch through
    /// <see cref="IDriveLines.WriteData"/> and leaves the read-data line alone. The value on the
    /// data bus is ignored in both cases. A side-effect-free access does not strobe.
    /// </remarks>
    public byte Read(byte offset, in BusAccess context) => ReadSwitch(offset, in context);

    /// <summary>
    /// Writes one soft switch. Only the low four bits of <paramref name="offset"/> are decoded.
    /// </summary>
    /// <param name="offset">A block offset <c>$0</c>–<c>$F</c>, or the host's <c>$C0xx</c> page offset.</param>
    /// <param name="value">
    /// The data bus. A Q6=1, Q7=1 write stores it in the mode register when enable is clear
    /// or test mode is set, and in the write latch when enable is asserted and test mode is
    /// clear. A write of offset <c>$C</c> while Q7 is high ignores this value and shifts the
    /// write latch.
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
    /// that is already selected does not flush and does not restart settle. Selecting a
    /// different drive invalidates byte-ready, so the next data read is fresh, drops write
    /// request on the outgoing mechanism, and asserts it on the incoming one while Q7 is high.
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
        var flushed = outgoing?.Flush() == true;
        if (diskIILocked && flushed)
        {
            cacheFlushCount++;
        }

        outgoing?.SetDriveEnable(false);
        outgoing?.SetWriteRequest(false);
        currentDrive = driveIndex;

        lastReadSpinPosition = -1;
        var incoming = mechanisms[currentDrive];
        incoming?.SetDriveEnable(motorOn);
        incoming?.SetWriteRequest(q7High);
        if (motorOn && evtContext is not null && incoming is not null)
        {
            incoming.LastUpdateCycle = evtContext.Now;
            if (motorOffPending)
            {
                incoming.SettleUntil = evtContext.Now + (Cycle)(ulong)motorSettleCycles;
            }
        }

        if (diskIILocked)
        {
            driveSelectCount++;
        }

        if (logger.IsEnabled(LogEventLevel.Verbose))
        {
            if (diskIILocked)
            {
                logger.Verbose(
                    "DiskII (slot {Slot}): drive select {OldDrive}→{NewDrive} (qt={QuarterTrack}).",
                    diagnosticSlot,
                    oldDrive + 1,
                    currentDrive + 1,
                    incoming?.QuarterTrack ?? 0);
            }
            else
            {
                logger.Verbose(
                    "IWM: drive select {OldDrive} to {NewDrive}.",
                    oldDrive + 1,
                    currentDrive + 1);
            }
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
    /// the one-second timer. Phase lines drop, drive 1 is selected, write request drops,
    /// and the mode register returns to <see cref="IwmMode.None"/>. Quarter-track, spin
    /// position, the data latch, and the write latch stay. <see cref="Reset"/> is power-on
    /// and does rewind the head and clear both latches.
    /// </remarks>
    public void OnResetAsserted(Cycle cycle)
    {
        // The Disk II machine flushes the scheduler before RESET', so the drift callback
        // and the motor-off callback are already gone. Forget them instead of cancelling
        // a handle the flush dropped. An unlocked block still cancels a live hold.
        driftScheduled = false;
        if (diskIILocked)
        {
            motorOffPending = false;
        }
        else
        {
            CancelPendingMotorOff();
        }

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
            mechanism.SetWriteRequest(false);
            mechanism.SetPhaseLines(0);
        }
    }

    /// <summary>
    /// Writes one mechanism's dirty cached track back to its medium and lets the failure propagate.
    /// </summary>
    /// <param name="driveIndex">Zero for drive 1, one for drive 2.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="driveIndex"/> is outside <c>0 .. <see cref="DriveCountValue"/> − 1</c>.
    /// </exception>
    /// <exception cref="InvalidOperationException">The medium rejected the write.</exception>
    /// <exception cref="ArgumentException">The medium rejected the track address or the buffer.</exception>
    /// <exception cref="IOException">The backing store failed.</exception>
    /// <exception cref="UnauthorizedAccessException">The host denied the write.</exception>
    /// <remarks>
    /// An index that was not supplied does nothing. Motor-off, drive deselect, and reset call
    /// <see cref="Drive525.Flush"/>, which logs a failed write and retains the dirty track.
    /// This method is the explicit flush and matches <see cref="DiskIIController.Flush(int)"/>.
    /// </remarks>
    public void Flush(int driveIndex)
        => mechanisms[ValidateDriveIndex(driveIndex)]?.FlushOrThrow();

    /// <summary>
    /// Flushes one mechanism and unmounts it.
    /// </summary>
    /// <param name="driveIndex">Zero for drive 1, one for drive 2.</param>
    /// <returns>
    /// <see langword="false"/> when that drive is empty or was not supplied, or when the probe
    /// flush fails and the medium stays mounted. <see langword="true"/> when the eject is accepted.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="driveIndex"/> is outside <c>0 .. <see cref="DriveCountValue"/> − 1</c>.
    /// </exception>
    /// <remarks>
    /// <para>
    /// The probe flush follows <see cref="DiskIIController.Eject(int)"/>.
    /// <see cref="InvalidOperationException"/>, <see cref="ArgumentException"/>,
    /// <see cref="IOException"/>, and <see cref="UnauthorizedAccessException"/> are logged
    /// and the medium stays mounted.
    /// </para>
    /// <para>
    /// When the motor is on and a clock is bound, the unmount waits one cycle so a nibble
    /// shifted in that window is flushed as well. With the motor off, or with no clock, the
    /// medium is dropped on this call. A flush that fails in the deferred window is logged
    /// and the medium is still dropped.
    /// </para>
    /// </remarks>
    public bool Eject(int driveIndex)
    {
        var index = ValidateDriveIndex(driveIndex);
        var drive = mechanisms[index];
        if (drive?.Media is null)
        {
            return false;
        }

        try
        {
            drive.FlushOrThrow();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            logger.Warning(ex, "IWM: eject of drive {Drive} rejected. Flush failed.", index + 1);
            return false;
        }

        OnMachineThread(() =>
        {
            if (evtContext is null || !motorOn)
            {
                ApplyEject(index, drive);
                return;
            }

            evtContext.Scheduler.ScheduleAfter(
                Cycle.One,
                ScheduledEventKind.DeferredWork,
                priority: 0,
                callback: _ => ApplyEject(index, drive),
                tag: this);
        });
        return true;
    }

    /// <summary>
    /// Handles RESET' being released. Latches were forced off when the line was asserted.
    /// </summary>
    /// <param name="cycle">The cycle at which the line was released. No latch changes on this edge.</param>
    public void OnResetReleased(Cycle cycle)
    {
        // Rising edge: OnResetAsserted already forced Disk II-compatible mode.
    }

    /// <summary>
    /// Forgets the byte-ready spin position so the next data read is fresh.
    /// </summary>
    /// <remarks>
    /// <see cref="DiskIIController"/> calls this on mount, eject, and track-cache invalidation
    /// of the selected drive. Drive select, a real motor transition, and Q7 falling already
    /// do the same inside the block.
    /// </remarks>
    internal void InvalidateByteReady() => lastReadSpinPosition = -1;

    private static int ValidateDriveIndex(int driveIndex)
    {
        if ((uint)driveIndex >= DriveCountValue)
        {
            throw new ArgumentOutOfRangeException(
                nameof(driveIndex),
                driveIndex,
                $"Drive index must be 0..{DriveCountValue - 1}.");
        }

        return driveIndex;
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

    private void OnMachineThread(Action action)
    {
        // A bare clock, the usual unit-test binding, has no machine dispatcher.
        // The action then runs on the caller, which already owns the scheduler.
        if (evtContext is IMachineDispatcher dispatcher)
        {
            dispatcher.Post(action);
        }
        else
        {
            action();
        }
    }

    private void ApplyEject(int driveIndex, Drive525 drive)
    {
        try
        {
            drive.FlushOrThrow();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            logger.Warning(
                ex,
                "IWM: deferred eject flush of drive {Drive} failed. Data may be lost.",
                driveIndex + 1);
        }

        drive.ResetTransientState();
        drive.Media = null;
        drive.ImagePath = null;
        if (ReferenceEquals(mechanisms[currentDrive], drive))
        {
            lastReadSpinPosition = -1;
        }
    }

    private byte ReadSwitch(byte offset, in BusAccess context)
    {
        if (!context.IsSideEffectFree)
        {
            ApplySwitch((byte)(offset & 0x0F), value: 0, isWrite: false);
        }

        return ReadPresentedByte(in context);
    }

    private byte ReadPresentedByte(in BusAccess context)
        => q6High && !q7High ? ReadSense() : ReadDataPath(in context);

    private byte ReadSense()
        => mechanisms[currentDrive]?.Sense == true ? (byte)0x80 : (byte)0x00;

    private byte ReadDataPath(in BusAccess context)
    {
        // Motor off is the floating bus, including while a nibble is still latched.
        // The latch is held for the next spin-up window.
        if (!motorOn)
        {
            return FloatingBus.Read(floatingBusSource, context.Cycle);
        }

        var drive = mechanisms[currentDrive];

        // While the head is settling, bit 7 stays clear so a BPL poll waits.
        // The latch is left as it was. With no clock the window is not applied,
        // matching DiskIIController before Initialize.
        if (evtContext is not null && drive is not null && drive.SettleUntil > evtContext.Now)
        {
            if (diskIILocked && !context.IsSideEffectFree && !q6High && !q7High)
            {
                dataReadCount++;
                settleSuppressedReadCount++;
            }

            return (byte)(LatchedOrFloating() & 0x7F);
        }

        // Byte-ready is the Q6-low / Q7-low poll. Q7 high returns the latch
        // without consuming the fresh-byte record.
        if (!q6High && !q7High && dataLatchValid && !context.IsSideEffectFree)
        {
            if (diskIILocked)
            {
                dataReadCount++;
            }

            var spin = drive?.SpinPosition ?? 0;
            if (spin == lastReadSpinPosition)
            {
                if (diskIILocked)
                {
                    staleByteCount++;
                }

                return (byte)(dataLatch & 0x7F);
            }

            lastReadSpinPosition = spin;
            if (diskIILocked)
            {
                freshByteCount++;
            }

            if (drive is not null)
            {
                drive.BytesServedOnCurrentTrack++;
                if (diskIILocked)
                {
                    freshByteObserver?.Invoke(drive, dataLatch);
                }
            }

            return dataLatch;
        }

        return LatchedOrFloating();
    }

    private byte LatchedOrFloating() => dataLatchValid ? dataLatch : FloatingByte;

    private void AdvanceSpinAndLatch()
    {
        // Q7 high: the write strobe already shifted the latch. Sampling read data
        // here would move the head a second time.
        if (!motorOn || q7High)
        {
            return;
        }

        var drive = mechanisms[currentDrive];
        if (drive is null)
        {
            dataLatch = FloatingByte;
            dataLatchValid = true;
            return;
        }

        var now = evtContext is null ? (Cycle?)null : evtContext.Now;
        var sample = drive.ReadData(now);
        if (sample.Kind == DriveReadKind.NoMedia)
        {
            dataLatch = FloatingByte;
            dataLatchValid = true;
            return;
        }

        if (sample.Kind != DriveReadKind.Data)
        {
            // Settling, or enable not asserted: the latch keeps the previous byte.
            return;
        }

        if (diskIILocked && sample.TrackLoaded)
        {
            cacheLoadCount++;
        }

        dataLatch = sample.Data;
        dataLatchValid = true;
        if (diskIILocked)
        {
            ScheduleDriftEvent(drive);
        }
    }

    private void ShiftWriteByte()
    {
        var drive = mechanisms[currentDrive];
        if (drive is null)
        {
            return;
        }

        var now = evtContext is null ? (Cycle?)null : evtContext.Now;
        var written = drive.WriteData(writeShift, now);
        if (!diskIILocked)
        {
            return;
        }

        if (written.TrackLoaded)
        {
            cacheLoadCount++;
        }

        if (written.Stored)
        {
            dataWriteCount++;
        }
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
                AdvanceSpinAndLatch();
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
        if (step.Kind == DriveStepKind.Ignored)
        {
            return;
        }

        if (step.Kind != DriveStepKind.Moved)
        {
            if (diskIILocked)
            {
                phaseNoOpCount++;
            }

            return;
        }

        if (diskIILocked)
        {
            if (step.Flushed)
            {
                cacheFlushCount++;
            }

            phasePulseCount++;
            trackChangeCount++;
        }

        ArmSettle(drive, trackStepSettleCycles);
        if (logger.IsEnabled(LogEventLevel.Verbose))
        {
            if (diskIILocked)
            {
                logger.Verbose(
                    "DiskII (slot {Slot}): drive {Drive} track step qt={OldQuarterTrack}→{NewQuarterTrack} (delta {Delta}).",
                    diagnosticSlot,
                    currentDrive + 1,
                    step.OldQuarterTrack,
                    step.NewQuarterTrack,
                    step.Delta);
            }
            else
            {
                logger.Verbose(
                    "IWM: drive {Drive} track step qt={OldQuarterTrack} to {NewQuarterTrack} (delta {Delta}).",
                    currentDrive + 1,
                    step.OldQuarterTrack,
                    step.NewQuarterTrack,
                    step.Delta);
            }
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

            // A real off-to-on transition restarts byte-ready. Re-enable during the hold
            // returns above and leaves the record in place.
            lastReadSpinPosition = -1;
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

            if (diskIILocked)
            {
                motorOnCount++;
                if (drive is not null && evtContext is not null)
                {
                    ScheduleDriftEvent(drive);
                }
            }

            if (logger.IsEnabled(LogEventLevel.Verbose))
            {
                if (diskIILocked)
                {
                    logger.Verbose(
                        "DiskII (slot {Slot}): motor ON (active drive {Drive}, qt={QuarterTrack}, settle={SettleCycles} cycles).",
                        diagnosticSlot,
                        currentDrive + 1,
                        drive?.QuarterTrack ?? 0,
                        motorSettleCycles);
                }
                else
                {
                    logger.Verbose(
                        "IWM: motor ON (drive {Drive}, settle={SettleCycles}).",
                        currentDrive + 1,
                        motorSettleCycles);
                }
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
        var drive = mechanisms[currentDrive];
        var flushed = drive?.Flush() == true;
        if (diskIILocked && flushed)
        {
            cacheFlushCount++;
        }

        motorOn = false;
        drive?.SetDriveEnable(false);
        if (diskIILocked)
        {
            motorOffCount++;
        }

        lastReadSpinPosition = -1;
        CancelDriftEvent();
        if (logger.IsEnabled(LogEventLevel.Verbose))
        {
            if (diskIILocked)
            {
                logger.Verbose(
                    "DiskII (slot {Slot}): motor OFF (active drive {Drive}, qt={QuarterTrack}).",
                    diagnosticSlot,
                    currentDrive + 1,
                    drive?.QuarterTrack ?? 0);
            }
            else
            {
                logger.Verbose("IWM: motor OFF (drive {Drive}).", currentDrive + 1);
            }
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

    private void ScheduleDriftEvent(Drive525 drive)
    {
        if (evtContext is null || driftScheduled)
        {
            return;
        }

        // One event a full track ahead recomputes the spin position while the CPU is halted.
        var trackBytes = drive.CachedTrack?.Length ?? GcrEncoder.StandardTrackLength;
        driftHandle = evtContext.Scheduler.ScheduleAfter(
            (Cycle)(ulong)(trackBytes * DiskIIController.CyclesPerByte),
            ScheduledEventKind.DeviceTimer,
            priority: 0,
            callback: driftDue,
            tag: this);
        driftScheduled = true;
    }

    private void DriftRecompute(IEventContext ctx)
    {
        driftScheduled = false;
        if (!motorOn)
        {
            return;
        }

        var drive = mechanisms[currentDrive];
        if (drive is null || drive.Media is null || drive.CachedTrack is null)
        {
            return;
        }

        if (q7High)
        {
            ScheduleDriftEvent(drive);
            return;
        }

        drive.AdvanceSpin(ctx.Now);
        ScheduleDriftEvent(drive);
    }

    private void CancelDriftEvent()
    {
        if (!driftScheduled)
        {
            return;
        }

        evtContext?.Scheduler.Cancel(driftHandle);
        driftScheduled = false;
    }

    private void SetQ6(bool high, byte value, bool isWrite)
    {
        // Offset $C while Q7 is high clocks the write latch. The bus value is not the nibble.
        if (!high && q7High)
        {
            ShiftWriteByte();
        }

        var loadMode = isWrite && high && q7High && ModeRegisterWritable;
        q6High = high;
        if (loadMode)
        {
            SetMode(value);
            return;
        }

        if (isWrite && high && q7High)
        {
            writeShift = value;
        }
    }

    private void SetQ7(bool high, byte value, bool isWrite)
    {
        // A write that completes Q6=1, Q7=1 while enable is clear loads the mode register.
        // Enable still asserted, including the one-second hold, loads the write latch
        // unless test mode is forcing a mode write.
        var loadMode = isWrite && high && q6High && ModeRegisterWritable;

        // Entering read mode drops the byte-ready record so the first data read after
        // Q7 was high is not suppressed by the previous drive position.
        if (!high && q7High)
        {
            lastReadSpinPosition = -1;
        }

        q7High = high;
        mechanisms[currentDrive]?.SetWriteRequest(high);
        if (loadMode)
        {
            SetMode(value);
            return;
        }

        if (isWrite && high && q6High)
        {
            writeShift = value;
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

    private void ClearReadLatch()
    {
        dataLatch = 0;
        dataLatchValid = false;
        lastReadSpinPosition = -1;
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
            mechanism.SetWriteRequest(false);
            mechanisms[i] = null;
        }
    }

    /// <summary>
    /// Disk II diagnostic counters. Zero on an unlocked block.
    /// </summary>
    /// <param name="DataReadCount">Reads of the data path in read mode.</param>
    /// <param name="FreshByteCount">Reads that served a new nibble.</param>
    /// <param name="SettleSuppressedReadCount">Reads with bit 7 cleared because the head was settling.</param>
    /// <param name="StaleByteCount">Reads where the CPU polled before the next nibble.</param>
    /// <param name="DataWriteCount">Write strobes that stored a byte.</param>
    /// <param name="PhasePulseCount">Phase accesses that moved the head.</param>
    /// <param name="PhaseNoOpCount">Phase accesses that did not move the head.</param>
    /// <param name="TrackChangeCount">Quarter-track changes.</param>
    /// <param name="MotorOnCount">Real motor-on transitions.</param>
    /// <param name="MotorOffCount">Motor-off transitions that stopped the platter.</param>
    /// <param name="DriveSelectCount">Drive-select changes.</param>
    /// <param name="CacheLoadCount">Quarter-track loads into the nibble cache.</param>
    /// <param name="CacheFlushCount">Dirty tracks written back to the medium.</param>
    internal readonly record struct LatchCountSnapshot(
        long DataReadCount,
        long FreshByteCount,
        long SettleSuppressedReadCount,
        long StaleByteCount,
        long DataWriteCount,
        long PhasePulseCount,
        long PhaseNoOpCount,
        long TrackChangeCount,
        long MotorOnCount,
        long MotorOffCount,
        long DriveSelectCount,
        long CacheLoadCount,
        long CacheFlushCount);
}