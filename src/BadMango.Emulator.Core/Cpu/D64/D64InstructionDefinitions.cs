// <copyright file="D64InstructionDefinitions.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Immutable shared table of every PocketCore D64 opcode and legal form.
/// </summary>
/// <remarks>
/// The assembler, decoder and dispatch tables all read this metadata. The table
/// describes instructions implemented by later stories as well as the Milestone 1A subset.
/// </remarks>
public static class D64InstructionDefinitions
{
    private static readonly D64InstructionDefinition?[] Definitions = CreateDefinitions();

    /// <summary>
    /// Gets the number of opcode slots in the D64 opcode space.
    /// </summary>
    public static int OpcodeCount => 64;

    /// <summary>
    /// Tries to get the definition for one opcode.
    /// </summary>
    /// <param name="opcode">The opcode number, 0–63.</param>
    /// <param name="definition">The definition when the opcode is defined.</param>
    /// <returns><see langword="true"/> when the opcode is defined.</returns>
    public static bool TryGet(byte opcode, out D64InstructionDefinition definition)
    {
        if (opcode < Definitions.Length && Definitions[opcode] is D64InstructionDefinition found)
        {
            definition = found;
            return true;
        }

        definition = null!;
        return false;
    }

    /// <summary>
    /// Gets the definition for one opcode.
    /// </summary>
    /// <param name="opcode">The opcode number, 0–63.</param>
    /// <returns>The definition.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when the opcode is undefined.</exception>
    public static D64InstructionDefinition Get(byte opcode)
    {
        if (!TryGet(opcode, out D64InstructionDefinition definition))
        {
            throw new ArgumentOutOfRangeException(nameof(opcode), opcode, "The opcode is not defined.");
        }

        return definition;
    }

    /// <summary>
    /// Determines whether the supplied system-register id is defined.
    /// </summary>
    /// <param name="systemRegisterId">The system-register id from the first unit.</param>
    /// <returns><see langword="true"/> when the id names a defined system register.</returns>
    public static bool IsDefinedSystemRegister(byte systemRegisterId) =>
        systemRegisterId is 0 or 2 or 3 or 4 or 5 or 6 or 7 or 8;

    private static D64InstructionDefinition?[] CreateDefinitions()
    {
        var definitions = new D64InstructionDefinition?[64];
        definitions[0] = Implied("NOP", 0);
        definitions[1] = RdRs("MOV", 1);
        definitions[2] = Immediate("MOVI32", 2, d64Width: 4, d32Width: 4, signed: false, d32Legal: true);
        definitions[3] = Immediate("MOVI64", 3, d64Width: 8, d32Width: 0, signed: false, d32Legal: false);
        definitions[4] = RdRs("ADD", 4);
        definitions[5] = AluImmediate("ADDI", 5);
        definitions[6] = RdRs("SUB", 6);
        definitions[7] = AluImmediate("SUBI", 7);
        definitions[8] = RdRs("AND", 8);
        definitions[9] = AluImmediate("ANDI", 9);
        definitions[10] = RdRs("OR", 10);
        definitions[11] = AluImmediate("ORI", 11);
        definitions[12] = RdRs("XOR", 12);
        definitions[13] = AluImmediate("XORI", 13);
        definitions[14] = RdRs("CMP", 14);
        definitions[15] = AluImmediate("CMPI", 15);
        definitions[16] = Memory("LD8", 16);
        definitions[17] = Memory("LD16", 17);
        definitions[18] = Memory("LD32", 18);
        definitions[19] = Memory("LD64", 19);
        definitions[20] = Memory("ST8", 20);
        definitions[21] = Memory("ST16", 21);
        definitions[22] = Memory("ST32", 22);
        definitions[23] = Memory("ST64", 23);
        definitions[24] = Branch("B", 24);
        definitions[25] = Branch("BEQ", 25);
        definitions[26] = Branch("BNE", 26);
        definitions[27] = Branch("BCS", 27);
        definitions[28] = Branch("BCC", 28);
        definitions[29] = Branch("BMI", 29);
        definitions[30] = Branch("BPL", 30);
        definitions[31] = Branch("BVS", 31);
        definitions[32] = Branch("BVC", 32);
        definitions[33] = Jump("JMP", 33);
        definitions[34] = Jump("CALL", 34);
        definitions[35] = Implied("RET", 35);
        definitions[36] = new("PUSH", 36, PrivilegeLevel.User, [Form0(D64RegisterFieldRole.Unused, D64RegisterFieldRole.General)]);
        definitions[37] = new("POP", 37, PrivilegeLevel.User, [Form0(D64RegisterFieldRole.General, D64RegisterFieldRole.Unused)]);
        definitions[38] = new("RDSYS", 38, PrivilegeLevel.Hypervisor, [Form0(D64RegisterFieldRole.General, D64RegisterFieldRole.System)]);
        definitions[39] = new("WRSYS", 39, PrivilegeLevel.Hypervisor, [Form0(D64RegisterFieldRole.System, D64RegisterFieldRole.General)]);
        definitions[40] = new("ENTERG", 40, PrivilegeLevel.Hypervisor, [Form0(D64RegisterFieldRole.Unused, D64RegisterFieldRole.General)]);
        definitions[41] = Implied("RETX", 41, PrivilegeLevel.Hypervisor);
        definitions[42] = new("INVTC", 42, PrivilegeLevel.Hypervisor, [Form0(D64RegisterFieldRole.Unused, D64RegisterFieldRole.General)]);
        definitions[43] = Implied("EI", 43, PrivilegeLevel.Hypervisor);
        definitions[44] = Implied("DI", 44, PrivilegeLevel.Hypervisor);
        definitions[45] = Implied("IRET", 45, PrivilegeLevel.Hypervisor);
        definitions[46] = Implied("HVCALL", 46, PrivilegeLevel.Hypervisor);
        definitions[47] = Implied("HALT", 47, PrivilegeLevel.Hypervisor);
        definitions[48] = IndirectJump("JMP", 48);
        definitions[49] = IndirectJump("CALL", 49);
        definitions[50] = Lea();
        definitions[51] = Block("MOVE", 51);
        definitions[52] = Block("FILL", 52);
        return definitions;
    }

    private static D64InstructionDefinition Implied(string mnemonic, byte opcode, PrivilegeLevel privilege = PrivilegeLevel.User) =>
        new(mnemonic, opcode, privilege, [Form0(D64RegisterFieldRole.Unused, D64RegisterFieldRole.Unused)]);

    private static D64InstructionDefinition RdRs(string mnemonic, byte opcode) =>
        new(mnemonic, opcode, PrivilegeLevel.User, [Form0(D64RegisterFieldRole.General, D64RegisterFieldRole.General)]);

    private static D64InstructionDefinition AluImmediate(string mnemonic, byte opcode) =>
        Immediate(mnemonic, opcode, d64Width: 4, d32Width: 2, signed: true, d32Legal: true);

    private static D64InstructionDefinition Immediate(
        string mnemonic,
        byte opcode,
        byte d64Width,
        byte d32Width,
        bool signed,
        bool d32Legal) =>
        new(
            mnemonic,
            opcode,
            PrivilegeLevel.User,
            [
                new(
                    Form: 1,
                    RdRole: D64RegisterFieldRole.General,
                    RsRole: D64RegisterFieldRole.Unused,
                    D64Length: (byte)(2 + d64Width),
                    D32Length: (byte)(d32Legal ? 2 + d32Width : 0),
                    D64PayloadWidth: d64Width,
                    D32PayloadWidth: d32Width,
                    D64PayloadSigned: signed,
                    D32PayloadSigned: signed,
                    D32Legal: d32Legal),
            ]);

    private static D64InstructionDefinition Memory(string mnemonic, byte opcode) =>
        new(
            mnemonic,
            opcode,
            PrivilegeLevel.User,
            [
                Form0(D64RegisterFieldRole.General, D64RegisterFieldRole.General),
                MemoryDisplacement(),
                AbsoluteAddress(),
                Form3(D64RegisterFieldRole.General, D64RegisterFieldRole.General),
            ]);

    private static D64InstructionDefinition Branch(string mnemonic, byte opcode) =>
        new(
            mnemonic,
            opcode,
            PrivilegeLevel.User,
            [
                new(
                    Form: 1,
                    RdRole: D64RegisterFieldRole.Unused,
                    RsRole: D64RegisterFieldRole.Unused,
                    D64Length: 6,
                    D32Length: 4,
                    D64PayloadWidth: 4,
                    D32PayloadWidth: 2,
                    D64PayloadSigned: true,
                    D32PayloadSigned: true,
                    D32Legal: true),
                new(
                    Form: 2,
                    RdRole: D64RegisterFieldRole.Unused,
                    RsRole: D64RegisterFieldRole.Unused,
                    D64Length: 10,
                    D32Length: 6,
                    D64PayloadWidth: 8,
                    D32PayloadWidth: 4,
                    D64PayloadSigned: false,
                    D32PayloadSigned: false,
                    D32Legal: true),
            ]);

    private static D64InstructionDefinition Jump(string mnemonic, byte opcode) =>
        new(
            mnemonic,
            opcode,
            PrivilegeLevel.User,
            [
                Form0(D64RegisterFieldRole.Unused, D64RegisterFieldRole.General),
                new(
                    Form: 2,
                    RdRole: D64RegisterFieldRole.Unused,
                    RsRole: D64RegisterFieldRole.Unused,
                    D64Length: 10,
                    D32Length: 6,
                    D64PayloadWidth: 8,
                    D32PayloadWidth: 4,
                    D64PayloadSigned: false,
                    D32PayloadSigned: false,
                    D32Legal: true),
            ]);

    private static D64InstructionDefinition IndirectJump(string mnemonic, byte opcode) =>
        new(
            mnemonic,
            opcode,
            PrivilegeLevel.User,
            [
                Form0(D64RegisterFieldRole.Unused, D64RegisterFieldRole.General),
                new(
                    Form: 1,
                    RdRole: D64RegisterFieldRole.Unused,
                    RsRole: D64RegisterFieldRole.General,
                    D64Length: 6,
                    D32Length: 4,
                    D64PayloadWidth: 4,
                    D32PayloadWidth: 2,
                    D64PayloadSigned: true,
                    D32PayloadSigned: true,
                    D32Legal: true),
                new(
                    Form: 2,
                    RdRole: D64RegisterFieldRole.Unused,
                    RsRole: D64RegisterFieldRole.Unused,
                    D64Length: 10,
                    D32Length: 6,
                    D64PayloadWidth: 8,
                    D32PayloadWidth: 4,
                    D64PayloadSigned: false,
                    D32PayloadSigned: false,
                    D32Legal: true),
                Form3(D64RegisterFieldRole.Unused, D64RegisterFieldRole.General),
            ]);

    private static D64InstructionDefinition Lea() =>
        new(
            "LEA",
            50,
            PrivilegeLevel.User,
            [
                Form0(D64RegisterFieldRole.General, D64RegisterFieldRole.General),
                MemoryDisplacement(),
                new(
                    Form: 2,
                    RdRole: D64RegisterFieldRole.General,
                    RsRole: D64RegisterFieldRole.Unused,
                    D64Length: 10,
                    D32Length: 6,
                    D64PayloadWidth: 8,
                    D32PayloadWidth: 4,
                    D64PayloadSigned: true,
                    D32PayloadSigned: true,
                    D32Legal: true),
                Form3(D64RegisterFieldRole.General, D64RegisterFieldRole.General),
            ]);

    private static D64InstructionDefinition Block(string mnemonic, byte opcode) =>
        new(
            mnemonic,
            opcode,
            PrivilegeLevel.User,
            [
                new(
                    Form: 1,
                    RdRole: D64RegisterFieldRole.General,
                    RsRole: D64RegisterFieldRole.General,
                    D64Length: 6,
                    D32Length: 4,
                    D64PayloadWidth: 4,
                    D32PayloadWidth: 2,
                    D64PayloadSigned: false,
                    D32PayloadSigned: false,
                    D32Legal: true),
            ]);

    private static D64FormDefinition Form0(D64RegisterFieldRole rdRole, D64RegisterFieldRole rsRole) =>
        new(
            Form: 0,
            RdRole: rdRole,
            RsRole: rsRole,
            D64Length: 2,
            D32Length: 2,
            D64PayloadWidth: 0,
            D32PayloadWidth: 0,
            D64PayloadSigned: false,
            D32PayloadSigned: false,
            D32Legal: true);

    private static D64FormDefinition MemoryDisplacement() =>
        new(
            Form: 1,
            RdRole: D64RegisterFieldRole.General,
            RsRole: D64RegisterFieldRole.General,
            D64Length: 6,
            D32Length: 4,
            D64PayloadWidth: 4,
            D32PayloadWidth: 2,
            D64PayloadSigned: true,
            D32PayloadSigned: true,
            D32Legal: true);

    private static D64FormDefinition AbsoluteAddress() =>
        new(
            Form: 2,
            RdRole: D64RegisterFieldRole.General,
            RsRole: D64RegisterFieldRole.Unused,
            D64Length: 10,
            D32Length: 6,
            D64PayloadWidth: 8,
            D32PayloadWidth: 4,
            D64PayloadSigned: false,
            D32PayloadSigned: false,
            D32Legal: true);

    private static D64FormDefinition Form3(D64RegisterFieldRole rdRole, D64RegisterFieldRole rsRole) =>
        new(
            Form: 3,
            RdRole: rdRole,
            RsRole: rsRole,
            D64Length: 8,
            D32Length: 6,
            D64PayloadWidth: 6,
            D32PayloadWidth: 4,
            D64PayloadSigned: true,
            D32PayloadSigned: true,
            D32Legal: true);
}