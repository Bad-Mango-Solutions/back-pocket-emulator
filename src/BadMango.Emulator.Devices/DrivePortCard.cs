// <copyright file="DrivePortCard.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using System.Linq;
using System.Text.Json;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Drives;
using BadMango.Emulator.Core.Interfaces;
using BadMango.Emulator.Core.Interfaces.Cpu;
using BadMango.Emulator.Storage.Media;

using Serilog;

/// <summary>
/// DrivePort slot card that routes SmartPort calls to block units and $C0nX soft switches to IWM 5.25" drives.
/// </summary>
[DeviceType("driveport")]
public sealed class DrivePortCard : ISlotCard, IBlockDeviceController, IResetReceiver, IDisposable, IProfileStorageCardWithTrackMedia, IProfileIdentified
{
    private const byte ProdosEntryOffset = 0x80;
    private const byte SmartPortEntryOffset = 0x83;
    private const int MaxFloppyUnits = 2;
    private readonly SlotIOHandlers handlers = new();
    private readonly ILogger logger;
    private readonly BlockDeviceRuntime runtime;
    private readonly IwmRegisterBlock iwm;
    private readonly List<DriveDeclaration> blockDeclarationsInProfileOrder = [];
    private readonly Dictionary<int, int> profileToSmartPortUnit = [];
    private readonly Dictionary<int, int> smartPortToProfileUnit = [];
    private readonly List<int> floppyProfileUnitsInOrder = [];
    private readonly Dictionary<int, int> profileToFloppyDriveIndex = [];
    private readonly Drive525[] floppyDrives = new Drive525[MaxFloppyUnits];
    private DiskIIBootRom? bootRom;
    private IEventContext? eventContext;
    private IBusTarget? romRegion;
    private string? profileId;
    private int slotNumber;
    private bool trapsRegistered;

    /// <summary>
    /// Initializes a new instance of the <see cref="DrivePortCard"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    public DrivePortCard(ILogger logger)
        : this(new BlockTimingOptions(), logger)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="DrivePortCard"/> class.
    /// </summary>
    /// <param name="timing">The runtime timing options.</param>
    /// <param name="logger">The logger.</param>
    public DrivePortCard(BlockTimingOptions timing, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(timing);
        ArgumentNullException.ThrowIfNull(logger);
        this.logger = logger.ForContext<DrivePortCard>();
        runtime = new BlockDeviceRuntime(timing, this.logger);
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
    public int FloppyDriveCount => floppyProfileUnitsInOrder.Count;

    /// <summary>
    /// Gets the currently selected IWM drive index.
    /// </summary>
    public int SelectedFloppyDriveIndex => iwm.SelectedDriveIndex;

    /// <summary>
    /// Creates a driveport card from profile configuration.
    /// </summary>
    /// <param name="cardConfig">The card configuration object.</param>
    /// <param name="logger">The logger.</param>
    /// <returns>The configured card.</returns>
    public static DrivePortCard FromProfileConfig(JsonElement? cardConfig, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        return new DrivePortCard(ParseTimingOptions(cardConfig), logger);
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
    }

    /// <inheritdoc />
    public void AddUnit(DriveDeclaration declaration, IBlockMedia? media, string? imagePath)
        => AddUnit(declaration, media, trackMedia: null, imagePath);

    /// <inheritdoc />
    public void AddUnit(DriveDeclaration declaration, IBlockMedia? blockMedia, I525Media? trackMedia, string? imagePath)
    {
        ArgumentNullException.ThrowIfNull(declaration);
        if (declaration.Kind == VolumeKind.Floppy525)
        {
            AddFloppyUnit(declaration, blockMedia, trackMedia, imagePath);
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
        => smartPortToProfileUnit.TryGetValue(smartPortUnit, out profileUnit);

    /// <summary>
    /// Attempts to map a profile unit id to its SmartPort unit number.
    /// </summary>
    /// <param name="profileUnit">The profile unit id.</param>
    /// <param name="smartPortUnit">The mapped 1-based SmartPort unit number when found.</param>
    /// <returns><see langword="true"/> when the mapping exists for a non-<c>floppy525</c> unit.</returns>
    public bool TryGetSmartPortUnitForProfileUnit(int profileUnit, out int smartPortUnit)
        => profileToSmartPortUnit.TryGetValue(profileUnit, out smartPortUnit);

    /// <summary>
    /// Gets every configured profile unit id on this card.
    /// </summary>
    /// <returns>The profile unit ids in ascending numeric order.</returns>
    public IReadOnlyList<int> GetProfileUnits()
    {
        int[] profileUnits = [.. profileToSmartPortUnit.Keys.Concat(profileToFloppyDriveIndex.Keys).Distinct().OrderBy(unit => unit)];
        return profileUnits;
    }

    /// <summary>
    /// Attempts to map a profile unit id to its floppy drive index.
    /// </summary>
    /// <param name="profileUnit">The profile unit id.</param>
    /// <param name="driveIndex">The mapped zero-based floppy drive index when found.</param>
    /// <returns><see langword="true"/> when the mapping exists for a <c>floppy525</c> unit.</returns>
    public bool TryGetFloppyDriveIndexForProfileUnit(int profileUnit, out int driveIndex)
        => profileToFloppyDriveIndex.TryGetValue(profileUnit, out driveIndex);

    /// <summary>
    /// Attempts to map a floppy drive index to its profile unit id.
    /// </summary>
    /// <param name="driveIndex">Zero-based floppy drive index.</param>
    /// <param name="profileUnit">The mapped profile unit id when found.</param>
    /// <returns><see langword="true"/> when the drive index is configured.</returns>
    public bool TryGetProfileUnitForFloppyDriveIndex(int driveIndex, out int profileUnit)
    {
        if ((uint)driveIndex >= (uint)floppyProfileUnitsInOrder.Count)
        {
            profileUnit = 0;
            return false;
        }

        profileUnit = floppyProfileUnitsInOrder[driveIndex];
        return true;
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
        if (!profileToSmartPortUnit.TryGetValue(profileUnit, out smartPortUnit))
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
        if (!profileToFloppyDriveIndex.TryGetValue(profileUnit, out driveIndex))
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
    /// Mounts a 5.25" medium on the profile unit that routes through the IWM side.
    /// </summary>
    /// <param name="profileUnit">The profile unit id.</param>
    /// <param name="media">The 5.25" medium to mount.</param>
    /// <param name="imagePath">The mounted image path, or <see langword="null"/>.</param>
    /// <remarks>
    /// Re-insert over a mounted disk flushes that disk before the swap is posted, matching
    /// <see cref="DiskIIController.Mount(int, I525Media, string?)"/>. A failed write-back rejects
    /// the mount and leaves the current disk in place. <see cref="Drive525.Flush"/> is not used:
    /// it logs and drops the failure, and a queued swap cannot throw that failure back to the caller.
    /// </remarks>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="media"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="profileUnit"/> is not a configured floppy unit.</exception>
    /// <exception cref="InvalidOperationException">The mounted disk could not be flushed, so the new medium was not installed.</exception>
    public void MountFloppyProfileUnit(int profileUnit, I525Media media, string? imagePath)
    {
        ArgumentNullException.ThrowIfNull(media);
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

        Post(() =>
        {
            Drive525 drive = floppyDrives[driveIndex];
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

            drive.ResetTransientState();
            drive.Media = media;
            drive.ImagePath = imagePath;
        });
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
    }

    /// <summary>
    /// Ejects one profile unit on the IWM side.
    /// </summary>
    /// <param name="profileUnit">The profile unit id.</param>
    /// <returns><see langword="true"/> when the eject was accepted.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="profileUnit"/> is not a configured floppy unit.</exception>
    public bool EjectFloppyProfileUnit(int profileUnit)
    {
        int driveIndex = RequireFloppyDriveIndex(profileUnit);
        return iwm.Eject(driveIndex);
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
        DriveControllerRegistry.Sync(eventContext, this, slotNumber, profileId);
    }

    /// <inheritdoc />
    public void Reset()
    {
        runtime.ClearBusyFlag();
        runtime.ClearPendingBootUnit();
        iwm.Reset();
    }

    /// <inheritdoc />
    public void OnResetAsserted(Cycle cycle)
    {
        runtime.ClearBusyFlag();
        runtime.ClearPendingBootUnit();
        iwm.OnResetAsserted(cycle);
    }

    /// <inheritdoc />
    public void OnResetReleased(Cycle cycle)
    {
        runtime.ClearBusyFlag();
        runtime.ClearPendingBootUnit();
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
        DriveControllerRegistry.Detach(eventContext, this);
        trapsRegistered = false;
        eventContext = null;
    }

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

    private void AddSmartPortUnit(DriveDeclaration declaration, IBlockMedia? blockMedia, string? imagePath)
    {
        if (declaration.Kind == VolumeKind.Floppy525)
        {
            throw new ArgumentException("floppy525 units cannot be routed through SmartPort.", nameof(declaration));
        }

        int smartPortUnit;
        if (profileToSmartPortUnit.TryGetValue(declaration.Unit, out int existingSmartPortUnit))
        {
            smartPortUnit = existingSmartPortUnit;
            int existingIndex = blockDeclarationsInProfileOrder.FindIndex(d => d.Unit == declaration.Unit);
            if (existingIndex >= 0)
            {
                blockDeclarationsInProfileOrder[existingIndex] = declaration;
            }
        }
        else
        {
            smartPortUnit = blockDeclarationsInProfileOrder.Count + 1;
            profileToSmartPortUnit[declaration.Unit] = smartPortUnit;
            smartPortToProfileUnit[smartPortUnit] = declaration.Unit;
            blockDeclarationsInProfileOrder.Add(declaration);
        }

        DriveDeclaration remappedDeclaration = declaration with { Unit = smartPortUnit };
        runtime.AddUnit(remappedDeclaration, blockMedia, imagePath);
        RegenerateFirmwareRomIfMachineOff();
    }

    private void AddFloppyUnit(DriveDeclaration declaration, IBlockMedia? blockMedia, I525Media? trackMedia, string? imagePath)
    {
        if (trackMedia is null && blockMedia is I525Media blockTrackMedia)
        {
            trackMedia = blockTrackMedia;
        }

        int driveIndex;
        if (profileToFloppyDriveIndex.TryGetValue(declaration.Unit, out int existingDriveIndex))
        {
            driveIndex = existingDriveIndex;
        }
        else
        {
            if (floppyProfileUnitsInOrder.Count >= MaxFloppyUnits)
            {
                throw new ArgumentException("DrivePort supports at most two floppy525 units.", nameof(declaration));
            }

            driveIndex = floppyProfileUnitsInOrder.Count;
            profileToFloppyDriveIndex[declaration.Unit] = driveIndex;
            floppyProfileUnitsInOrder.Add(declaration.Unit);
            iwm.SupplyDrives(floppyDrives.Take(floppyProfileUnitsInOrder.Count).ToArray());
        }

        Drive525 drive = floppyDrives[driveIndex];
        drive.Media = trackMedia;
        drive.ImagePath = imagePath;
    }

    private int RequireFloppyDriveIndex(int profileUnit)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(profileUnit, 1);
        if (!profileToFloppyDriveIndex.TryGetValue(profileUnit, out int driveIndex))
        {
            throw new ArgumentOutOfRangeException(
                nameof(profileUnit),
                profileUnit,
                "The profile unit is not a configured DrivePort floppy525 unit.");
        }

        return driveIndex;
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
        trapsRegistered = true;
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
        return runtime.HandleSmartPort(cpu, bus, context);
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

        int romUnits = Math.Max(1, runtime.HighestConfiguredUnit);
        romRegion = new FirmwareRom(BlockFirmwareImage.Create(slotNumber, romUnits, runtime.AnyRemovableConfiguredUnit));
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