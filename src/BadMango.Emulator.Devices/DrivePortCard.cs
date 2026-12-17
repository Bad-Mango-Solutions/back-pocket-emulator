// <copyright file="DrivePortCard.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Text.Json;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Cpu;
using BadMango.Emulator.Core.Drives;
using BadMango.Emulator.Core.Interfaces;
using BadMango.Emulator.Core.Interfaces.Cpu;
using BadMango.Emulator.Storage;
using BadMango.Emulator.Storage.FileSystems;
using BadMango.Emulator.Storage.Formats;
using BadMango.Emulator.Storage.Gcr;
using BadMango.Emulator.Storage.Media;

using Serilog;
using Serilog.Events;

/// <summary>
/// DrivePort slot card that routes SmartPort calls to block units and $C0nX soft switches to IWM 5.25" drives.
/// </summary>
[DeviceType("driveport")]
public sealed class DrivePortCard : ISlotCard, IBlockDeviceController, IResetReceiver, IDisposable, IProfileStorageCardWithTrackMedia, IProfileIdentified, IBootableStorageSurface, IStorageController
{
    private const byte BootEntryOffset = 0x10;
    private const byte ProdosEntryOffset = 0x80;
    private const byte SmartPortEntryOffset = 0x83;
    private const byte DiskSectorEntryOffset = 0x5C;
    private const Addr DecodeTableBase = 0x0356;
    private const Addr BufferPointerLowAddress = 0x0026;
    private const Addr BufferPointerHighAddress = 0x0027;
    private const Addr SlotIndexAddress = 0x002B;
    private const Addr ScratchAddress = 0x003C;
    private const Addr SectorAddress = 0x003D;
    private const Addr HeaderTrackAddress = 0x0040;
    private const Addr TrackAddress = 0x0041;
    private const Addr RwtsVectorAddress = 0x03D9;
    private const Addr RwtsVectorLimit = 0xD000;
    private const Addr BootBlockAddress = 0x0800;
    private const Addr BootEntryAddress = 0x0801;
    private const Addr ScanGiveUpAddress = 0xFABA;
    private const int BootPageSize = 256;
    private const int MaxFloppyUnits = UnitTable.MaximumFloppyDrives;
    private static readonly byte[] RwtsEnterWts =
    [
        0x08, 0x78, 0x20, 0x00, 0xBD, 0xB0, 0x03,
        0x28, 0x18, 0x60, 0x28, 0x38, 0x60,
    ];

    private readonly SlotIOHandlers handlers = new();
    private readonly ILogger logger;
    private readonly BlockTimingOptions timing;
    private readonly BlockDeviceRuntime runtime;
    private readonly IwmRegisterBlock iwm;
    private readonly byte[] decodedTrack = new byte[SectorSkew.SectorsPerTrack * GcrEncoder.BytesPerSector];
    private readonly byte[] sectorTransfer = new byte[GcrEncoder.BytesPerSector];
    private readonly Drive525[] floppyDrives = new Drive525[MaxFloppyUnits];
    private readonly Dictionary<int, FloppyRuntimeState> floppyRuntimeStates = [];
    private readonly BlockPrFailureGuard prFailureGuard = new();
    private UnitTable unitTable;
    private byte[] nibbleTrack = [];
    private DiskIIBootRom? bootRom;
    private IEventContext? eventContext;
    private IBusTarget? romRegion;
    private string? profileId;
    private int slotNumber;
    private bool trapsRegistered;
    private bool rwtsRecognitionTrapsRegistered;
    private bool rwtsRecognitionTrapsOwned;
    private bool rwtsProbeRegistered;
    private bool rwtsProbeOwned;
    private bool rwtsEntryOwned;
    private Addr? rwtsEntryAddress;
    private TrapInfo? shadowedRwtsTrap;
    private TrapInfo? rwtsSessionObserver;
    private bool rwtsUnregisterWatching;
    private bool suppressRwtsUnregister;
    private bool? lastRwtsCallValid;
    private bool disposed;
    private bool pendingScanBootArmed;
    private int? pendingScanBootProfileUnit;
    private int? activeFloppyScanBootProfileUnit;

    /// <summary>
    /// Initializes a new instance of the <see cref="DrivePortCard"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="maxUnits">The maximum 1-based unit number (1..127). The default is 8.</param>
    public DrivePortCard(ILogger logger, int maxUnits = BlockDeviceRuntime.DefaultMaxUnits)
        : this(new BlockTimingOptions(), logger, maxUnits)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="DrivePortCard"/> class.
    /// </summary>
    /// <param name="timing">The runtime timing options.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="maxUnits">The maximum 1-based unit number (1..127). The default is 8.</param>
    public DrivePortCard(BlockTimingOptions timing, ILogger logger, int maxUnits = BlockDeviceRuntime.DefaultMaxUnits)
    {
        ArgumentNullException.ThrowIfNull(timing);
        ArgumentNullException.ThrowIfNull(logger);
        this.logger = logger.ForContext<DrivePortCard>();
        this.timing = timing;
        runtime = new BlockDeviceRuntime(timing, this.logger, maxUnits);
        unitTable = UnitTable.Create([], maxUnits);
        iwm = new IwmRegisterBlock(this.logger);
        iwm.AttachToIoPage(handlers);
        for (int driveIndex = 0; driveIndex < MaxFloppyUnits; driveIndex++)
        {
            floppyDrives[driveIndex] = new Drive525(driveIndex, this.logger, static _ => { }, static (_, _, _) => { });
        }
    }

    /// <inheritdoc />
    public string Name => "DrivePort";

    /// <inheritdoc />
    public string DeviceType => "DrivePort";

    /// <inheritdoc />
    public PeripheralKind Kind => PeripheralKind.SlotCard;

    /// <inheritdoc />
    public int SlotNumber
    {
        get => slotNumber;
        set
        {
            slotNumber = value;
            runtime.Slot = value;
            RegenerateFirmwareRom();
            RegisterTrapsIfReady();
            DriveControllerRegistry.Sync(eventContext, this, slotNumber, profileId);
        }
    }

    /// <inheritdoc />
    public string? ProfileId
    {
        get => profileId;
        set
        {
            profileId = value;
            DriveControllerRegistry.Sync(eventContext, this, slotNumber, profileId);
        }
    }

    /// <inheritdoc />
    public SlotIOHandlers? IOHandlers => handlers;

    /// <inheritdoc />
    public IBusTarget? ROMRegion => romRegion;

    /// <inheritdoc />
    public IBusTarget? ExpansionROMRegion => null;

    /// <inheritdoc />
    public int UnitCount => runtime.UnitCount;

    /// <summary>
    /// Gets the maximum 1-based unit number supported by this card.
    /// </summary>
    public int MaxUnits => runtime.MaxUnits;

    /// <inheritdoc />
    public int HighestConfiguredUnit => runtime.HighestConfiguredUnit;

    /// <inheritdoc />
    public bool ExposesSmartPort => true;

    /// <summary>
    /// Gets the number of SmartPort-visible units configured on the block side.
    /// </summary>
    public int DriveCount => runtime.HighestConfiguredUnit;

    /// <summary>
    /// Gets the number of configured 5.25" units attached to the IWM path.
    /// </summary>
    public int FloppyDriveCount => unitTable.FloppyDriveCount;

    /// <summary>
    /// Gets the currently selected IWM drive index.
    /// </summary>
    public int SelectedFloppyDriveIndex => iwm.SelectedDriveIndex;

    /// <inheritdoc />
    public UnitTable UnitTable => unitTable;

    /// <summary>
    /// Gets whether the most recent recognized RWTS entry passed the IOB and DCT check.
    /// </summary>
    /// <value>
    /// <see langword="true"/> when the call matched a sector-offered drive,
    /// <see langword="false"/> when the check declined it, or <see langword="null"/>
    /// until a recognized entry is fetched. Servicing the call is a later issue.
    /// </value>
    internal bool? LastRwtsCallValid => lastRwtsCallValid;

    /// <summary>
    /// Creates a driveport card from profile configuration.
    /// </summary>
    /// <param name="cardConfig">The card configuration object.</param>
    /// <param name="logger">The logger.</param>
    /// <returns>The configured card.</returns>
    public static DrivePortCard FromProfileConfig(JsonElement? cardConfig, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        return new DrivePortCard(ParseTimingOptions(cardConfig), logger, ParseMaximumUnits(cardConfig));
    }

    /// <summary>
    /// Loads an optional user-supplied 256-byte Disk II P5A boot ROM.
    /// </summary>
    /// <param name="bootRomBytes">The user-supplied P5A boot ROM bytes.</param>
    /// <remarks>
    /// <para>
    /// The P5A image is an optional Disk II-faithful override for software that depends on
    /// exact Disk II ROM bytes, such as copy-protected titles. The clean-room image remains
    /// the default when no image is loaded.
    /// </para>
    /// <para>
    /// The image replaces the whole clean-room slot page, so the slot presents as a plain
    /// Disk II. The ProDOS and SmartPort entries and ID bytes are gone, and block / SmartPort
    /// units are not reachable from guest software while it is loaded. The host traps at
    /// <c>$Cn80</c> and <c>$Cn83</c> remain registered, but nothing in the guest calls them.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="bootRomBytes"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when the P5A image is not exactly 256 bytes.</exception>
    public void LoadBootRom(byte[] bootRomBytes)
    {
        ArgumentNullException.ThrowIfNull(bootRomBytes);
        bootRom = new DiskIIBootRom(bootRomBytes);
        romRegion = bootRom;
        UpdateRwtsRecognitionTraps();
    }

    /// <inheritdoc />
    public void AddUnit(DriveDeclaration declaration, IBlockMedia? media, string? imagePath)
        => AddUnit(declaration, media, trackMedia: null, mediaFormat: null, imagePath);

    /// <summary>
    /// Adds or replaces one configured unit with optional block and track views.
    /// </summary>
    /// <param name="declaration">The drive declaration.</param>
    /// <param name="blockMedia">The block media, if any.</param>
    /// <param name="trackMedia">The 5.25&quot; track media, if any.</param>
    /// <param name="imagePath">The mounted image path, if any.</param>
    public void AddUnit(DriveDeclaration declaration, IBlockMedia? blockMedia, I525Media? trackMedia, string? imagePath)
        => AddUnit(declaration, blockMedia, trackMedia, mediaFormat: null, imagePath);

    /// <inheritdoc />
    public void AddUnit(DriveDeclaration declaration, IBlockMedia? blockMedia, I525Media? trackMedia, MediaFormat? mediaFormat, string? imagePath)
    {
        ArgumentNullException.ThrowIfNull(declaration);
        if (declaration.Kind == VolumeKind.Floppy525)
        {
            AddFloppyUnit(declaration, blockMedia, trackMedia, mediaFormat, imagePath);
            return;
        }

        if (trackMedia is not null)
        {
            throw new ArgumentException("Only floppy525 units accept 5.25\" track media.", nameof(trackMedia));
        }

        AddSmartPortUnit(declaration, blockMedia, imagePath);
    }

    /// <inheritdoc />
    public void Mount(int unitIndex, IBlockMedia media, string? imagePath, bool removable)
    {
        runtime.ValidateMount(unitIndex, media);
        Post(() =>
        {
            runtime.Mount(unitIndex, media, imagePath, removable);
            RegenerateFirmwareRomIfMachineOff();
        });
    }

    /// <inheritdoc />
    public bool Eject(int unitIndex, EjectKind kind)
    {
        bool eligible = runtime.ProbeEject(unitIndex, kind);
        if (!eligible)
        {
            return false;
        }

        Post(() => runtime.FinishEject(unitIndex, kind, flushAgain: kind != EjectKind.Force));
        return true;
    }

    /// <inheritdoc />
    public void Flush(int unitIndex) => runtime.Flush(unitIndex);

    /// <inheritdoc />
    public BlockUnitSnapshot GetUnit(int unitIndex) => runtime.GetUnit(unitIndex);

    /// <inheritdoc />
    public BlockBootUnit GetBootUnit(int unitIndex)
    {
        BlockUnitSnapshot unit = GetUnit(unitIndex);
        return new BlockBootUnit(unit.HasMedia, unit.Kind);
    }

    /// <inheritdoc />
    public bool TryGetBootUnit(int unit, out BlockBootUnit bootUnit)
    {
        if (!runtime.TryGetUnit(unit, out BlockUnitSnapshot snapshot))
        {
            bootUnit = default;
            return false;
        }

        bootUnit = new BlockBootUnit(snapshot.HasMedia, snapshot.Kind);
        return true;
    }

    /// <inheritdoc />
    public void SetPendingBootUnit(int unit) => runtime.SetPendingBootUnit(unit);

    /// <inheritdoc />
    public void ClearPendingBootUnit() => runtime.ClearPendingBootUnit();

    /// <inheritdoc />
    public IBlockMedia? GetMedia(int unitIndex) => runtime.GetMedia(unitIndex);

    /// <summary>
    /// Attempts to map a SmartPort unit number to its profile unit id.
    /// </summary>
    /// <param name="smartPortUnit">The 1-based SmartPort unit number.</param>
    /// <param name="profileUnit">The mapped profile unit id when found.</param>
    /// <returns><see langword="true"/> when the mapping exists.</returns>
    public bool TryGetProfileUnitForSmartPortUnit(int smartPortUnit, out int profileUnit)
    {
        if (unitTable.TryGetBySmartPortNumber(smartPortUnit, out UnitDescriptor? descriptor))
        {
            profileUnit = descriptor.ProfileUnit;
            return true;
        }

        profileUnit = 0;
        return false;
    }

    /// <summary>
    /// Attempts to map a profile unit id to its SmartPort unit number.
    /// </summary>
    /// <param name="profileUnit">The profile unit id.</param>
    /// <param name="smartPortUnit">The mapped 1-based SmartPort unit number when found.</param>
    /// <returns><see langword="true"/> when the mapping exists for a non-<c>floppy525</c> unit.</returns>
    public bool TryGetSmartPortUnitForProfileUnit(int profileUnit, out int smartPortUnit)
    {
        if (unitTable.TryGetByProfileUnit(profileUnit, out UnitDescriptor? descriptor)
            && descriptor.SmartPortNumber is int mapped)
        {
            smartPortUnit = mapped;
            return true;
        }

        smartPortUnit = 0;
        return false;
    }

    /// <summary>
    /// Gets every configured profile unit id on this card.
    /// </summary>
    /// <returns>The profile unit ids in ascending numeric order.</returns>
    public IReadOnlyList<int> GetProfileUnits()
    {
        int[] profileUnits = new int[unitTable.Count];
        for (int index = 0; index < unitTable.Count; index++)
        {
            profileUnits[index] = unitTable[index].ProfileUnit;
        }

        Array.Sort(profileUnits);
        return profileUnits;
    }

    /// <inheritdoc />
    public IReadOnlyList<BootableUnit> GetBootCandidates()
    {
        var candidates = new List<BootableUnit>(unitTable.Count);
        foreach (UnitDescriptor descriptor in unitTable)
        {
            if (descriptor.Kind == VolumeKind.Floppy525)
            {
                if (!TryGetFloppyDriveSnapshotForProfileUnit(descriptor.ProfileUnit, out _, out DriveSnapshot drive))
                {
                    continue;
                }

                if (descriptor.SmartPortNumber is not int)
                {
                    candidates.Add(new BootableUnit(descriptor.ProfileUnit, drive.HasMedia, VolumeKind.Floppy525, BootAccessPath.Nibble));
                    continue;
                }

                if (!TryGetBlockUnitForProfileUnit(descriptor.ProfileUnit, out _, out BlockUnitSnapshot block))
                {
                    candidates.Add(new BootableUnit(descriptor.ProfileUnit, drive.HasMedia, VolumeKind.Floppy525, BootAccessPath.Nibble));
                    continue;
                }

                bool hasBlockMedia = block.HasMedia;
                bool hasNibbleMedia = drive.HasMedia;
                BootAccessPath access = hasBlockMedia ? BootAccessPath.Block : BootAccessPath.Nibble;
                candidates.Add(new BootableUnit(descriptor.ProfileUnit, hasBlockMedia || hasNibbleMedia, VolumeKind.Floppy525, access));
                continue;
            }

            if (TryGetBlockUnitForProfileUnit(descriptor.ProfileUnit, out _, out BlockUnitSnapshot unit))
            {
                candidates.Add(new BootableUnit(descriptor.ProfileUnit, unit.HasMedia, unit.Kind, BootAccessPath.Block));
            }
        }

        return candidates;
    }

    /// <inheritdoc />
    public void SetPendingBootCandidate(int? unit)
    {
        if (unit.HasValue && !unitTable.TryGetByProfileUnit(unit.Value, out _))
        {
            throw new ArgumentOutOfRangeException(nameof(unit), unit.Value, "The profile unit is not configured on this DrivePort card.");
        }

        pendingScanBootArmed = true;
        pendingScanBootProfileUnit = unit;
        activeFloppyScanBootProfileUnit = null;
    }

    /// <inheritdoc />
    public void ClearPendingBootCandidate()
    {
        pendingScanBootArmed = false;
        pendingScanBootProfileUnit = null;
        activeFloppyScanBootProfileUnit = null;
        runtime.ClearPendingBootUnit();
    }

    /// <summary>
    /// Attempts to map a profile unit id to its floppy drive index.
    /// </summary>
    /// <param name="profileUnit">The profile unit id.</param>
    /// <param name="driveIndex">The mapped zero-based floppy drive index when found.</param>
    /// <returns><see langword="true"/> when the mapping exists for a <c>floppy525</c> unit.</returns>
    public bool TryGetFloppyDriveIndexForProfileUnit(int profileUnit, out int driveIndex)
    {
        if (unitTable.TryGetByProfileUnit(profileUnit, out UnitDescriptor? descriptor)
            && descriptor.FloppyDriveIndex is int mapped)
        {
            driveIndex = mapped;
            return true;
        }

        driveIndex = 0;
        return false;
    }

    /// <summary>
    /// Attempts to map a floppy drive index to its profile unit id.
    /// </summary>
    /// <param name="driveIndex">Zero-based floppy drive index.</param>
    /// <param name="profileUnit">The mapped profile unit id when found.</param>
    /// <returns><see langword="true"/> when the drive index is configured.</returns>
    public bool TryGetProfileUnitForFloppyDriveIndex(int driveIndex, out int profileUnit)
    {
        if (unitTable.TryGetByFloppyDriveIndex(driveIndex, out UnitDescriptor? descriptor))
        {
            profileUnit = descriptor.ProfileUnit;
            return true;
        }

        profileUnit = 0;
        return false;
    }

    /// <summary>
    /// Attempts to read the block-unit snapshot for one profile unit.
    /// </summary>
    /// <param name="profileUnit">The profile unit id.</param>
    /// <param name="smartPortUnit">The mapped 1-based SmartPort unit number.</param>
    /// <param name="snapshot">The current block-unit snapshot when found.</param>
    /// <returns><see langword="true"/> when the profile unit maps to the block side.</returns>
    public bool TryGetBlockUnitForProfileUnit(int profileUnit, out int smartPortUnit, out BlockUnitSnapshot snapshot)
    {
        if (!TryGetSmartPortUnitForProfileUnit(profileUnit, out smartPortUnit))
        {
            snapshot = default;
            return false;
        }

        snapshot = runtime.GetUnit(smartPortUnit - 1);
        return true;
    }

    /// <summary>
    /// Gets the current floppy-drive snapshot for one profile unit.
    /// </summary>
    /// <param name="profileUnit">The profile unit id.</param>
    /// <param name="driveIndex">The mapped zero-based floppy drive index.</param>
    /// <param name="snapshot">The current drive snapshot when found.</param>
    /// <returns><see langword="true"/> when the profile unit maps to the floppy side.</returns>
    public bool TryGetFloppyDriveSnapshotForProfileUnit(int profileUnit, out int driveIndex, out DriveSnapshot snapshot)
    {
        if (!TryGetFloppyDriveIndexForProfileUnit(profileUnit, out driveIndex))
        {
            snapshot = default;
            return false;
        }

        Drive525 drive = floppyDrives[driveIndex];
        bool selected = iwm.SelectedDriveIndex == driveIndex;
        bool motorOn = selected && iwm.IsMotorOn;
        bool motorOffPending = selected && iwm.IsMotorOffPending;
        I525Media? media = drive.Media;
        snapshot = new DriveSnapshot(
            Selected: selected,
            MotorOn: motorOn,
            PhaseLatch: drive.PhaseLines,
            QuarterTrack: drive.QuarterTrack,
            WriteProtect: media?.IsReadOnly == true,
            HasMedia: media is not null,
            MountedImagePath: drive.ImagePath,
            Geometry: media?.Geometry,
            UnflushedChanges: drive.IsTrackDirty,
            MotorOffPending: motorOffPending);
        return true;
    }

    /// <summary>
    /// Attempts to read the current runtime mode for a DrivePort <c>floppy525</c> profile unit.
    /// </summary>
    /// <param name="profileUnit">The profile unit id.</param>
    /// <param name="mode">The active runtime mode when found.</param>
    /// <returns><see langword="true"/> when the profile unit is a configured <c>floppy525</c> unit.</returns>
    public bool TryGetFloppyProfileUnitMode(int profileUnit, out Floppy525Mode mode)
    {
        if (TryGetFloppyRuntimeState(profileUnit, out FloppyRuntimeState? state) && state is not null)
        {
            mode = state.ActiveMode;
            return true;
        }

        mode = default;
        return false;
    }

    /// <summary>
    /// Attempts to read the offered and active runtime modes for a DrivePort <c>floppy525</c> profile unit.
    /// </summary>
    /// <param name="profileUnit">The profile unit id.</param>
    /// <param name="offeredMode">The mode offered by the mounted media.</param>
    /// <param name="activeMode">The mode currently routed by the card.</param>
    /// <returns><see langword="true"/> when the profile unit is configured.</returns>
    public bool TryGetFloppyProfileUnitModes(int profileUnit, out Floppy525Mode offeredMode, out Floppy525Mode activeMode)
    {
        if (TryGetFloppyRuntimeState(profileUnit, out FloppyRuntimeState? state) && state is not null)
        {
            offeredMode = state.OfferedMode;
            activeMode = state.ActiveMode;
            return true;
        }

        offeredMode = default;
        activeMode = default;
        return false;
    }

    /// <summary>
    /// Attempts to read one host-layer busy reason for a DrivePort <c>floppy525</c> profile unit.
    /// </summary>
    /// <param name="profileUnit">The profile unit id.</param>
    /// <param name="reason">A user-facing busy reason when the unit is busy.</param>
    /// <returns><see langword="true"/> when the profile unit is busy.</returns>
    public bool TryGetFloppyProfileUnitBusyReason(int profileUnit, out string? reason)
    {
        reason = null;
        if (!TryGetFloppyRuntimeState(profileUnit, out FloppyRuntimeState? state))
        {
            return false;
        }

        if (state is null)
        {
            return false;
        }

        if (state.ActiveMode is Floppy525Mode.Nibble or Floppy525Mode.Sector)
        {
            if (!TryGetFloppyDriveSnapshotForProfileUnit(profileUnit, out _, out DriveSnapshot snapshot))
            {
                return false;
            }

            if (snapshot.MotorOn)
            {
                reason = "motor is on";
                return true;
            }

            if (snapshot.UnflushedChanges)
            {
                reason = "current track has unsaved writes";
                return true;
            }

            if (state.SectorCommandInFlight)
            {
                reason = "a sector command is in flight";
                return true;
            }

            if (state.SectorWritePending)
            {
                reason = "sector writes are unflushed";
                return true;
            }

            return false;
        }

        if (!TryGetSmartPortUnitForProfileUnit(profileUnit, out int smartPortUnit))
        {
            return false;
        }

        if (runtime.IsBusy)
        {
            reason = "a SmartPort command is in flight";
            return true;
        }

        if (runtime.HasPendingWrite(smartPortUnit - 1))
        {
            reason = "block writes are unflushed";
            return true;
        }

        return false;
    }

    /// <summary>
    /// Sets the runtime mode for one DrivePort <c>floppy525</c> profile unit.
    /// </summary>
    /// <param name="profileUnit">The profile unit id.</param>
    /// <param name="mode">The requested runtime mode.</param>
    /// <param name="force">
    /// <see langword="true"/> to flush a busy unit and then switch.
    /// <see langword="false"/> to reject the switch while the unit is busy.
    /// </param>
    /// <returns>The resolved active mode after the switch.</returns>
    /// <remarks>
    /// Profile-unit lookup, mode resolution, and block-mount validation finish before this
    /// method returns. A failure leaves the unit as it was. Drive and SmartPort routing run
    /// on the machine thread.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="profileUnit"/> is not a configured floppy unit.</exception>
    /// <exception cref="ArgumentException">Thrown when block mode rejects the mounted block media.</exception>
    /// <exception cref="InvalidOperationException">Thrown when the requested mode cannot be applied, or the unit is busy and <paramref name="force"/> is <see langword="false"/>.</exception>
    public Floppy525Mode SetFloppyProfileUnitMode(int profileUnit, Floppy525Mode mode, bool force = false)
    {
        EnsureFloppyHostReady(profileUnit, "mode switch", force);
        FloppyRuntimeState state = GetFloppyRuntimeState(profileUnit);
        return ApplyFloppyRouting(
            profileUnit,
            state,
            requestedMode: mode,
            trackMedia: state.TrackMedia,
            blockMedia: state.BlockMedia,
            mediaFormat: state.MediaFormat,
            imagePath: state.ImagePath,
            markDiskSwitched: true,
            reinsertFlush: false);
    }

    /// <summary>
    /// Mounts a 5.25" medium on the profile unit that routes through the IWM side.
    /// </summary>
    /// <param name="profileUnit">The profile unit id.</param>
    /// <param name="media">The 5.25" medium to mount.</param>
    /// <param name="imagePath">The mounted image path, or <see langword="null"/>.</param>
    /// <remarks>
    /// Re-insert over a mounted disk flushes that disk before the swap is posted, matching
    /// <see cref="DiskIIController.Mount(int, I525Media, string?)"/>. Unflushed trapped sector
    /// writes are flushed with the same rejection: a failed write-back leaves the current disk
    /// in place. The posted swap flushes the nibble side again, best-effort, so a write that
    /// lands after the probe is not dropped. That second flush logs a warning
    /// (<c>deferred re-insert flush</c>, <c>Data may be lost</c>) and continues when it fails.
    /// <see cref="Drive525.Flush"/> is not used: it logs and drops the failure, and a queued
    /// swap cannot throw that failure back to the caller.
    /// </remarks>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="media"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="profileUnit"/> is not a configured floppy unit.</exception>
    /// <exception cref="ArgumentException">Thrown when block mode rejects the mounted block media.</exception>
    /// <exception cref="InvalidOperationException">The mounted disk could not be flushed, so the new medium was not installed.</exception>
    public void MountFloppyProfileUnit(int profileUnit, I525Media media, string? imagePath)
        => MountFloppyProfileUnit(profileUnit, media, media as IBlockMedia, mediaFormat: null, imagePath);

    /// <summary>
    /// Mounts one 5.25" medium with optional block and format views on one DrivePort profile unit.
    /// </summary>
    /// <param name="profileUnit">The profile unit id.</param>
    /// <param name="trackMedia">The 5.25" track media to mount.</param>
    /// <param name="blockMedia">The block view for the same medium, if available.</param>
    /// <param name="mediaFormat">The mounted media format descriptor, if available.</param>
    /// <param name="imagePath">The mounted image path, or <see langword="null"/>.</param>
    /// <remarks>
    /// Profile-unit lookup, mode resolution, and block-mount validation finish before this
    /// method returns. A failure leaves the current disk in place. See
    /// <see cref="MountFloppyProfileUnit(int, I525Media, string?)"/> for the re-insert flush.
    /// </remarks>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="trackMedia"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="profileUnit"/> is not a configured floppy unit.</exception>
    /// <exception cref="ArgumentException">Thrown when block mode rejects the mounted block media.</exception>
    /// <exception cref="InvalidOperationException">The mounted disk could not be flushed, or the media cannot be routed in the current mode.</exception>
    public void MountFloppyProfileUnit(int profileUnit, I525Media trackMedia, IBlockMedia? blockMedia, MediaFormat? mediaFormat, string? imagePath)
    {
        ArgumentNullException.ThrowIfNull(trackMedia);
        int driveIndex = RequireFloppyDriveIndex(profileUnit);
        Drive525 mounted = floppyDrives[driveIndex];
        if (mounted.Media is not null)
        {
            try
            {
                mounted.FlushOrThrow();
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
            {
                logger.Warning(
                    ex,
                    "DrivePort (slot {Slot}): implicit eject of floppy525 unit {Unit} for re-insert rejected. Flush of the mounted disk failed.",
                    slotNumber,
                    profileUnit);
                throw new InvalidOperationException(
                    $"Cannot mount over existing disk in drive {profileUnit}: flush of currently mounted disk failed: {ex.Message}",
                    ex);
            }
        }

        FloppyRuntimeState state = GetFloppyRuntimeState(profileUnit);
        try
        {
            CommitPendingSectorWrites(state);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            logger.Warning(
                ex,
                "DrivePort (slot {Slot}): implicit eject of floppy525 unit {Unit} for re-insert rejected. Flush of the mounted sector image failed.",
                slotNumber,
                profileUnit);
            throw new InvalidOperationException(
                $"Cannot mount over existing disk in drive {profileUnit}: flush of currently mounted disk failed: {ex.Message}",
                ex);
        }

        ApplyFloppyRouting(
            profileUnit,
            state,
            requestedMode: null,
            trackMedia,
            blockMedia: blockMedia ?? trackMedia as IBlockMedia,
            mediaFormat,
            imagePath,
            markDiskSwitched: false,
            reinsertFlush: true);
    }

    /// <summary>
    /// Flushes one profile unit on the IWM side.
    /// </summary>
    /// <param name="profileUnit">The profile unit id.</param>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="profileUnit"/> is not a configured floppy unit.</exception>
    /// <exception cref="InvalidOperationException">The medium rejected the write.</exception>
    /// <exception cref="ArgumentException">The medium rejected the track address or buffer.</exception>
    /// <exception cref="IOException">The backing store failed.</exception>
    /// <exception cref="UnauthorizedAccessException">The host denied the write.</exception>
    public void FlushFloppyProfileUnit(int profileUnit)
    {
        int driveIndex = RequireFloppyDriveIndex(profileUnit);
        iwm.Flush(driveIndex);
        CommitPendingSectorWrites(GetFloppyRuntimeState(profileUnit));
    }

    /// <summary>
    /// Ejects one profile unit on the IWM side.
    /// </summary>
    /// <param name="profileUnit">The profile unit id.</param>
    /// <returns>
    /// <see langword="true"/> when the eject was accepted. A failed sector-image or nibble
    /// flush returns <see langword="false"/> and leaves the image mounted.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="profileUnit"/> is not a configured floppy unit.</exception>
    /// <remarks>
    /// Pending sector writes are flushed before the mechanism unmounts. A successful eject
    /// drops the runtime sector image, track media, cached volume, and unflushed-write flag
    /// so a later RWTS call is not serviced against the ejected disk.
    /// </remarks>
    public bool EjectFloppyProfileUnit(int profileUnit)
    {
        int driveIndex = RequireFloppyDriveIndex(profileUnit);
        FloppyRuntimeState state = GetFloppyRuntimeState(profileUnit);
        try
        {
            CommitPendingSectorWrites(state);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            logger.Warning(
                ex,
                "DrivePort (slot {Slot}): eject of floppy525 unit {Unit} rejected. Sector image flush failed.",
                slotNumber,
                profileUnit);
            return false;
        }

        if (!iwm.Eject(driveIndex))
        {
            return false;
        }

        ClearEjectedFloppyImage(state);

        // While the machine is off the empty bay must drop Disk II identity immediately.
        // A powered machine keeps the live page until the next power transition.
        RegenerateFirmwareRomIfMachineOff();
        return true;
    }

    /// <inheritdoc />
    public void Mount(int profileUnit, DiskImageOpenResult openResult, string resolvedPath)
        => Mount(profileUnit, openResult, resolvedPath, StorageMountOptions.Normal);

    /// <inheritdoc />
    public void Mount(int profileUnit, DiskImageOpenResult openResult, string resolvedPath, StorageMountOptions options)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(profileUnit, UnitTable.MinimumProfileUnit);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(profileUnit, MaxUnits);
        ArgumentNullException.ThrowIfNull(openResult);
        ArgumentException.ThrowIfNullOrWhiteSpace(resolvedPath);
        if (!unitTable.TryGetByProfileUnit(profileUnit, out UnitDescriptor? descriptor))
        {
            throw new ArgumentOutOfRangeException(nameof(profileUnit), profileUnit, $"Drive {profileUnit} is not configured.");
        }

        IBlockMedia? blockMedia = openResult switch
        {
            Image525AndBlockResult both => both.BlockMedia,
            ImageBlockResult blockOnly => blockOnly.Media,
            _ => null,
        };
        if (descriptor.Kind == VolumeKind.Floppy525)
        {
            EnsureFloppyHostReady(profileUnit, "insert", options.Force);
            I525Media? trackMedia = openResult switch
            {
                Image525AndBlockResult both => both.TrackMedia,
                Image525Result trackOnly => trackOnly.Media,
                _ => null,
            };
            if (trackMedia is null)
            {
                throw new InvalidOperationException(
                    $"Image '{resolvedPath}' has no 5.25\" track view (format: {openResult.Format}); cannot mount on drive {profileUnit} (floppy525).");
            }

            MountFloppyProfileUnit(profileUnit, trackMedia, blockMedia, openResult.MediaFormat, resolvedPath);
            return;
        }

        if (descriptor.SmartPortNumber is not int smartPortUnit)
        {
            throw new InvalidOperationException($"Drive {profileUnit} is not configured.");
        }

        BlockUnitSnapshot unit = runtime.GetUnit(smartPortUnit - 1);
        if (!unit.Removable)
        {
            throw new InvalidOperationException($"Drive {profileUnit} is not removable (kind: {unit.Kind}).");
        }

        if (blockMedia is null)
        {
            throw new InvalidOperationException(
                $"Image '{resolvedPath}' has no block view (format: {openResult.Format}); cannot mount on drive {profileUnit} ({unit.Kind}).");
        }

        if (BlockDriveMediaSizes.HasCompatibilityList(unit.Kind.ToString())
            && !BlockDriveMediaSizes.IsAllowed(unit.Kind.ToString(), blockMedia.BlockCount))
        {
            throw new InvalidOperationException(
                "Mount rejected: " + BlockDriveMediaSizes.FormatMountRejection("Drive", profileUnit, unit.Kind.ToString(), blockMedia.BlockCount));
        }

        if (unit.HasMedia)
        {
            Flush(smartPortUnit - 1);
        }

        Mount(smartPortUnit - 1, blockMedia, resolvedPath, removable: true);
    }

    /// <inheritdoc />
    public StorageEjectReceipt Eject(int profileUnit, StorageEjectOptions options)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(profileUnit, UnitTable.MinimumProfileUnit);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(profileUnit, MaxUnits);
        if (!unitTable.TryGetByProfileUnit(profileUnit, out UnitDescriptor? descriptor))
        {
            throw new ArgumentOutOfRangeException(nameof(profileUnit), profileUnit, $"Drive {profileUnit} is not configured.");
        }

        if (descriptor.Kind == VolumeKind.Floppy525)
        {
            EnsureFloppyHostReady(profileUnit, "eject", options.Kind == StorageEjectKind.Force);
            if (!IsFloppyBlockRouted(profileUnit))
            {
                bool ejected = EjectFloppyProfileUnit(profileUnit);
                if (ejected)
                {
                    return StorageEjectReceipt.Completed;
                }

                _ = TryGetFloppyDriveSnapshotForProfileUnit(profileUnit, out _, out DriveSnapshot snapshot);
                throw snapshot.HasMedia
                    ? new InvalidOperationException($"Eject of drive {profileUnit} rejected: flush failed (image remains mounted).")
                    : new InvalidOperationException($"Drive {profileUnit} is already empty.");
            }
        }

        if (descriptor.SmartPortNumber is not int smartPortUnit)
        {
            throw new InvalidOperationException($"Drive {profileUnit} is not configured.");
        }

        BlockUnitSnapshot unit = runtime.GetUnit(smartPortUnit - 1);
        if (!unit.Removable)
        {
            throw new InvalidOperationException($"Drive {profileUnit} is not removable (kind: {unit.Kind}).");
        }

        if (!unit.HasMedia)
        {
            throw new InvalidOperationException($"Drive {profileUnit} is already empty.");
        }

        EjectKind kind = options.Kind == StorageEjectKind.Force ? EjectKind.Force : EjectKind.Soft;
        bool blockEjected = Eject(smartPortUnit - 1, kind);
        if (!blockEjected)
        {
            throw new InvalidOperationException($"Eject of drive {profileUnit} rejected.");
        }

        return StorageEjectReceipt.Completed;
    }

    /// <inheritdoc />
    void IStorageController.Flush(int profileUnit)
    {
        if (TryGetFloppyDriveIndexForProfileUnit(profileUnit, out _))
        {
            FlushFloppyHostUnit(profileUnit);
            return;
        }

        if (!TryGetSmartPortUnitForProfileUnit(profileUnit, out int smartPortUnit))
        {
            throw new ArgumentOutOfRangeException(nameof(profileUnit), profileUnit, $"Drive {profileUnit} is not configured.");
        }

        runtime.Flush(smartPortUnit - 1);
    }

    /// <inheritdoc />
    public StorageUnitSnapshot GetUnitSnapshot(int profileUnit)
    {
        if (!unitTable.TryGetByProfileUnit(profileUnit, out UnitDescriptor? descriptor))
        {
            throw new ArgumentOutOfRangeException(nameof(profileUnit), profileUnit, $"Drive {profileUnit} is not configured.");
        }

        if (descriptor.Kind == VolumeKind.Floppy525)
        {
            if (IsFloppyBlockRouted(profileUnit) && descriptor.SmartPortNumber is int blockSmartPortUnit)
            {
                BlockUnitSnapshot blockUnit = runtime.GetUnit(blockSmartPortUnit - 1);
                bool knownModes = TryGetFloppyProfileUnitModes(profileUnit, out Floppy525Mode blockOffered, out Floppy525Mode blockActive);
                Floppy525Mode offered = knownModes ? blockOffered : Floppy525Mode.Block;
                Floppy525Mode active = knownModes ? blockActive : Floppy525Mode.Block;
                return new StorageUnitSnapshot(
                    Kind: VolumeKind.Floppy525,
                    Removable: true,
                    HasMedia: blockUnit.HasMedia,
                    WriteProtect: blockUnit.WriteProtect,
                    MountedImagePath: blockUnit.ImagePath,
                    Geometry: null,
                    BlockCount: blockUnit.HasMedia ? blockUnit.BlockCount : null,
                    Selected: false,
                    MotorOn: false,
                    PhaseLatch: 0,
                    QuarterTrack: 0,
                    MotorOffPending: false,
                    SmartPortUnit: descriptor.SmartPortNumber,
                    Mode: descriptor.Mode,
                    OfferedMode: offered,
                    ActiveMode: active,
                    RwtsEntryAddress: offered == Floppy525Mode.Sector ? rwtsEntryAddress : null);
            }

            _ = TryGetFloppyDriveSnapshotForProfileUnit(profileUnit, out _, out DriveSnapshot snapshot);
            TryGetFloppyProfileUnitModes(profileUnit, out Floppy525Mode offeredMode, out Floppy525Mode activeMode);
            return new StorageUnitSnapshot(
                Kind: VolumeKind.Floppy525,
                Removable: true,
                HasMedia: snapshot.HasMedia,
                WriteProtect: snapshot.WriteProtect,
                MountedImagePath: snapshot.MountedImagePath,
                Geometry: snapshot.Geometry,
                BlockCount: null,
                Selected: snapshot.Selected,
                MotorOn: snapshot.MotorOn,
                PhaseLatch: (byte)snapshot.PhaseLatch,
                QuarterTrack: snapshot.QuarterTrack,
                MotorOffPending: snapshot.MotorOffPending,
                SmartPortUnit: descriptor.SmartPortNumber,
                Mode: descriptor.Mode,
                OfferedMode: offeredMode,
                ActiveMode: activeMode,
                RwtsEntryAddress: offeredMode == Floppy525Mode.Sector ? rwtsEntryAddress : null);
        }

        if (descriptor.SmartPortNumber is not int smartPortUnit)
        {
            throw new InvalidOperationException($"Drive {profileUnit} is not configured.");
        }

        BlockUnitSnapshot unit = runtime.GetUnit(smartPortUnit - 1);
        return new StorageUnitSnapshot(
            Kind: unit.Kind,
            Removable: unit.Removable,
            HasMedia: unit.HasMedia,
            WriteProtect: unit.WriteProtect,
            MountedImagePath: unit.ImagePath,
            Geometry: null,
            BlockCount: unit.HasMedia ? unit.BlockCount : null,
            Selected: false,
            MotorOn: false,
            PhaseLatch: 0,
            QuarterTrack: 0,
            MotorOffPending: false,
            SmartPortUnit: descriptor.Kind == VolumeKind.Floppy525 ? null : smartPortUnit);
    }

    /// <inheritdoc />
    public bool TryGetTrackAccess(int profileUnit, [NotNullWhen(true)] out StorageTrackAccess? trackAccess)
    {
        trackAccess = null;
        if (!TryGetFloppyDriveSnapshotForProfileUnit(profileUnit, out int driveIndex, out DriveSnapshot snapshot))
        {
            return false;
        }

        I525Media? media = GetFloppyMedia(driveIndex);
        if (media is null)
        {
            return false;
        }

        trackAccess = new StorageTrackAccess(media, snapshot);
        return true;
    }

    /// <summary>
    /// Gets the mounted 5.25" media for one IWM drive.
    /// </summary>
    /// <param name="driveIndex">Zero-based drive index (0 or 1).</param>
    /// <returns>The mounted 5.25" media, or <see langword="null"/> when empty.</returns>
    public I525Media? GetFloppyMedia(int driveIndex)
    {
        if ((uint)driveIndex >= MaxFloppyUnits)
        {
            throw new ArgumentOutOfRangeException(nameof(driveIndex), "Drive index must be 0 or 1.");
        }

        return floppyDrives[driveIndex].Media;
    }

    /// <inheritdoc />
    public void Initialize(IEventContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        eventContext = context;
        iwm.BindClock(context);
        RegisterTrapsIfReady();
        UpdateRwtsRecognitionTraps();
        DriveControllerRegistry.Sync(eventContext, this, slotNumber, profileId);
    }

    /// <inheritdoc />
    public void Reset()
    {
        runtime.ClearBusyFlag();
        runtime.ClearPendingBootUnit();
        pendingScanBootArmed = false;
        pendingScanBootProfileUnit = null;
        activeFloppyScanBootProfileUnit = null;
        iwm.Reset();

        // Power-on drops the PR# reboot window. Soft RESET leaves it: the reboot
        // this guard just allowed has to stay inside the window.
        prFailureGuard.Clear();

        // Mount and eject while powered leave the live page alone. Power-off and
        // power-on both call Reset, so the next cold transition matches the media
        // that is mounted now. A user P5A image stays in place.
        RegenerateFirmwareRom();
    }

    /// <inheritdoc />
    public void OnResetAsserted(Cycle cycle)
    {
        runtime.ClearBusyFlag();
        runtime.ClearPendingBootUnit();
        pendingScanBootArmed = false;
        pendingScanBootProfileUnit = null;
        activeFloppyScanBootProfileUnit = null;
        iwm.OnResetAsserted(cycle);
        DisarmRwtsEntry();
    }

    /// <inheritdoc />
    public void OnResetReleased(Cycle cycle)
    {
        runtime.ClearBusyFlag();
        runtime.ClearPendingBootUnit();
        pendingScanBootArmed = false;
        pendingScanBootProfileUnit = null;
        activeFloppyScanBootProfileUnit = null;
        TryArmRwts(cpu: null);
    }

    /// <inheritdoc />
    public void OnExpansionROMSelected()
    {
    }

    /// <inheritdoc />
    public void OnExpansionROMDeselected()
    {
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        foreach (var failure in runtime.FlushAndDisposeRamUnits())
        {
            logger.Warning(
                failure.Error,
                "Failed to flush RAM save image for unit {Unit} while disposing DrivePort card in slot {Slot}.",
                failure.Unit,
                slotNumber);
        }

        for (int driveIndex = 0; driveIndex < MaxFloppyUnits; driveIndex++)
        {
            try
            {
                iwm.Flush(driveIndex);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                logger.Warning(
                    ex,
                    "Failed to flush DrivePort 5.25\" drive {Drive} in slot {Slot} during dispose.",
                    driveIndex + 1,
                    slotNumber);
            }
        }

        iwm.BindClock(null);
        DetachRwtsUnregisterWatch();
        DriveControllerRegistry.Detach(eventContext, this);
        RemoveRwtsRecognitionTraps();
        trapsRegistered = false;
        eventContext = null;
    }

    /// <summary>
    /// Chains a guest-OS session observer onto the armed RWTS entry without replacing it.
    /// </summary>
    /// <param name="context">The machine that owns the drive registry.</param>
    /// <param name="address">The recognized entry address.</param>
    /// <param name="handler">The observe-only session handler.</param>
    /// <param name="name">The session trap name.</param>
    /// <param name="scope">The scope the observer would have used on its own.</param>
    /// <returns><see langword="true"/> when the card that owns the entry accepted the observer.</returns>
    internal static bool TryChainSessionObserver(
        IEventContext? context,
        Addr address,
        TrapHandler handler,
        string name,
        TrapScope scope)
    {
        ArgumentNullException.ThrowIfNull(handler);
        ArgumentNullException.ThrowIfNull(name);
        if (context?.GetComponent<IDriveControllerRegistry>() is not IDriveControllerRegistry controllers)
        {
            return false;
        }

        foreach (DriveControllerBinding binding in controllers.Bindings)
        {
            if (binding.Host is not DrivePortCard card
                || !card.rwtsEntryOwned
                || card.rwtsEntryAddress != address)
            {
                continue;
            }

            card.rwtsSessionObserver = new TrapInfo(
                address,
                name,
                TrapCategory.OperatingSystem,
                TrapOperation.Call,
                handler,
                "Guest OS session trap.",
                true,
                null,
                scope);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Drops a chained session observer so disarming the monitor leaves the RWTS entry in place.
    /// </summary>
    /// <param name="context">The machine that owns the drive registry.</param>
    /// <param name="address">The entry address the observer was chained at.</param>
    /// <param name="handler">The same delegate passed to <see cref="TryChainSessionObserver"/>.</param>
    /// <returns><see langword="true"/> when an owning card released that handler.</returns>
    internal static bool TryReleaseSessionObserver(IEventContext? context, Addr address, TrapHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        if (context?.GetComponent<IDriveControllerRegistry>() is not IDriveControllerRegistry controllers)
        {
            return false;
        }

        bool released = false;
        foreach (DriveControllerBinding binding in controllers.Bindings)
        {
            if (binding.Host is not DrivePortCard card)
            {
                continue;
            }

            if (card.rwtsSessionObserver is TrapInfo observer
                && observer.Address == address
                && observer.Handler == handler)
            {
                card.rwtsSessionObserver = null;
                released = true;
            }

            if (card.shadowedRwtsTrap is TrapInfo shadow
                && shadow.Address == address
                && shadow.Handler == handler)
            {
                card.shadowedRwtsTrap = null;
                released = true;
            }
        }

        return released;
    }

    /// <summary>
    /// Gets the 5.25" mechanism for a configured drive index.
    /// </summary>
    /// <param name="driveIndex">Zero for drive 1, one for drive 2.</param>
    /// <returns>The mechanism.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="driveIndex"/> is outside 0 or 1.</exception>
    internal Drive525 GetFloppyDrive(int driveIndex)
    {
        if ((uint)driveIndex >= MaxFloppyUnits)
        {
            throw new ArgumentOutOfRangeException(nameof(driveIndex), "Drive index must be 0 or 1.");
        }

        return floppyDrives[driveIndex];
    }

    private static TrapResult GiveUpScan()
        => TrapResult.SuccessWithRedirect(new Cycle(3), ScanGiveUpAddress);

    private static bool IsValidRwtsVtoc(ReadOnlySpan<byte> sector, DiskGeometry geometry)
        => Dos33Layout.IsVtoc(sector, geometry.TrackCount, geometry.SectorsPerTrack);

    private static BlockTimingOptions ParseTimingOptions(JsonElement? cardConfig)
    {
        if (cardConfig is not { ValueKind: JsonValueKind.Object } config)
        {
            return new BlockTimingOptions();
        }

        BlockTimingMode mode = BlockTimingMode.Instant;
        if (config.TryGetProperty("timing", out JsonElement timingValue))
        {
            if (timingValue.ValueKind != JsonValueKind.String)
            {
                throw new InvalidOperationException("config.timing must be \"instant\" or \"approximate\".");
            }

            mode = timingValue.GetString()?.ToLowerInvariant() switch
            {
                "instant" => BlockTimingMode.Instant,
                "approximate" => BlockTimingMode.Approximate,
                _ => throw new InvalidOperationException("config.timing must be \"instant\" or \"approximate\"."),
            };
        }

        int cyclesPerBlock = 4096;
        if (config.TryGetProperty("cyclesPerBlock", out JsonElement cyclesValue))
        {
            if (mode != BlockTimingMode.Approximate)
            {
                throw new InvalidOperationException("config.cyclesPerBlock requires config.timing \"approximate\".");
            }

            if (cyclesValue.ValueKind != JsonValueKind.Number || !cyclesValue.TryGetInt32(out cyclesPerBlock) || cyclesPerBlock <= 0)
            {
                throw new InvalidOperationException("config.cyclesPerBlock must be a positive integer.");
            }
        }

        return new BlockTimingOptions(mode: mode, cyclesPerBlock: cyclesPerBlock);
    }

    private static int ParseMaximumUnits(JsonElement? cardConfig)
    {
        if (cardConfig is not { ValueKind: JsonValueKind.Object } config
            || !config.TryGetProperty("maxUnits", out JsonElement value))
        {
            return BlockDeviceRuntime.DefaultMaxUnits;
        }

        if (value.ValueKind != JsonValueKind.Number
            || !value.TryGetInt32(out int maximumUnits)
            || maximumUnits is < UnitTable.MinimumProfileUnit or > UnitTable.MaximumSupportedProfileUnit)
        {
            throw new InvalidOperationException(
                $"config.maxUnits must be an integer in the range {UnitTable.MinimumProfileUnit}..{UnitTable.MaximumSupportedProfileUnit}.");
        }

        return maximumUnits;
    }

    private void AddSmartPortUnit(DriveDeclaration declaration, IBlockMedia? blockMedia, string? imagePath)
    {
        if (declaration.Kind == VolumeKind.Floppy525)
        {
            throw new ArgumentException("floppy525 units cannot be routed through SmartPort.", nameof(declaration));
        }

        // Block and auto floppy525 units are numbered after every non-5.25" unit.
        // Remember() therefore increases their SmartPort numbers. Move the runtime
        // slots before the new unit occupies the index those floppies used to hold.
        Dictionary<int, int> previousFloppySmartPorts = CaptureFloppyBlockSmartPorts();
        UnitDescriptor descriptor = Remember(declaration);
        RelocateShiftedFloppyBlockUnits(previousFloppySmartPorts);
        if (descriptor.SmartPortNumber is not int smartPortUnit)
        {
            throw new InvalidOperationException($"Profile unit {declaration.Unit} has no SmartPort number.");
        }

        runtime.AddUnit(declaration with { Unit = smartPortUnit }, blockMedia, imagePath);
        RegenerateFirmwareRomIfMachineOff();
    }

    private Dictionary<int, int> CaptureFloppyBlockSmartPorts()
    {
        var smartPorts = new Dictionary<int, int>();
        foreach (UnitDescriptor descriptor in unitTable.Where(static candidate => candidate.Kind == VolumeKind.Floppy525 && candidate.SmartPortNumber.HasValue))
        {
            smartPorts.Add(descriptor.ProfileUnit, descriptor.SmartPortNumber.GetValueOrDefault());
        }

        return smartPorts;
    }

    private void RelocateShiftedFloppyBlockUnits(Dictionary<int, int> previousSmartPorts)
    {
        var moves = new List<(int From, int To)>();
        foreach ((int profileUnit, int previousSmartPort) in previousSmartPorts)
        {
            if (TryGetSmartPortUnitForProfileUnit(profileUnit, out int currentSmartPort)
                && currentSmartPort != previousSmartPort)
            {
                moves.Add((previousSmartPort, currentSmartPort));
            }
        }

        moves.Sort(static (left, right) => right.From.CompareTo(left.From));
        foreach ((int from, int to) in moves)
        {
            runtime.MoveConfiguredUnit(from, to);
        }
    }

    private void AddFloppyUnit(DriveDeclaration declaration, IBlockMedia? blockMedia, I525Media? trackMedia, MediaFormat? mediaFormat, string? imagePath)
    {
        if (trackMedia is null && blockMedia is I525Media blockTrackMedia)
        {
            trackMedia = blockTrackMedia;
        }

        int previousFloppyCount = unitTable.FloppyDriveCount;
        UnitDescriptor descriptor = Remember(declaration);
        if (descriptor.FloppyDriveIndex is not int driveIndex)
        {
            throw new InvalidOperationException($"Profile unit {declaration.Unit} has no 5.25\" drive index.");
        }

        if (unitTable.FloppyDriveCount != previousFloppyCount)
        {
            iwm.SupplyDrives(floppyDrives.Take(unitTable.FloppyDriveCount).ToArray());
        }

        Floppy525MountResolution mounted = Floppy525UnitPolicy.ResolveMountedMode(
            declaration,
            hasTrackView: trackMedia is not null,
            hasBlockView: blockMedia is not null,
            mediaFormat,
            trackMedia?.Geometry,
            p5aOverride: bootRom is not null,
            slot: slotNumber,
            cardType: DeviceType,
            imagePath);

        floppyRuntimeStates[declaration.Unit] = new FloppyRuntimeState(
            declaration.Mode,
            mounted.OfferedMode,
            mounted.ActiveMode,
            trackMedia,
            blockMedia,
            mediaFormat,
            imagePath);

        if (descriptor.SmartPortNumber is int smartPortUnit)
        {
            IBlockMedia? mountedBlockMedia = mounted.ActiveMode == Floppy525Mode.Block ? blockMedia : null;
            runtime.AddUnit(
                declaration with { Unit = smartPortUnit },
                mountedBlockMedia,
                mounted.ActiveMode == Floppy525Mode.Block ? imagePath : null);
            RegenerateFirmwareRomIfMachineOff();
        }

        FloppyRuntimeState state = floppyRuntimeStates[declaration.Unit];
        ApplyFloppyRouting(
            declaration.Unit,
            state,
            requestedMode: null,
            trackMedia: state.TrackMedia,
            blockMedia: state.BlockMedia,
            mediaFormat: state.MediaFormat,
            imagePath: state.ImagePath,
            markDiskSwitched: false,
            reinsertFlush: false);
    }

    private UnitDescriptor Remember(DriveDeclaration declaration)
    {
        unitTable = unitTable.WithDeclaration(declaration);
        if (!unitTable.TryGetByProfileUnit(declaration.Unit, out UnitDescriptor? descriptor))
        {
            throw new InvalidOperationException($"Profile unit {declaration.Unit} was not stored.");
        }

        return descriptor;
    }

    private int RequireFloppyDriveIndex(int profileUnit)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(profileUnit, 1);
        if (!TryGetFloppyDriveIndexForProfileUnit(profileUnit, out int driveIndex))
        {
            throw new ArgumentOutOfRangeException(
                nameof(profileUnit),
                profileUnit,
                "The profile unit is not a configured DrivePort floppy525 unit.");
        }

        return driveIndex;
    }

    private bool TryGetFloppyRuntimeState(int profileUnit, out FloppyRuntimeState? state)
    {
        if (!TryGetFloppyDriveIndexForProfileUnit(profileUnit, out _))
        {
            state = null;
            return false;
        }

        if (floppyRuntimeStates.TryGetValue(profileUnit, out state) && state is not null)
        {
            return true;
        }

        state = new FloppyRuntimeState(
            Floppy525Mode.Nibble,
            Floppy525Mode.Nibble,
            Floppy525Mode.Nibble,
            null,
            null,
            null,
            null);
        floppyRuntimeStates[profileUnit] = state;
        return true;
    }

    private FloppyRuntimeState GetFloppyRuntimeState(int profileUnit)
    {
        if (TryGetFloppyRuntimeState(profileUnit, out FloppyRuntimeState? state) && state is not null)
        {
            return state;
        }

        throw new ArgumentOutOfRangeException(
            nameof(profileUnit),
            profileUnit,
            "The profile unit is not a configured DrivePort floppy525 unit.");
    }

    private Floppy525MountResolution ResolveMountedMode(
        int profileUnit,
        Floppy525Mode requestedMode,
        I525Media? trackMedia,
        IBlockMedia? blockMedia,
        MediaFormat? mediaFormat,
        string? imagePath)
    {
        if (!unitTable.TryGetByProfileUnit(profileUnit, out UnitDescriptor? descriptor))
        {
            throw new ArgumentOutOfRangeException(
                nameof(profileUnit),
                profileUnit,
                "The profile unit is not configured on this DrivePort card.");
        }

        DriveDeclaration declaration = descriptor.Declaration with { Mode = requestedMode };
        Floppy525MountResolution resolved = Floppy525UnitPolicy.ResolveMountedMode(
            declaration,
            hasTrackView: trackMedia is not null,
            hasBlockView: blockMedia is not null,
            mediaFormat,
            trackMedia?.Geometry,
            p5aOverride: bootRom is not null,
            slot: slotNumber,
            cardType: DeviceType,
            imagePath);
        if (resolved.ActiveMode == Floppy525Mode.Block && descriptor.SmartPortNumber is not int)
        {
            throw new InvalidOperationException(
                $"Profile unit {profileUnit} cannot switch to mode 'block' because no SmartPort unit is reserved.");
        }

        return resolved;
    }

    private bool IsFloppyBlockRouted(int profileUnit)
        => TryGetFloppyProfileUnitMode(profileUnit, out Floppy525Mode mode) && mode == Floppy525Mode.Block;

    private void EnsureFloppyHostReady(int profileUnit, string operation, bool force)
    {
        if (!TryGetFloppyProfileUnitBusyReason(profileUnit, out string? reason) || string.IsNullOrWhiteSpace(reason))
        {
            return;
        }

        string op = char.ToUpperInvariant(operation[0]) + operation[1..];
        if (!force)
        {
            throw new InvalidOperationException($"{op} of drive {profileUnit} rejected: unit is busy ({reason}).");
        }

        try
        {
            FlushFloppyHostUnit(profileUnit);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException(
                $"{op} of drive {profileUnit} failed: forced flush failed ({ex.Message}).",
                ex);
        }
    }

    private void FlushFloppyHostUnit(int profileUnit)
    {
        if (IsFloppyBlockRouted(profileUnit))
        {
            if (!TryGetSmartPortUnitForProfileUnit(profileUnit, out int smartPortUnit))
            {
                throw new InvalidOperationException($"Drive {profileUnit} is not configured.");
            }

            runtime.Flush(smartPortUnit - 1);
            return;
        }

        FlushFloppyProfileUnit(profileUnit);
    }

    /// <summary>
    /// Writes pending trapped sector changes through to the backing store.
    /// </summary>
    /// <param name="state">The floppy unit whose sector image may be unflushed.</param>
    /// <exception cref="InvalidOperationException">The medium rejected the write.</exception>
    /// <exception cref="ArgumentException">The medium rejected the sector address or buffer.</exception>
    /// <exception cref="IOException">The backing store failed.</exception>
    /// <exception cref="UnauthorizedAccessException">The host denied the write.</exception>
    private void CommitPendingSectorWrites(FloppyRuntimeState state)
    {
        if (state.SectorWritePending && state.SectorImage is SectorImageMedia image)
        {
            image.Flush();
            state.SectorWritePending = false;
        }
    }

    /// <summary>
    /// Drops the mounted image from a floppy unit after the mechanism has accepted an eject.
    /// </summary>
    /// <param name="state">The runtime state cleared so RWTS is not serviced against the ejected image.</param>
    private void ClearEjectedFloppyImage(FloppyRuntimeState state)
    {
        state.TrackMedia = null;
        state.BlockMedia = null;
        state.MediaFormat = null;
        state.ImagePath = null;
        state.SectorImage = null;
        state.CachedVolume = null;
        state.SectorWritePending = false;
    }

    private Floppy525Mode ApplyFloppyRouting(
        int profileUnit,
        FloppyRuntimeState state,
        Floppy525Mode? requestedMode,
        I525Media? trackMedia,
        IBlockMedia? blockMedia,
        MediaFormat? mediaFormat,
        string? imagePath,
        bool markDiskSwitched,
        bool reinsertFlush)
    {
        CommitPendingSectorWrites(state);
        int driveIndex = RequireFloppyDriveIndex(profileUnit);
        Floppy525Mode requested = requestedMode ?? state.RequestedMode;
        Floppy525MountResolution mounted = ResolveMountedMode(
            profileUnit,
            requested,
            trackMedia,
            blockMedia,
            mediaFormat,
            imagePath);
        Floppy525Mode activeMode = mounted.ActiveMode;
        IBlockMedia? routedBlock = activeMode == Floppy525Mode.Block ? blockMedia : null;
        int? runtimeIndex = null;
        if (TryGetSmartPortUnitForProfileUnit(profileUnit, out int smartPortUnit))
        {
            runtimeIndex = smartPortUnit - 1;
            if (routedBlock is not null)
            {
                runtime.ValidateMount(runtimeIndex.Value, routedBlock);
            }
        }

        // Captured before Post so a later mount or mode switch cannot change the queued swap.
        I525Media? routedTrack = trackMedia;
        string? routedPath = imagePath;
        Floppy525Mode routedMode = activeMode;
        if (requestedMode is Floppy525Mode updatedRequest)
        {
            state.RequestedMode = updatedRequest;
        }

        state.ActiveMode = routedMode;
        state.OfferedMode = mounted.OfferedMode;
        state.TrackMedia = routedTrack;
        state.BlockMedia = blockMedia;
        state.MediaFormat = mediaFormat;
        state.ImagePath = routedPath;
        state.SectorImage = (trackMedia as ISectorImageMediaProvider)?.SectorImage;
        state.WriteProtect = unitTable.TryGetByProfileUnit(profileUnit, out UnitDescriptor? descriptor)
            && descriptor.Declaration.WriteProtect;
        state.SectorWritePending = false;
        RefreshRwtsVolume(state);
        UpdateRwtsRecognitionTraps();

        Post(() =>
        {
            Drive525 drive = floppyDrives[driveIndex];
            if (reinsertFlush)
            {
                try
                {
                    drive.FlushOrThrow();
                }
                catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
                {
                    logger.Warning(
                        ex,
                        "DrivePort (slot {Slot}): deferred re-insert flush of floppy525 unit {Unit} failed. Data may be lost.",
                        slotNumber,
                        profileUnit);
                }
            }

            drive.ResetTransientState();
            drive.Media = routedMode is Floppy525Mode.Nibble or Floppy525Mode.Sector ? routedTrack : null;
            drive.ImagePath = routedMode is Floppy525Mode.Nibble or Floppy525Mode.Sector ? routedPath : null;
            if (runtimeIndex is int index)
            {
                runtime.SetMountedMedia(
                    index,
                    routedBlock,
                    routedBlock is not null ? routedPath : null,
                    markDiskSwitched);
            }

            // Nibble and sector units have no SmartPort index, and the slot page still has to
            // pick up their Disk II identity.
            RegenerateFirmwareRomIfMachineOff();
        });
        return routedMode;
    }

    private void RegisterTrapsIfReady()
    {
        if (trapsRegistered || slotNumber is < 1 or > 7 || eventContext is null)
        {
            return;
        }

        ITrapRegistry? registry = eventContext.GetComponent<ITrapRegistry>();
        if (registry is null)
        {
            return;
        }

        Addr slotBase = 0xC000u + ((uint)slotNumber << 8);
        registry.RegisterSlotDependent(
            slotBase + BootEntryOffset,
            slotNumber,
            "DRIVEPORT_BOOT_ENTRY",
            TrapCategory.SlotFirmware,
            HandleBootEntryTrap,
            "DrivePort scan-initiated boot entry.");
        registry.RegisterSlotDependent(
            slotBase + ProdosEntryOffset,
            slotNumber,
            "DRIVEPORT_PRODOS",
            TrapCategory.SlotFirmware,
            HandleProdosTrap,
            "DrivePort ProDOS block entry.");
        registry.RegisterSlotDependent(
            slotBase + SmartPortEntryOffset,
            slotNumber,
            "DRIVEPORT_SMARTPORT",
            TrapCategory.SlotFirmware,
            HandleSmartPortTrap,
            "DrivePort SmartPort command entry.");
        registry.RegisterSlotDependent(
            slotBase + DiskSectorEntryOffset,
            slotNumber,
            "DRIVEPORT_DISK_SECTOR",
            TrapCategory.SlotFirmware,
            HandleDiskSectorTrap,
            "DrivePort trapped Disk II sector-reader entry for scan boot.");
        registry.RegisterSlotDependent(
            slotBase + (uint)BlockFirmwareImage.NonScanFailureOffset,
            slotNumber,
            "DRIVEPORT_PR_FAILURE",
            TrapCategory.SlotFirmware,
            HandlePrFailureTrap,
            "DrivePort non-scan boot failure. Reboots, unless this card already rebooted within five emulated seconds.");
        trapsRegistered = true;
    }

    private void UpdateRwtsRecognitionTraps()
    {
        ITrapRegistry? registry = eventContext?.GetComponent<ITrapRegistry>();
        if (registry is null)
        {
            return;
        }

        EnsureRwtsUnregisterWatch(registry);
        bool offered = OffersRwtsSector();
        if (!offered)
        {
            RemoveRwtsRecognitionTraps();
            return;
        }

        if (!rwtsRecognitionTrapsRegistered)
        {
            int existingCount = 0;
            for (uint offset = 0; offset < 3; offset++)
            {
                TrapInfo? existing = registry.GetTrapInfo(
                    RwtsVectorAddress + offset,
                    TrapOperation.Write);
                if (existing is not null)
                {
                    if (existing.Value.Name != "DRIVEPORT_RWTS_VECTOR")
                    {
                        throw new InvalidOperationException(
                            $"A write trap is already registered at ${RwtsVectorAddress + offset:X4}.");
                    }

                    existingCount++;
                }
            }

            if (existingCount is not (0 or 3))
            {
                throw new InvalidOperationException("DrivePort RWTS vector write traps are only partially registered.");
            }

            if (existingCount == 0)
            {
                for (uint offset = 0; offset < 3; offset++)
                {
                    registry.Register(
                        RwtsVectorAddress + offset,
                        TrapOperation.Write,
                        "DRIVEPORT_RWTS_VECTOR",
                        TrapCategory.OperatingSystem,
                        HandleRwtsVectorWrite,
                        "Re-checks the DOS 3.3 RWTS entry signature after a page-3 vector write.",
                        TrapScope.Machine);
                }
            }

            rwtsRecognitionTrapsRegistered = true;
            rwtsRecognitionTrapsOwned = existingCount == 0;
        }

        if (rwtsEntryAddress.HasValue
            && registry.GetTrapInfo(rwtsEntryAddress.Value)?.Name == "DRIVEPORT_RWTS")
        {
            ApplyRwtsActive(armed: true);
            return;
        }

        rwtsEntryAddress = null;
        RegisterRwtsProbe(registry);
        TryArmRwts(cpu: null, registry);
    }

    private void RemoveRwtsRecognitionTraps()
    {
        ITrapRegistry? registry = eventContext?.GetComponent<ITrapRegistry>();
        if (registry is not null && HasOtherRwtsSectorCard())
        {
            TransferRwtsRecognitionTraps(registry);
            ClearRwtsLocalState();
            return;
        }

        if (registry is not null)
        {
            DisarmRwtsEntry(registry);
            UnregisterRwtsProbe(registry);
            UnregisterOwnedVectorTraps(registry);
        }

        ClearRwtsLocalState();
    }

    private void RegisterRwtsProbe(ITrapRegistry registry)
    {
        if (rwtsProbeRegistered)
        {
            return;
        }

        TrapInfo? existing = registry.GetTrapInfo(RwtsVectorAddress);
        if (existing is not null)
        {
            if (existing.Value.Name != "DRIVEPORT_RWTS_PROBE")
            {
                return;
            }

            rwtsProbeRegistered = true;
            rwtsProbeOwned = false;
            return;
        }

        registry.Register(
            RwtsVectorAddress,
            "DRIVEPORT_RWTS_PROBE",
            TrapCategory.OperatingSystem,
            HandleRwtsFirstUse,
            "Re-checks a previously written DOS 3.3 RWTS vector on first fetch.",
            TrapScope.Machine);
        rwtsProbeRegistered = true;
        rwtsProbeOwned = true;
    }

    private void UnregisterRwtsProbe(ITrapRegistry registry)
    {
        if (rwtsProbeRegistered && rwtsProbeOwned)
        {
            registry.Unregister(RwtsVectorAddress);
        }

        rwtsProbeRegistered = false;
        rwtsProbeOwned = false;
    }

    private void RetireRwtsProbe(ITrapRegistry registry)
    {
        if (registry.GetTrapInfo(RwtsVectorAddress)?.Name == "DRIVEPORT_RWTS_PROBE")
        {
            registry.Unregister(RwtsVectorAddress);
        }

        rwtsProbeRegistered = false;
        rwtsProbeOwned = false;
        IDriveControllerRegistry? controllers = eventContext?.GetComponent<IDriveControllerRegistry>();
        if (controllers is null)
        {
            return;
        }

        foreach (DriveControllerBinding binding in controllers.Bindings)
        {
            if (binding.Host is DrivePortCard other && !ReferenceEquals(other, this))
            {
                other.rwtsProbeRegistered = false;
                other.rwtsProbeOwned = false;
            }
        }
    }

    private TrapResult HandleRwtsVectorWrite(ICpu cpu, IMemoryBus bus, IEventContext context)
    {
        ArgumentNullException.ThrowIfNull(cpu);
        ArgumentNullException.ThrowIfNull(bus);
        ArgumentNullException.ThrowIfNull(context);
        TryArmRwts(cpu);
        return TrapResult.NotHandled;
    }

    private TrapResult HandleRwtsFirstUse(ICpu cpu, IMemoryBus bus, IEventContext context)
    {
        ArgumentNullException.ThrowIfNull(cpu);
        ArgumentNullException.ThrowIfNull(bus);
        ArgumentNullException.ThrowIfNull(context);
        TryArmRwts(cpu);
        return TrapResult.NotHandled;
    }

    private void TryArmRwts(ICpu? cpu, ITrapRegistry? registry = null)
    {
        registry ??= eventContext?.GetComponent<ITrapRegistry>();
        if (registry is null || !rwtsRecognitionTrapsRegistered || eventContext is null)
        {
            return;
        }

        if (!TryReadRwtsTarget(cpu, eventContext.Bus, out Addr target)
            || !MatchesRwtsPrologue(cpu, eventContext.Bus, target))
        {
            DisarmRwtsEntry(registry);
            RegisterRwtsProbe(registry);
            return;
        }

        if (rwtsEntryAddress == target
            && registry.GetTrapInfo(target)?.Name == "DRIVEPORT_RWTS")
        {
            ApplyRwtsActive(armed: true);
            return;
        }

        DisarmRwtsEntry(registry);
        TrapInfo? existing = registry.GetTrapInfo(target);
        if (existing?.Name == "DRIVEPORT_RWTS")
        {
            rwtsEntryAddress = target;
            rwtsEntryOwned = false;
            RetireRwtsProbe(registry);
            ApplyRwtsActive(armed: true);
            return;
        }

        shadowedRwtsTrap = existing;
        if (existing is not null)
        {
            registry.Unregister(target);
        }

        registry.Register(
            target,
            "DRIVEPORT_RWTS",
            TrapCategory.OperatingSystem,
            HandleRwtsEntry,
            "Recognized stock 48K DOS 3.3 RWTS entry.",
            TrapScope.GuestOsSession);
        rwtsEntryAddress = target;
        rwtsEntryOwned = true;
        RetireRwtsProbe(registry);
        PublishRwtsActive(armed: true);
    }

    private TrapResult HandleRwtsEntry(ICpu cpu, IMemoryBus bus, IEventContext context)
    {
        ArgumentNullException.ThrowIfNull(cpu);
        ArgumentNullException.ThrowIfNull(bus);
        ArgumentNullException.ThrowIfNull(context);

        TrapResult shadowed = shadowedRwtsTrap is TrapInfo prior && prior.IsEnabled
            ? prior.Handler(cpu, bus, context)
            : TrapResult.NotHandled;
        if (shadowed.Handled)
        {
            return shadowed;
        }

        if (rwtsSessionObserver is TrapInfo observer && observer.IsEnabled)
        {
            TrapResult observed = observer.Handler(cpu, bus, context);
            if (observed.Handled)
            {
                return observed;
            }
        }

        ITrapRegistry? registry = context.GetComponent<ITrapRegistry>();
        if (!TryReadRwtsTarget(cpu, context.Bus, out Addr target)
            || !MatchesRwtsPrologue(cpu, context.Bus, target)
            || rwtsEntryAddress != target)
        {
            DisarmRwtsEntry(registry);
            if (registry is not null)
            {
                RegisterRwtsProbe(registry);
            }

            return TrapResult.NotHandled;
        }

        lastRwtsCallValid = TryResolveRwtsCall(
            cpu,
            context,
            out Addr iob,
            out DrivePortCard? selectedCard,
            out int profileUnit,
            out FloppyRuntimeState? state,
            out byte command);
        if (logger.IsEnabled(LogEventLevel.Debug))
        {
            logger.Debug(
                "DrivePort RWTS call at ${Address:X4} {Outcome} the IOB and DCT check.",
                target,
                lastRwtsCallValid == true ? "passed" : "failed");
        }

        if (lastRwtsCallValid != true
            || selectedCard is null
            || state is null
            || command == 0x04)
        {
            return TrapResult.NotHandled;
        }

        return selectedCard.ServiceRwtsCall(cpu, iob, profileUnit, state, command);
    }

    private bool TryReadRwtsTarget(ICpu? cpu, IMemoryBus bus, out Addr target)
    {
        byte opcode = ReadRwtsByte(cpu, bus, RwtsVectorAddress);
        target = opcode == 0x4C
            ? (Addr)(ReadRwtsByte(cpu, bus, RwtsVectorAddress + 1)
                | (ReadRwtsByte(cpu, bus, RwtsVectorAddress + 2) << 8))
            : 0;
        return opcode == 0x4C && target < RwtsVectorLimit;
    }

    private bool MatchesRwtsPrologue(ICpu? cpu, IMemoryBus bus, Addr target)
    {
        for (int index = 0; index < RwtsEnterWts.Length; index++)
        {
            if (ReadRwtsByte(cpu, bus, target + (uint)index) != RwtsEnterWts[index])
            {
                return false;
            }
        }

        return true;
    }

    private byte ReadRwtsByte(ICpu? cpu, IMemoryBus bus, Addr address)
    {
        if (cpu is not null)
        {
            return cpu.Peek8(address);
        }

        var access = new BusAccess(
            address,
            0,
            8,
            BusAccessMode.Decomposed,
            true,
            AccessIntent.DebugRead,
            0,
            default,
            AccessFlags.NoSideEffects);
        return bus.Read8(in access);
    }

    private bool TryResolveRwtsCall(
        ICpu cpu,
        IEventContext context,
        out Addr iob,
        out DrivePortCard? selectedCard,
        out int profileUnit,
        out FloppyRuntimeState? state,
        out byte command)
    {
        iob = (Addr)(cpu.Registers.Y.GetByte() | (cpu.Registers.A.GetByte() << 8));
        selectedCard = null;
        profileUnit = 0;
        state = null;
        command = cpu.Peek8(iob + 0x0C);
        if (cpu.Peek8(iob) != 0x01
            || command is not (0x00 or 0x01 or 0x02 or 0x04))
        {
            return false;
        }

        Addr dct = (Addr)(cpu.Peek8(iob + 0x06) | (cpu.Peek8(iob + 0x07) << 8));
        if (cpu.Peek8(dct) != 0x00 || cpu.Peek8(dct + 1) != 0x01)
        {
            return false;
        }

        int slot = cpu.Peek8(iob + 0x01) >> 4;
        int drive = cpu.Peek8(iob + 0x02);
        if (slot is < 1 or > 7 || drive is < 1 or > 2)
        {
            return false;
        }

        IDriveControllerRegistry? controllers =
            (eventContext ?? context).GetComponent<IDriveControllerRegistry>();
        if (controllers is null)
        {
            return false;
        }

        foreach (DriveControllerBinding binding in controllers.Bindings)
        {
            if (binding.Host is DrivePortCard card
                && binding.PrimarySlot == slot
                && card.TryGetRwtsSectorState(drive, out profileUnit, out state))
            {
                selectedCard = card;
                return true;
            }
        }

        return false;
    }

    private bool TryGetRwtsSectorState(int drive, out int profileUnit, out FloppyRuntimeState? state)
    {
        int driveIndex = drive - 1;
        foreach (UnitDescriptor descriptor in unitTable)
        {
            if (descriptor.FloppyDriveIndex == driveIndex
                && floppyRuntimeStates.TryGetValue(descriptor.ProfileUnit, out FloppyRuntimeState? candidate)
                && candidate?.OfferedMode == Floppy525Mode.Sector
                && candidate.ActiveMode == Floppy525Mode.Sector)
            {
                profileUnit = descriptor.ProfileUnit;
                state = candidate;
                return true;
            }
        }

        profileUnit = 0;
        state = null;
        return false;
    }

    private TrapResult ServiceRwtsCall(
        ICpu cpu,
        Addr iob,
        int profileUnit,
        FloppyRuntimeState state,
        byte command)
    {
        // An empty sector bay, or a mount with no 16x256 sector image, stays on the IWM.
        // The shared entry trap stays armed; this call falls through to guest RWTS.
        if (state.SectorImage is null)
        {
            return TrapResult.NotHandled;
        }

        state.SectorCommandInFlight = true;
        try
        {
            cpu.Poke8(iob + 0x0F, cpu.Peek8(iob + 0x01));
            cpu.Poke8(iob + 0x10, cpu.Peek8(iob + 0x02));
            byte result = ExecuteRwtsCommand(cpu, iob, profileUnit, state, command);
            cpu.Poke8(iob + 0x0D, result);
            cpu.Registers.P.SetCarry(result != 0);
            if (result is 0 or 0x20 && state.CachedVolume is byte volume)
            {
                cpu.Poke8(iob + 0x0E, volume);
            }

            return TrapResult.Success(GetRwtsCycles(command));
        }
        finally
        {
            state.SectorCommandInFlight = false;
        }
    }

    private byte ExecuteRwtsCommand(
        ICpu cpu,
        Addr iob,
        int profileUnit,
        FloppyRuntimeState state,
        byte command)
    {
        int track = cpu.Peek8(iob + 0x04);
        int sector = cpu.Peek8(iob + 0x05);
        byte expectedVolume = cpu.Peek8(iob + 0x03);
        SectorImageMedia image = state.SectorImage
            ?? throw new InvalidOperationException("A trapped sector call requires a mounted sector image.");
        if ((uint)track >= (uint)image.Geometry.TrackCount
            || (uint)sector >= (uint)image.Geometry.SectorsPerTrack)
        {
            return 0x40;
        }

        if (expectedVolume != 0 && state.CachedVolume is null)
        {
            return 0x20;
        }

        if (expectedVolume != 0 && expectedVolume != state.CachedVolume)
        {
            return 0x20;
        }

        if (command == 0x02
            && (state.WriteProtect || image.IsReadOnly))
        {
            return 0x10;
        }

        try
        {
            int physical = SectorSkew.LogicalToPhysical(SectorOrder.Dos33, sector);
            int driveIndex = RequireFloppyDriveIndex(profileUnit);
            Drive525 drive = floppyDrives[driveIndex];
            if (command == 0x00)
            {
                return 0;
            }

            // Commit every dirty quarter-track and leave its buffer loaded, so the head
            // does not move. DropTrackCache below removes only the on-axis quarter
            // (track * 4). An off-axis quarter of this same track stays: a read of it is
            // self-sync gap, not this track's sector encoding, and WriteTrack does not
            // decode that quarter into the sector image. A later edit and flush therefore
            // cannot write the pre-write sectors back over this transfer. Reloading the
            // off-axis cache would discard the nibble stream still under the head.
            if (drive.IsTrackDirty)
            {
                drive.FlushOrThrow();
            }

            ushort buffer = (ushort)(cpu.Peek8(iob + 0x08) | (cpu.Peek8(iob + 0x09) << 8));
            if (command == 0x01)
            {
                image.ReadSectorPhysical(track, physical, sectorTransfer);
                BusBlockCopy.WriteSector(cpu, buffer, sectorTransfer);
                return 0;
            }

            BusBlockCopy.ReadSector(cpu, buffer, sectorTransfer);
            image.WriteSectorPhysical(track, physical, sectorTransfer);
            drive.DropTrackCache(track);
            if (iwm.SelectedDriveIndex == driveIndex)
            {
                iwm.InvalidateByteReady();
            }

            state.SectorWritePending = true;
            if (track == Dos33Layout.VtocTrack && sector == Dos33Layout.VtocSector)
            {
                state.CachedVolume = IsValidRwtsVtoc(sectorTransfer, image.Geometry)
                    ? sectorTransfer[Dos33Layout.Vtoc.VolumeOffset]
                    : null;
            }

            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            if (logger.IsEnabled(LogEventLevel.Debug))
            {
                logger.Debug(ex, "DrivePort RWTS command {Command:X2} failed for unit {Unit}.", command, profileUnit);
            }

            return 0x40;
        }
    }

    private Cycle GetRwtsCycles(byte command)
    {
        ulong cycles = command switch
        {
            0x00 => (ulong)timing.StatusCycles,
            0x01 => (ulong)timing.ReadCycles,
            0x02 => (ulong)timing.WriteCycles,
            _ => 0,
        };
        if (command is 0x01 or 0x02 && timing.Mode == BlockTimingMode.Approximate)
        {
            cycles += (ulong)timing.CyclesPerBlock;
        }

        return new Cycle(cycles);
    }

    private void RefreshRwtsVolume(FloppyRuntimeState state)
    {
        state.CachedVolume = null;
        if (state.SectorImage is not SectorImageMedia image
            || image.Geometry.TrackCount <= Dos33Layout.VtocTrack)
        {
            return;
        }

        try
        {
            int physical = SectorSkew.LogicalToPhysical(SectorOrder.Dos33, Dos33Layout.VtocSector);
            image.ReadSectorPhysical(Dos33Layout.VtocTrack, physical, sectorTransfer);
            if (IsValidRwtsVtoc(sectorTransfer, image.Geometry))
            {
                state.CachedVolume = sectorTransfer[Dos33Layout.Vtoc.VolumeOffset];
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            if (logger.IsEnabled(LogEventLevel.Debug))
            {
                logger.Debug(ex, "DrivePort could not cache the mounted DOS volume.");
            }
        }
    }

    private bool HasOtherRwtsSectorCard()
    {
        IDriveControllerRegistry? controllers = eventContext?.GetComponent<IDriveControllerRegistry>();
        if (controllers is null)
        {
            return false;
        }

        foreach (DriveControllerBinding binding in controllers.Bindings)
        {
            if (binding.Host is DrivePortCard other
                && !ReferenceEquals(other, this)
                && other.OffersRwtsSector())
            {
                return true;
            }
        }

        return false;
    }

    private bool OffersRwtsSector()
        => bootRom is null && floppyRuntimeStates.Values.Any(
            static state => state.OfferedMode == Floppy525Mode.Sector);

    private void TransferRwtsRecognitionTraps(ITrapRegistry registry)
    {
        DrivePortCard? replacement = FindOfferingReplacement();
        if (replacement is null)
        {
            return;
        }

        bool ownedEntry = rwtsEntryOwned;
        bool ownedProbe = rwtsProbeOwned;
        bool ownedVectors = rwtsRecognitionTrapsOwned;
        if (ownedEntry)
        {
            DisarmRwtsEntry(registry);
        }

        if (ownedProbe)
        {
            UnregisterRwtsProbe(registry);
        }

        if (ownedVectors)
        {
            UnregisterOwnedVectorTraps(registry);
        }

        if (ownedVectors)
        {
            replacement.rwtsRecognitionTrapsRegistered = false;
            replacement.rwtsRecognitionTrapsOwned = false;
        }

        if (ownedProbe)
        {
            replacement.rwtsProbeRegistered = false;
            replacement.rwtsProbeOwned = false;
        }

        if (ownedEntry)
        {
            replacement.rwtsEntryAddress = null;
            replacement.rwtsEntryOwned = false;
            replacement.shadowedRwtsTrap = null;
            replacement.rwtsSessionObserver = null;
        }

        if (ownedEntry || ownedProbe || ownedVectors)
        {
            replacement.UpdateRwtsRecognitionTraps();
        }
    }

    private void DisarmRwtsEntry(ITrapRegistry? registry = null)
    {
        registry ??= eventContext?.GetComponent<ITrapRegistry>();
        bool dropped = false;
        if (registry is not null && rwtsEntryAddress is Addr address && rwtsEntryOwned)
        {
            TrapInfo? current = registry.GetTrapInfo(address);
            if (current?.Name == "DRIVEPORT_RWTS")
            {
                suppressRwtsUnregister = true;
                try
                {
                    registry.Unregister(address);
                }
                finally
                {
                    suppressRwtsUnregister = false;
                }

                RestoreDisplacedObservers(registry);
                dropped = true;
            }
            else if (current is null)
            {
                RestoreDisplacedObservers(registry);
                dropped = true;
            }
        }

        rwtsEntryAddress = null;
        rwtsEntryOwned = false;
        shadowedRwtsTrap = null;
        rwtsSessionObserver = null;
        if (dropped)
        {
            PublishRwtsActive(armed: false);
        }
    }

    private void RestoreShadowedRwtsTrap(ITrapRegistry registry)
    {
        if (shadowedRwtsTrap is not TrapInfo shadowed)
        {
            return;
        }

        if (shadowed.SlotNumber is int slot)
        {
            registry.RegisterSlotDependent(
                shadowed.Address,
                shadowed.Operation,
                slot,
                shadowed.Name,
                shadowed.Category,
                shadowed.Handler,
                shadowed.Description,
                shadowed.Scope);
            return;
        }

        registry.RegisterWithContext(
            shadowed.Address,
            shadowed.Operation,
            shadowed.MemoryContext,
            shadowed.Name,
            shadowed.Category,
            shadowed.Handler,
            shadowed.Description,
            shadowed.Scope);
        if (!shadowed.IsEnabled)
        {
            registry.SetEnabled(
                shadowed.Address,
                shadowed.Operation,
                false,
                shadowed.MemoryContext);
        }
    }

    private void RestoreDisplacedObservers(ITrapRegistry registry)
    {
        RestoreShadowedRwtsTrap(registry);
        if (rwtsSessionObserver is not TrapInfo observer || registry.GetTrapInfo(observer.Address) is not null)
        {
            return;
        }

        registry.Register(
            observer.Address,
            observer.Name,
            observer.Category,
            observer.Handler,
            observer.Description,
            observer.Scope);
    }

    private void UnregisterOwnedVectorTraps(ITrapRegistry registry)
    {
        if (!rwtsRecognitionTrapsRegistered || !rwtsRecognitionTrapsOwned)
        {
            return;
        }

        for (uint offset = 0; offset < 3; offset++)
        {
            registry.Unregister(RwtsVectorAddress + offset, TrapOperation.Write);
        }
    }

    private void ClearRwtsLocalState()
    {
        rwtsRecognitionTrapsRegistered = false;
        rwtsRecognitionTrapsOwned = false;
        rwtsProbeRegistered = false;
        rwtsProbeOwned = false;
        rwtsEntryAddress = null;
        rwtsEntryOwned = false;
        shadowedRwtsTrap = null;
        rwtsSessionObserver = null;
    }

    private DrivePortCard? FindOfferingReplacement()
    {
        IDriveControllerRegistry? controllers = eventContext?.GetComponent<IDriveControllerRegistry>();
        if (controllers is null)
        {
            return null;
        }

        foreach (DriveControllerBinding binding in controllers.Bindings)
        {
            if (binding.Host is DrivePortCard other
                && !ReferenceEquals(other, this)
                && other.OffersRwtsSector())
            {
                return other;
            }
        }

        return null;
    }

    private void ApplyRwtsActive(bool armed)
    {
        foreach (FloppyRuntimeState state in floppyRuntimeStates.Values)
        {
            if (state.OfferedMode != Floppy525Mode.Sector || state.RequestedMode == Floppy525Mode.Sector)
            {
                continue;
            }

            state.ActiveMode = armed ? Floppy525Mode.Sector : Floppy525Mode.Nibble;
        }
    }

    private void PublishRwtsActive(bool armed)
    {
        ApplyRwtsActive(armed);
        IDriveControllerRegistry? controllers = eventContext?.GetComponent<IDriveControllerRegistry>();
        if (controllers is null)
        {
            return;
        }

        foreach (DriveControllerBinding binding in controllers.Bindings)
        {
            if (binding.Host is DrivePortCard other && !ReferenceEquals(other, this))
            {
                other.ApplyRwtsActive(armed);
            }
        }
    }

    private void EnsureRwtsUnregisterWatch(ITrapRegistry registry)
    {
        if (rwtsUnregisterWatching || registry is not ITrapRegistryObserver observer)
        {
            return;
        }

        observer.TrapUnregistered += OnRwtsTrapUnregistered;
        rwtsUnregisterWatching = true;
    }

    private void DetachRwtsUnregisterWatch()
    {
        if (!rwtsUnregisterWatching
            || eventContext?.GetComponent<ITrapRegistry>() is not ITrapRegistryObserver observer)
        {
            rwtsUnregisterWatching = false;
            return;
        }

        observer.TrapUnregistered -= OnRwtsTrapUnregistered;
        rwtsUnregisterWatching = false;
    }

    private void OnRwtsTrapUnregistered(Addr address, TrapOperation operation, MemoryContext memoryContext)
    {
        if (suppressRwtsUnregister
            || operation != TrapOperation.Call
            || rwtsEntryAddress != address
            || !rwtsEntryOwned)
        {
            return;
        }

        ITrapRegistry? registry = eventContext?.GetComponent<ITrapRegistry>();
        if (registry is not null)
        {
            if (shadowedRwtsTrap is TrapInfo shadow && shadow.Scope != TrapScope.GuestOsSession)
            {
                RestoreShadowedRwtsTrap(registry);
            }

            RegisterRwtsProbe(registry);
        }

        rwtsEntryAddress = null;
        rwtsEntryOwned = false;
        shadowedRwtsTrap = null;
        rwtsSessionObserver = null;
        PublishRwtsActive(armed: false);
    }

    private TrapResult HandlePrFailureTrap(ICpu cpu, IMemoryBus bus, IEventContext context)
    {
        ArgumentNullException.ThrowIfNull(cpu);
        ArgumentNullException.ThrowIfNull(bus);
        ArgumentNullException.ThrowIfNull(context);
        if (bootRom is not null)
        {
            return TrapResult.NotHandled;
        }

        // The CPU passes its own event context, which is not the machine, so the
        // clock comes from the context stored at initialization.
        IEventContext clock = eventContext ?? context;
        return prFailureGuard.Handle(cpu, clock, slotNumber, BlockPrFailureGuard.FallbackAddress(slotNumber), logger);
    }

    private TrapResult HandleBootEntryTrap(ICpu cpu, IMemoryBus bus, IEventContext context)
    {
        ArgumentNullException.ThrowIfNull(cpu);
        ArgumentNullException.ThrowIfNull(bus);
        ArgumentNullException.ThrowIfNull(context);

        if (bootRom is not null)
        {
            return TrapResult.NotHandled;
        }

        bool scanEntry = pendingScanBootArmed;
        pendingScanBootArmed = false;
        int? targetProfileUnit = pendingScanBootProfileUnit;
        pendingScanBootProfileUnit = null;
        int slotToken = slotNumber << 4;

        if (targetProfileUnit.HasValue)
        {
            if (TryBootProfileUnit(cpu, slotToken, targetProfileUnit.Value))
            {
                return TrapResult.SuccessWithRedirect(new Cycle(8), BootEntryAddress);
            }

            // The $Cn10 stub would boot the card's default block unit. JMP $FABA
            // returns the scan to the next target instead.
            return GiveUpScan();
        }

        foreach (int unit in GetBootEntryOrder(scanEntry))
        {
            if (!TryBootProfileUnit(cpu, slotToken, unit))
            {
                continue;
            }

            return TrapResult.SuccessWithRedirect(new Cycle(8), BootEntryAddress);
        }

        return scanEntry
            ? GiveUpScan()
            : GiveUpDirectEntry();
    }

    private TrapResult HandleProdosTrap(ICpu cpu, IMemoryBus bus, IEventContext context)
    {
        ArgumentNullException.ThrowIfNull(cpu);
        ArgumentNullException.ThrowIfNull(bus);
        ArgumentNullException.ThrowIfNull(context);
        return runtime.HandleProdos(cpu, bus, context);
    }

    private TrapResult HandleSmartPortTrap(ICpu cpu, IMemoryBus bus, IEventContext context)
    {
        ArgumentNullException.ThrowIfNull(cpu);
        ArgumentNullException.ThrowIfNull(bus);
        ArgumentNullException.ThrowIfNull(context);
        if (bootRom is not null)
        {
            return TrapResult.NotHandled;
        }

        return runtime.HandleSmartPort(cpu, bus, context);
    }

    private TrapResult HandleDiskSectorTrap(ICpu cpu, IMemoryBus bus, IEventContext context)
    {
        ArgumentNullException.ThrowIfNull(cpu);
        ArgumentNullException.ThrowIfNull(bus);
        ArgumentNullException.ThrowIfNull(context);
        if (bootRom is not null || activeFloppyScanBootProfileUnit is null)
        {
            return TrapResult.NotHandled;
        }

        if (!TryGetFloppyDriveIndexForProfileUnit(activeFloppyScanBootProfileUnit.Value, out int driveIndex))
        {
            return TrapResult.NotHandled;
        }

        if (!TryReadFloppyBootLoop(cpu, driveIndex))
        {
            return TrapResult.NotHandled;
        }

        cpu.Registers.X.SetByte(cpu.Peek8(SlotIndexAddress));
        return TrapResult.SuccessWithRedirect(new Cycle(8), BootEntryAddress);
    }

    private IEnumerable<BootableUnit> OrderedScanCandidates(bool skipEmpty)
    {
        IEnumerable<BootableUnit> candidates = GetBootCandidates();
        if (skipEmpty)
        {
            candidates = candidates.Where(static candidate => candidate.HasMedia);
        }

        return candidates
            .OrderBy(static candidate => BootScanOrder.Rank(candidate.Kind))
            .ThenBy(candidate => DeclarationIndex(candidate.Unit));
    }

    private IReadOnlyList<int> GetBootEntryOrder(bool scanEntry)
    {
        BootScanTrapController? policy = eventContext?.GetComponent<BootScanTrapController>();
        if (policy is not null)
        {
            return scanEntry
                ? policy.GetScanSlotBootOrder(slotNumber)
                : policy.GetDirectSlotBootOrder(slotNumber);
        }

        return OrderedScanCandidates(skipEmpty: true)
            .Select(static candidate => candidate.Unit)
            .ToArray();
    }

    private TrapResult GiveUpDirectEntry()
        => TrapResult.SuccessWithRedirect(
            new Cycle(3),
            (Addr)((0xC000u + ((uint)slotNumber << 8)) + BlockFirmwareImage.NonScanFailureOffset));

    private int DeclarationIndex(int unit)
    {
        for (int index = 0; index < unitTable.Count; index++)
        {
            if (unitTable[index].ProfileUnit == unit)
            {
                return index;
            }
        }

        return int.MaxValue;
    }

    private bool TryBootProfileUnit(ICpu cpu, int slotToken, int profileUnit)
    {
        BootableUnit? selected = null;
        foreach (BootableUnit candidate in GetBootCandidates())
        {
            if (candidate.Unit == profileUnit)
            {
                selected = candidate;
                break;
            }
        }

        if (selected is null || !selected.Value.HasMedia)
        {
            return false;
        }

        BootableUnit chosen = selected.Value;
        if (chosen.Access == BootAccessPath.Nibble)
        {
            return TryGetFloppyDriveIndexForProfileUnit(profileUnit, out int driveIndex)
                && TryBootFloppy525(cpu, slotToken, profileUnit, driveIndex);
        }

        return TryGetBlockUnitForProfileUnit(profileUnit, out int blockUnit, out BlockUnitSnapshot snapshot)
            && snapshot.HasMedia
            && TryBootBlockUnit(cpu, slotToken, blockUnit);
    }

    private bool TryBootFloppy525(ICpu cpu, int slotToken, int profileUnit, int driveIndex)
    {
        Drive525 drive = floppyDrives[driveIndex];
        if (drive.Media is not I525Media mounted || !IsDiskIiGeometry(mounted.Geometry))
        {
            return false;
        }

        iwm.SelectDrive(driveIndex);
        BusAccess access = default;
        iwm.Write(0x09, 0x00, in access);

        BuildDecodeTable(cpu);
        cpu.Poke8(SlotIndexAddress, (byte)slotToken);
        cpu.Poke8(BufferPointerLowAddress, 0x00);
        cpu.Poke8(BufferPointerHighAddress, 0x08);
        cpu.Poke8(SectorAddress, 0x00);
        cpu.Poke8(TrackAddress, 0x00);
        cpu.Poke8(HeaderTrackAddress, 0x00);
        cpu.Poke8(ScratchAddress, 0x00);

        if (!TryReadFloppyBootLoop(cpu, driveIndex))
        {
            activeFloppyScanBootProfileUnit = null;
            return false;
        }

        activeFloppyScanBootProfileUnit = profileUnit;
        cpu.Registers.X.SetByte((byte)slotToken);
        return true;
    }

    private bool TryReadFloppyBootLoop(ICpu cpu, int driveIndex)
    {
        Drive525 drive = floppyDrives[driveIndex];
        if (drive.Media is null)
        {
            return false;
        }

        do
        {
            int track = cpu.Peek8(TrackAddress);
            int sector = cpu.Peek8(SectorAddress);
            ushort destination = (ushort)(cpu.Peek8(BufferPointerLowAddress) | (cpu.Peek8(BufferPointerHighAddress) << 8));
            if (!TryReadDriveSector(drive, track, sector, destination, cpu))
            {
                return false;
            }

            cpu.Poke8(BufferPointerHighAddress, (byte)(cpu.Peek8(BufferPointerHighAddress) + 1));
            cpu.Poke8(SectorAddress, (byte)(cpu.Peek8(SectorAddress) + 1));
        }
        while (cpu.Peek8(SectorAddress) < cpu.Peek8(BootBlockAddress));

        cpu.Registers.A.SetByte(cpu.Peek8(SectorAddress));
        cpu.Registers.Y.SetByte(0x00);
        cpu.Registers.P.SetCarry(true);
        cpu.Poke8(ScratchAddress, 0xFF);
        return true;
    }

    private bool TryReadDriveSector(Drive525 drive, int track, int sector, ushort destination, ICpu cpu)
    {
        I525Media? mounted = drive.Media;
        if (mounted is null
            || (uint)track >= (uint)mounted.Geometry.TrackCount
            || (uint)sector >= (uint)mounted.Geometry.SectorsPerTrack)
        {
            return false;
        }

        int length = mounted.OptimalTrackLength;
        if (nibbleTrack.Length != length)
        {
            nibbleTrack = new byte[length];
        }

        if (!drive.TryCopyQuarterTrack(checked(track * 4), nibbleTrack))
        {
            return false;
        }

        int decodedMask = GcrEncoder.DecodeTrack(nibbleTrack, decodedTrack);
        if ((decodedMask & (1 << sector)) == 0)
        {
            return false;
        }

        int offset = sector * GcrEncoder.BytesPerSector;
        BusBlockCopy.WriteSector(cpu, destination, decodedTrack.AsSpan(offset, GcrEncoder.BytesPerSector));
        cpu.Poke8(HeaderTrackAddress, (byte)track);
        return true;
    }

    private bool TryBootBlockUnit(ICpu cpu, int slotToken, int blockUnit)
    {
        if (!runtime.TryBootUnit(cpu, blockUnit, slotToken))
        {
            return false;
        }

        activeFloppyScanBootProfileUnit = null;
        return true;
    }

    private bool IsDiskIiGeometry(DiskGeometry geometry)
        => geometry.SectorsPerTrack == SectorSkew.SectorsPerTrack
            && geometry.BytesPerSector == GcrEncoder.BytesPerSector;

    private void BuildDecodeTable(ICpu cpu)
    {
        byte[] writeTable = GcrEncoder.GetWriteTable();
        for (int index = 0; index < writeTable.Length; index++)
        {
            byte nibble = writeTable[index];
            cpu.Poke8((Addr)(DecodeTableBase + nibble - 0x80), (byte)index);
        }
    }

    private void RegenerateFirmwareRom()
    {
        if (slotNumber is < 1 or > 7)
        {
            return;
        }

        if (bootRom is not null)
        {
            romRegion = bootRom;
            return;
        }

        int romUnits = Math.Min(Math.Max(1, runtime.HighestConfiguredUnit), BlockFirmwareImage.MaxUnitCount);
        romRegion = new FirmwareRom(BlockFirmwareImage.Create(
            slotNumber,
            romUnits,
            runtime.AnyRemovableConfiguredUnit,
            PresentsAsDiskII()));
    }

    /// <summary>
    /// A mounted nibble or sector 5.25&quot; unit has no SmartPort number. ProDOS then has to
    /// see a 16-sector Disk II, or its boot block takes the block entry and the read fails.
    /// An empty bay keeps the block page so the no-boot stub still warm-starts. A card that
    /// also has a SmartPort unit keeps the block page.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> when every unit is off the SmartPort bus and one nibble or sector
    /// floppy has media mounted.
    /// </returns>
    private bool PresentsAsDiskII()
    {
        bool nibbleSide = false;
        foreach (UnitDescriptor descriptor in unitTable)
        {
            if (descriptor.SmartPortNumber.HasValue)
            {
                return false;
            }

            if (descriptor.Kind == VolumeKind.Floppy525
                && descriptor.Mode is Floppy525Mode.Nibble or Floppy525Mode.Sector
                && floppyRuntimeStates.TryGetValue(descriptor.ProfileUnit, out FloppyRuntimeState? state)
                && state.TrackMedia is not null)
            {
                nibbleSide = true;
            }
        }

        return nibbleSide;
    }

    private void RegenerateFirmwareRomIfMachineOff()
    {
        if (eventContext is IMachine machine && machine.State != MachineState.Off)
        {
            return;
        }

        RegenerateFirmwareRom();
    }

    private void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (eventContext is IMachineDispatcher dispatcher)
        {
            dispatcher.Post(action);
            return;
        }

        action();
    }

    private sealed class FloppyRuntimeState(
        Floppy525Mode requestedMode,
        Floppy525Mode offeredMode,
        Floppy525Mode activeMode,
        I525Media? trackMedia,
        IBlockMedia? blockMedia,
        MediaFormat? mediaFormat,
        string? imagePath)
    {
        public Floppy525Mode RequestedMode { get; set; } = requestedMode;

        public Floppy525Mode OfferedMode { get; set; } = offeredMode;

        public Floppy525Mode ActiveMode { get; set; } = activeMode;

        public I525Media? TrackMedia { get; set; } = trackMedia;

        public IBlockMedia? BlockMedia { get; set; } = blockMedia;

        public MediaFormat? MediaFormat { get; set; } = mediaFormat;

        public string? ImagePath { get; set; } = imagePath;

        public SectorImageMedia? SectorImage { get; set; }

        public byte? CachedVolume { get; set; }

        public bool WriteProtect { get; set; }

        public bool SectorCommandInFlight { get; set; }

        public bool SectorWritePending { get; set; }
    }

    private sealed class FirmwareRom : IBusTarget
    {
        private readonly byte[] romBytes;

        public FirmwareRom(byte[] romBytes)
        {
            ArgumentNullException.ThrowIfNull(romBytes);
            if (romBytes.Length != 256)
            {
                throw new ArgumentException("DrivePort firmware ROM must be exactly 256 bytes.", nameof(romBytes));
            }

            this.romBytes = romBytes;
        }

        public TargetCaps Capabilities => TargetCaps.SupportsPeek;

        public byte Read8(uint offset, in BusAccess access)
            => romBytes[offset & 0xFF];

        public void Write8(uint offset, byte value, in BusAccess access)
        {
        }
    }
}