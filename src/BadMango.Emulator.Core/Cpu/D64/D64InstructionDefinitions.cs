// <copyright file="D64InstructionDefinitions.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

using BadMango.Emulator.Core;

/// <summary>
/// Immutable D64 instruction table covering every ISA §3 opcode and legal form.
/// </summary>
/// <remarks>
/// Lengths and payload widths follow ISA §1–§2 for both decoding modes. The table
/// contains no execution handlers and no instruction semantics.
/// </remarks>
public static class D64InstructionDefinitions
{
    private static readonly D64InstructionDefinition[] DefinitionsByOpcode = CreateDefinitions();
    private static readonly Dictionary<string, D64InstructionDefinition[]> DefinitionsByMnemonic = CreateMnemonicMap();

    /// <summary>
    /// Gets every defined opcode, indexed by opcode number. Undefined slots are <see langword="null"/>.
    /// </summary>
    public static IReadOnlyList<D64InstructionDefinition?> ByOpcode { get; } = Array.AsReadOnly(DefinitionsByOpcode);

    /// <summary>
    /// Attempts to get the definition for an opcode.
    /// </summary>
    /// <param name="opcode">The opcode, 0–63.</param>
    /// <param name="definition">The definition when the opcode is defined.</param>
    /// <returns><see langword="true"/> when the opcode is defined.</returns>
    public static bool TryGetByOpcode(byte opcode, out D64InstructionDefinition definition)
    {
        if (opcode < DefinitionsByOpcode.Length && DefinitionsByOpcode[opcode] is D64InstructionDefinition found)
        {
            definition = found;
            return true;
        }

        definition = null!;
        return false;
    }

    /// <summary>
    /// Attempts to get every definition that uses a mnemonic.
    /// </summary>
    /// <param name="mnemonic">The mnemonic, matched without regard to case.</param>
    /// <param name="definitions">The matching definitions.</param>
    /// <returns><see langword="true"/> when at least one definition uses the mnemonic.</returns>
    public static bool TryGetByMnemonic(string mnemonic, out IReadOnlyList<D64InstructionDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(mnemonic);
        if (DefinitionsByMnemonic.TryGetValue(mnemonic, out D64InstructionDefinition[]? found))
        {
            definitions = Array.AsReadOnly(found);
            return true;
        }

        definitions = [];
        return false;
    }

    /// <summary>
    /// Gets the instruction length for an opcode and form in the supplied decoding mode.
    /// </summary>
    /// <param name="opcode">The opcode.</param>
    /// <param name="form">The form number.</param>
    /// <param name="decodingMode">The decoding mode.</param>
    /// <returns>The instruction length in bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The opcode or form is illegal in the decoding mode.</exception>
    public static int GetInstructionLength(byte opcode, byte form, D64DecodingMode decodingMode)
    {
        if (!TryGetByOpcode(opcode, out D64InstructionDefinition definition) || !definition.TryGetForm(form, out D64FormMetadata metadata))
        {
            throw new ArgumentOutOfRangeException(nameof(form), "The opcode or form is not a legal D64 encoding.");
        }

        return metadata.GetLength(decodingMode);
    }

    private static D64InstructionDefinition[] CreateDefinitions()
    {
        D64InstructionDefinition[] definitions = new D64InstructionDefinition[64];

        Add(definitions, Implied("NOP", 0, PrivilegeLevel.User));
        Add(definitions, RegisterPair("MOV", 1));
        Add(definitions, MoveImmediate("MOVI32", 2, d64Payload: 4, d32Payload: 4, legalInD32: true));
        Add(definitions, MoveImmediate("MOVI64", 3, d64Payload: 8, d32Payload: 0, legalInD32: false));
        Add(definitions, RegisterPair("ADD", 4));
        Add(definitions, AluImmediate("ADDI", 5));
        Add(definitions, RegisterPair("SUB", 6));
        Add(definitions, AluImmediate("SUBI", 7));
        Add(definitions, RegisterPair("AND", 8));
        Add(definitions, AluImmediate("ANDI", 9));
        Add(definitions, RegisterPair("OR", 10));
        Add(definitions, AluImmediate("ORI", 11));
        Add(definitions, RegisterPair("XOR", 12));
        Add(definitions, AluImmediate("XORI", 13));
        Add(definitions, RegisterPair("CMP", 14));
        Add(definitions, AluImmediate("CMPI", 15));
        Add(definitions, Memory("LD8", 16));
        Add(definitions, Memory("LD16", 17));
        Add(definitions, Memory("LD32", 18));
        Add(definitions, Memory("LD64", 19));
        Add(definitions, Memory("ST8", 20));
        Add(definitions, Memory("ST16", 21));
        Add(definitions, Memory("ST32", 22));
        Add(definitions, Memory("ST64", 23));
        Add(definitions, Branch("B", 24));
        Add(definitions, Branch("BEQ", 25));
        Add(definitions, Branch("BNE", 26));
        Add(definitions, Branch("BCS", 27));
        Add(definitions, Branch("BCC", 28));
        Add(definitions, Branch("BMI", 29));
        Add(definitions, Branch("BPL", 30));
        Add(definitions, Branch("BVS", 31));
        Add(definitions, Branch("BVC", 32));
        Add(definitions, DirectJump("JMP", 33));
        Add(definitions, DirectJump("CALL", 34));
        Add(definitions, Implied("RET", 35, PrivilegeLevel.User));
        Add(definitions, RsOnly("PUSH", 36, PrivilegeLevel.User));
        Add(definitions, RdOnly("POP", 37, PrivilegeLevel.User));
        Add(definitions, RdOnly("RDSYS", 38, PrivilegeLevel.Hypervisor, D64UsedRegisterFields.Rd | D64UsedRegisterFields.Rs));
        Add(definitions, RsOnly("WRSYS", 39, PrivilegeLevel.Hypervisor, D64UsedRegisterFields.Rd | D64UsedRegisterFields.Rs));
        Add(definitions, RsOnly("ENTERG", 40, PrivilegeLevel.Hypervisor));
        Add(definitions, Implied("RETX", 41, PrivilegeLevel.Hypervisor));
        Add(definitions, RsOnly("INVTC", 42, PrivilegeLevel.Hypervisor));
        Add(definitions, Implied("EI", 43, PrivilegeLevel.Hypervisor));
        Add(definitions, Implied("DI", 44, PrivilegeLevel.Hypervisor));
        Add(definitions, Implied("IRET", 45, PrivilegeLevel.Hypervisor));
        Add(definitions, Implied("HVCALL", 46, PrivilegeLevel.Hypervisor));
        Add(definitions, Implied("HALT", 47, PrivilegeLevel.Hypervisor));
        Add(definitions, MemoryIndirect("JMP", 48));
        Add(definitions, MemoryIndirect("CALL", 49));
        Add(definitions, Lea());
        Add(definitions, Block("MOVE", 51));
        Add(definitions, Block("FILL", 52));

        return definitions;
    }

    private static Dictionary<string, D64InstructionDefinition[]> CreateMnemonicMap()
    {
        Dictionary<string, List<D64InstructionDefinition>> grouped = new(StringComparer.OrdinalIgnoreCase);
        foreach (D64InstructionDefinition? definition in DefinitionsByOpcode)
        {
            if (definition is null)
            {
                continue;
            }

            if (!grouped.TryGetValue(definition.Mnemonic, out List<D64InstructionDefinition>? list))
            {
                list = [];
                grouped[definition.Mnemonic] = list;
            }

            list.Add(definition);
        }

        Dictionary<string, D64InstructionDefinition[]> map = new(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, List<D64InstructionDefinition>> pair in grouped)
        {
            map[pair.Key] = [.. pair.Value];
        }

        return map;
    }

    private static void Add(D64InstructionDefinition[] definitions, D64InstructionDefinition definition)
    {
        definitions[definition.Opcode] = definition;
    }

    private static D64InstructionDefinition Implied(string mnemonic, byte opcode, PrivilegeLevel privilege)
    {
        return new D64InstructionDefinition(mnemonic, opcode, privilege, [Form0(D64UsedRegisterFields.None)]);
    }

    private static D64InstructionDefinition RegisterPair(string mnemonic, byte opcode)
    {
        return new D64InstructionDefinition(
            mnemonic,
            opcode,
            PrivilegeLevel.User,
            [Form0(D64UsedRegisterFields.Rd | D64UsedRegisterFields.Rs)]);
    }

    private static D64InstructionDefinition RdOnly(
        string mnemonic,
        byte opcode,
        PrivilegeLevel privilege,
        D64UsedRegisterFields usedRegisterFields = D64UsedRegisterFields.Rd)
    {
        return new D64InstructionDefinition(mnemonic, opcode, privilege, [Form0(usedRegisterFields)]);
    }

    private static D64InstructionDefinition RsOnly(
        string mnemonic,
        byte opcode,
        PrivilegeLevel privilege,
        D64UsedRegisterFields usedRegisterFields = D64UsedRegisterFields.Rs)
    {
        return new D64InstructionDefinition(mnemonic, opcode, privilege, [Form0(usedRegisterFields)]);
    }

    private static D64InstructionDefinition MoveImmediate(
        string mnemonic,
        byte opcode,
        byte d64Payload,
        byte d32Payload,
        bool legalInD32)
    {
        return new D64InstructionDefinition(
            mnemonic,
            opcode,
            PrivilegeLevel.User,
            [Form1(D64UsedRegisterFields.Rd, d64Payload, d32Payload, legalInD32)]);
    }

    private static D64InstructionDefinition AluImmediate(string mnemonic, byte opcode)
    {
        return new D64InstructionDefinition(
            mnemonic,
            opcode,
            PrivilegeLevel.User,
            [Form1(D64UsedRegisterFields.Rd, d64Payload: 4, d32Payload: 2, legalInD32: true)]);
    }

    private static D64InstructionDefinition Memory(string mnemonic, byte opcode)
    {
        return new D64InstructionDefinition(
            mnemonic,
            opcode,
            PrivilegeLevel.User,
            [
                Form0(D64UsedRegisterFields.Rd | D64UsedRegisterFields.Rs),
                Form1(D64UsedRegisterFields.Rd | D64UsedRegisterFields.Rs, d64Payload: 4, d32Payload: 2, legalInD32: true),
                Form2(D64UsedRegisterFields.Rd, d64Payload: 8, d32Payload: 4),
                Form3(),
            ]);
    }

    private static D64InstructionDefinition Branch(string mnemonic, byte opcode)
    {
        return new D64InstructionDefinition(
            mnemonic,
            opcode,
            PrivilegeLevel.User,
            [
                Form1(D64UsedRegisterFields.None, d64Payload: 4, d32Payload: 2, legalInD32: true),
                Form2(D64UsedRegisterFields.None, d64Payload: 8, d32Payload: 4),
            ]);
    }

    private static D64InstructionDefinition DirectJump(string mnemonic, byte opcode)
    {
        return new D64InstructionDefinition(
            mnemonic,
            opcode,
            PrivilegeLevel.User,
            [
                Form0(D64UsedRegisterFields.Rs),
                Form2(D64UsedRegisterFields.None, d64Payload: 8, d32Payload: 4),
            ]);
    }

    private static D64InstructionDefinition MemoryIndirect(string mnemonic, byte opcode)
    {
        return new D64InstructionDefinition(
            mnemonic,
            opcode,
            PrivilegeLevel.User,
            [
                Form0(D64UsedRegisterFields.Rs),
                Form1(D64UsedRegisterFields.Rs, d64Payload: 4, d32Payload: 2, legalInD32: true),
                Form2(D64UsedRegisterFields.None, d64Payload: 8, d32Payload: 4),
                new D64FormMetadata(
                    3,
                    D64UsedRegisterFields.Rs,
                    d64Length: 8,
                    d32Length: 6,
                    d64PayloadWidth: 6,
                    d32PayloadWidth: 4,
                    isLegalInD32: true),
            ]);
    }

    private static D64InstructionDefinition Lea()
    {
        return new D64InstructionDefinition(
            "LEA",
            50,
            PrivilegeLevel.User,
            [
                Form0(D64UsedRegisterFields.Rd | D64UsedRegisterFields.Rs),
                Form1(D64UsedRegisterFields.Rd | D64UsedRegisterFields.Rs, d64Payload: 4, d32Payload: 2, legalInD32: true),
                Form2(D64UsedRegisterFields.Rd, d64Payload: 8, d32Payload: 4),
                Form3(),
            ]);
    }

    private static D64InstructionDefinition Block(string mnemonic, byte opcode)
    {
        return new D64InstructionDefinition(
            mnemonic,
            opcode,
            PrivilegeLevel.User,
            [Form1(D64UsedRegisterFields.Rd | D64UsedRegisterFields.Rs, d64Payload: 4, d32Payload: 2, legalInD32: true)]);
    }

    private static D64FormMetadata Form0(D64UsedRegisterFields usedRegisterFields)
    {
        return new D64FormMetadata(0, usedRegisterFields, d64Length: 2, d32Length: 2, d64PayloadWidth: 0, d32PayloadWidth: 0, isLegalInD32: true);
    }

    private static D64FormMetadata Form1(
        D64UsedRegisterFields usedRegisterFields,
        byte d64Payload,
        byte d32Payload,
        bool legalInD32)
    {
        byte d64Length = (byte)(2 + d64Payload);
        byte d32Length = legalInD32 ? (byte)(2 + d32Payload) : (byte)0;
        return new D64FormMetadata(1, usedRegisterFields, d64Length, d32Length, d64Payload, legalInD32 ? d32Payload : (byte)0, legalInD32);
    }

    private static D64FormMetadata Form2(D64UsedRegisterFields usedRegisterFields, byte d64Payload, byte d32Payload)
    {
        return new D64FormMetadata(
            2,
            usedRegisterFields,
            d64Length: (byte)(2 + d64Payload),
            d32Length: (byte)(2 + d32Payload),
            d64Payload,
            d32Payload,
            isLegalInD32: true);
    }

    private static D64FormMetadata Form3()
    {
        return new D64FormMetadata(
            3,
            D64UsedRegisterFields.Rd | D64UsedRegisterFields.Rs,
            d64Length: 8,
            d32Length: 6,
            d64PayloadWidth: 6,
            d32PayloadWidth: 4,
            isLegalInD32: true);
    }
}