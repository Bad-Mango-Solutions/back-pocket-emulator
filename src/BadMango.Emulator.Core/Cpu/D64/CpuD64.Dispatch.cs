// <copyright file="CpuD64.Dispatch.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

using System.Runtime.CompilerServices;

/// <content>
/// D64 decode, dispatch-table compilation and address calculation.
/// </content>
public sealed partial class CpuD64
{
    private static readonly D64OpcodeDispatch UnimplementedDispatch = ExecuteUnimplemented;
    private static readonly D64OpcodeDispatch InvalidDispatch = ExecuteInvalid;
    private static readonly D64OpcodeDispatch NopDispatch = ExecuteNop;
    private static readonly D64OpcodeDispatch MovDispatch = ExecuteMov;
    private static readonly D64OpcodeDispatch Movi32Dispatch = ExecuteMovi32;
    private static readonly D64OpcodeDispatch Movi64Dispatch = ExecuteMovi64;
    private static readonly D64OpcodeDispatch AddDispatch = ExecuteAdd;
    private static readonly D64OpcodeDispatch AddiDispatch = ExecuteAddi;
    private static readonly D64OpcodeDispatch SubDispatch = ExecuteSub;
    private static readonly D64OpcodeDispatch SubiDispatch = ExecuteSubi;
    private static readonly D64OpcodeDispatch AndDispatch = ExecuteAnd;
    private static readonly D64OpcodeDispatch AndiDispatch = ExecuteAndi;
    private static readonly D64OpcodeDispatch OrDispatch = ExecuteOr;
    private static readonly D64OpcodeDispatch OriDispatch = ExecuteOri;
    private static readonly D64OpcodeDispatch XorDispatch = ExecuteXor;
    private static readonly D64OpcodeDispatch XoriDispatch = ExecuteXori;
    private static readonly D64OpcodeDispatch CmpDispatch = ExecuteCmp;
    private static readonly D64OpcodeDispatch CmpiDispatch = ExecuteCmpi;
    private static readonly D64OpcodeDispatch Ld8Dispatch = ExecuteLd8;
    private static readonly D64OpcodeDispatch Ld16Dispatch = ExecuteLd16;
    private static readonly D64OpcodeDispatch Ld32Dispatch = ExecuteLd32;
    private static readonly D64OpcodeDispatch Ld64Dispatch = ExecuteLd64;
    private static readonly D64OpcodeDispatch St8Dispatch = ExecuteSt8;
    private static readonly D64OpcodeDispatch St16Dispatch = ExecuteSt16;
    private static readonly D64OpcodeDispatch St32Dispatch = ExecuteSt32;
    private static readonly D64OpcodeDispatch St64Dispatch = ExecuteSt64;
    private static readonly D64OpcodeDispatch BranchDispatch = ExecuteBranch;
    private static readonly D64OpcodeDispatch JmpDispatch = ExecuteJmp;
    private static readonly D64OpcodeDispatch CallDispatch = ExecuteCall;
    private static readonly D64OpcodeDispatch RetDispatch = ExecuteRet;
    private static readonly D64OpcodeDispatch PushDispatch = ExecutePush;
    private static readonly D64OpcodeDispatch PopDispatch = ExecutePop;
    private static readonly D64OpcodeDispatch RdSysDispatch = ExecuteRdSys;
    private static readonly D64OpcodeDispatch WrSysDispatch = ExecuteWrSys;

    /// <summary>
    /// Decodes one instruction at the supplied address.
    /// </summary>
    /// <param name="address">The instruction address.</param>
    /// <param name="decodingMode">The decoding mode.</param>
    /// <param name="instruction">The decoded instruction when successful.</param>
    /// <param name="faultStatus">The <c>FSC</c> value when decoding fails.</param>
    /// <param name="faultAddress">The <c>FAR</c> value when decoding fails.</param>
    /// <returns><see langword="true"/> when decoding succeeds.</returns>
    internal bool TryDecode(
        ulong address,
        D64DecodingMode decodingMode,
        out D64DecodedInstruction instruction,
        out ulong faultStatus,
        out ulong faultAddress)
    {
        instruction = default;
        faultStatus = 0;
        faultAddress = address;

        if (!Memory.TryRead(address, 2, out ulong firstUnitValue, out faultAddress))
        {
            faultStatus = D64Constants.FirmwareAddressFault;
            return false;
        }

        ushort firstUnit = (ushort)firstUnitValue;
        byte opcode = (byte)(firstUnit >> 10);
        byte form = (byte)((firstUnit >> 8) & 0b11);
        byte rd = (byte)((firstUnit >> 4) & 0b1111);
        byte rs = (byte)(firstUnit & 0b1111);
        D64OpcodeTableEntry entry = activeTable[opcode];

        if (entry.Definition is null)
        {
            faultStatus = D64Constants.InvalidOpcode;
            faultAddress = address;
            return false;
        }

        if (Privilege < entry.Definition.Privilege)
        {
            // Guest PrivilegeViolation exits belong to #1220. Firmware stays at Hypervisor,
            // so this path is unreachable after Reset. The check still runs first.
            faultStatus = D64Constants.InvalidOpcode;
            faultAddress = address;
            return false;
        }

        if (entry.Handler == UnimplementedDispatch)
        {
            faultStatus = D64Constants.InvalidOpcode;
            faultAddress = address;
            return false;
        }

        if (!entry.Definition.TryGetForm(form, out D64FormDefinition formDefinition))
        {
            faultStatus = D64Constants.InvalidOpcode;
            faultAddress = address;
            return false;
        }

        if (decodingMode == D64DecodingMode.D32 && !formDefinition.D32Legal)
        {
            faultStatus = D64Constants.InvalidOpcode;
            faultAddress = address;
            return false;
        }

        if (!IsRegisterFieldLegal(formDefinition.RdRole, rd) || !IsRegisterFieldLegal(formDefinition.RsRole, rs))
        {
            faultStatus = D64Constants.InvalidOpcode;
            faultAddress = address;
            return false;
        }

        int length = formDefinition.GetLength(decodingMode);
        int payloadWidth = formDefinition.GetPayloadWidth(decodingMode);
        ulong payload = 0;
        byte indexRegister = 0;
        byte scale = 1;
        if (payloadWidth > 0)
        {
            if (!TryReadPayload(address + 2, form, decodingMode, formDefinition, out payload, out indexRegister, out scale, out faultAddress))
            {
                faultStatus = faultAddress == address ? D64Constants.InvalidOpcode : D64Constants.FirmwareAddressFault;
                if (faultStatus == D64Constants.InvalidOpcode)
                {
                    faultAddress = address;
                }

                return false;
            }
        }

        instruction = new(
            entry.Handler,
            opcode,
            form,
            rd,
            rs,
            (byte)length,
            payload,
            indexRegister,
            scale,
            address,
            address + (ulong)length);
        return true;
    }

    /// <summary>
    /// Computes the effective address for forms 0–3.
    /// </summary>
    /// <param name="instruction">The decoded instruction.</param>
    /// <param name="address">The effective address.</param>
    /// <returns><see langword="true"/> when the form names a memory address.</returns>
    internal bool TryComputeAddress(in D64DecodedInstruction instruction, out ulong address)
    {
        switch (instruction.Form)
        {
            case 0:
                address = GetRegister(instruction.Rs);
                return true;
            case 1:
                address = GetRegister(instruction.Rs) + instruction.Payload;
                return true;
            case 2:
                address = instruction.Payload;
                return true;
            case 3:
                address = GetRegister(instruction.Rs) + (GetRegister(instruction.IndexRegister) << instruction.Scale switch
                {
                    1 => 0,
                    2 => 1,
                    4 => 2,
                    _ => 3,
                }) + instruction.Payload;
                return true;
            default:
                address = 0;
                return false;
        }
    }

    private static D64OpcodeTableEntry[] CompileD64Table()
    {
        var table = new D64OpcodeTableEntry[64];
        for (int opcode = 0; opcode < table.Length; opcode++)
        {
            D64InstructionDefinitions.TryGet((byte)opcode, out D64InstructionDefinition? definition);
            table[opcode] = new(SelectHandler((byte)opcode, definition), definition);
        }

        return table;
    }

    private static D64OpcodeDispatch SelectHandler(byte opcode, D64InstructionDefinition? definition)
    {
        if (definition is null)
        {
            return InvalidDispatch;
        }

        return opcode switch
        {
            0 => NopDispatch,
            1 => MovDispatch,
            2 => Movi32Dispatch,
            3 => Movi64Dispatch,
            4 => AddDispatch,
            5 => AddiDispatch,
            6 => SubDispatch,
            7 => SubiDispatch,
            8 => AndDispatch,
            9 => AndiDispatch,
            10 => OrDispatch,
            11 => OriDispatch,
            12 => XorDispatch,
            13 => XoriDispatch,
            14 => CmpDispatch,
            15 => CmpiDispatch,
            16 => Ld8Dispatch,
            17 => Ld16Dispatch,
            18 => Ld32Dispatch,
            19 => Ld64Dispatch,
            20 => St8Dispatch,
            21 => St16Dispatch,
            22 => St32Dispatch,
            23 => St64Dispatch,
            24 or 25 or 26 or 27 or 28 or 29 or 30 or 31 or 32 => BranchDispatch,
            33 => JmpDispatch,
            34 => CallDispatch,
            35 => RetDispatch,
            36 => PushDispatch,
            37 => PopDispatch,
            38 => RdSysDispatch,
            39 => WrSysDispatch,
            _ => UnimplementedDispatch,
        };
    }

    private static bool IsRegisterFieldLegal(D64RegisterFieldRole role, byte field) =>
        role switch
        {
            D64RegisterFieldRole.Unused => field == 0,
            D64RegisterFieldRole.System => D64InstructionDefinitions.IsDefinedSystemRegister(field),
            _ => true,
        };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong SignExtend(ulong value, int width) =>
        width switch
        {
            2 => (ulong)(short)value,
            4 => (ulong)(int)value,
            8 => value,
            _ => value,
        };

    private static void ExecuteInvalid(CpuD64 cpu, in D64DecodedInstruction instruction) =>
        cpu.RaiseFault(D64Constants.InvalidOpcode, instruction.FaultingPc);

    private static void ExecuteUnimplemented(CpuD64 cpu, in D64DecodedInstruction instruction) =>
        cpu.RaiseFault(D64Constants.InvalidOpcode, instruction.FaultingPc);

    private bool TryReadPayload(
        ulong payloadAddress,
        byte form,
        D64DecodingMode decodingMode,
        D64FormDefinition formDefinition,
        out ulong payload,
        out byte indexRegister,
        out byte scale,
        out ulong faultAddress)
    {
        payload = 0;
        indexRegister = 0;
        scale = 1;
        faultAddress = payloadAddress;

        if (form == 3)
        {
            if (!Memory.TryRead(payloadAddress, 2, out ulong indexUnit, out faultAddress))
            {
                return false;
            }

            if ((indexUnit & 0xFFC0) != 0)
            {
                faultAddress = payloadAddress - 2;
                return false;
            }

            indexRegister = (byte)(indexUnit & 0b1111);
            scale = (byte)(1 << (int)((indexUnit >> 4) & 0b11));
            int displacementWidth = decodingMode == D64DecodingMode.D32 ? 2 : 4;
            if (!Memory.TryRead(payloadAddress + 2, displacementWidth, out ulong displacement, out faultAddress))
            {
                return false;
            }

            payload = SignExtend(displacement, displacementWidth);
            return true;
        }

        int width = formDefinition.GetPayloadWidth(decodingMode);
        if (!Memory.TryRead(payloadAddress, width, out ulong raw, out faultAddress))
        {
            return false;
        }

        payload = formDefinition.IsPayloadSigned(decodingMode) ? SignExtend(raw, width) : raw;
        return true;
    }
}