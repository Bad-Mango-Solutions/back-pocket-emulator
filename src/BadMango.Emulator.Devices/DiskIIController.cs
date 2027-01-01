// <copyright file="DiskIIController.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Drives;
using BadMango.Emulator.Devices.GuestOs;
using BadMango.Emulator.Storage.Gcr;
using BadMango.Emulator.Storage.Media;

using Serilog;
using Serilog.Events;

/// <summary>
/// Working Disk II controller — replaces the body of <see cref="DiskIIControllerStub"/>
/// for the configured / image-bearing factory path while leaving the stub for the
/// no-config / no-image case.
/// </summary>
/// <remarks>
/// <para>
/// Implements PRD §6.2 FR-D1…D10, §6.6 FR-R1…R4, and §7 FR-T1…T3 / FR-T5:
/// </para>
/// <list type="bullet">
/// <item><description>Two drives per controller, each holding head quarter-track, spin
/// position, motor state, write-protect, and the currently mounted <see cref="I525Media"/>
/// (FR-D2).</description></item>
/// <item><description>16 soft switches at <c>$C0n0–$C0nF</c> using the table from
/// <c>Disk II Controller Device Specification.md</c> §2.2 (FR-D3).</description></item>
/// <item><description>Phase stepper that updates the head on valid phase-overlap sequences
/// and clamps at 0 / <c>4 × trackCount − 4</c> (FR-D4).</description></item>
/// <item><description>Q6/Q7 dispatch covering read-data, write-protect sense, write-mode
/// enable, and write-load (FR-D5).</description></item>
/// <item><description>On-demand spin-position recompute on <c>$C0nC</c> reads — no
/// per-cycle polling — with a single rescheduling event preventing drift (FR-D6).</description></item>
/// <item><description>Software motor control. <c>$C088,X</c> arms the NE556 one-second
/// motor-off delay (Sather, p. 9-13) instead of stopping the platter at once;
/// <c>$C089,X</c> before it expires cancels the delay with no new spin-up. A drive
/// select during the hold steers the still-asserted enable to the other drive
/// (Sather, pp. 9-12 to 9-13) and leaves the pending stop at its original deadline.
/// ~1 ms motor settling and ~30 ms track-step settling (FR-D7).</description></item>
/// <item><description>Sector-backed writes mark the track dirty; flush when the motor
/// actually stops (NE556 expiry or an immediate stop), on drive-deselect, eject, or
/// <see cref="Flush"/>; nibble-backed writes go straight through (FR-D8). Parse failures
/// are logged via the injected Serilog logger.</description></item>
/// <item><description>Boot ROM loaded from a user-supplied 256-byte P5A image (FR-D9).</description></item>
/// <item><description>Per-drive debug surface via <see cref="GetDriveSnapshot"/> (FR-D10).</description></item>
/// <item><description>Async-safe mount/eject deferred to the next scheduler turn (FR-R1);
/// eject flushes first and rejects on flush failure (FR-R2); hot-swap resets per-drive
/// state (FR-R3); mid-motor insertion resets the settling timer (FR-R4).</description></item>
/// </list>
/// <para>
/// Each mechanism is a <see cref="Drive525"/> driven through <see cref="IDriveLines"/>.
/// An <see cref="IwmRegisterBlock"/> locked in Disk II mode owns the soft switches, the
/// Q6/Q7 latches, the NE556 motor timer, drive select, and the drift event. This card
/// keeps the slot ROM, the <c>disk-ii-compatible</c> registration, and the
/// <see cref="IDiskController"/> surface.
/// </para>
/// <para>
/// The class is annotated with <see cref="DeviceTypeAttribute"/> so the auto-discovery
/// scan in <see cref="DeviceFactoryRegistry"/> registers it as the canonical
/// <c>disk-ii-compatible</c> slot card factory. Although the constructor has no
/// parameterless overload (it requires an injected <see cref="ILogger"/> plus optional
/// boot ROM and settle-cycle parameters that all carry default values), the registry
/// resolves the logger via the <see cref="DeviceFactoryRegistry.LoggerFactory"/>
/// supplied to the registry constructor at invocation time and supplies defaults
/// for the rest, so the controller is available out-of-the-box from any
/// auto-discovery call site.
/// </para>
/// </remarks>
[DeviceType("disk-ii-compatible")]
public sealed class DiskIIController : ISlotCard, IDiskController, IResetReceiver, IFlushableStorage, IProfileIdentified
{
    /// <summary>
    /// Number of CPU cycles required for one nibble byte to pass under the read head
    /// (4 µs per bit × 8 bits at the nominal Apple II 1 MHz clock).
    /// </summary>
    public const int CyclesPerByte = 32;

    /// <summary>
    /// Default cycle count modeling motor spin-up settling (~1 ms at 1 MHz).
    /// </summary>
    public const int DefaultMotorSettleCycles = 1000;

    /// <summary>
    /// Default cycle count modeling track-step head settling (~30 ms at 1 MHz).
    /// </summary>
    public const int DefaultTrackStepSettleCycles = 30000;

    /// <summary>
    /// Default cycle count for the NE556 motor-off hold: about one second at the same
    /// 1 MHz clock assumed by <see cref="DefaultMotorSettleCycles"/>. Sather,
    /// <i>Understanding the Apple IIe</i>, p. 9-13.
    /// </summary>
    public const int DefaultMotorOffDelayCycles = 1_000_000;

    private const int DriveCountValue = 2;

    /// <summary>
    /// Number of bytes captured after a data-field prologue: 343 6-and-2 encoded
    /// nibbles followed by two epilogue bytes (the third epilogue byte, <c>$EB</c>,
    /// is not required for RWTS acceptance and is not validated).
    /// </summary>
    private const int DataFieldCaptureLength = Drive525.DataFieldCaptureLength;

    /// <summary>
    /// 256-byte GCR 6-and-2 inverse translate table cached locally so the live
    /// stream parser never allocates per-byte. Indexed by the on-disk nibble value;
    /// returns the original 6-bit data value, or <c>0xFF</c> for nibbles that aren't
    /// valid 6-and-2 encodings.
    /// </summary>
    private static readonly byte[] ReadTable = GcrEncoder.GetReadTable();

    private readonly SlotIOHandlers handlers = new();
    private readonly Drive525[] drives = new Drive525[DriveCountValue];
    private readonly IBusTarget expansionRomRegion;
    private readonly int motorSettleCycles;
    private readonly ILogger logger;
    private readonly IwmRegisterBlock registers;

    /// <summary>
    /// One delegate shared by both drives. A dirty-track flush calls it with the drive index.
    /// The read path does not.
    /// </summary>
    private readonly Action<int> notifyWritten;

    /// <summary>
    /// Decoded-sector observer. Null when boot-load tracking is off, which leaves the
    /// data-field path a single null check and allocates nothing.
    /// </summary>
    private IDecodedDiskRead? decodedReads;

    private IBusTarget? romRegion;

    private IEventContext? evtContext;
    private int slotNumber;
    private string? profileId;

    // Sectors the track encoder could not decode on a dirty-track write. The latch
    // block does not own the drive callback that reports them.
    private long writeTrackUndecodedSectorCount;

    /// <summary>
    /// Initializes a new instance of the <see cref="DiskIIController"/> class.
    /// </summary>
    /// <param name="logger">
    /// Serilog logger used for non-fatal diagnostic output (missing boot code at
    /// <c>$Cn00</c>, sector-image write-back parse failures, etc.). Required so
    /// the controller can be wired through Autofac without a fallback global
    /// logger; tests should pass <c>Generator.Log().Object</c> from
    /// <c>BadMango.Unit.Components</c>.
    /// </param>
    /// <param name="bootRom">
    /// Optional <see cref="DiskIIBootRom"/> exposed at <c>$Cn00–$CnFF</c>. When
    /// <see langword="null"/>, no slot ROM is published; another card (e.g. the
    /// Extended 80-column ROM) may then own the slot ROM space, or the system boot
    /// ROM will surface a warning at <see cref="Initialize"/> time (FR-D9).
    /// </param>
    /// <param name="motorSettleCycles">Cycles to wait after motor-on before reads return live data (defaults to ~1 ms at 1 MHz).</param>
    /// <param name="trackStepSettleCycles">Cycles a track-step adds to head settle (defaults to ~30 ms at 1 MHz).</param>
    /// <param name="motorOffDelayCycles">
    /// Cycles after <c>$C088,X</c> before the platter stops. Defaults to about one second
    /// at 1 MHz (<see cref="DefaultMotorOffDelayCycles"/>; Sather, p. 9-13). Zero stops
    /// the motor on the access.
    /// </param>
    /// <exception cref="ArgumentNullException">If <paramref name="logger"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">If a settle-cycle or motor-off delay parameter is negative.</exception>
    public DiskIIController(
        ILogger logger,
        DiskIIBootRom? bootRom = null,
        int motorSettleCycles = DefaultMotorSettleCycles,
        int trackStepSettleCycles = DefaultTrackStepSettleCycles,
        int motorOffDelayCycles = DefaultMotorOffDelayCycles)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentOutOfRangeException.ThrowIfNegative(motorSettleCycles);
        ArgumentOutOfRangeException.ThrowIfNegative(trackStepSettleCycles);
        ArgumentOutOfRangeException.ThrowIfNegative(motorOffDelayCycles);

        this.logger = logger.ForContext<DiskIIController>();
        this.motorSettleCycles = motorSettleCycles;
        notifyWritten = NotifyVolumeWritten;
        registers = new IwmRegisterBlock(
            this.logger,
            motorSettleCycles,
            trackStepSettleCycles,
            motorOffDelayCycles,
            diskIILocked: true,
            ObserveStreamByte);
        romRegion = bootRom;
        expansionRomRegion = new DiskIIExpansionRomStub();

        for (var i = 0; i < drives.Length; i++)
        {
            drives[i] = new Drive525(i, this.logger, notifyWritten, ReportUndecodedTrackSectors);
        }

        registers.SupplyDrives(drives);
        registers.AttachToIoPage(handlers);
    }

    /// <inheritdoc />
    public string Name => "Disk II Controller";

    /// <inheritdoc />
    public string DeviceType => "DiskII";

    /// <inheritdoc />
    public PeripheralKind Kind => PeripheralKind.SlotCard;

    /// <inheritdoc />
    public int SlotNumber
    {
        get => slotNumber;
        set
        {
            slotNumber = value;
            registers.DiagnosticSlot = value;
            DriveControllerRegistry.Sync(evtContext, this, slotNumber, profileId);
        }
    }

    /// <inheritdoc />
    public string? ProfileId
    {
        get => profileId;
        set
        {
            profileId = value;
            DriveControllerRegistry.Sync(evtContext, this, slotNumber, profileId);
        }
    }

    /// <inheritdoc />
    public SlotIOHandlers? IOHandlers => handlers;

    /// <inheritdoc />
    public IBusTarget? ROMRegion => romRegion;

    /// <inheritdoc />
    public IBusTarget? ExpansionROMRegion => expansionRomRegion;

    /// <inheritdoc />
    public int DriveCount => DriveCountValue;

    /// <summary>
    /// Gets a value indicating whether the motor is currently energised.
    /// </summary>
    /// <value>
    /// <see langword="true"/> while the platter is spinning, including spin-up settle and the
    /// NE556 motor-off delay.
    /// </value>
    public bool IsMotorOn => registers.IsMotorOn;

    /// <summary>
    /// Gets the zero-based index of the currently selected drive (<c>0</c> = drive 1, <c>1</c> = drive 2).
    /// </summary>
    /// <value>The selected drive index.</value>
    public int SelectedDriveIndex => registers.SelectedDriveIndex;

    /// <summary>
    /// Gets a value indicating whether the Q6 latch is high.
    /// </summary>
    /// <value><see langword="true"/> when Q6 is high.</value>
    public bool IsQ6High => registers.IsQ6High;

    /// <summary>
    /// Gets a value indicating whether the Q7 latch is high.
    /// </summary>
    /// <value><see langword="true"/> when Q7 is high.</value>
    public bool IsQ7High => registers.IsQ7High;

    /// <inheritdoc />
    public void Initialize(IEventContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        evtContext = context;
        registers.BindClock(context);

        // FR-D9: if no user-supplied boot ROM was provided, peek at $Cn00 to see if
        // another card has already populated the slot ROM space. If it's still $FF
        // (effectively unpopulated), surface a single warning but continue.
        if (romRegion is null && SlotNumber is >= 1 and <= 7)
        {
            try
            {
                var addr = (uint)(0xC000 + (SlotNumber << 8));
                var probe = new BusAccess(
                    Address: addr,
                    Value: 0,
                    WidthBits: 8,
                    Mode: BusAccessMode.Decomposed,
                    EmulationFlag: true,
                    Intent: AccessIntent.DebugRead,
                    SourceId: 0,
                    Cycle: context.Now,
                    Flags: AccessFlags.NoSideEffects);
                var first = context.Bus.Read8(in probe);
                if (first == 0xFF)
                {
                    logger.Warning(
                        "DiskII (slot {Slot}): no boot ROM supplied and ${Addr:X4} reads $FF; system boot ROM will not boot from this slot.",
                        SlotNumber,
                        addr);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
            {
                // Bus may not have the slot ROM region mapped at all in some test setups; that's fine.
            }
        }

        // Profile builds initialize the card before the slot is assigned. InsertSlotCard
        // assigns the slot first. Either path publishes whatever address is known, and a
        // machine without a registry leaves this as a no-op.
        DriveControllerRegistry.Sync(evtContext, this, slotNumber, profileId);
    }

    /// <summary>
    /// Loads the user-supplied 256-byte P5A boot ROM image, replacing whatever ROM (if any)
    /// was provided to the constructor. Intended for the profile-driven build path where
    /// the slot-card factory itself has no access to the <c>rom-images</c> table; the
    /// <see cref="MachineBuilder"/> resolves the ROM from <c>config.rom</c> and pushes
    /// the bytes in via this method before the <see cref="ISlotManager"/> installs the card.
    /// </summary>
    /// <param name="bootRomBytes">A 256-byte buffer containing the P5A boot ROM payload.</param>
    /// <exception cref="ArgumentNullException">If <paramref name="bootRomBytes"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// If <paramref name="bootRomBytes"/> is not exactly <see cref="DiskIIBootRom.RomSize"/> bytes.
    /// </exception>
    public void LoadBootRom(byte[] bootRomBytes)
    {
        ArgumentNullException.ThrowIfNull(bootRomBytes);
        romRegion = new DiskIIBootRom(bootRomBytes);
    }

    /// <inheritdoc />
    public void OnExpansionROMSelected()
    {
        // No-op: expansion ROM is a passive RomTarget, no select-side effects modeled.
    }

    /// <inheritdoc />
    public void OnExpansionROMDeselected()
    {
        // No-op: see OnExpansionROMSelected.
    }

    /// <inheritdoc />
    public void Reset() => registers.Reset();

    /// <inheritdoc />
    /// <remarks>
    /// <para>
    /// Models the controller's response to the RESET' line on slot pin 31. Sather,
    /// <i>Understanding the Apple IIe</i>, Table 9.1 note 1 (p. 9-12): "RESET' forces all
    /// switches off" — that is, all four stepper phases off (Q0–Q3), drives off (Q4), drive 1
    /// selected (Q5), and Q6/Q7 off (read mode). Unlike <see cref="Reset"/> (power-on), the
    /// head position, the spinning disk position and the data register are physical state
    /// that RESET does not touch, so they are preserved. Dirty tracks are flushed so stopping
    /// the drive never drops written data.
    /// </para>
    /// <para>
    /// The machine flushes the scheduler on RESET, which already removed the drift event and
    /// any pending NE556 motor-off event, so they are forgotten rather than cancelled.
    /// Sather, p. 9-13: the one-second turn-off delay does not apply to RESET. Pressing RESET
    /// clears the delay timer and turns the drive off almost immediately. Power-off
    /// (<see cref="Reset"/>) also stops the motor on the call and cancels a pending delay.
    /// </para>
    /// </remarks>
    public void OnResetAsserted(Cycle cycle) => registers.OnResetAsserted(cycle);

    /// <inheritdoc />
    public void OnResetReleased(Cycle cycle)
    {
    }

    /// <summary>
    /// Sets the observer for decoded sectors, mounts, ejects, and committed writes.
    /// </summary>
    /// <param name="observer">
    /// The observer, or <see langword="null"/> to leave the read path a null check.
    /// </param>
    /// <remarks>
    /// The data-field parser calls the observer only after a checksum-valid decode, and
    /// only when this reference is non-null. The call passes integers and allocates nothing.
    /// </remarks>
    public void SetDecodedReadObserver(IDecodedDiskRead? observer) => decodedReads = observer;

    /// <inheritdoc />
    public void Mount(int driveIndex, I525Media media, string? imagePath = null)
        => this.Mount(driveIndex, media, imagePath, afterApplied: null);

    /// <summary>
    /// Mounts media and runs <paramref name="afterApplied"/> after the deferred swap has
    /// dropped any previous disk and installed <paramref name="media"/>. The callback runs
    /// on the machine thread, including when the motor is on and the swap waits one cycle.
    /// </summary>
    /// <param name="driveIndex">The zero-based drive index.</param>
    /// <param name="media">The medium to mount.</param>
    /// <param name="imagePath">Optional path surfaced by <see cref="GetDriveSnapshot"/>.</param>
    /// <param name="afterApplied">
    /// Work that must not run until the previous media has been dropped, or <see langword="null"/>.
    /// </param>
    public void Mount(int driveIndex, I525Media media, string? imagePath, Action? afterApplied)
        => this.Mount(driveIndex, media, imagePath, afterApplied, afterRejected: null);

    /// <summary>
    /// Mounts media and runs <paramref name="afterApplied"/> after the deferred swap has
    /// dropped any previous disk and installed <paramref name="media"/>. The callback runs
    /// on the machine thread, including when the motor is on and the swap waits one cycle.
    /// <paramref name="afterRejected"/> runs when a deferred apply cannot keep the current disk flushed.
    /// </summary>
    /// <param name="driveIndex">The zero-based drive index.</param>
    /// <param name="media">The medium to mount.</param>
    /// <param name="imagePath">Optional path surfaced by <see cref="GetDriveSnapshot"/>.</param>
    /// <param name="afterApplied">
    /// Work that must not run until the previous media has been dropped, or <see langword="null"/>.
    /// </param>
    /// <param name="afterRejected">
    /// Work that runs once when the deferred mount is rejected, or <see langword="null"/>.
    /// </param>
    public void Mount(int driveIndex, I525Media media, string? imagePath, Action? afterApplied, Action? afterRejected)
    {
        ValidateDriveIndex(driveIndex);
        ArgumentNullException.ThrowIfNull(media);

        // Re-insert over an existing mount implies an eject of the current disk first
        // (the operator-facing equivalent of physically swapping the diskette). FR-R2:
        // the implicit eject must flush the current disk; if that flush fails, reject
        // the mount and leave the prior disk untouched so the operator can react.
        var existingDrive = drives[driveIndex];
        if (existingDrive.Media is not null)
        {
            try
            {
                existingDrive.FlushOrThrow();
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
            {
                logger.Warning(
                    ex,
                    "DiskII (slot {Slot}): implicit eject of drive {Drive} for re-insert rejected — flush of currently mounted disk failed.",
                    SlotNumber,
                    driveIndex + 1);
                throw new InvalidOperationException(
                    $"Cannot mount over existing disk in drive {driveIndex + 1}: flush of currently mounted disk failed: {ex.Message}",
                    ex);
            }

            // Flush succeeded — physically eject the existing disk so the drive is
            // empty before the new mount is applied (immediately or deferred).
            // The registry callback stays on ApplyMount so the previous file is closed
            // only after this eject has flushed.
            OnMachineThread(() => ApplyEject(driveIndex));
        }

        // FR-R1: defer the actual swap to the next scheduler turn so the controller
        // never observes a half-mounted drive mid-byte. The half-byte hazard only
        // exists while the controller is actively transferring (motor on with a wired
        // scheduler); in any other state we apply the mount immediately so it is
        // observable without requiring a scheduler tick. This matters before the
        // machine has booted (the scheduler is wired but not running) — otherwise the
        // pre-boot insert would be queued behind a tick that never fires before the
        // boot path samples drive 1, and the machine would fall back to the diskless
        // Applesoft prompt instead of booting from the inserted image.
        //
        // The motor check and the scheduling run on the machine thread (see OnMachineThread),
        // so a mount from the host never races the CPU or the scheduler.
        OnMachineThread(() =>
        {
            if (evtContext is null || !registers.IsMotorOn)
            {
                ApplyMount(driveIndex, media, imagePath, afterApplied, afterRejected);
                return;
            }

            evtContext.Scheduler.ScheduleAfter(
                Cycle.One,
                ScheduledEventKind.DeferredWork,
                priority: 0,
                callback: _ => ApplyMount(driveIndex, media, imagePath, afterApplied, afterRejected),
                tag: this);
        });
    }

    /// <inheritdoc />
    public bool Eject(int driveIndex) => this.Eject(driveIndex, afterApplied: null);

    /// <summary>
    /// Unmounts one drive and runs <paramref name="afterApplied"/> after the deferred eject
    /// has flushed and dropped the media. The callback runs on the machine thread, including
    /// when the motor is on and the eject is scheduled one cycle later.
    /// </summary>
    /// <param name="driveIndex">The zero-based drive index.</param>
    /// <param name="afterApplied">
    /// Work that must not run until the drive has released its media, or <see langword="null"/>.
    /// </param>
    /// <returns>
    /// <see langword="false"/> when the drive is empty, the probe flush fails, or an inline eject is cancelled and the disk stays mounted.
    /// </returns>
    public bool Eject(int driveIndex, Action? afterApplied)
    {
        ValidateDriveIndex(driveIndex);
        var drive = drives[driveIndex];
        if (drive.Media is null)
        {
            return false;
        }

        // FR-R2: flush first; if flush fails, reject the eject. We do a *probe*
        // flush here so callers immediately learn that the eject was refused, but
        // the authoritative flush happens inside the deferred callback so any
        // writes the CPU performs in the gap between Eject() and ApplyEject (the
        // FR-R1 "no half-state mid-byte" window) are also persisted.
        try
        {
            drive.FlushOrThrow();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            logger.Warning(ex, "DiskII (slot {Slot}): eject of drive {Drive} rejected — flush failed.", SlotNumber, driveIndex + 1);
            return false;
        }

        var ejected = true;
        OnMachineThread(() =>
        {
            if (evtContext is null || !registers.IsMotorOn)
            {
                ejected = ApplyEject(driveIndex, afterApplied);
                return;
            }

            evtContext.Scheduler.ScheduleAfter(
                Cycle.One,
                ScheduledEventKind.DeferredWork,
                priority: 0,
                callback: _ => ApplyEject(driveIndex, afterApplied),
                tag: this);
        });
        return ejected;
    }

    /// <inheritdoc />
    public void Flush(int driveIndex)
    {
        ValidateDriveIndex(driveIndex);

        // Power-off and `disk flush` must see I/O and authorization failures directly.
        // Best-effort paths (motor-off, reset) call Drive525.Flush and log instead.
        drives[driveIndex].FlushOrThrow();
    }

    /// <inheritdoc />
    public DriveSnapshot GetDriveSnapshot(int driveIndex)
    {
        ValidateDriveIndex(driveIndex);
        var drive = drives[driveIndex];
        var selected = registers.SelectedDriveIndex;
        return new DriveSnapshot(
            Selected: driveIndex == selected,
            MotorOn: registers.IsMotorOn && driveIndex == selected,
            PhaseLatch: drive.PhaseLines,
            QuarterTrack: drive.QuarterTrack,
            WriteProtect: drive.Sense,
            HasMedia: drive.Media is not null,
            MountedImagePath: drive.ImagePath,
            Geometry: drive.Media?.Geometry,
            UnflushedChanges: drive.IsTrackDirty,
            MotorOffPending: registers.IsMotorOffPending && driveIndex == selected);
    }

    /// <inheritdoc />
    public I525Media? GetMedia(int driveIndex)
    {
        ValidateDriveIndex(driveIndex);
        return drives[driveIndex].Media;
    }

    /// <inheritdoc />
    public void InvalidateTrackCache(int driveIndex)
    {
        ValidateDriveIndex(driveIndex);
        var drive = drives[driveIndex];

        // A failed write leaves the track dirty; the cache is dropped only after a successful flush.
        drive.InvalidateTrackCache();
        if (driveIndex == registers.SelectedDriveIndex)
        {
            registers.InvalidateByteReady();
        }
    }

    /// <inheritdoc />
    public DiskActivitySnapshot GetActivitySnapshot()
    {
        var perDrive = new DiskDriveActivity[DriveCountValue];
        for (var i = 0; i < DriveCountValue; i++)
        {
            var d = drives[i];
            perDrive[i] = new DiskDriveActivity(
                ObservedAddressFields: d.ObservedAddressFields,
                ObservedAddressFieldChecksumErrors: d.ObservedAddressFieldChecksumErrors,
                LastObservedVolume: d.HasObservedAddressField ? d.LastObservedVolume : null,
                LastObservedTrack: d.HasObservedAddressField ? d.LastObservedTrack : null,
                LastObservedSector: d.HasObservedAddressField ? d.LastObservedSector : null,
                LastObservedChecksum: d.HasObservedAddressField ? d.LastObservedChecksum : null,
                LastObservedChecksumValid: d.HasObservedAddressField ? d.LastObservedChecksumValid : null,
                BytesServedOnCurrentTrack: d.BytesServedOnCurrentTrack,
                ObservedDataPrologues: d.ObservedDataPrologues,
                ObservedDataFieldDecodeSuccesses: d.ObservedDataFieldDecodeSuccesses,
                ObservedDataFieldChecksumErrors: d.ObservedDataFieldChecksumErrors,
                ObservedDataFieldDecodeErrors: d.ObservedDataFieldDecodeErrors,
                ObservedDataFieldEpilogueMismatches: d.ObservedDataFieldEpilogueMismatches,
                LastDataPrologueGapBytes: d.HasMeasuredDataPrologueGap ? d.LastDataPrologueGapBytes : null,
                MinDataPrologueGapBytes: d.HasMeasuredDataPrologueGap ? d.MinDataPrologueGapBytes : null,
                MaxDataPrologueGapBytes: d.HasMeasuredDataPrologueGap ? d.MaxDataPrologueGapBytes : null);
        }

        var counts = registers.LatchCounts;
        return new DiskActivitySnapshot(
            dataReadCount: counts.DataReadCount,
            freshByteCount: counts.FreshByteCount,
            settleSuppressedReadCount: counts.SettleSuppressedReadCount,
            staleByteCount: counts.StaleByteCount,
            dataWriteCount: counts.DataWriteCount,
            phasePulseCount: counts.PhasePulseCount,
            phaseNoOpCount: counts.PhaseNoOpCount,
            trackChangeCount: counts.TrackChangeCount,
            motorOnCount: counts.MotorOnCount,
            motorOffCount: counts.MotorOffCount,
            driveSelectCount: counts.DriveSelectCount,
            cacheLoadCount: counts.CacheLoadCount,
            cacheFlushCount: counts.CacheFlushCount,
            motorOffPending: registers.IsMotorOffPending,
            drives: perDrive,
            writeTrackUndecodedSectorCount: writeTrackUndecodedSectorCount);
    }

    private static void ValidateDriveIndex(int driveIndex)
    {
        if ((uint)driveIndex >= DriveCountValue)
        {
            throw new ArgumentOutOfRangeException(nameof(driveIndex), driveIndex, $"Drive index must be 0..{DriveCountValue - 1}.");
        }
    }

    /// <summary>
    /// Feeds a freshly clocked nibble into the per-drive stream parser. Maintains a
    /// sliding three-byte window matching both the GCR address-field prologue
    /// (<c>$D5 $AA $96</c>) and the GCR data-field prologue (<c>$D5 $AA $AD</c>).
    /// </summary>
    /// <param name="drive">The drive whose stream is being observed.</param>
    /// <param name="value">The fresh byte being served to the CPU.</param>
    /// <remarks>
    /// <para>
    /// On an address-prologue hit the next eight bytes are decoded as 4-and-4
    /// volume / track / sector / checksum; on a data-prologue hit the next 345 bytes
    /// (343 data + 2 epilogue) are captured, run through the 6-and-2 XOR-chain
    /// decode using <see cref="GcrEncoder.GetReadTable"/>, and classified as
    /// success / decode-error (bad 6-and-2 nibble) / checksum-error (non-zero XOR
    /// residual) / epilogue-mismatch (bytes after the 343 weren't <c>$DE $AA</c>).
    /// The bytes between an address-field decode and the next data prologue are
    /// recorded as a paired gap so the <c>diskmon</c> surface can show whether
    /// the data prologue lands inside RWTS's ~60-byte scan window.
    /// </para>
    /// <para>
    /// Parses what the CPU actually sees, not what is on disk: if the byte-ready
    /// timing model serves duplicate or skipped bytes, the parser sees that too,
    /// which is exactly what makes this signal useful for diagnosing seek / settle
    /// bugs where the byte stream the CPU consumes differs from the encoded image.
    /// </para>
    /// </remarks>
    private void ObserveStreamByte(Drive525 drive, byte value)
    {
        // Shift the 3-byte sliding window forward.
        drive.SlidingW2 = drive.SlidingW1;
        drive.SlidingW1 = drive.SlidingW0;
        drive.SlidingW0 = value;

        // If we are tracking the gap to the next data prologue, count this fresh byte.
        if (drive.DataPrologueGapActive)
        {
            // Cap at int.MaxValue so the counter never wraps; any sane gap is < 10000.
            if (drive.DataPrologueGapBytes < int.MaxValue)
            {
                drive.DataPrologueGapBytes++;
            }
        }

        if (drive.AddressParseStage > 0)
        {
            // Collecting 8 bytes after $D5 $AA $96.
            drive.AddressParseBuffer[drive.AddressParseStage - 1] = value;
            drive.AddressParseStage++;
            if (drive.AddressParseStage > 8)
            {
                // 4-and-4 decode: each pair (hi, lo) of nibbles encodes one byte as
                // ((hi << 1) | 1) & lo. Bytes are vol, trk, sec, chk in that order.
                var buf = drive.AddressParseBuffer;
                var vol = (byte)(((buf[0] << 1) | 1) & buf[1]);
                var trk = (byte)(((buf[2] << 1) | 1) & buf[3]);
                var sec = (byte)(((buf[4] << 1) | 1) & buf[5]);
                var chk = (byte)(((buf[6] << 1) | 1) & buf[7]);
                drive.LastObservedVolume = vol;
                drive.LastObservedTrack = trk;
                drive.LastObservedSector = sec;
                drive.LastObservedChecksum = chk;
                var expected = (byte)(vol ^ trk ^ sec);
                drive.LastObservedChecksumValid = expected == chk;
                drive.HasObservedAddressField = true;
                drive.ObservedAddressFields++;
                if (!drive.LastObservedChecksumValid)
                {
                    drive.ObservedAddressFieldChecksumErrors++;
                }

                drive.AddressParseStage = 0;

                if (logger.IsEnabled(LogEventLevel.Verbose))
                {
                    logger.Verbose(
                        "DiskII (slot {Slot}): drive {Drive} qt={QuarterTrack} address field vol=${Volume:X2} trk=${Track:X2} sec=${Sector:X2} chk=${Checksum:X2} ({ChecksumStatus}).",
                        SlotNumber,
                        registers.SelectedDriveIndex + 1,
                        drive.QuarterTrack,
                        vol,
                        trk,
                        sec,
                        chk,
                        drive.LastObservedChecksumValid ? "ok" : "BAD");
                }

                // Start a fresh gap measurement: bytes from here to the next data
                // prologue. Reset any in-flight data-field parse — RWTS only honours
                // the data field that follows the most recent address field.
                drive.DataPrologueGapActive = true;
                drive.DataPrologueGapBytes = 0;
                drive.DataParseStage = 0;
            }

            return;
        }

        if (drive.DataParseStage > 0)
        {
            // Collecting 345 bytes after $D5 $AA $AD: 343 encoded nibbles + 2 epilogue.
            drive.DataParseBuffer[drive.DataParseStage - 1] = value;
            drive.DataParseStage++;
            if (drive.DataParseStage > DataFieldCaptureLength)
            {
                FinaliseDataField(drive);
                drive.DataParseStage = 0;
            }

            return;
        }

        if (drive.SlidingW2 == 0xD5 && drive.SlidingW1 == 0xAA)
        {
            if (drive.SlidingW0 == 0x96)
            {
                drive.AddressParseStage = 1;
            }
            else if (drive.SlidingW0 == 0xAD)
            {
                drive.ObservedDataPrologues++;
                if (drive.DataPrologueGapActive)
                {
                    var gap = drive.DataPrologueGapBytes;

                    // The gap counter started incrementing on the byte after the
                    // 8th 4-and-4 address byte and includes the trailing $DE $AA
                    // $EB address-field epilogue (3 bytes), the inter-field gap
                    // proper, and the leading $D5 $AA $AD data prologue (3 bytes)
                    // itself. Subtract 6 so the reported gap equals the bytes
                    // RWTS would actually scan past after the address field's
                    // epilogue (the standard track layout puts the data prologue
                    // exactly 5 bytes after the address epilogue; RWTS's scan
                    // window is ~60 bytes, so any gap > ~50 here is a smoking gun
                    // for the encoder laying fields outside the scan window).
                    var paired = gap > 6 ? gap - 6 : 0;
                    drive.LastDataPrologueGapBytes = paired;
                    if (!drive.HasMeasuredDataPrologueGap || paired < drive.MinDataPrologueGapBytes)
                    {
                        drive.MinDataPrologueGapBytes = paired;
                    }

                    if (!drive.HasMeasuredDataPrologueGap || paired > drive.MaxDataPrologueGapBytes)
                    {
                        drive.MaxDataPrologueGapBytes = paired;
                    }

                    drive.HasMeasuredDataPrologueGap = true;
                    drive.DataPrologueGapActive = false;
                }

                drive.DataParseStage = 1;
            }
        }
    }

    /// <summary>
    /// Runs the GCR 6-and-2 XOR-chain decode on the 343 nibbles captured after a
    /// <c>$D5 $AA $AD</c> data prologue, validates the trailing two-byte epilogue,
    /// and updates the per-drive data-field counters accordingly.
    /// </summary>
    /// <param name="drive">The drive whose captured data field should be decoded.</param>
    private void FinaliseDataField(Drive525 drive)
    {
        var buf = drive.DataParseBuffer;

        // First decode all 343 nibbles via the inverse 6-and-2 read table. Any byte
        // that isn't a valid 6-and-2 nibble (read table returns 0xFF) means RWTS
        // would have rejected the field outright.
        var readTable = ReadTable;
        for (var i = 0; i < 343; i++)
        {
            if (readTable[buf[i]] == 0xFF)
            {
                drive.ObservedDataFieldDecodeErrors++;
                if (logger.IsEnabled(LogEventLevel.Verbose))
                {
                    logger.Verbose(
                        "DiskII (slot {Slot}): drive {Drive} qt={QuarterTrack} data field after vol=${Volume:X2} trk=${Track:X2} sec=${Sector:X2} → DECODE-ERROR (invalid nibble ${BadNibble:X2} at offset {Offset}).",
                        SlotNumber,
                        registers.SelectedDriveIndex + 1,
                        drive.QuarterTrack,
                        drive.LastObservedVolume,
                        drive.LastObservedTrack,
                        drive.LastObservedSector,
                        buf[i],
                        i);
                }

                return;
            }
        }

        // XOR-chain decode: each nibble's 6-bit value is XOR'd with a running
        // accumulator; the chain's final residual must be zero for the checksum to
        // verify.
        byte last = 0;
        for (var i = 0; i < 343; i++)
        {
            last ^= readTable[buf[i]];
        }

        var checksumValid = last == 0;
        var epilogueValid = buf[343] == 0xDE && buf[344] == 0xAA;

        if (checksumValid)
        {
            drive.ObservedDataFieldDecodeSuccesses++;
            if (decodedReads is not null)
            {
                decodedReads.OnDecodedSector(SlotNumber, registers.SelectedDriveIndex, drive.LastObservedTrack, drive.LastObservedSector);
            }
        }
        else
        {
            drive.ObservedDataFieldChecksumErrors++;
        }

        if (!epilogueValid)
        {
            drive.ObservedDataFieldEpilogueMismatches++;
        }

        if (logger.IsEnabled(LogEventLevel.Verbose))
        {
            string outcome = checksumValid
                ? (epilogueValid ? "ok" : "ok (epilogue-mismatch)")
                : (epilogueValid ? "CHECKSUM-ERROR" : "CHECKSUM-ERROR + epilogue-mismatch");

            logger.Verbose(
                "DiskII (slot {Slot}): drive {Drive} qt={QuarterTrack} data field after vol=${Volume:X2} trk=${Track:X2} sec=${Sector:X2} → {Outcome} (epilogue ${EpilogueByte0:X2} ${EpilogueByte1:X2}).",
                SlotNumber,
                registers.SelectedDriveIndex + 1,
                drive.QuarterTrack,
                drive.LastObservedVolume,
                drive.LastObservedTrack,
                drive.LastObservedSector,
                outcome,
                buf[343],
                buf[344]);
        }
    }

    /// <summary>
    /// Runs <paramref name="action"/> on the owning machine's thread: inline when the caller is
    /// already there or the machine is quiescent, otherwise at the next instruction boundary.
    /// Without a machine dispatcher (for example a bare test context) it runs inline.
    /// </summary>
    /// <param name="action">The controller-state mutation to perform.</param>
    private void OnMachineThread(Action action)
    {
        if (evtContext is IMachineDispatcher dispatcher)
        {
            dispatcher.Post(action);
        }
        else
        {
            action();
        }
    }

    private void ApplyMount(int driveIndex, I525Media media, string? imagePath, Action? afterApplied = null, Action? afterRejected = null)
    {
        var drive = drives[driveIndex];

        // FR-R3: hot-swap resets per-drive state so the next sector read starts cleanly.
        // A storage error keeps the current disk, skips the volume-change notice, and
        // reports the rejection so the host can dispose the unused replacement image.
        try
        {
            drive.FlushOrThrow();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            logger.Warning(
                ex,
                "DiskII (slot {Slot}): mount of drive {Drive} rejected — flush of currently mounted disk failed.",
                SlotNumber,
                driveIndex + 1);
            afterRejected?.Invoke();
            return;
        }

        drive.ResetTransientState();
        drive.Media = media;
        drive.ImagePath = imagePath;

        // Reset byte-ready gating: the new disk's spin position has no relation
        // to what was recorded for the previous disk or drive session.
        if (driveIndex == registers.SelectedDriveIndex)
        {
            registers.InvalidateByteReady();
        }

        // FR-R4: insertion during an active motor cycle resets the settling timer.
        if (registers.IsMotorOn && driveIndex == registers.SelectedDriveIndex && evtContext is not null)
        {
            drive.SettleUntil = evtContext.Now + (Cycle)(ulong)motorSettleCycles;
            drive.LastUpdateCycle = evtContext.Now;
        }

        NotifyVolumeChanged(driveIndex);
        afterApplied?.Invoke();
    }

    private void NotifyVolumeChanged(int driveIndex)
    {
        if (decodedReads is not null)
        {
            decodedReads.OnVolumeChanged(SlotNumber, driveIndex);
        }
    }

    private void NotifyVolumeWritten(int driveIndex)
    {
        if (decodedReads is not null)
        {
            decodedReads.OnVolumeWritten(SlotNumber, driveIndex);
        }
    }

    private void ReportUndecodedTrackSectors(int driveIndex, int track, IReadOnlyList<int> sectors)
    {
        var sectorList = string.Join(", ", sectors);
        writeTrackUndecodedSectorCount += sectors.Count;
        logger.Warning(
            "DiskII (slot {Slot}): dirty-track flush on drive {Drive}, track {Track} decoded fewer sectors; undecoded physical sector(s): {Sectors}.",
            SlotNumber,
            driveIndex + 1,
            track,
            sectorList);
    }

    private bool ApplyEject(int driveIndex, Action? afterApplied = null)
    {
        var drive = drives[driveIndex];

        // Re-flush in case the CPU dirtied the cached track between Eject() and
        // this deferred callback (FR-R1/FR-R2 — no half-state mid-byte means we
        // also can't drop a freshly written nibble at the swap point). A storage
        // error cancels the eject so the disk and its dirty track stay mounted.
        // ObjectDisposedException derives from InvalidOperationException.
        try
        {
            drive.FlushOrThrow();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            logger.Warning(
                ex,
                "DiskII (slot {Slot}): eject of drive {Drive} cancelled; the disk remains mounted.",
                SlotNumber,
                driveIndex + 1);
            return false;
        }

        drive.ResetTransientState();
        drive.Media = null;
        drive.ImagePath = null;

        // Reset byte-ready gating for the now-empty drive.
        if (driveIndex == registers.SelectedDriveIndex)
        {
            registers.InvalidateByteReady();
        }

        NotifyVolumeChanged(driveIndex);
        afterApplied?.Invoke();
        return true;
    }
}