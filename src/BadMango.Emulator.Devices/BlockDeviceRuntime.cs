// <copyright file="BlockDeviceRuntime.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using System.Diagnostics.CodeAnalysis;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Cpu;
using BadMango.Emulator.Core.Interfaces;
using BadMango.Emulator.Core.Interfaces.Cpu;
using BadMango.Emulator.Storage;
using BadMango.Emulator.Storage.Media;

using Serilog;
using Serilog.Events;

/// <summary>
/// Describes the DIB identity used for hard-disk fallback units.
/// </summary>
/// <param name="Type">The DIB device type byte.</param>
/// <param name="Id">The DIB identifier string.</param>
public readonly record struct HardDiskDibIdentity(byte Type, string Id);

/// <summary>
/// Implements ProDOS and SmartPort block-device command handling for mounted units.
/// </summary>
public sealed class BlockDeviceRuntime
{
    /// <summary>
    /// The default maximum unit count.
    /// </summary>
    public const int DefaultMaxUnits = 8;

    /// <summary>
    /// The largest supported maximum unit count.
    /// </summary>
    public const int MaximumMaxUnits = 127;

    private const int BlockSize = 512;
    private const byte ProdosCommandAddress = 0x42;
    private const byte ProdosUnitAddress = 0x43;
    private const byte ProdosBufferAddress = 0x44;
    private const byte ProdosBlockAddress = 0x46;
    private const byte ProdosDriveMask = 0x80;
    private const byte ProdosLowNibbleMask = 0x0F;
    private const ushort StackPage = 0x0100;
    private const int DibIdLength = 16;
    private const int DibStandardIdLengthOffset = 4;
    private const int DibStandardIdStringOffset = 5;
    private const int DibStandardDeviceTypeOffset = 21;
    private const int DibStandardDeviceSubtypeOffset = 22;
    private const int DibStandardFirmwareVersionLowOffset = 23;
    private const int DibStandardFirmwareVersionHighOffset = 24;
    private const int DibExtendedIdLengthOffset = 5;
    private const int DibExtendedIdStringOffset = 6;
    private const int DibExtendedDeviceTypeOffset = 22;
    private const int DibExtendedDeviceSubtypeOffset = 23;
    private const int DibExtendedFirmwareVersionLowOffset = 24;
    private const int DibExtendedFirmwareVersionHighOffset = 25;
    private const byte DibTypeRam = 0x00;
    private const byte DibTypeFloppy35 = 0x01;
    private const byte DibTypeFloppy525 = 0x0A;
    private const byte DibTypeHardDisk = 0x02;
    private const byte DibSubtypeRemovable = 0xC0;
    private const byte DibSubtypeNonRemovable = 0xE0;
    private const byte SmartPortStandardInlineBytes = 3;
    private const byte SmartPortExtendedInlineBytes = 5;
    private const byte SmartPortStatusParameterCount = 3;
    private const byte SmartPortReadWriteParameterCount = 3;
    private const byte SmartPortFormatParameterCount = 1;
    private const byte SmartPortControlParameterCount = 3;
    private const byte SmartPortInitParameterCount = 1;
    private const byte SmartPortStatusCodeDevice = 0;
    private const byte SmartPortStatusCodeDib = 3;
    private const byte SmartPortHostStatusInterruptNone = 0x40;
    private const int SmartPortHostStatusLength = 8;
    private const ushort SmartPortInterfaceVersion = 0x1000;
    private const byte SmartPortControlCodeClearDiskSwitched = 0;
    private const byte SmartPortControlCodeSoftEject = 4;
    private const ushort DibFirmwareVersion = 0x0100;
    private const byte DeviceStatusBlockDevice = 0x80;
    private const byte DeviceStatusWriteAllowed = 0x40;
    private const byte DeviceStatusReadAllowed = 0x20;
    private const byte DeviceStatusOnline = 0x10;
    private const byte DeviceStatusFormatAllowed = 0x08;
    private const byte DeviceStatusWriteProtected = 0x04;

    private readonly UnitState?[] units;
    private readonly byte[] transferBuffer = new byte[BlockSize];
    private readonly byte[] zeroBlock = new byte[BlockSize];
    private readonly BlockTimingOptions timing;
    private readonly ILogger logger;
    private readonly HardDiskDibIdentity hardDiskIdentity;
    private int unitCount;
    private bool busy;
    private int slot;
    private int? pendingBootUnit;
    private int? bootUnitSwap;

    /// <summary>
    /// Initializes a new instance of the <see cref="BlockDeviceRuntime"/> class.
    /// </summary>
    /// <param name="timing">The deterministic timing options.</param>
    /// <param name="logger">The logger.</param>
    public BlockDeviceRuntime(BlockTimingOptions timing, ILogger logger)
        : this(timing, new HardDiskDibIdentity(DibTypeHardDisk, "SMARTPORT"), logger, DefaultMaxUnits)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="BlockDeviceRuntime"/> class.
    /// </summary>
    /// <param name="timing">The deterministic timing options.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="maxUnits">The maximum 1-based unit number.</param>
    public BlockDeviceRuntime(BlockTimingOptions timing, ILogger logger, int maxUnits)
        : this(timing, new HardDiskDibIdentity(DibTypeHardDisk, "SMARTPORT"), logger, maxUnits)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="BlockDeviceRuntime"/> class.
    /// </summary>
    /// <param name="timing">The deterministic timing options.</param>
    /// <param name="maxUnits">The maximum 1-based unit number.</param>
    /// <param name="logger">The logger.</param>
    public BlockDeviceRuntime(BlockTimingOptions timing, int maxUnits, ILogger logger)
        : this(timing, new HardDiskDibIdentity(DibTypeHardDisk, "SMARTPORT"), logger, maxUnits)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="BlockDeviceRuntime"/> class.
    /// </summary>
    /// <param name="timing">The deterministic timing options.</param>
    /// <param name="hardDiskIdentity">The fallback hard-disk DIB identity.</param>
    /// <param name="logger">The logger.</param>
    public BlockDeviceRuntime(BlockTimingOptions timing, HardDiskDibIdentity hardDiskIdentity, ILogger logger)
        : this(timing, hardDiskIdentity, logger, DefaultMaxUnits)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="BlockDeviceRuntime"/> class.
    /// </summary>
    /// <param name="timing">The deterministic timing options.</param>
    /// <param name="hardDiskIdentity">The fallback hard-disk DIB identity.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="maxUnits">The maximum 1-based unit number.</param>
    public BlockDeviceRuntime(
        BlockTimingOptions timing,
        HardDiskDibIdentity hardDiskIdentity,
        ILogger logger,
        int maxUnits)
    {
        ArgumentNullException.ThrowIfNull(timing);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxUnits, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxUnits, MaximumMaxUnits);
        ValidateHardDiskIdentity(hardDiskIdentity, nameof(hardDiskIdentity));

        this.timing = timing;
        this.hardDiskIdentity = hardDiskIdentity;
        this.logger = logger.ForContext<BlockDeviceRuntime>();
        units = new UnitState?[maxUnits];
        MaxUnits = maxUnits;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="BlockDeviceRuntime"/> class.
    /// </summary>
    /// <param name="timing">The deterministic timing options.</param>
    /// <param name="hardDiskIdentity">The fallback hard-disk DIB identity.</param>
    /// <param name="maxUnits">The maximum 1-based unit number.</param>
    /// <param name="logger">The logger.</param>
    public BlockDeviceRuntime(
        BlockTimingOptions timing,
        HardDiskDibIdentity hardDiskIdentity,
        int maxUnits,
        ILogger logger)
        : this(timing, hardDiskIdentity, logger, maxUnits)
    {
    }

    private enum CommandKind
    {
        Status,
        Read,
        Write,
        Format,
        Control,
        Init,
    }

    /// <summary>
    /// Gets the maximum 1-based unit number supported by this runtime.
    /// </summary>
    public int MaxUnits { get; }

    /// <summary>
    /// Gets or sets the hosting slot number used for ProDOS unit-byte slot validation.
    /// </summary>
    /// <value>The slot number (1-7), or <c>0</c> to disable slot-bit validation.</value>
    public int Slot
    {
        get => slot;
        set
        {
            if (value is < 0 or > 7)
            {
                throw new ArgumentOutOfRangeException(nameof(value), "Slot must be in the range 0..7.");
            }

            slot = value;
        }
    }

    /// <summary>
    /// Gets the number of configured units, including empty bays.
    /// </summary>
    public int UnitCount => unitCount;

    /// <summary>
    /// Gets a value indicating whether a block command is currently in flight.
    /// </summary>
    public bool IsBusy => busy;

    /// <summary>
    /// Gets the highest 1-based unit number that is configured, or zero when no unit is configured.
    /// </summary>
    public int HighestConfiguredUnit
    {
        get
        {
            for (int index = MaxUnits - 1; index >= 0; index--)
            {
                if (units[index] is not null)
                {
                    return index + 1;
                }
            }

            return 0;
        }
    }

    /// <summary>
    /// Gets a value indicating whether any configured unit is removable.
    /// </summary>
    public bool AnyRemovableConfiguredUnit
    {
        get
        {
            foreach (UnitState? unit in units)
            {
                if (unit?.Declaration.Removable == true)
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>
    /// Arms scan-initiated boot for one unit.
    /// </summary>
    /// <param name="unit">The 1-based block unit.</param>
    /// <remarks>
    /// The next ProDOS block-zero read of logical unit 1 comes from this unit.
    /// For unit 3 or higher, logical unit 1 and that unit stay swapped on ProDOS
    /// <c>$Cn80</c> and SmartPort calls, including STATUS, until
    /// <see cref="ClearPendingBootUnit"/>.
    /// </remarks>
    public void SetPendingBootUnit(int unit)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(unit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(unit, MaxUnits);
        pendingBootUnit = unit;
        bootUnitSwap = unit >= 3 ? unit : null;
    }

    /// <summary>
    /// Clears pending boot-unit and active swap state.
    /// </summary>
    public void ClearPendingBootUnit()
    {
        pendingBootUnit = null;
        bootUnitSwap = null;
    }

    /// <summary>
    /// Gets the pending scan boot unit, when one has been armed on this runtime.
    /// </summary>
    /// <param name="unit">The 1-based pending unit.</param>
    /// <returns><see langword="true"/> when a pending unit exists.</returns>
    public bool TryGetPendingBootUnit(out int unit)
    {
        if (pendingBootUnit is int pending)
        {
            unit = pending;
            return true;
        }

        unit = 0;
        return false;
    }

    /// <summary>
    /// Loads block zero from a configured unit for a direct slot boot entry.
    /// </summary>
    /// <param name="cpu">The CPU receiving the boot block.</param>
    /// <param name="unit">The 1-based configured unit.</param>
    /// <param name="slotToken">The slot token to place in X and <c>$002B</c>.</param>
    /// <returns><see langword="true"/> when the unit has media and boot block was loaded.</returns>
    public bool TryBootUnit(ICpu cpu, int unit, int slotToken)
    {
        ArgumentNullException.ThrowIfNull(cpu);
        ArgumentOutOfRangeException.ThrowIfLessThan(unit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(unit, MaxUnits);

        UnitState? state = TryGetConfiguredUnit(unit);
        if (state?.Media is not IBlockMedia media)
        {
            return false;
        }

        media.ReadBlock(0, transferBuffer);
        BusBlockCopy.Write(cpu, 0x0800, transferBuffer);
        pendingBootUnit = null;
        bootUnitSwap = unit >= 3 ? unit : null;
        cpu.Registers.X.SetByte((byte)slotToken);
        cpu.Poke8(0x002B, (byte)slotToken);
        cpu.Poke8(ProdosUnitAddress, (byte)(slotToken | (unit == 2 ? ProdosDriveMask : 0)));
        return true;
    }

    /// <summary>
    /// Adds or replaces one configured unit.
    /// </summary>
    /// <param name="declaration">The unit declaration.</param>
    /// <param name="media">The mounted media, if any.</param>
    /// <param name="imagePath">The optional mounted image path.</param>
    public void AddUnit(DriveDeclaration declaration, IBlockMedia? media, string? imagePath)
    {
        ArgumentNullException.ThrowIfNull(declaration);
        ValidateUnitRange(declaration.Unit, MaxUnits);
        ValidateDeclarationKind(declaration.Kind);
        ValidateDeclarationBacking(declaration);
        ValidateRemovableFloppyDeclaration(declaration);
        ValidateMedia(media, declaration.Unit, declaration.Kind);
        ValidateRamDeclaration(declaration, media);

        int unitIndex = declaration.Unit - 1;
        UnitState? existing = units[unitIndex];
        bool replacementWithMountedMedia = existing is { Media: not null } && media is not null;
        bool diskSwitched = replacementWithMountedMedia;

        if (existing is null)
        {
            unitCount++;
        }

        units[unitIndex] = new UnitState(declaration, media, imagePath, diskSwitched);
    }

    /// <summary>
    /// Mounts block media in one configured unit.
    /// </summary>
    /// <param name="unitIndex">The zero-based unit index.</param>
    /// <param name="media">The block media to mount.</param>
    /// <param name="imagePath">The mounted image path, if any.</param>
    /// <param name="removable">Whether the mounted media is removable.</param>
    public void Mount(int unitIndex, IBlockMedia media, string? imagePath, bool removable)
    {
        ValidateMount(unitIndex, media);
        UnitState unit = GetConfiguredUnitByIndex(unitIndex);
        bool replacingMountedMedia = unit.Media is not null;
        unit.Declaration = unit.Declaration with { Removable = removable };
        unit.Media = media;
        unit.ImagePath = imagePath;
        unit.WritePending = false;
        unit.DiskSwitched |= replacingMountedMedia;
    }

    /// <summary>
    /// Replaces the mounted media reference for one configured unit.
    /// </summary>
    /// <param name="unitIndex">The zero-based unit index.</param>
    /// <param name="media">The mounted media, or <see langword="null"/> to expose no disk.</param>
    /// <param name="imagePath">The mounted image path, if any.</param>
    /// <param name="markDiskSwitched">Whether to set the disk-switched condition.</param>
    public void SetMountedMedia(int unitIndex, IBlockMedia? media, string? imagePath, bool markDiskSwitched)
    {
        if (media is not null)
        {
            ValidateMount(unitIndex, media);
        }
        else if ((uint)unitIndex >= MaxUnits || units[unitIndex] is null)
        {
            throw new ArgumentOutOfRangeException(
                nameof(unitIndex),
                $"Unit index must be in the range 0..{MaxUnits - 1}.");
        }

        UnitState unit = GetConfiguredUnitByIndex(unitIndex);
        unit.Media = media;
        unit.ImagePath = imagePath;
        unit.WritePending = false;
        unit.DiskSwitched |= markDiskSwitched;
    }

    /// <summary>
    /// Ejects media from one configured unit.
    /// </summary>
    /// <param name="unitIndex">The zero-based unit index.</param>
    /// <param name="kind">The eject behavior.</param>
    /// <returns><see langword="true"/> if media was removed; otherwise, <see langword="false"/>.</returns>
    public bool Eject(int unitIndex, EjectKind kind)
    {
        UnitState unit = GetConfiguredUnitByIndex(unitIndex);
        if (!IsEjectAllowed(unit, kind))
        {
            return false;
        }

        if (!FlushForEject(unit, kind))
        {
            return false;
        }

        ClearUnit(unit);
        return true;
    }

    /// <summary>
    /// Flushes pending writes for one configured unit.
    /// </summary>
    /// <param name="unitIndex">The zero-based unit index.</param>
    public void Flush(int unitIndex)
    {
        if ((uint)unitIndex >= MaxUnits || units[unitIndex] is not UnitState configured)
        {
            return;
        }

        configured.Media?.Flush();
        configured.WritePending = false;
    }

    /// <summary>
    /// Gets a value indicating whether one configured unit has unflushed block writes.
    /// </summary>
    /// <param name="unitIndex">The zero-based unit index.</param>
    /// <returns><see langword="true"/> when the configured unit has unflushed writes.</returns>
    public bool HasPendingWrite(int unitIndex)
    {
        if ((uint)unitIndex >= MaxUnits || units[unitIndex] is not UnitState configured)
        {
            return false;
        }

        return configured.WritePending;
    }

    /// <summary>
    /// Gets a snapshot of one configured unit.
    /// </summary>
    /// <param name="unitIndex">The zero-based unit index.</param>
    /// <returns>The unit snapshot.</returns>
    public BlockUnitSnapshot GetUnit(int unitIndex)
    {
        UnitState unit = GetConfiguredUnitByIndex(unitIndex);
        IBlockMedia? media = unit.Media;
        bool writeProtect = unit.Declaration.WriteProtect || (media?.IsReadOnly ?? false);
        return new(
            HasMedia: media is not null,
            Removable: unit.Declaration.Removable,
            WriteProtect: writeProtect,
            DiskSwitched: unit.DiskSwitched,
            Kind: unit.Declaration.Kind,
            BlockSize: media?.BlockSize ?? 0,
            BlockCount: media?.BlockCount ?? 0,
            ImagePath: unit.ImagePath);
    }

    /// <summary>
    /// Attempts to get a snapshot of a 1-based configured unit.
    /// </summary>
    /// <param name="unit">The 1-based unit number.</param>
    /// <param name="snapshot">The unit snapshot when configured.</param>
    /// <returns><see langword="true"/> when the unit is configured.</returns>
    public bool TryGetUnit(int unit, out BlockUnitSnapshot snapshot)
    {
        if (unit >= 1 && unit <= MaxUnits && units[unit - 1] is not null)
        {
            snapshot = GetUnit(unit - 1);
            return true;
        }

        snapshot = default;
        return false;
    }

    /// <summary>
    /// Checks whether an eject can succeed and performs the synchronous flush probe.
    /// </summary>
    /// <param name="unitIndex">The zero-based unit index.</param>
    /// <param name="kind">The eject behavior.</param>
    /// <returns><see langword="true"/> if eject is eligible; otherwise, <see langword="false"/>.</returns>
    public bool ProbeEject(int unitIndex, EjectKind kind)
    {
        if (!TryGetConfiguredUnit(unitIndex, out UnitState? unit) || !IsEjectAllowed(unit, kind))
        {
            return false;
        }

        return FlushForEject(unit, kind);
    }

    /// <summary>
    /// Gets media from one configured unit.
    /// </summary>
    /// <param name="unitIndex">The zero-based unit index.</param>
    /// <returns>The mounted media, or <see langword="null"/>.</returns>
    public IBlockMedia? GetMedia(int unitIndex)
    {
        UnitState unit = GetConfiguredUnitByIndex(unitIndex);
        return unit.Media;
    }

    /// <summary>
    /// Clears the busy flag set while command handlers are executing.
    /// </summary>
    public void ClearBusyFlag()
    {
        busy = false;
    }

    /// <summary>
    /// Flushes and disposes all configured RAM unit media.
    /// </summary>
    /// <returns>A list of flush failures encountered per unit.</returns>
    public IReadOnlyList<(int Unit, Exception Error)> FlushAndDisposeRamUnits()
    {
        var failures = new List<(int Unit, Exception Error)>();
        foreach (UnitState? unit in units)
        {
            if (unit?.Declaration.Backing != VolumeBacking.Ram || unit.Media is null)
            {
                continue;
            }

            IBlockMedia media = unit.Media;
            try
            {
                using var disposable = media as IDisposable;
                media.Flush();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failures.Add((unit.Declaration.Unit, ex));
            }
            finally
            {
                unit.Media = null;
                unit.ImagePath = null;
            }
        }

        return failures;
    }

    /// <summary>
    /// Handles a trap entry for the ProDOS command interface.
    /// </summary>
    /// <param name="cpu">The CPU instance.</param>
    /// <param name="bus">The memory bus.</param>
    /// <param name="context">The event context.</param>
    /// <returns>A handled trap result that returns via RTS.</returns>
    public TrapResult HandleProdos(ICpu cpu, IMemoryBus bus, IEventContext context)
    {
        ArgumentNullException.ThrowIfNull(cpu);
        ArgumentNullException.ThrowIfNull(bus);
        ArgumentNullException.ThrowIfNull(context);

        busy = true;
        try
        {
            byte command = cpu.Read8(ProdosCommandAddress);
            byte unitByte = cpu.Read8(ProdosUnitAddress);
            ushort bufferAddress = ReadWord(cpu, ProdosBufferAddress);
            ushort blockNumber = ReadWord(cpu, ProdosBlockAddress);

            byte resultCode;
            CommandKind commandKind;
            int blocksTransferred = 0;

            UnitState? unitState;
            byte resolveResult;

            // Units 1 and 2 stay a one-shot: after this read the firmware unit byte already names them.
            // Unit 3+ keeps a symmetric swap, so this call resolves the unit byte the same way later calls do.
            if (pendingBootUnit.HasValue && !bootUnitSwap.HasValue)
            {
                int pendingUnit = pendingBootUnit.Value;
                pendingBootUnit = null;
                unitState = TryGetConfiguredUnit(pendingUnit);
                resolveResult = unitState is null ? SmartPortError.NoDevice : SmartPortError.Ok;
            }
            else
            {
                pendingBootUnit = null;
                if (!TryResolveProdosUnit(unitByte, out unitState, out resolveResult))
                {
                    resolveResult = resolveResult == 0 ? SmartPortError.BadUnit : resolveResult;
                }
            }

            if (resolveResult != SmartPortError.Ok)
            {
                resultCode = resolveResult;
                commandKind = CommandKind.Status;
            }
            else
            {
                resultCode = command switch
                {
                    SmartPortCommand.Status => ExecuteProdosStatus(unitState!, out commandKind),
                    SmartPortCommand.Read => ExecuteRead(unitState!, cpu, bufferAddress, blockNumber, out commandKind),
                    SmartPortCommand.Write => ExecuteWrite(unitState!, cpu, bufferAddress, blockNumber, out commandKind),
                    SmartPortCommand.Format => ExecuteFormat(unitState!, out commandKind),
                    _ => SetBadCommand(out commandKind),
                };

                if (resultCode == SmartPortError.Ok && command == SmartPortCommand.Status && unitState!.Media is not null)
                {
                    int blockCount = unitState!.Media.BlockCount;
                    cpu.Registers.X.SetByte((byte)(blockCount & 0xFF));
                    cpu.Registers.Y.SetByte((byte)((blockCount >> 8) & 0xFF));
                }

                if (resultCode == SmartPortError.Ok && command is SmartPortCommand.Read or SmartPortCommand.Write or SmartPortCommand.Format)
                {
                    blocksTransferred = 1;
                }
            }

            LogProdos(command, unitByte, blockNumber, resultCode);
            SetResult(cpu, resultCode);
            return TrapResult.Success(GetCycles(commandKind, blocksTransferred));
        }
        finally
        {
            busy = false;
        }
    }

    /// <summary>
    /// Handles a trap entry for the SmartPort command interface.
    /// </summary>
    /// <param name="cpu">The CPU instance.</param>
    /// <param name="bus">The memory bus.</param>
    /// <param name="context">The event context.</param>
    /// <returns>A handled trap result that returns via RTS.</returns>
    public TrapResult HandleSmartPort(ICpu cpu, IMemoryBus bus, IEventContext context)
    {
        ArgumentNullException.ThrowIfNull(cpu);
        ArgumentNullException.ThrowIfNull(bus);
        ArgumentNullException.ThrowIfNull(context);

        busy = true;
        try
        {
            ushort stackedReturnAddress = ReadStackedReturnAddress(cpu);
            ushort inlineAddress = (ushort)(stackedReturnAddress + 1);

            byte command = cpu.Read8(inlineAddress);
            bool isExtendedCommand = IsExtendedCommand(command);
            byte baseCommand = NormalizeCommand(command);

            RewriteStackedReturnAddress(
                cpu,
                (ushort)(stackedReturnAddress + (isExtendedCommand ? SmartPortExtendedInlineBytes : SmartPortStandardInlineBytes)));

            if (!TryResolveParameterListAddress(cpu, inlineAddress, isExtendedCommand, out ushort parameterListAddress))
            {
                CommandKind unsupportedAddressKind = ResolveCommandKind(baseCommand);
                LogRejectedSmartPortPointer(command);
                WriteSmartPortTransferredByteCount(cpu, bytesTransferred: 0);
                SetResult(cpu, SmartPortError.UnsupportedAddress);
                return TrapResult.Success(GetCycles(unsupportedAddressKind, blocksTransferred: 0));
            }

            CommandKind commandKind;
            int blocksTransferred = 0;
            int bytesTransferred = 0;

            byte resultCode = isExtendedCommand
                ? baseCommand switch
                {
                    SmartPortCommand.Status => ExecuteSmartPortStatusExtended(cpu, parameterListAddress, out commandKind, out bytesTransferred),
                    SmartPortCommand.Read => ExecuteSmartPortReadExtended(cpu, parameterListAddress, out commandKind, out bytesTransferred),
                    SmartPortCommand.Write => ExecuteSmartPortWriteExtended(cpu, parameterListAddress, out commandKind),
                    SmartPortCommand.Format => ExecuteSmartPortFormat(cpu, parameterListAddress, out commandKind),
                    SmartPortCommand.Control => ExecuteSmartPortControlExtended(cpu, parameterListAddress, out commandKind),
                    SmartPortCommand.Init => ExecuteSmartPortInit(cpu, parameterListAddress, out commandKind),
                    _ => SetBadCommand(out commandKind),
                }
                : baseCommand switch
                {
                    SmartPortCommand.Status => ExecuteSmartPortStatus(cpu, parameterListAddress, out commandKind, out bytesTransferred),
                    SmartPortCommand.Read => ExecuteSmartPortRead(cpu, parameterListAddress, out commandKind, out bytesTransferred),
                    SmartPortCommand.Write => ExecuteSmartPortWrite(cpu, parameterListAddress, out commandKind),
                    SmartPortCommand.Format => ExecuteSmartPortFormat(cpu, parameterListAddress, out commandKind),
                    SmartPortCommand.Control => ExecuteSmartPortControl(cpu, parameterListAddress, out commandKind),
                    SmartPortCommand.Init => ExecuteSmartPortInit(cpu, parameterListAddress, out commandKind),
                    _ => SetBadCommand(out commandKind),
                };

            if (resultCode == SmartPortError.Ok && baseCommand is SmartPortCommand.Read or SmartPortCommand.Write or SmartPortCommand.Format)
            {
                blocksTransferred = 1;
            }

            LogSmartPort(cpu, command, parameterListAddress, resultCode);
            WriteSmartPortTransferredByteCount(cpu, resultCode == SmartPortError.Ok ? bytesTransferred : 0);
            SetResult(cpu, resultCode);
            return TrapResult.Success(GetCycles(commandKind, blocksTransferred));
        }
        finally
        {
            busy = false;
        }
    }

    /// <summary>
    /// Drops media after <see cref="ProbeEject"/> has already reported that the eject can proceed.
    /// </summary>
    /// <param name="unitIndex">The zero-based unit index.</param>
    /// <param name="kind">The eject behavior.</param>
    /// <param name="flushAgain">
    /// <see langword="true"/> to flush once more before dropping the media. Force ejects pass
    /// <see langword="false"/> because the probe already flushed and logged.
    /// </param>
    internal void FinishEject(int unitIndex, EjectKind kind, bool flushAgain)
    {
        if (!TryGetConfiguredUnit(unitIndex, out UnitState? unit) || !IsEjectAllowed(unit, kind))
        {
            return;
        }

        // Soft and unmount flushes run again here. A write can land after the probe
        // succeeded, and this flush can then fail; the caller was already told the
        // eject worked. DiskIIController.ApplyEject has the same window. Force skips
        // this flush so a failed probe flush is not logged a second time.
        if (flushAgain)
        {
            _ = FlushForEject(unit, kind);
        }

        ClearUnit(unit);
    }

    /// <summary>
    /// Rejects a mount that the runtime cannot apply.
    /// </summary>
    /// <param name="unitIndex">The zero-based unit index.</param>
    /// <param name="media">The block media to mount.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="media"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="unitIndex"/> is outside the supported unit range.</exception>
    /// <exception cref="ArgumentException">
    /// Thrown when the unit is not configured or the media geometry is not a legal block volume.
    /// </exception>
    internal void ValidateMount(int unitIndex, IBlockMedia media)
    {
        ArgumentNullException.ThrowIfNull(media);
        if ((uint)unitIndex >= MaxUnits)
        {
            throw new ArgumentOutOfRangeException(
                nameof(unitIndex),
                $"Unit index must be in the range 0..{MaxUnits - 1}.");
        }

        UnitState? configuredUnit = units[unitIndex];
        if (configuredUnit is null)
        {
            throw new ArgumentException($"Unit index {unitIndex} is not configured.", nameof(unitIndex));
        }

        ValidateMedia(media, unitIndex + 1, configuredUnit.Declaration.Kind);
    }

    private static void ClearUnit(UnitState unit)
    {
        unit.Media = null;
        unit.ImagePath = null;
        unit.WritePending = false;
        unit.DiskSwitched = false;
    }

    private static ushort ReadWord(ICpu cpu, ushort address)
    {
        byte low = cpu.Read8(address);
        byte high = cpu.Read8((ushort)(address + 1));
        return (ushort)(low | (high << 8));
    }

    private static byte SetBadCommand(out CommandKind commandKind)
    {
        commandKind = CommandKind.Status;
        return SmartPortError.BadCommand;
    }

    private static bool IsExtendedCommand(byte command) => (command & SmartPortCommand.ExtendedBit) != 0;

    private static byte NormalizeCommand(byte command)
        => IsExtendedCommand(command) ? (byte)(command & ~SmartPortCommand.ExtendedBit) : command;

    private static CommandKind ResolveCommandKind(byte command)
        => command switch
        {
            SmartPortCommand.Read => CommandKind.Read,
            SmartPortCommand.Write => CommandKind.Write,
            SmartPortCommand.Format => CommandKind.Format,
            SmartPortCommand.Control => CommandKind.Control,
            SmartPortCommand.Init => CommandKind.Init,
            _ => CommandKind.Status,
        };

    private static bool TryResolveParameterListAddress(ICpu cpu, ushort inlineAddress, bool isExtendedCommand, out ushort parameterListAddress)
    {
        parameterListAddress = ReadWord(cpu, (ushort)(inlineAddress + 1));
        if (!isExtendedCommand)
        {
            return true;
        }

        return IsLongwordPointerInBankZero(cpu, (ushort)(inlineAddress + 1));
    }

    private static bool IsLongwordPointerInBankZero(ICpu cpu, ushort address)
    {
        byte bank = cpu.Read8((ushort)(address + 2));
        byte top = cpu.Read8((ushort)(address + 3));
        return bank == 0 && top == 0;
    }

    private static uint ReadUInt24(ICpu cpu, ushort address)
        => (uint)cpu.Read8(address)
            | ((uint)cpu.Read8((ushort)(address + 1)) << 8)
            | ((uint)cpu.Read8((ushort)(address + 2)) << 16);

    private static uint ReadUInt32(ICpu cpu, ushort address)
        => (uint)cpu.Read8(address)
            | ((uint)cpu.Read8((ushort)(address + 1)) << 8)
            | ((uint)cpu.Read8((ushort)(address + 2)) << 16)
            | ((uint)cpu.Read8((ushort)(address + 3)) << 24);

    private static void ValidateUnitRange(int unit, int maxUnits)
    {
        if (unit < 1 || unit > maxUnits)
        {
            throw new ArgumentOutOfRangeException(nameof(unit), $"Unit must be in the range 1..{maxUnits}.");
        }
    }

    private static void ValidateDeclarationKind(VolumeKind kind)
    {
        if (kind is VolumeKind.Floppy35 or VolumeKind.Floppy525 or VolumeKind.HardDisk or VolumeKind.Ram or VolumeKind.Network)
        {
            return;
        }

        throw new ArgumentException($"Unsupported block-device kind '{kind}'.", nameof(kind));
    }

    private static void ValidateDeclarationBacking(DriveDeclaration declaration)
    {
        if (declaration.Backing == VolumeBacking.Ram && declaration.Kind != VolumeKind.Ram)
        {
            throw new ArgumentException("RAM backing requires kind 'ram'.", nameof(declaration));
        }

        if (declaration.Kind == VolumeKind.Ram && declaration.Backing != VolumeBacking.Ram)
        {
            throw new ArgumentException("Kind 'ram' requires RAM backing.", nameof(declaration));
        }
    }

    private static void ValidateRamDeclaration(DriveDeclaration declaration, IBlockMedia? media)
    {
        if (declaration.Kind != VolumeKind.Ram)
        {
            return;
        }

        if (declaration.Removable)
        {
            throw new ArgumentException("RAM volumes cannot be removable.", nameof(declaration));
        }

        if (declaration.Blocks.HasValue && declaration.Blocks.Value is < 1 or > BlockVolumeLimits.MaxBlocks)
        {
            throw new ArgumentException($"RAM volume blocks must be in the range 1..{BlockVolumeLimits.MaxBlocks}.", nameof(declaration));
        }

        if (media is null)
        {
            throw new ArgumentException("RAM volumes require mounted media.", nameof(media));
        }

        if (declaration.Blocks.HasValue && declaration.Blocks.Value != media.BlockCount)
        {
            throw new ArgumentException(
                $"RAM volume blocks {declaration.Blocks.Value} do not match media block count {media.BlockCount}.",
                nameof(declaration));
        }
    }

    private static void ValidateRemovableFloppyDeclaration(DriveDeclaration declaration)
    {
        if (declaration.Kind is not (VolumeKind.Floppy35 or VolumeKind.Floppy525))
        {
            return;
        }

        string kind = declaration.Kind.ToString();
        if (!declaration.Removable)
        {
            throw new ArgumentException(
                $"{kind} volumes must be removable. removable false contradicts kind '{kind}'.",
                nameof(declaration));
        }

        if (declaration.Blocks.HasValue && !BlockDriveMediaSizes.IsAllowed(kind, declaration.Blocks.Value))
        {
            throw new ArgumentException(
                $"Unit {declaration.Unit} {BlockDriveMediaSizes.FormatMiss(kind, declaration.Blocks.Value)}",
                nameof(declaration));
        }
    }

    private static void ValidateMedia(IBlockMedia? media, int unit, VolumeKind kind)
    {
        if (media is null)
        {
            return;
        }

        if (media.BlockSize != BlockSize)
        {
            throw new ArgumentException($"Unit {unit} uses a block size of {media.BlockSize}, expected {BlockSize}.", nameof(media));
        }

        if (media.BlockCount is < 1 or > BlockVolumeLimits.MaxBlocks)
        {
            throw new ArgumentException($"Unit {unit} has block count {media.BlockCount}, expected 1..{BlockVolumeLimits.MaxBlocks}.", nameof(media));
        }

        if (BlockDriveMediaSizes.HasCompatibilityList(kind.ToString())
            && !BlockDriveMediaSizes.IsAllowed(kind.ToString(), media.BlockCount))
        {
            throw new ArgumentException(
                $"Unit {unit} {BlockDriveMediaSizes.FormatMiss(kind.ToString(), media.BlockCount)}",
                nameof(media));
        }
    }

    private static void ValidateHardDiskIdentity(HardDiskDibIdentity identity, string paramName)
    {
        string id = identity.Id;
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new ArgumentException("Hard-disk DIB identity string is required.", paramName);
        }

        if (id.Length > DibIdLength)
        {
            throw new ArgumentException(
                $"Hard-disk DIB identity must fit the {DibIdLength}-byte DIB ID field.",
                paramName);
        }

        if (!IsPrintableAscii(id))
        {
            throw new ArgumentException("Hard-disk DIB identity must be printable ASCII.", paramName);
        }
    }

    private static bool IsPrintableAscii(string value)
    {
        foreach (char character in value)
        {
            if (character is < (char)0x20 or > (char)0x7E)
            {
                return false;
            }
        }

        return true;
    }

    private static void SetResult(ICpu cpu, byte resultCode)
    {
        cpu.Registers.A.SetByte(resultCode);
        cpu.Registers.P.SetCarry(resultCode != SmartPortError.Ok);
    }

    private static void WriteSmartPortTransferredByteCount(ICpu cpu, int bytesTransferred)
    {
        cpu.Registers.X.SetByte((byte)(bytesTransferred & 0xFF));
        cpu.Registers.Y.SetByte((byte)((bytesTransferred >> 8) & 0xFF));
    }

    private static int ResolveSmartPortStatusTransferredBytes(byte statusCode, bool extendedLayout)
        => statusCode switch
        {
            SmartPortStatusCodeDevice => extendedLayout ? 5 : 4,
            SmartPortStatusCodeDib => extendedLayout ? 26 : 25,
            _ => 0,
        };

    private static void WriteUnitZeroSmartPortStatus(ICpu cpu, ushort statusBufferAddress, int highestConfiguredUnit)
    {
        cpu.Write8(statusBufferAddress, (byte)highestConfiguredUnit);
        cpu.Write8((ushort)(statusBufferAddress + 1), SmartPortHostStatusInterruptNone);
        cpu.Write8((ushort)(statusBufferAddress + 2), 0x00);
        cpu.Write8((ushort)(statusBufferAddress + 3), 0x00);
        cpu.Write8((ushort)(statusBufferAddress + 4), (byte)(SmartPortInterfaceVersion & 0xFF));
        cpu.Write8((ushort)(statusBufferAddress + 5), (byte)((SmartPortInterfaceVersion >> 8) & 0xFF));
        cpu.Write8((ushort)(statusBufferAddress + 6), 0x00);
        cpu.Write8((ushort)(statusBufferAddress + 7), 0x00);
    }

    private static bool IsWriteProtected(UnitState unit, IBlockMedia media)
        => unit.Declaration.WriteProtect || media.IsReadOnly;

    private static byte BuildDeviceStatusByte(bool isOnline, bool isWriteProtected)
    {
        byte status = DeviceStatusBlockDevice | DeviceStatusReadAllowed | DeviceStatusFormatAllowed;
        if (isOnline)
        {
            status |= DeviceStatusOnline;
        }

        if (isWriteProtected)
        {
            status |= DeviceStatusWriteProtected;
        }
        else
        {
            status |= DeviceStatusWriteAllowed;
        }

        return status;
    }

    private static void WriteBlockCount(ICpu cpu, ushort startAddress, uint blockCount, bool extendedLayout)
    {
        cpu.Write8(startAddress, (byte)(blockCount & 0xFF));
        cpu.Write8((ushort)(startAddress + 1), (byte)((blockCount >> 8) & 0xFF));
        cpu.Write8((ushort)(startAddress + 2), (byte)((blockCount >> 16) & 0xFF));
        if (extendedLayout)
        {
            cpu.Write8((ushort)(startAddress + 3), (byte)((blockCount >> 24) & 0xFF));
        }
    }

    private (byte Type, string Id) GetDibIdentity(VolumeKind kind)
    {
        return kind switch
        {
            VolumeKind.Ram => (DibTypeRam, "RAM"),
            VolumeKind.Floppy35 => (DibTypeFloppy35, "UNIDISK"),
            VolumeKind.Floppy525 => (DibTypeFloppy525, "FLOPPY525"),
            VolumeKind.Network => (DibTypeHardDisk, "WORKSTATION"),
            _ => (hardDiskIdentity.Type, hardDiskIdentity.Id),
        };
    }

    private bool TryGetConfiguredUnit(int unitIndex, [NotNullWhen(true)] out UnitState? unit)
    {
        if ((uint)unitIndex >= MaxUnits)
        {
            unit = null;
            return false;
        }

        unit = units[unitIndex];
        return unit is not null;
    }

    private bool IsEjectAllowed(UnitState unit, EjectKind kind)
        => unit.Declaration.Removable
            && unit.Media is not null
            && !(busy && kind is EjectKind.Soft or EjectKind.Unmount);

    private bool FlushForEject(UnitState unit, EjectKind kind)
    {
        IBlockMedia? media = unit.Media;
        if (media is null)
        {
            return false;
        }

        try
        {
            media.Flush();
            unit.WritePending = false;
            return true;
        }
        catch (ObjectDisposedException ex)
        {
            if (logger.IsEnabled(LogEventLevel.Debug))
            {
                logger.Debug(
                    ex,
                    "Eject flush skipped for unit {Unit}: image backend was already closed.",
                    unit.Declaration.Unit);
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (kind == EjectKind.Force)
            {
                logger.Warning(ex, "Force eject flush failed for unit {Unit}.", unit.Declaration.Unit);
                return true;
            }

            logger.Warning(ex, "Eject flush failed for unit {Unit}.", unit.Declaration.Unit);
            return false;
        }
    }

    private bool TryResolveProdosUnit(byte unitByte, [NotNullWhen(true)] out UnitState? unitState, out byte resultCode)
    {
        unitState = null;
        resultCode = SmartPortError.BadUnit;
        int unitNumber;

        if (slot != 0)
        {
            int unitSlot = (unitByte & 0x70) >> 4;
            if (slot == 5 && unitSlot == 2)
            {
                unitNumber = (unitByte & ProdosDriveMask) == 0 ? 3 : 4;
            }
            else if (unitSlot == slot)
            {
                unitNumber = (unitByte & ProdosDriveMask) == 0 ? 1 : 2;
            }
            else
            {
                return false;
            }
        }
        else
        {
            unitNumber = (unitByte & ProdosDriveMask) == 0 ? 1 : 2;
        }

        if ((unitByte & ProdosLowNibbleMask) != 0)
        {
            return false;
        }

        unitState = TryGetConfiguredUnit(MapLogicalToPhysicalUnit(unitNumber));
        resultCode = unitState is null ? SmartPortError.NoDevice : SmartPortError.Ok;
        return unitState is not null;
    }

    private UnitState? TryGetConfiguredUnit(int unitNumber)
        => unitNumber >= 1 && unitNumber <= MaxUnits ? units[unitNumber - 1] : null;

    private bool TryGetSmartPortUnit(byte unitNumber, out UnitState? unitState)
    {
        unitState = null;
        if (unitNumber < 1 || unitNumber > MaxUnits)
        {
            return false;
        }

        int physicalUnit = MapLogicalToPhysicalUnit(unitNumber);
        unitState = units[physicalUnit - 1];
        return true;
    }

    private int MapLogicalToPhysicalUnit(int logicalUnit)
        => bootUnitSwap switch
        {
            int swappedUnit when logicalUnit == 1 => swappedUnit,
            int swappedUnit when logicalUnit == swappedUnit => 1,
            _ => logicalUnit,
        };

    private byte ExecuteSmartPortStatus(ICpu cpu, ushort parameterListAddress, out CommandKind commandKind, out int bytesTransferred)
        => ExecuteSmartPortStatusCore(cpu, parameterListAddress, out commandKind, out bytesTransferred, extendedLayout: false);

    private byte ExecuteSmartPortStatusExtended(ICpu cpu, ushort parameterListAddress, out CommandKind commandKind, out int bytesTransferred)
        => ExecuteSmartPortStatusCore(cpu, parameterListAddress, out commandKind, out bytesTransferred, extendedLayout: true);

    private byte ExecuteSmartPortStatusCore(ICpu cpu, ushort parameterListAddress, out CommandKind commandKind, out int bytesTransferred, bool extendedLayout)
    {
        commandKind = CommandKind.Status;
        bytesTransferred = 0;
        if (cpu.Read8(parameterListAddress) != SmartPortStatusParameterCount)
        {
            return SmartPortError.BadParamCount;
        }

        byte unitNumber = cpu.Read8((ushort)(parameterListAddress + 1));
        ushort statusBufferAddress = ReadWord(cpu, (ushort)(parameterListAddress + 2));
        if (extendedLayout && !IsLongwordPointerInBankZero(cpu, (ushort)(parameterListAddress + 2)))
        {
            return SmartPortError.UnsupportedAddress;
        }

        byte statusCode = cpu.Read8((ushort)(parameterListAddress + (extendedLayout ? 6 : 4)));

        if (unitNumber == 0)
        {
            if (statusCode != SmartPortStatusCodeDevice)
            {
                return SmartPortError.BadCommand;
            }

            WriteUnitZeroSmartPortStatus(cpu, statusBufferAddress, HighestConfiguredUnit);
            bytesTransferred = SmartPortHostStatusLength;
            return SmartPortError.Ok;
        }

        if (!TryGetSmartPortUnit(unitNumber, out UnitState? unitState))
        {
            return SmartPortError.BadUnit;
        }

        if (unitState is null)
        {
            return SmartPortError.NoDevice;
        }

        byte resultCode = ExecuteStatus(unitState, cpu, statusBufferAddress, statusCode, out commandKind, extendedLayout);
        if (resultCode == SmartPortError.Ok)
        {
            bytesTransferred = ResolveSmartPortStatusTransferredBytes(statusCode, extendedLayout);
        }

        return resultCode;
    }

    private byte ExecuteSmartPortRead(ICpu cpu, ushort parameterListAddress, out CommandKind commandKind, out int bytesTransferred)
        => ExecuteSmartPortReadCore(cpu, parameterListAddress, out commandKind, out bytesTransferred, extendedLayout: false);

    private byte ExecuteSmartPortReadExtended(ICpu cpu, ushort parameterListAddress, out CommandKind commandKind, out int bytesTransferred)
        => ExecuteSmartPortReadCore(cpu, parameterListAddress, out commandKind, out bytesTransferred, extendedLayout: true);

    private byte ExecuteSmartPortReadCore(ICpu cpu, ushort parameterListAddress, out CommandKind commandKind, out int bytesTransferred, bool extendedLayout)
    {
        commandKind = CommandKind.Read;
        bytesTransferred = 0;
        if (cpu.Read8(parameterListAddress) != SmartPortReadWriteParameterCount)
        {
            return SmartPortError.BadParamCount;
        }

        byte unitNumber = cpu.Read8((ushort)(parameterListAddress + 1));
        if (!TryGetSmartPortUnit(unitNumber, out UnitState? unitState))
        {
            return SmartPortError.BadUnit;
        }

        if (unitState is null)
        {
            return SmartPortError.NoDevice;
        }

        ushort bufferAddress = ReadWord(cpu, (ushort)(parameterListAddress + 2));
        if (extendedLayout && !IsLongwordPointerInBankZero(cpu, (ushort)(parameterListAddress + 2)))
        {
            return SmartPortError.UnsupportedAddress;
        }

        uint blockNumber = extendedLayout
            ? ReadUInt32(cpu, (ushort)(parameterListAddress + 6))
            : ReadUInt24(cpu, (ushort)(parameterListAddress + 4));

        byte resultCode = ExecuteRead(unitState, cpu, bufferAddress, blockNumber, out commandKind);
        if (resultCode == SmartPortError.Ok)
        {
            bytesTransferred = BlockSize;
        }

        return resultCode;
    }

    private byte ExecuteSmartPortWrite(ICpu cpu, ushort parameterListAddress, out CommandKind commandKind)
        => ExecuteSmartPortWriteCore(cpu, parameterListAddress, out commandKind, extendedLayout: false);

    private byte ExecuteSmartPortWriteExtended(ICpu cpu, ushort parameterListAddress, out CommandKind commandKind)
        => ExecuteSmartPortWriteCore(cpu, parameterListAddress, out commandKind, extendedLayout: true);

    private byte ExecuteSmartPortWriteCore(ICpu cpu, ushort parameterListAddress, out CommandKind commandKind, bool extendedLayout)
    {
        commandKind = CommandKind.Write;
        if (cpu.Read8(parameterListAddress) != SmartPortReadWriteParameterCount)
        {
            return SmartPortError.BadParamCount;
        }

        byte unitNumber = cpu.Read8((ushort)(parameterListAddress + 1));
        if (!TryGetSmartPortUnit(unitNumber, out UnitState? unitState))
        {
            return SmartPortError.BadUnit;
        }

        if (unitState is null)
        {
            return SmartPortError.NoDevice;
        }

        ushort bufferAddress = ReadWord(cpu, (ushort)(parameterListAddress + 2));
        if (extendedLayout && !IsLongwordPointerInBankZero(cpu, (ushort)(parameterListAddress + 2)))
        {
            return SmartPortError.UnsupportedAddress;
        }

        uint blockNumber = extendedLayout
            ? ReadUInt32(cpu, (ushort)(parameterListAddress + 6))
            : ReadUInt24(cpu, (ushort)(parameterListAddress + 4));

        return ExecuteWrite(unitState, cpu, bufferAddress, blockNumber, out commandKind);
    }

    private byte ExecuteSmartPortFormat(ICpu cpu, ushort parameterListAddress, out CommandKind commandKind)
    {
        commandKind = CommandKind.Format;
        if (cpu.Read8(parameterListAddress) != SmartPortFormatParameterCount)
        {
            return SmartPortError.BadParamCount;
        }

        byte unitNumber = cpu.Read8((ushort)(parameterListAddress + 1));
        if (!TryGetSmartPortUnit(unitNumber, out UnitState? unitState))
        {
            return SmartPortError.BadUnit;
        }

        if (unitState is null)
        {
            return SmartPortError.NoDevice;
        }

        return ExecuteFormat(unitState, out commandKind);
    }

    private byte ExecuteSmartPortControl(ICpu cpu, ushort parameterListAddress, out CommandKind commandKind)
        => ExecuteSmartPortControlCore(cpu, parameterListAddress, out commandKind, extendedLayout: false);

    private byte ExecuteSmartPortControlExtended(ICpu cpu, ushort parameterListAddress, out CommandKind commandKind)
        => ExecuteSmartPortControlCore(cpu, parameterListAddress, out commandKind, extendedLayout: true);

    private byte ExecuteSmartPortControlCore(ICpu cpu, ushort parameterListAddress, out CommandKind commandKind, bool extendedLayout)
    {
        commandKind = CommandKind.Control;
        if (cpu.Read8(parameterListAddress) != SmartPortControlParameterCount)
        {
            return SmartPortError.BadParamCount;
        }

        byte unitNumber = cpu.Read8((ushort)(parameterListAddress + 1));
        if (!TryGetSmartPortUnit(unitNumber, out UnitState? unitState))
        {
            return SmartPortError.BadUnit;
        }

        if (unitState is null)
        {
            return SmartPortError.NoDevice;
        }

        if (extendedLayout && !IsLongwordPointerInBankZero(cpu, (ushort)(parameterListAddress + 2)))
        {
            return SmartPortError.UnsupportedAddress;
        }

        byte controlCode = cpu.Read8((ushort)(parameterListAddress + (extendedLayout ? 6 : 4)));
        return ExecuteControl(unitState, controlCode, out commandKind);
    }

    private byte ExecuteSmartPortInit(ICpu cpu, ushort parameterListAddress, out CommandKind commandKind)
    {
        commandKind = CommandKind.Init;
        if (cpu.Read8(parameterListAddress) != SmartPortInitParameterCount)
        {
            return SmartPortError.BadParamCount;
        }

        byte unitNumber = cpu.Read8((ushort)(parameterListAddress + 1));
        if (!TryGetSmartPortUnit(unitNumber, out UnitState? unitState))
        {
            return SmartPortError.BadUnit;
        }

        if (unitState is null)
        {
            return SmartPortError.NoDevice;
        }

        return ExecuteInit(unitState, out commandKind);
    }

    private void LogProdos(byte command, byte unitByte, ushort blockNumber, byte resultCode)
    {
        if (!logger.IsEnabled(LogEventLevel.Debug))
        {
            return;
        }

        logger.Debug(
            "ProDOS command {Command} unitByte {UnitByte} block {Block} result {Result}.",
            command,
            unitByte,
            blockNumber,
            resultCode);
    }

    private void LogSmartPort(ICpu cpu, byte command, ushort parameterListAddress, byte resultCode)
    {
        if (!logger.IsEnabled(LogEventLevel.Debug))
        {
            return;
        }

        bool isExtendedCommand = IsExtendedCommand(command);
        byte baseCommand = NormalizeCommand(command);

        if (baseCommand is SmartPortCommand.Read or SmartPortCommand.Write)
        {
            byte unitNumber = cpu.Read8((ushort)(parameterListAddress + 1));
            uint blockNumber = isExtendedCommand
                ? ReadUInt32(cpu, (ushort)(parameterListAddress + 6))
                : ReadUInt24(cpu, (ushort)(parameterListAddress + 4));
            logger.Debug(
                "SmartPort command {Command} parameterList {ParameterListAddress} unit {Unit} block {Block} result {Result}.",
                command,
                parameterListAddress,
                unitNumber,
                blockNumber,
                resultCode);
            return;
        }

        if (baseCommand is SmartPortCommand.Status or SmartPortCommand.Format or SmartPortCommand.Control or SmartPortCommand.Init)
        {
            byte unitNumber = cpu.Read8((ushort)(parameterListAddress + 1));
            logger.Debug(
                "SmartPort command {Command} parameterList {ParameterListAddress} unit {Unit} result {Result}.",
                command,
                parameterListAddress,
                unitNumber,
                resultCode);
            return;
        }

        logger.Debug(
            "SmartPort command {Command} parameterList {ParameterListAddress} result {Result}.",
            command,
            parameterListAddress,
            resultCode);
    }

    private void LogRejectedSmartPortPointer(byte command)
    {
        if (!logger.IsEnabled(LogEventLevel.Debug))
        {
            return;
        }

        logger.Debug(
            "SmartPort command {Command} rejected an extended parameter-list pointer outside bank 0, result {Result}.",
            command,
            SmartPortError.UnsupportedAddress);
    }

    private byte ExecuteProdosStatus(UnitState unit, out CommandKind commandKind)
    {
        commandKind = CommandKind.Status;
        if (ConsumeDiskSwitched(unit))
        {
            return SmartPortError.DiskSwitched;
        }

        if (unit.Media is null)
        {
            return SmartPortError.Offline;
        }

        return SmartPortError.Ok;
    }

    private byte ExecuteStatus(UnitState unit, ICpu cpu, ushort bufferAddress, byte statusCode, out CommandKind commandKind, bool extendedLayout)
    {
        commandKind = CommandKind.Status;
        if (ConsumeDiskSwitched(unit))
        {
            return SmartPortError.DiskSwitched;
        }

        IBlockMedia? media = unit.Media;
        if (media is null)
        {
            if (unit.Declaration.Removable && statusCode == SmartPortStatusCodeDib)
            {
                return WriteDibStatus(unit, cpu, bufferAddress, media: null, extendedLayout);
            }

            return SmartPortError.Offline;
        }

        return statusCode switch
        {
            SmartPortStatusCodeDevice => WriteDeviceStatus(unit, cpu, bufferAddress, media, extendedLayout),
            SmartPortStatusCodeDib => WriteDibStatus(unit, cpu, bufferAddress, media, extendedLayout),
            _ => SmartPortError.BadCommand,
        };
    }

    private byte WriteDeviceStatus(UnitState unit, ICpu cpu, ushort bufferAddress, IBlockMedia media, bool extendedLayout)
    {
        uint blockCount = (uint)media.BlockCount;
        bool isWriteProtected = IsWriteProtected(unit, media);
        byte statusByte = BuildDeviceStatusByte(isOnline: true, isWriteProtected);

        cpu.Write8(bufferAddress, statusByte);
        WriteBlockCount(cpu, (ushort)(bufferAddress + 1), blockCount, extendedLayout);
        return SmartPortError.Ok;
    }

    private byte WriteDibStatus(UnitState unit, ICpu cpu, ushort bufferAddress, IBlockMedia? media, bool extendedLayout)
    {
        uint blockCount = (uint)(media?.BlockCount ?? 0);
        bool isWriteProtected = media is null ? unit.Declaration.WriteProtect : IsWriteProtected(unit, media);
        byte statusByte = BuildDeviceStatusByte(isOnline: media is not null, isWriteProtected);
        var dib = GetDibIdentity(unit.Declaration.Kind);
        byte subtype = unit.Declaration.Removable ? DibSubtypeRemovable : DibSubtypeNonRemovable;
        int idLengthOffset = extendedLayout ? DibExtendedIdLengthOffset : DibStandardIdLengthOffset;
        int idStringOffset = extendedLayout ? DibExtendedIdStringOffset : DibStandardIdStringOffset;
        int typeOffset = extendedLayout ? DibExtendedDeviceTypeOffset : DibStandardDeviceTypeOffset;
        int subtypeOffset = extendedLayout ? DibExtendedDeviceSubtypeOffset : DibStandardDeviceSubtypeOffset;
        int firmwareLowOffset = extendedLayout ? DibExtendedFirmwareVersionLowOffset : DibStandardFirmwareVersionLowOffset;
        int firmwareHighOffset = extendedLayout ? DibExtendedFirmwareVersionHighOffset : DibStandardFirmwareVersionHighOffset;

        cpu.Write8(bufferAddress, statusByte);
        WriteBlockCount(cpu, (ushort)(bufferAddress + 1), blockCount, extendedLayout);
        int idLength = Math.Min(dib.Id.Length, DibIdLength);
        cpu.Write8((ushort)(bufferAddress + idLengthOffset), (byte)idLength);

        for (int index = 0; index < DibIdLength; index++)
        {
            byte value = index < idLength ? (byte)dib.Id[index] : (byte)' ';
            cpu.Write8((ushort)(bufferAddress + idStringOffset + index), value);
        }

        cpu.Write8((ushort)(bufferAddress + typeOffset), dib.Type);
        cpu.Write8((ushort)(bufferAddress + subtypeOffset), subtype);
        cpu.Write8((ushort)(bufferAddress + firmwareLowOffset), (byte)(DibFirmwareVersion & 0xFF));
        cpu.Write8((ushort)(bufferAddress + firmwareHighOffset), (byte)((DibFirmwareVersion >> 8) & 0xFF));
        return SmartPortError.Ok;
    }

    private byte ExecuteRead(UnitState unit, ICpu cpu, ushort bufferAddress, uint blockNumber, out CommandKind commandKind)
    {
        commandKind = CommandKind.Read;
        if (ConsumeDiskSwitched(unit))
        {
            return SmartPortError.DiskSwitched;
        }

        if (unit.Media is null)
        {
            return SmartPortError.Offline;
        }

        if (blockNumber >= (uint)unit.Media.BlockCount)
        {
            return SmartPortError.BadBlock;
        }

        int mediaBlock = (int)blockNumber;

        try
        {
            unit.Media.ReadBlock(mediaBlock, transferBuffer);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.Error(ex, "Read failed for unit {Unit} block {Block}.", unit.Declaration.Unit, mediaBlock);
            return SmartPortError.IoError;
        }

        BusBlockCopy.Write(cpu, bufferAddress, transferBuffer);
        return SmartPortError.Ok;
    }

    private byte ExecuteWrite(UnitState unit, ICpu cpu, ushort bufferAddress, uint blockNumber, out CommandKind commandKind)
    {
        commandKind = CommandKind.Write;
        if (ConsumeDiskSwitched(unit))
        {
            return SmartPortError.DiskSwitched;
        }

        if (unit.Media is null)
        {
            return SmartPortError.Offline;
        }

        if (IsWriteProtected(unit, unit.Media))
        {
            return SmartPortError.WriteProtected;
        }

        if (blockNumber >= (uint)unit.Media.BlockCount)
        {
            return SmartPortError.BadBlock;
        }

        int mediaBlock = (int)blockNumber;

        BusBlockCopy.Read(cpu, bufferAddress, transferBuffer);

        try
        {
            unit.Media.WriteBlock(mediaBlock, transferBuffer);
            unit.WritePending = true;
            return SmartPortError.Ok;
        }
        catch (InvalidOperationException)
        {
            return SmartPortError.WriteProtected;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.Error(ex, "Write failed for unit {Unit} block {Block}.", unit.Declaration.Unit, mediaBlock);
            return SmartPortError.IoError;
        }
    }

    private byte ExecuteFormat(UnitState unit, out CommandKind commandKind)
    {
        commandKind = CommandKind.Format;
        if (ConsumeDiskSwitched(unit))
        {
            return SmartPortError.DiskSwitched;
        }

        if (unit.Media is null)
        {
            return SmartPortError.Offline;
        }

        if (IsWriteProtected(unit, unit.Media))
        {
            return SmartPortError.WriteProtected;
        }

        try
        {
            for (int index = 0; index < unit.Media.BlockCount; index++)
            {
                unit.Media.WriteBlock(index, zeroBlock);
            }

            unit.WritePending = true;
            return SmartPortError.Ok;
        }
        catch (InvalidOperationException)
        {
            return SmartPortError.WriteProtected;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.Error(ex, "Format failed for unit {Unit}.", unit.Declaration.Unit);
            return SmartPortError.IoError;
        }
    }

    private byte ExecuteControl(UnitState unit, byte controlCode, out CommandKind commandKind)
    {
        commandKind = CommandKind.Control;
        if (ConsumeDiskSwitched(unit))
        {
            return SmartPortError.DiskSwitched;
        }

        return controlCode switch
        {
            SmartPortControlCodeClearDiskSwitched => SmartPortError.Ok,
            SmartPortControlCodeSoftEject => SoftEjectFromGuest(unit),
            _ => SmartPortError.BadCommand,
        };
    }

    private byte ExecuteInit(UnitState unit, out CommandKind commandKind)
    {
        commandKind = CommandKind.Init;
        if (ConsumeDiskSwitched(unit))
        {
            return SmartPortError.DiskSwitched;
        }

        return SmartPortError.Ok;
    }

    private byte SoftEject(UnitState unit)
    {
        if (!unit.Declaration.Removable)
        {
            return SmartPortError.BadCommand;
        }

        if (unit.Media is null)
        {
            return SmartPortError.Ok;
        }

        try
        {
            unit.Media.Flush();
            ClearUnit(unit);
            return SmartPortError.Ok;
        }
        catch (ObjectDisposedException ex)
        {
            if (logger.IsEnabled(LogEventLevel.Debug))
            {
                logger.Debug(
                    ex,
                    "Guest soft eject skipped flush for unit {Unit}: image backend was already closed.",
                    unit.Declaration.Unit);
            }

            ClearUnit(unit);
            return SmartPortError.Ok;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.Error(ex, "Soft eject failed for unit {Unit}.", unit.Declaration.Unit);
            return SmartPortError.IoError;
        }
    }

    private byte SoftEjectFromGuest(UnitState unit)
    {
        busy = false;
        return SoftEject(unit);
    }

    private UnitState GetConfiguredUnitByIndex(int unitIndex)
    {
        if ((uint)unitIndex >= MaxUnits)
        {
            throw new ArgumentOutOfRangeException(nameof(unitIndex), $"Unit index must be in the range 0..{MaxUnits - 1}.");
        }

        UnitState? unit = units[unitIndex];
        if (unit is null)
        {
            throw new ArgumentOutOfRangeException(nameof(unitIndex), $"Unit index {unitIndex} is not configured.");
        }

        return unit;
    }

    private bool ConsumeDiskSwitched(UnitState unit)
    {
        if (!unit.DiskSwitched)
        {
            return false;
        }

        unit.DiskSwitched = false;
        return true;
    }

    private ushort ReadStackedReturnAddress(ICpu cpu)
    {
        byte stackPointer = cpu.Registers.SP.GetByte();
        byte low = cpu.Read8((ushort)(StackPage + ((stackPointer + 1) & 0xFF)));
        byte high = cpu.Read8((ushort)(StackPage + ((stackPointer + 2) & 0xFF)));
        return (ushort)(low | (high << 8));
    }

    private void RewriteStackedReturnAddress(ICpu cpu, ushort value)
    {
        byte stackPointer = cpu.Registers.SP.GetByte();
        cpu.Write8((ushort)(StackPage + ((stackPointer + 1) & 0xFF)), (byte)(value & 0xFF));
        cpu.Write8((ushort)(StackPage + ((stackPointer + 2) & 0xFF)), (byte)((value >> 8) & 0xFF));
    }

    private Cycle GetCycles(CommandKind commandKind, int blocksTransferred)
    {
        ulong cycles = commandKind switch
        {
            CommandKind.Status => (ulong)timing.StatusCycles,
            CommandKind.Read => (ulong)timing.ReadCycles,
            CommandKind.Write => (ulong)timing.WriteCycles,
            CommandKind.Format => (ulong)timing.FormatCycles,
            CommandKind.Control => (ulong)timing.ControlCycles,
            CommandKind.Init => (ulong)timing.InitCycles,
            _ => (ulong)timing.StatusCycles,
        };

        if (timing.Mode == BlockTimingMode.Approximate && blocksTransferred > 0)
        {
            cycles += (ulong)timing.CyclesPerBlock * (ulong)blocksTransferred;
        }

        return new Cycle(cycles);
    }

    private sealed class UnitState
    {
        public UnitState(DriveDeclaration declaration, IBlockMedia? media, string? imagePath, bool diskSwitched)
        {
            Declaration = declaration;
            Media = media;
            ImagePath = imagePath;
            DiskSwitched = diskSwitched;
        }

        public DriveDeclaration Declaration { get; set; }

        public IBlockMedia? Media { get; set; }

        public string? ImagePath { get; set; }

        public bool DiskSwitched { get; set; }

        public bool WritePending { get; set; }
    }
}