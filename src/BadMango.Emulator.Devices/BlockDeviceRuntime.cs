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
using BadMango.Emulator.Storage.Media;

using Serilog;
using Serilog.Events;

/// <summary>
/// Implements ProDOS and SmartPort block-device command handling for mounted units.
/// </summary>
public sealed class BlockDeviceRuntime
{
    private const int BlockSize = 512;
    private const int MaxBlockCount = 65535;
    private const byte ProdosCommandAddress = 0x42;
    private const byte ProdosUnitAddress = 0x43;
    private const byte ProdosBufferAddress = 0x44;
    private const byte ProdosBlockAddress = 0x46;
    private const byte ProdosDriveMask = 0x80;
    private const byte ProdosLowNibbleMask = 0x0F;
    private const byte ExtendedCommandBit = 0x40;
    private const ushort StackPage = 0x0100;
    private const int MaxUnits = 8;
    private const int DibIdLength = 16;
    private const int DibIdLengthOffset = 4;
    private const int DibIdStringOffset = 5;
    private const int DibDeviceTypeOffset = 21;
    private const int DibDeviceSubtypeOffset = 22;
    private const int DibFirmwareVersionLowOffset = 23;
    private const int DibFirmwareVersionHighOffset = 24;
    private const byte DibTypeRam = 0x00;
    private const byte DibTypeFloppy35 = 0x01;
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
    private const byte SmartPortControlCodeClearDiskSwitched = 0;
    private const byte SmartPortControlCodeSoftEject = 4;
    private const ushort DibFirmwareVersion = 0x0100;
    private const byte DeviceStatusBlockDevice = 0x80;
    private const byte DeviceStatusWriteAllowed = 0x40;
    private const byte DeviceStatusReadAllowed = 0x20;
    private const byte DeviceStatusOnline = 0x10;
    private const byte DeviceStatusFormatAllowed = 0x08;
    private const byte DeviceStatusWriteProtected = 0x04;

    private readonly UnitState?[] units = new UnitState[MaxUnits];
    private readonly byte[] transferBuffer = new byte[BlockSize];
    private readonly byte[] zeroBlock = new byte[BlockSize];
    private readonly BlockTimingOptions timing;
    private readonly ILogger logger;
    private int unitCount;
    private bool busy;
    private int slot;

    /// <summary>
    /// Initializes a new instance of the <see cref="BlockDeviceRuntime"/> class.
    /// </summary>
    /// <param name="timing">The deterministic timing options.</param>
    /// <param name="logger">The logger.</param>
    public BlockDeviceRuntime(BlockTimingOptions timing, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(timing);
        ArgumentNullException.ThrowIfNull(logger);

        this.timing = timing;
        this.logger = logger.ForContext<BlockDeviceRuntime>();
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
    /// Adds or replaces one configured unit.
    /// </summary>
    /// <param name="declaration">The unit declaration.</param>
    /// <param name="media">The mounted media, if any.</param>
    /// <param name="imagePath">The optional mounted image path.</param>
    public void AddUnit(DriveDeclaration declaration, IBlockMedia? media, string? imagePath)
    {
        ArgumentNullException.ThrowIfNull(declaration);
        ValidateUnitRange(declaration.Unit);
        ValidateDeclarationKind(declaration.Kind);
        ValidateMedia(media, declaration.Unit);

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
        unit.DiskSwitched |= replacingMountedMedia;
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

            if (!TryResolveProdosUnit(unitByte, out UnitState? unitState))
            {
                resultCode = SmartPortError.BadUnit;
                commandKind = CommandKind.Status;
            }
            else
            {
                resultCode = command switch
                {
                    SmartPortCommand.Status => ExecuteProdosStatus(unitState, out commandKind),
                    SmartPortCommand.Read => ExecuteRead(unitState, cpu, bufferAddress, blockNumber, out commandKind),
                    SmartPortCommand.Write => ExecuteWrite(unitState, cpu, bufferAddress, blockNumber, out commandKind),
                    SmartPortCommand.Format => ExecuteFormat(unitState, out commandKind),
                    _ => SetBadCommand(out commandKind),
                };

                if (resultCode == SmartPortError.Ok && command == SmartPortCommand.Status && unitState.Media is not null)
                {
                    int blockCount = unitState.Media.BlockCount;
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
            ushort parameterListAddress = ReadWord(cpu, (ushort)(inlineAddress + 1));

            RewriteStackedReturnAddress(
                cpu,
                (ushort)(stackedReturnAddress + (IsExtendedCommand(command) ? SmartPortExtendedInlineBytes : SmartPortStandardInlineBytes)));

            CommandKind commandKind;
            int blocksTransferred = 0;

            byte resultCode = IsExtendedCommand(command)
                ? SetBadCommand(out commandKind)
                : command switch
                {
                    SmartPortCommand.Status => ExecuteSmartPortStatus(cpu, parameterListAddress, out commandKind),
                    SmartPortCommand.Read => ExecuteSmartPortRead(cpu, parameterListAddress, out commandKind),
                    SmartPortCommand.Write => ExecuteSmartPortWrite(cpu, parameterListAddress, out commandKind),
                    SmartPortCommand.Format => ExecuteSmartPortFormat(cpu, parameterListAddress, out commandKind),
                    SmartPortCommand.Control => ExecuteSmartPortControl(cpu, parameterListAddress, out commandKind),
                    SmartPortCommand.Init => ExecuteSmartPortInit(cpu, parameterListAddress, out commandKind),
                    _ => SetBadCommand(out commandKind),
                };

            if (resultCode == SmartPortError.Ok && command is SmartPortCommand.Read or SmartPortCommand.Write or SmartPortCommand.Format)
            {
                blocksTransferred = 1;
            }

            LogSmartPort(cpu, command, parameterListAddress, resultCode);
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
        if (flushAgain && !FlushForEject(unit, kind))
        {
            return;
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

        if (units[unitIndex] is null)
        {
            throw new ArgumentException($"Unit index {unitIndex} is not configured.", nameof(unitIndex));
        }

        ValidateMedia(media, unitIndex + 1);
    }

    private static void ClearUnit(UnitState unit)
    {
        unit.Media = null;
        unit.ImagePath = null;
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

    private static bool IsExtendedCommand(byte command) => (command & ExtendedCommandBit) != 0;

    private static void ValidateUnitRange(int unit)
    {
        if (unit is < 1 or > MaxUnits)
        {
            throw new ArgumentOutOfRangeException(nameof(unit), $"Unit must be in the range 1..{MaxUnits}.");
        }
    }

    private static void ValidateDeclarationKind(VolumeKind kind)
    {
        if (kind is VolumeKind.Floppy35 or VolumeKind.HardDisk or VolumeKind.Ram or VolumeKind.Network)
        {
            return;
        }

        throw new ArgumentException($"Unsupported block-device kind '{kind}'.", nameof(kind));
    }

    private static void ValidateMedia(IBlockMedia? media, int unit)
    {
        if (media is null)
        {
            return;
        }

        if (media.BlockSize != BlockSize)
        {
            throw new ArgumentException($"Unit {unit} uses a block size of {media.BlockSize}, expected {BlockSize}.", nameof(media));
        }

        if (media.BlockCount is < 1 or > MaxBlockCount)
        {
            throw new ArgumentException($"Unit {unit} has block count {media.BlockCount}, expected 1..{MaxBlockCount}.", nameof(media));
        }
    }

    private static void SetResult(ICpu cpu, byte resultCode)
    {
        cpu.Registers.A.SetByte(resultCode);
        cpu.Registers.P.SetCarry(resultCode != SmartPortError.Ok);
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

    private static (byte Type, byte Subtype, string Id) GetDibIdentity(VolumeKind kind)
    {
        return kind switch
        {
            VolumeKind.Ram => (DibTypeRam, DibSubtypeNonRemovable, "RAM"),
            VolumeKind.Floppy35 => (DibTypeFloppy35, DibSubtypeRemovable, "UNIDISK"),
            VolumeKind.Network => (DibTypeHardDisk, DibSubtypeNonRemovable, "WORKSTATION"),
            _ => (DibTypeHardDisk, DibSubtypeNonRemovable, "SMARTPORT"),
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

    private bool TryResolveProdosUnit(byte unitByte, [NotNullWhen(true)] out UnitState? unitState)
    {
        unitState = null;
        if (slot != 0 && (unitByte & 0x70) != (slot << 4))
        {
            return false;
        }

        if ((unitByte & ProdosLowNibbleMask) != 0)
        {
            return false;
        }

        int unitNumber = (unitByte & ProdosDriveMask) == 0 ? 1 : 2;
        unitState = units[unitNumber - 1];
        return unitState is not null;
    }

    private bool TryGetSmartPortUnit(byte unitNumber, out UnitState? unitState)
    {
        unitState = null;
        if (unitNumber is < 1 or > MaxUnits)
        {
            return false;
        }

        unitState = units[unitNumber - 1];
        return true;
    }

    private byte ExecuteSmartPortStatus(ICpu cpu, ushort parameterListAddress, out CommandKind commandKind)
    {
        commandKind = CommandKind.Status;
        if (cpu.Read8(parameterListAddress) != SmartPortStatusParameterCount)
        {
            return SmartPortError.BadParamCount;
        }

        byte unitNumber = cpu.Read8((ushort)(parameterListAddress + 1));
        ushort statusBufferAddress = ReadWord(cpu, (ushort)(parameterListAddress + 2));
        byte statusCode = cpu.Read8((ushort)(parameterListAddress + 4));

        if (unitNumber == 0)
        {
            cpu.Write8(statusBufferAddress, (byte)unitCount);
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

        return ExecuteStatus(unitState, cpu, statusBufferAddress, statusCode, out commandKind);
    }

    private byte ExecuteSmartPortRead(ICpu cpu, ushort parameterListAddress, out CommandKind commandKind)
    {
        commandKind = CommandKind.Read;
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
        int blockNumber = cpu.Read8((ushort)(parameterListAddress + 4))
            | (cpu.Read8((ushort)(parameterListAddress + 5)) << 8)
            | (cpu.Read8((ushort)(parameterListAddress + 6)) << 16);

        return ExecuteRead(unitState, cpu, bufferAddress, blockNumber, out commandKind);
    }

    private byte ExecuteSmartPortWrite(ICpu cpu, ushort parameterListAddress, out CommandKind commandKind)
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
        int blockNumber = cpu.Read8((ushort)(parameterListAddress + 4))
            | (cpu.Read8((ushort)(parameterListAddress + 5)) << 8)
            | (cpu.Read8((ushort)(parameterListAddress + 6)) << 16);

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

        byte controlCode = cpu.Read8((ushort)(parameterListAddress + 4));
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

        if (command is SmartPortCommand.Read or SmartPortCommand.Write)
        {
            byte unitNumber = cpu.Read8((ushort)(parameterListAddress + 1));
            int blockNumber = cpu.Read8((ushort)(parameterListAddress + 4))
                | (cpu.Read8((ushort)(parameterListAddress + 5)) << 8)
                | (cpu.Read8((ushort)(parameterListAddress + 6)) << 16);
            logger.Debug(
                "SmartPort command {Command} parameterList {ParameterListAddress} unit {Unit} block {Block} result {Result}.",
                command,
                parameterListAddress,
                unitNumber,
                blockNumber,
                resultCode);
            return;
        }

        if (command is SmartPortCommand.Status or SmartPortCommand.Format or SmartPortCommand.Control or SmartPortCommand.Init)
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

    private byte ExecuteStatus(UnitState unit, ICpu cpu, ushort bufferAddress, byte statusCode, out CommandKind commandKind)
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
                return WriteDibStatus(unit, cpu, bufferAddress, media: null);
            }

            return SmartPortError.Offline;
        }

        return statusCode switch
        {
            SmartPortStatusCodeDevice => WriteDeviceStatus(unit, cpu, bufferAddress, media),
            SmartPortStatusCodeDib => WriteDibStatus(unit, cpu, bufferAddress, media),
            _ => SmartPortError.BadCommand,
        };
    }

    private byte WriteDeviceStatus(UnitState unit, ICpu cpu, ushort bufferAddress, IBlockMedia media)
    {
        int blockCount = media.BlockCount;
        bool isWriteProtected = IsWriteProtected(unit, media);
        byte statusByte = BuildDeviceStatusByte(isOnline: true, isWriteProtected);

        cpu.Write8(bufferAddress, statusByte);
        cpu.Write8((ushort)(bufferAddress + 1), (byte)(blockCount & 0xFF));
        cpu.Write8((ushort)(bufferAddress + 2), (byte)((blockCount >> 8) & 0xFF));
        cpu.Write8((ushort)(bufferAddress + 3), (byte)((blockCount >> 16) & 0xFF));
        return SmartPortError.Ok;
    }

    private byte WriteDibStatus(UnitState unit, ICpu cpu, ushort bufferAddress, IBlockMedia? media)
    {
        int blockCount = media?.BlockCount ?? 0;
        bool isWriteProtected = media is null ? unit.Declaration.WriteProtect : IsWriteProtected(unit, media);
        byte statusByte = BuildDeviceStatusByte(isOnline: media is not null, isWriteProtected);
        var dib = GetDibIdentity(unit.Declaration.Kind);

        cpu.Write8(bufferAddress, statusByte);
        cpu.Write8((ushort)(bufferAddress + 1), (byte)(blockCount & 0xFF));
        cpu.Write8((ushort)(bufferAddress + 2), (byte)((blockCount >> 8) & 0xFF));
        cpu.Write8((ushort)(bufferAddress + 3), (byte)((blockCount >> 16) & 0xFF));
        cpu.Write8((ushort)(bufferAddress + DibIdLengthOffset), (byte)dib.Id.Length);

        for (int index = 0; index < DibIdLength; index++)
        {
            byte value = index < dib.Id.Length ? (byte)dib.Id[index] : (byte)' ';
            cpu.Write8((ushort)(bufferAddress + DibIdStringOffset + index), value);
        }

        cpu.Write8((ushort)(bufferAddress + DibDeviceTypeOffset), dib.Type);
        cpu.Write8((ushort)(bufferAddress + DibDeviceSubtypeOffset), dib.Subtype);
        cpu.Write8((ushort)(bufferAddress + DibFirmwareVersionLowOffset), (byte)(DibFirmwareVersion & 0xFF));
        cpu.Write8((ushort)(bufferAddress + DibFirmwareVersionHighOffset), (byte)((DibFirmwareVersion >> 8) & 0xFF));
        return SmartPortError.Ok;
    }

    private byte ExecuteRead(UnitState unit, ICpu cpu, ushort bufferAddress, int blockNumber, out CommandKind commandKind)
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

        if ((uint)blockNumber >= (uint)unit.Media.BlockCount)
        {
            return SmartPortError.BadBlock;
        }

        try
        {
            unit.Media.ReadBlock(blockNumber, transferBuffer);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.Error(ex, "Read failed for unit {Unit} block {Block}.", unit.Declaration.Unit, blockNumber);
            return SmartPortError.IoError;
        }

        BusBlockCopy.Write(cpu, bufferAddress, transferBuffer);
        return SmartPortError.Ok;
    }

    private byte ExecuteWrite(UnitState unit, ICpu cpu, ushort bufferAddress, int blockNumber, out CommandKind commandKind)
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

        if ((uint)blockNumber >= (uint)unit.Media.BlockCount)
        {
            return SmartPortError.BadBlock;
        }

        BusBlockCopy.Read(cpu, bufferAddress, transferBuffer);

        try
        {
            unit.Media.WriteBlock(blockNumber, transferBuffer);
            return SmartPortError.Ok;
        }
        catch (InvalidOperationException)
        {
            return SmartPortError.WriteProtected;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.Error(ex, "Write failed for unit {Unit} block {Block}.", unit.Declaration.Unit, blockNumber);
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
    }
}