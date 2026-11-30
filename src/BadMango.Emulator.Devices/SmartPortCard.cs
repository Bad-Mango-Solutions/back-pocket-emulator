// <copyright file="SmartPortCard.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using System.Text.Json;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Interfaces;
using BadMango.Emulator.Core.Interfaces.Cpu;
using BadMango.Emulator.Storage.Media;

using Serilog;

/// <summary>
/// SmartPort slot card backed by the shared block-device runtime.
/// </summary>
[DeviceType("smartport")]
public sealed class SmartPortCard : ISlotCard, IBlockDeviceController, IFlushableStorage, IResetReceiver, IDisposable, IProfileStorageCard
{
    private const byte ProdosEntryOffset = 0x80;
    private const byte SmartPortEntryOffset = 0x83;
    private readonly SlotIOHandlers handlers = new();
    private readonly ILogger logger;
    private readonly BlockDeviceRuntime runtime;
    private IEventContext? eventContext;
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
    public bool ExposesSmartPort => true;

    /// <inheritdoc />
    public int DriveCount => runtime.HighestConfiguredUnitIndex;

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
        configuredUnitCount = runtime.HighestConfiguredUnitIndex;
        if (IsMachineOff())
        {
            RegenerateFirmwareRom();
        }
    }

    /// <inheritdoc />
    public void Mount(int unitIndex, IBlockMedia media, string? imagePath, bool removable)
    {
        ArgumentNullException.ThrowIfNull(media);
        if (unitIndex is < 0 or > 7)
        {
            throw new ArgumentOutOfRangeException(nameof(unitIndex), "Unit index must be in the range 0..7.");
        }

        if (media.BlockSize != 512)
        {
            throw new ArgumentException($"Unit {unitIndex + 1} uses a block size of {media.BlockSize}, expected 512.", nameof(media));
        }

        if (media.BlockCount is < 1 or > 65535)
        {
            throw new ArgumentException($"Unit {unitIndex + 1} has block count {media.BlockCount}, expected 1..65535.", nameof(media));
        }

        Post(() =>
        {
            runtime.Mount(unitIndex, media, imagePath, removable);
            configuredUnitCount = runtime.HighestConfiguredUnitIndex;
            if (IsMachineOff())
            {
                RegenerateFirmwareRom();
            }
        });
    }

    /// <inheritdoc />
    public bool Eject(int unitIndex, EjectKind kind)
    {
        bool result = runtime.ProbeEject(unitIndex, kind);
        if (result)
        {
            Post(() => runtime.Eject(unitIndex, kind));
        }

        return result;
    }

    /// <inheritdoc />
    public void Flush(int unitIndex)
    {
        runtime.Flush(unitIndex);
    }

    /// <inheritdoc />
    public BlockUnitSnapshot GetUnit(int unitIndex) => runtime.GetUnit(unitIndex);

    /// <inheritdoc />
    public IBlockMedia? GetMedia(int unitIndex) => runtime.GetMedia(unitIndex);

    /// <inheritdoc />
    public void Initialize(IEventContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        eventContext = context;
        RegisterTrapsIfReady();
    }

    /// <inheritdoc />
    public void Reset()
    {
        runtime.ClearBusyFlag();
    }

    /// <inheritdoc />
    public void OnResetAsserted(Cycle cycle)
    {
        runtime.ClearBusyFlag();
    }

    /// <inheritdoc />
    public void OnResetReleased(Cycle cycle)
    {
        runtime.ClearBusyFlag();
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
            "SmartPort standard command entry.");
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