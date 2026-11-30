// <copyright file="BlockDeviceRuntime.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using System.IO;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Cpu;
using BadMango.Emulator.Core.Interfaces;
using BadMango.Emulator.Core.Interfaces.Cpu;
using BadMango.Emulator.Storage.Media;

using Serilog;

/// <summary>
/// Implements ProDOS and SmartPort block-device command handling for mounted units.
/// </summary>
public sealed class BlockDeviceRuntime
{
    private const int BlockSize = 512;

    private readonly UnitState?[] units = new UnitState[8];
    private readonly byte[] transferBuffer = new byte[BlockSize];
    private readonly byte[] zeroBlock = new byte[BlockSize];
    private readonly BlockTimingOptions timing;
    private readonly ILogger logger;
    private int unitCount;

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
    /// Adds or replaces one configured unit.
    /// </summary>
    /// <param name="declaration">The unit declaration.</param>
    /// <param name="media">The mounted media, if any.</param>
    /// <param name="imagePath">The optional mounted image path.</param>
    public void AddUnit(DriveDeclaration declaration, IBlockMedia? media, string? imagePath)
    {
        ArgumentNullException.ThrowIfNull(declaration);
        ValidateUnitRange(declaration.Unit);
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

        byte command = cpu.Read8(0x42);
        byte unitByte = cpu.Read8(0x43);
        ushort bufferAddress = ReadWord(cpu, 0x44);
        ushort blockNumber = ReadWord(cpu, 0x46);

        byte resultCode;
        CommandKind commandKind;

        if (!TryResolveProdosUnit(unitByte, out int unitNumber, out UnitState unitState))
        {
            resultCode = SmartPortError.BadUnit;
            commandKind = CommandKind.Status;
        }
        else
        {
            resultCode = command switch
            {
                SmartPortCommand.Status => ExecuteStatus(unitState, cpu, bufferAddress, statusCode: 0, out commandKind),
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
        }

        SetResult(cpu, resultCode);
        return TrapResult.Success(GetCycles(commandKind, GetProdosBlockCount(commandKind, unitState, resultCode)));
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

        ushort stackedReturnAddress = ReadStackedReturnAddress(cpu);
        ushort inlineAddress = (ushort)(stackedReturnAddress + 1);

        byte command = cpu.Read8(inlineAddress);
        ushort parameterListAddress = ReadWord(cpu, (ushort)(inlineAddress + 1));

        RewriteStackedReturnAddress(cpu, (ushort)(stackedReturnAddress + 3));

        byte resultCode;
        CommandKind commandKind;

        if (command is >= 0x40 and <= 0x49)
        {
            commandKind = ToCommandKind((byte)(command & 0x0F));
            resultCode = SmartPortError.BadCommand;
        }
        else
        {
            resultCode = command switch
            {
                SmartPortCommand.Status => ExecuteSmartPortStatus(cpu, parameterListAddress, out commandKind),
                SmartPortCommand.Read => ExecuteSmartPortRead(cpu, parameterListAddress, out commandKind),
                SmartPortCommand.Write => ExecuteSmartPortWrite(cpu, parameterListAddress, out commandKind),
                SmartPortCommand.Format => ExecuteSmartPortFormat(cpu, parameterListAddress, out commandKind),
                SmartPortCommand.Control => ExecuteSmartPortControl(cpu, parameterListAddress, out commandKind),
                SmartPortCommand.Init => ExecuteSmartPortInit(cpu, parameterListAddress, out commandKind),
                _ => SetBadCommand(out commandKind),
            };
        }

        SetResult(cpu, resultCode);
        return TrapResult.Success(GetCycles(commandKind, GetCommandBlockCount(commandKind, resultCode, parameterListAddress, cpu)));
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

    private static CommandKind ToCommandKind(byte command)
    {
        return command switch
        {
            SmartPortCommand.Status => CommandKind.Status,
            SmartPortCommand.Read => CommandKind.Read,
            SmartPortCommand.Write => CommandKind.Write,
            SmartPortCommand.Format => CommandKind.Format,
            SmartPortCommand.Control => CommandKind.Control,
            SmartPortCommand.Init => CommandKind.Init,
            _ => CommandKind.Status,
        };
    }

    private static void ValidateUnitRange(int unit)
    {
        if (unit is < 1 or > 8)
        {
            throw new ArgumentOutOfRangeException(nameof(unit), "Unit must be in the range 1..8.");
        }
    }

    private static void ValidateMedia(IBlockMedia? media, int unit)
    {
        if (media is null)
        {
            return;
        }

        if (media.BlockSize != BlockSize)
        {
            throw new InvalidOperationException($"Unit {unit} uses a block size of {media.BlockSize}, expected {BlockSize}.");
        }

        if (media.BlockCount is < 1 or > 65535)
        {
            throw new InvalidOperationException($"Unit {unit} has block count {media.BlockCount}, expected 1..65535.");
        }
    }

    private static void SetResult(ICpu cpu, byte resultCode)
    {
        cpu.Registers.A.SetByte(resultCode);
        cpu.Registers.P.SetCarry(resultCode != SmartPortError.Ok);
    }

    private static bool IsWriteProtected(UnitState unit, IBlockMedia media)
        => unit.Declaration.WriteProtect || media.IsReadOnly;

    private static byte BuildDeviceStatusByte(UnitState unit, IBlockMedia media)
    {
        byte status = 0x80 | 0x20 | 0x10 | 0x08;
        if (IsWriteProtected(unit, media))
        {
            status |= 0x04;
        }
        else
        {
            status |= 0x40;
        }

        return status;
    }

    private static (byte Type, byte Subtype, string Id) GetDibIdentity(VolumeKind kind)
    {
        return kind switch
        {
            VolumeKind.Ram => (0x00, 0xE0, "RAM"),
            VolumeKind.Floppy35 => (0x01, 0xC0, "UNIDISK"),
            VolumeKind.Network => (0x02, 0xE0, "WORKSTATION"),
            _ => (0x02, 0xE0, "SMARTPORT"),
        };
    }

    private bool TryResolveProdosUnit(byte unitByte, out int unitNumber, out UnitState unitState)
    {
        unitNumber = 0;
        unitState = null!;

        if ((unitByte & 0x0F) != 0)
        {
            return false;
        }

        unitNumber = (unitByte & 0x80) == 0 ? 1 : 2;
        UnitState? candidate = units[unitNumber - 1];
        if (candidate is null)
        {
            return false;
        }

        unitState = candidate;
        return true;
    }

    private bool TryGetSmartPortUnit(byte unitNumber, out UnitState? unitState)
    {
        unitState = null;
        if (unitNumber is < 1 or > 8)
        {
            return false;
        }

        unitState = units[unitNumber - 1];
        return true;
    }

    private byte ExecuteSmartPortStatus(ICpu cpu, ushort parameterListAddress, out CommandKind commandKind)
    {
        commandKind = CommandKind.Status;
        if (cpu.Read8(parameterListAddress) != 3)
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
        if (cpu.Read8(parameterListAddress) != 3)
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
        if (cpu.Read8(parameterListAddress) != 3)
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
        if (cpu.Read8(parameterListAddress) != 1)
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
        if (cpu.Read8(parameterListAddress) != 3)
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
        if (cpu.Read8(parameterListAddress) != 1)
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

    private byte ExecuteStatus(UnitState unit, ICpu cpu, ushort bufferAddress, byte statusCode, out CommandKind commandKind)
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

        return statusCode switch
        {
            0 => WriteDeviceStatus(unit, cpu, bufferAddress),
            3 => WriteDibStatus(unit, cpu, bufferAddress),
            1 or 2 => SmartPortError.BadCommand,
            _ => SmartPortError.BadCommand,
        };
    }

    private byte WriteDeviceStatus(UnitState unit, ICpu cpu, ushort bufferAddress)
    {
        IBlockMedia media = unit.Media!;
        byte statusByte = BuildDeviceStatusByte(unit, media);
        int blockCount = media.BlockCount;

        cpu.Write8(bufferAddress, statusByte);
        cpu.Write8((ushort)(bufferAddress + 1), (byte)(blockCount & 0xFF));
        cpu.Write8((ushort)(bufferAddress + 2), (byte)((blockCount >> 8) & 0xFF));
        cpu.Write8((ushort)(bufferAddress + 3), (byte)((blockCount >> 16) & 0xFF));
        return SmartPortError.Ok;
    }

    private byte WriteDibStatus(UnitState unit, ICpu cpu, ushort bufferAddress)
    {
        IBlockMedia media = unit.Media!;
        byte statusByte = BuildDeviceStatusByte(unit, media);
        int blockCount = media.BlockCount;
        var dib = GetDibIdentity(unit.Declaration.Kind);

        cpu.Write8(bufferAddress, statusByte);
        cpu.Write8((ushort)(bufferAddress + 1), (byte)(blockCount & 0xFF));
        cpu.Write8((ushort)(bufferAddress + 2), (byte)((blockCount >> 8) & 0xFF));
        cpu.Write8((ushort)(bufferAddress + 3), (byte)((blockCount >> 16) & 0xFF));
        cpu.Write8((ushort)(bufferAddress + 4), (byte)dib.Id.Length);

        for (int index = 0; index < 16; index++)
        {
            byte value = index < dib.Id.Length ? (byte)dib.Id[index] : (byte)' ';
            cpu.Write8((ushort)(bufferAddress + 5 + index), value);
        }

        cpu.Write8((ushort)(bufferAddress + 21), dib.Type);
        cpu.Write8((ushort)(bufferAddress + 22), dib.Subtype);
        cpu.Write8((ushort)(bufferAddress + 23), 0x00);
        cpu.Write8((ushort)(bufferAddress + 24), 0x01);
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
            return SmartPortError.BlockOutOfRange;
        }

        try
        {
            unit.Media.ReadBlock(blockNumber, transferBuffer);
            BusBlockCopy.Write(cpu, bufferAddress, transferBuffer);
            return SmartPortError.Ok;
        }
        catch (InvalidOperationException)
        {
            return SmartPortError.WriteProtected;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.Error(ex, "Read failed for unit {Unit} block {Block}.", unit.Declaration.Unit, blockNumber);
            return SmartPortError.IoError;
        }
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
            return SmartPortError.BlockOutOfRange;
        }

        try
        {
            BusBlockCopy.Read(cpu, bufferAddress, transferBuffer);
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
            0 => ClearDiskSwitched(unit),
            4 => SoftEject(unit),
            1 or 2 or 3 or 5 => SmartPortError.BadCommand,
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

        unit.DiskSwitched = false;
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
            unit.Media = null;
            unit.ImagePath = null;
            unit.DiskSwitched = false;
            return SmartPortError.Ok;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.Error(ex, "Soft eject failed for unit {Unit}.", unit.Declaration.Unit);
            return SmartPortError.IoError;
        }
    }

    private byte ClearDiskSwitched(UnitState unit)
    {
        unit.DiskSwitched = false;
        return SmartPortError.Ok;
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
        byte low = cpu.Read8((ushort)(0x0100 + ((stackPointer + 1) & 0xFF)));
        byte high = cpu.Read8((ushort)(0x0100 + ((stackPointer + 2) & 0xFF)));
        return (ushort)(low | (high << 8));
    }

    private void RewriteStackedReturnAddress(ICpu cpu, ushort value)
    {
        byte stackPointer = cpu.Registers.SP.GetByte();
        cpu.Write8((ushort)(0x0100 + ((stackPointer + 1) & 0xFF)), (byte)(value & 0xFF));
        cpu.Write8((ushort)(0x0100 + ((stackPointer + 2) & 0xFF)), (byte)((value >> 8) & 0xFF));
    }

    private int GetCommandBlockCount(CommandKind commandKind, byte resultCode, ushort parameterListAddress, ICpu cpu)
    {
        if (resultCode != SmartPortError.Ok)
        {
            return 0;
        }

        return commandKind switch
        {
            CommandKind.Read => 1,
            CommandKind.Write => 1,
            CommandKind.Format => GetUnitBlockCountForSmartPortFormat(parameterListAddress, cpu),
            _ => 0,
        };
    }

    private int GetUnitBlockCountForSmartPortFormat(ushort parameterListAddress, ICpu cpu)
    {
        byte unitNumber = cpu.Read8((ushort)(parameterListAddress + 1));
        if (unitNumber is < 1 or > 8)
        {
            return 0;
        }

        UnitState? unit = units[unitNumber - 1];
        return unit?.Media?.BlockCount ?? 0;
    }

    private int GetProdosBlockCount(CommandKind commandKind, UnitState unitState, byte resultCode)
    {
        if (resultCode != SmartPortError.Ok)
        {
            return 0;
        }

        return commandKind switch
        {
            CommandKind.Read => 1,
            CommandKind.Write => 1,
            CommandKind.Format => unitState.Media?.BlockCount ?? 0,
            _ => 0,
        };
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

        public DriveDeclaration Declaration { get; }

        public IBlockMedia? Media { get; set; }

        public string? ImagePath { get; set; }

        public bool DiskSwitched { get; set; }
    }
}