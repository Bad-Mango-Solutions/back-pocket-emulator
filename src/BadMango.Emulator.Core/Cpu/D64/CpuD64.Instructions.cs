// <copyright file="CpuD64.Instructions.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

using System.Runtime.CompilerServices;

/// <content>
/// Native D64 instruction handlers for opcodes 0–39.
/// </content>
public sealed partial class CpuD64
{
    private static void ExecuteNop(CpuD64 cpu, in D64DecodedInstruction instruction)
    {
        cpu.AddTicks(1);
        cpu.PC = instruction.NextPc;
    }

    private static void ExecuteMov(CpuD64 cpu, in D64DecodedInstruction instruction)
    {
        ulong value = cpu.GetRegister(instruction.Rs);
        cpu.SetRegister(instruction.Rd, value);
        cpu.SetNz(value, 64);
        cpu.AddTicks(1);
        cpu.PC = instruction.NextPc;
    }

    private static void ExecuteMovi32(CpuD64 cpu, in D64DecodedInstruction instruction)
    {
        cpu.SetRegister(instruction.Rd, instruction.Payload);
        cpu.SetNz(instruction.Payload, 64);
        cpu.AddTicks(2);
        cpu.PC = instruction.NextPc;
    }

    private static void ExecuteMovi64(CpuD64 cpu, in D64DecodedInstruction instruction)
    {
        cpu.SetRegister(instruction.Rd, instruction.Payload);
        cpu.SetNz(instruction.Payload, 64);
        cpu.AddTicks(2);
        cpu.PC = instruction.NextPc;
    }

    private static void ExecuteAdd(CpuD64 cpu, in D64DecodedInstruction instruction) =>
        cpu.ExecuteAddCore(instruction, cpu.GetRegister(instruction.Rs), ticks: 1);

    private static void ExecuteAddi(CpuD64 cpu, in D64DecodedInstruction instruction) =>
        cpu.ExecuteAddCore(instruction, instruction.Payload, ticks: 2);

    private static void ExecuteSub(CpuD64 cpu, in D64DecodedInstruction instruction) =>
        cpu.ExecuteSubCore(instruction, cpu.GetRegister(instruction.Rs), ticks: 1, writeResult: true);

    private static void ExecuteSubi(CpuD64 cpu, in D64DecodedInstruction instruction) =>
        cpu.ExecuteSubCore(instruction, instruction.Payload, ticks: 2, writeResult: true);

    private static void ExecuteAnd(CpuD64 cpu, in D64DecodedInstruction instruction) =>
        cpu.ExecuteLogic(instruction, cpu.GetRegister(instruction.Rd) & cpu.GetRegister(instruction.Rs), ticks: 1);

    private static void ExecuteAndi(CpuD64 cpu, in D64DecodedInstruction instruction) =>
        cpu.ExecuteLogic(instruction, cpu.GetRegister(instruction.Rd) & instruction.Payload, ticks: 2);

    private static void ExecuteOr(CpuD64 cpu, in D64DecodedInstruction instruction) =>
        cpu.ExecuteLogic(instruction, cpu.GetRegister(instruction.Rd) | cpu.GetRegister(instruction.Rs), ticks: 1);

    private static void ExecuteOri(CpuD64 cpu, in D64DecodedInstruction instruction) =>
        cpu.ExecuteLogic(instruction, cpu.GetRegister(instruction.Rd) | instruction.Payload, ticks: 2);

    private static void ExecuteXor(CpuD64 cpu, in D64DecodedInstruction instruction) =>
        cpu.ExecuteLogic(instruction, cpu.GetRegister(instruction.Rd) ^ cpu.GetRegister(instruction.Rs), ticks: 1);

    private static void ExecuteXori(CpuD64 cpu, in D64DecodedInstruction instruction) =>
        cpu.ExecuteLogic(instruction, cpu.GetRegister(instruction.Rd) ^ instruction.Payload, ticks: 2);

    private static void ExecuteCmp(CpuD64 cpu, in D64DecodedInstruction instruction) =>
        cpu.ExecuteSubCore(instruction, cpu.GetRegister(instruction.Rs), ticks: 1, writeResult: false);

    private static void ExecuteCmpi(CpuD64 cpu, in D64DecodedInstruction instruction) =>
        cpu.ExecuteSubCore(instruction, instruction.Payload, ticks: 2, writeResult: false);

    private static void ExecuteLd8(CpuD64 cpu, in D64DecodedInstruction instruction) =>
        cpu.ExecuteLoad(instruction, width: 1, ticks: 2);

    private static void ExecuteLd16(CpuD64 cpu, in D64DecodedInstruction instruction) =>
        cpu.ExecuteLoad(instruction, width: 2, ticks: 2);

    private static void ExecuteLd32(CpuD64 cpu, in D64DecodedInstruction instruction) =>
        cpu.ExecuteLoad(instruction, width: 4, ticks: 2);

    private static void ExecuteLd64(CpuD64 cpu, in D64DecodedInstruction instruction) =>
        cpu.ExecuteLoad(instruction, width: 8, ticks: 2);

    private static void ExecuteSt8(CpuD64 cpu, in D64DecodedInstruction instruction) =>
        cpu.ExecuteStore(instruction, width: 1, ticks: 2);

    private static void ExecuteSt16(CpuD64 cpu, in D64DecodedInstruction instruction) =>
        cpu.ExecuteStore(instruction, width: 2, ticks: 2);

    private static void ExecuteSt32(CpuD64 cpu, in D64DecodedInstruction instruction) =>
        cpu.ExecuteStore(instruction, width: 4, ticks: 2);

    private static void ExecuteSt64(CpuD64 cpu, in D64DecodedInstruction instruction) =>
        cpu.ExecuteStore(instruction, width: 8, ticks: 2);

    private static void ExecuteBranch(CpuD64 cpu, in D64DecodedInstruction instruction)
    {
        if (instruction.Form != 1)
        {
            cpu.RaiseFault(D64Constants.InvalidOpcode, instruction.FaultingPc);
            return;
        }

        if ((instruction.Payload & 1) != 0)
        {
            cpu.RaiseFault(D64Constants.InvalidOpcode, instruction.FaultingPc);
            return;
        }

        bool taken = instruction.Opcode switch
        {
            24 => true,
            25 => (cpu.P & D64Constants.ZeroFlag) != 0,
            26 => (cpu.P & D64Constants.ZeroFlag) == 0,
            27 => (cpu.P & D64Constants.CarryFlag) != 0,
            28 => (cpu.P & D64Constants.CarryFlag) == 0,
            29 => (cpu.P & D64Constants.NegativeFlag) != 0,
            30 => (cpu.P & D64Constants.NegativeFlag) == 0,
            31 => (cpu.P & D64Constants.OverflowFlag) != 0,
            _ => (cpu.P & D64Constants.OverflowFlag) == 0,
        };

        cpu.AddTicks(taken ? 2UL : 1UL);
        cpu.PC = taken ? instruction.NextPc + instruction.Payload : instruction.NextPc;
    }

    private static void ExecuteJmp(CpuD64 cpu, in D64DecodedInstruction instruction)
    {
        cpu.AddTicks(2);
        cpu.PC = instruction.Form == 0 ? cpu.GetRegister(instruction.Rs) : instruction.Payload;
    }

    private static void ExecuteCall(CpuD64 cpu, in D64DecodedInstruction instruction)
    {
        ulong target = instruction.Form == 0 ? cpu.GetRegister(instruction.Rs) : instruction.Payload;
        if (!cpu.TryStackPush(instruction.NextPc))
        {
            return;
        }

        cpu.AddTicks(3);
        cpu.PC = target;
    }

    private static void ExecuteRet(CpuD64 cpu, in D64DecodedInstruction instruction)
    {
        if (!cpu.TryStackPop(out ulong target))
        {
            return;
        }

        cpu.AddTicks(3);
        cpu.PC = target;
        _ = instruction;
    }

    private static void ExecutePush(CpuD64 cpu, in D64DecodedInstruction instruction)
    {
        ulong value = cpu.GetRegister(instruction.Rs);
        if (!cpu.TryStackPush(value))
        {
            return;
        }

        cpu.AddTicks(2);
        cpu.PC = instruction.NextPc;
    }

    private static void ExecutePop(CpuD64 cpu, in D64DecodedInstruction instruction)
    {
        ulong address = cpu.SP;
        if (!cpu.Memory.TryRead(address, D64Constants.StackSlotSize, out ulong value, out ulong faultAddress))
        {
            cpu.AddTicks(D64Constants.FaultingMemoryTicks);
            cpu.RaiseFault(D64Constants.FirmwareAddressFault, faultAddress);
            return;
        }

        cpu.AddTicks(2);
        cpu.AddTicks(MemoryAccessTicks(address, D64Constants.StackSlotSize));
        cpu.SetRegister(instruction.Rd, value);
        cpu.SetNz(value, 64);
        if (instruction.Rd != 15)
        {
            cpu.SetRegister(15, address + D64Constants.StackSlotSize);
        }

        cpu.PC = instruction.NextPc;
    }

    private static void ExecuteRdSys(CpuD64 cpu, in D64DecodedInstruction instruction)
    {
        cpu.SetRegister(instruction.Rd, cpu.ReadSystemRegister(instruction.Rs));
        cpu.AddTicks(2);
        cpu.PC = instruction.NextPc;
    }

    private static void ExecuteWrSys(CpuD64 cpu, in D64DecodedInstruction instruction)
    {
        if (!cpu.TryWriteSystemRegister(instruction.Rd, cpu.GetRegister(instruction.Rs)))
        {
            cpu.RaiseFault(D64Constants.InvalidOpcode, instruction.FaultingPc);
            return;
        }

        cpu.AddTicks(2);
        cpu.PC = instruction.NextPc;
    }

    private void ExecuteAddCore(in D64DecodedInstruction instruction, ulong rhs, ulong ticks)
    {
        ulong lhs = GetRegister(instruction.Rd);
        ulong result = lhs + rhs;
        SetRegister(instruction.Rd, result);
        SetAddFlags(lhs, rhs, result);
        AddTicks(ticks);
        PC = instruction.NextPc;
    }

    private void ExecuteSubCore(in D64DecodedInstruction instruction, ulong rhs, ulong ticks, bool writeResult)
    {
        ulong lhs = GetRegister(instruction.Rd);
        ulong result = lhs - rhs;
        if (writeResult)
        {
            SetRegister(instruction.Rd, result);
        }

        SetSubFlags(lhs, rhs, result);
        AddTicks(ticks);
        PC = instruction.NextPc;
    }

    private void ExecuteLogic(in D64DecodedInstruction instruction, ulong result, ulong ticks)
    {
        SetRegister(instruction.Rd, result);
        SetNz(result, 64);
        AddTicks(ticks);
        PC = instruction.NextPc;
    }

    private void ExecuteLoad(in D64DecodedInstruction instruction, int width, ulong ticks)
    {
        if (instruction.Form == 3)
        {
            RaiseFault(D64Constants.InvalidOpcode, instruction.FaultingPc);
            return;
        }

        if (!TryComputeAddress(in instruction, out ulong address))
        {
            RaiseFault(D64Constants.InvalidOpcode, instruction.FaultingPc);
            return;
        }

        if (!TryReadData(address, width, out ulong value))
        {
            return;
        }

        AddTicks(ticks);
        SetRegister(instruction.Rd, value);
        SetNz(value, width * 8);
        PC = instruction.NextPc;
    }

    private void ExecuteStore(in D64DecodedInstruction instruction, int width, ulong ticks)
    {
        if (instruction.Form == 3)
        {
            RaiseFault(D64Constants.InvalidOpcode, instruction.FaultingPc);
            return;
        }

        if (!TryComputeAddress(in instruction, out ulong address))
        {
            RaiseFault(D64Constants.InvalidOpcode, instruction.FaultingPc);
            return;
        }

        if (!TryWriteData(address, width, GetRegister(instruction.Rd)))
        {
            return;
        }

        AddTicks(ticks);
        PC = instruction.NextPc;
    }

    private ulong ReadSystemRegister(byte systemRegisterId) =>
        systemRegisterId switch
        {
            0 => P,
            2 => SR,
            3 => PTBR,
            4 => ASID,
            5 => VBAR,
            6 => FAR,
            7 => FSC,
            8 => MODE,
            _ => 0,
        };

    private bool TryWriteSystemRegister(byte systemRegisterId, ulong value)
    {
        switch (systemRegisterId)
        {
            case 0:
                P = (ushort)(value & D64Constants.DefinedStatusMask);
                return true;
            case 2:
                if (value != (ushort)PrivilegeLevel.Hypervisor)
                {
                    return false;
                }

                SR = (ushort)PrivilegeLevel.Hypervisor;
                return true;
            case 3:
                if ((value & 0xFFF) != 0)
                {
                    return false;
                }

                PTBR = value;
                return true;
            case 4:
                ASID = (ushort)value;
                return true;
            case 5:
                if ((value & 0xFFF) != 0)
                {
                    return false;
                }

                VBAR = value;
                return true;
            case 6:
                FAR = value;
                return true;
            case 7:
                FSC = value;
                return true;
            case 8:
                if (value > D64Constants.ModeWdc65832)
                {
                    return false;
                }

                MODE = (byte)value;
                activeTable = d64Table;
                return true;
            default:
                return false;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void SetNz(ulong value, int width)
    {
        ulong mask = width == 64 ? ulong.MaxValue : (1UL << width) - 1;
        ulong truncated = value & mask;
        ushort flags = (ushort)(P & ~(D64Constants.NegativeFlag | D64Constants.ZeroFlag));
        if (truncated == 0)
        {
            flags |= D64Constants.ZeroFlag;
        }

        ulong signBit = 1UL << (width - 1);
        if ((truncated & signBit) != 0)
        {
            flags |= D64Constants.NegativeFlag;
        }

        P = flags;
    }

    private void SetAddFlags(ulong lhs, ulong rhs, ulong result)
    {
        SetNz(result, 64);
        ushort flags = (ushort)(P & ~(D64Constants.CarryFlag | D64Constants.OverflowFlag));
        if (result < lhs)
        {
            flags |= D64Constants.CarryFlag;
        }

        bool overflow = ((~(lhs ^ rhs) & (lhs ^ result)) >> 63) != 0;
        if (overflow)
        {
            flags |= D64Constants.OverflowFlag;
        }

        P = flags;
    }

    private void SetSubFlags(ulong lhs, ulong rhs, ulong result)
    {
        SetNz(result, 64);
        ushort flags = (ushort)(P & ~(D64Constants.CarryFlag | D64Constants.OverflowFlag));
        if (lhs >= rhs)
        {
            flags |= D64Constants.CarryFlag;
        }

        bool overflow = (((lhs ^ rhs) & (lhs ^ result)) >> 63) != 0;
        if (overflow)
        {
            flags |= D64Constants.OverflowFlag;
        }

        P = flags;
    }
}