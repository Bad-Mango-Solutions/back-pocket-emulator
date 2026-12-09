// <copyright file="SmartPortCard.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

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
/// SmartPort slot card backed by the shared block-device runtime.
/// </summary>
[DeviceType("smartport")]
public sealed class SmartPortCard : ISlotCard, IBlockDeviceController, IFlushableStorage, IResetReceiver, IDisposable, IProfileStorageCard, IProfileIdentified
{
    private const byte BootEntryOffset = 0x10;
    private const byte ProdosEntryOffset = 0x80;
    private const byte SmartPortEntryOffset = 0x83;
    private readonly SlotIOHandlers handlers = new();
    private readonly ILogger logger;
    private readonly BlockDeviceRuntime runtime;
    private readonly BlockPrFailureGuard prFailureGuard = new();
    private IEventContext? eventContext;
    private string? profileId;
    private IBusTarget? romRegion;
    private int slotNumber;
    private int configuredUnitCount;
    private bool trapsRegistered;
    private bool firmwareOnlyLogged;

    /// <summary>
    /// Initializes a new instance of the <see cref="SmartPortCard"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    public SmartPortCard(ILogger logger)
        : this(new BlockTimingOptions(), logger)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SmartPortCard"/> class.
    /// </summary>
    /// <param name="timing">The runtime timing options.</param>
    /// <param name="logger">The logger.</param>
    public SmartPortCard(BlockTimingOptions timing, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(timing);
        ArgumentNullException.ThrowIfNull(logger);
        this.logger = logger.ForContext<SmartPortCard>();
        runtime = new BlockDeviceRuntime(timing, this.logger);

        for (byte offset = 0; offset < 0x10; offset++)
        {
            handlers.Set(offset, HandleIoRead, HandleIoWrite);
        }
    }

    /// <inheritdoc />
    public string Name => "SmartPort";

    /// <inheritdoc />
    public string DeviceType => "SmartPort";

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

    /// <inheritdoc />
    public int DriveCount => runtime.HighestConfiguredUnit;

    /// <summary>
    /// Creates a smartport card from profile configuration.
    /// </summary>
    /// <param name="cardConfig">The card configuration object.</param>
    /// <param name="logger">The logger.</param>
    /// <returns>The configured card.</returns>
    public static SmartPortCard FromProfileConfig(JsonElement? cardConfig, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        return new SmartPortCard(ParseTimingOptions(cardConfig), logger);
    }

    /// <summary>
    /// Adds or replaces one configured unit declaration.
    /// </summary>
    /// <param name="declaration">The drive declaration to add.</param>
    /// <param name="media">The optional mounted media.</param>
    /// <param name="imagePath">The optional mounted image path.</param>
    public void AddUnit(DriveDeclaration declaration, IBlockMedia? media, string? imagePath)
    {
        runtime.AddUnit(declaration, media, imagePath);
        configuredUnitCount = runtime.HighestConfiguredUnit;
        if (IsMachineOff())
        {
            RegenerateFirmwareRom();
        }
    }

    /// <inheritdoc />
    public void Mount(int unitIndex, IBlockMedia media, string? imagePath, bool removable)
    {
        runtime.ValidateMount(unitIndex, media);
        Post(() =>
        {
            runtime.Mount(unitIndex, media, imagePath, removable);
            configuredUnitCount = runtime.HighestConfiguredUnit;
            if (IsMachineOff())
            {
                RegenerateFirmwareRom();
            }
        });
    }

    /// <inheritdoc />
    public bool Eject(int unitIndex, EjectKind kind)
    {
        // The probe flushes on the caller thread and is the result this method returns.
        // Soft and unmount post a second flush so a write in the gap is persisted. That
        // posted flush can fail after the caller has already been told the eject worked;
        // DiskIIController.ApplyEject has the same window. Force already flushed and, when
        // that flush failed, already logged, so the posted finish only drops the media.
        bool eligible = runtime.ProbeEject(unitIndex, kind);
        if (!eligible)
        {
            return false;
        }

        Post(() => runtime.FinishEject(unitIndex, kind, flushAgain: kind != EjectKind.Force));
        return true;
    }

    /// <inheritdoc />
    public void Flush(int unitIndex)
    {
        runtime.Flush(unitIndex);
    }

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

    /// <inheritdoc />
    public void Initialize(IEventContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        eventContext = context;
        RegisterTrapsIfReady();
        DriveControllerRegistry.Sync(eventContext, this, slotNumber, profileId);
    }

    /// <inheritdoc />
    public void Reset()
    {
        runtime.ClearBusyFlag();
        runtime.ClearPendingBootUnit();

        // Power-on drops the PR# reboot window. Soft RESET leaves it: the reboot
        // this guard just allowed has to stay inside the window.
        prFailureGuard.Clear();
    }

    /// <inheritdoc />
    public void OnResetAsserted(Cycle cycle)
    {
        runtime.ClearBusyFlag();
        runtime.ClearPendingBootUnit();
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
                "Failed to flush RAM save image for unit {Unit} while disposing SmartPort card in slot {Slot}.",
                failure.Unit,
                slotNumber);
        }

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

        if (config.TryGetProperty("maxUnits", out _))
        {
            throw new InvalidOperationException("config.maxUnits is not a supported smartport key.");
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
            "SP_BOOT_ENTRY",
            TrapCategory.SlotFirmware,
            HandleBootEntryTrap,
            "SmartPort ordered scan and direct boot entry.");
        registry.RegisterSlotDependent(
            slotBase + ProdosEntryOffset,
            slotNumber,
            "SP_PRODOS",
            TrapCategory.SlotFirmware,
            HandleProdosTrap,
            "SmartPort ProDOS block entry.");
        registry.RegisterSlotDependent(
            slotBase + SmartPortEntryOffset,
            slotNumber,
            "SP_SMARTPORT",
            TrapCategory.SlotFirmware,
            HandleSmartPortTrap,
            "SmartPort command entry (standard and extended).");
        registry.RegisterSlotDependent(
            slotBase + (uint)BlockFirmwareImage.NonScanFailureOffset,
            slotNumber,
            "SP_PR_FAILURE",
            TrapCategory.SlotFirmware,
            HandlePrFailureTrap,
            "SmartPort non-scan boot failure. Reboots, unless this card already rebooted within five emulated seconds.");
        trapsRegistered = true;
    }

    private TrapResult HandleBootEntryTrap(ICpu cpu, IMemoryBus bus, IEventContext context)
    {
        ArgumentNullException.ThrowIfNull(cpu);
        ArgumentNullException.ThrowIfNull(bus);
        ArgumentNullException.ThrowIfNull(context);

        BootScanTrapController? policy = eventContext?.GetComponent<BootScanTrapController>();
        int? selectedUnit = null;
        bool scanEntry = policy?.ConsumePendingScanSlot(slotNumber, out selectedUnit) == true;
        if (!scanEntry && runtime.TryGetPendingBootUnit(out int pendingUnit))
        {
            scanEntry = true;
            selectedUnit = pendingUnit;
        }

        IReadOnlyList<int> units = scanEntry
            ? selectedUnit.HasValue
                ? [selectedUnit.Value]
                : policy!.GetScanSlotBootOrder(slotNumber)
            : selectedUnit.HasValue
                ? [selectedUnit.Value]
                : policy?.GetDirectSlotBootOrder(slotNumber) ?? DefaultBootOrder();

        foreach (int unit in units)
        {
            if (runtime.TryBootUnit(cpu, unit, slotNumber << 4))
            {
                return TrapResult.SuccessWithRedirect(new Cycle(8), 0x0801);
            }
        }

        Addr destination = scanEntry ? 0xFABA : (Addr)(SlotBase() + BlockFirmwareImage.NonScanFailureOffset);
        return TrapResult.SuccessWithRedirect(new Cycle(3), destination);
    }

    private IReadOnlyList<int> DefaultBootOrder()
    {
        var units = new int[runtime.HighestConfiguredUnit];
        for (int unit = 1; unit <= units.Length; unit++)
        {
            units[unit - 1] = unit;
        }

        return units;
    }

    private uint SlotBase() => 0xC000u + ((uint)slotNumber << 8);

    private TrapResult HandlePrFailureTrap(ICpu cpu, IMemoryBus bus, IEventContext context)
    {
        ArgumentNullException.ThrowIfNull(cpu);
        ArgumentNullException.ThrowIfNull(bus);
        ArgumentNullException.ThrowIfNull(context);

        // The CPU passes its own event context, which is not the machine, so the
        // clock comes from the context stored at initialization.
        IEventContext clock = eventContext ?? context;
        return prFailureGuard.Handle(cpu, clock, slotNumber, BlockPrFailureGuard.FallbackAddress(slotNumber), logger);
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

        int romUnits = Math.Max(1, configuredUnitCount);
        romRegion = new FirmwareRom(BlockFirmwareImage.Create(slotNumber, romUnits, runtime.AnyRemovableConfiguredUnit));
    }

    private bool IsMachineOff() => eventContext is IMachine machine && machine.State == MachineState.Off;

    private void LogFirmwareOnlyAccess()
    {
        if (firmwareOnlyLogged)
        {
            return;
        }

        logger.Information(
            "SmartPort card in slot {Slot} is firmware-only at $C0n0-$C0nF; reads return $00 and writes are ignored.",
            slotNumber);
        firmwareOnlyLogged = true;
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

    private byte HandleIoRead(byte offset, in BusAccess context)
    {
        if (!context.IsSideEffectFree)
        {
            LogFirmwareOnlyAccess();
        }

        return 0x00;
    }

    private void HandleIoWrite(byte offset, byte value, in BusAccess context)
    {
        if (!context.IsSideEffectFree)
        {
            LogFirmwareOnlyAccess();
        }
    }

    private sealed class FirmwareRom : IBusTarget
    {
        private readonly byte[] romBytes;

        public FirmwareRom(byte[] romBytes)
        {
            ArgumentNullException.ThrowIfNull(romBytes);
            if (romBytes.Length != 256)
            {
                throw new ArgumentException("SmartPort firmware ROM must be exactly 256 bytes.", nameof(romBytes));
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