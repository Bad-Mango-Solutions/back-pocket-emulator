// <copyright file="D64AssemblerTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Tests;

using System.Text;

using BadMango.Emulator.Assembler;
using BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Tests for the minimal D64 firmware assembler.
/// </summary>
[TestFixture]
public class D64AssemblerTests
{
    /// <summary>
    /// Implied firmware instructions assemble to the specified bytes.
    /// </summary>
    [Test]
    public void ImpliedInstructions_AssembleToSpecifiedBytes()
    {
        byte[] payload = AssembleOk(".CPU \"D64\"\nNOP\nRETX\nIRET\nHVCALL\nHALT\n");
        Assert.That(payload, Is.EqualTo(new byte[] { 0x00, 0x00, 0x00, 0xA4, 0x00, 0xB4, 0x00, 0xB8, 0x00, 0xBC }));
    }

    /// <summary>
    /// Every in-scope opcode and operand form matches independently written bytes.
    /// </summary>
    [Test]
    public void EveryOpcodeAndForm_MatchesIndependentEncodings()
    {
        EncodingPlan plan = new();
        plan.Line(".CPU \"D64\"");
        plan.Implied("NOP", 0);
        plan.Instruction("MOV R1, R2", Unit(1, 0, 1, 2));
        plan.Instruction("MOVI32 R3, #0", Unit(2, 1, 3, 0), U32(0));
        plan.Instruction("MOVI32 R3, #4294967295", Unit(2, 1, 3, 0), U32(uint.MaxValue));
        plan.Instruction("MOVI64 R4, #-9223372036854775808", Unit(3, 1, 4, 0), U64(0x8000000000000000UL));
        plan.Instruction("MOVI64 R4, #18446744073709551615", Unit(3, 1, 4, 0), U64(ulong.MaxValue));
        plan.Instruction("ADD R5, R6", Unit(4, 0, 5, 6));
        plan.Instruction("ADDI R7, #-2147483648", Unit(5, 1, 7, 0), I32(int.MinValue));
        plan.Instruction("ADDI R7, #2147483647", Unit(5, 1, 7, 0), I32(int.MaxValue));
        plan.Instruction("SUB R8, R9", Unit(6, 0, 8, 9));
        plan.Instruction("SUBI R8, #-1", Unit(7, 1, 8, 0), I32(-1));
        plan.Instruction("AND R0, R1", Unit(8, 0, 0, 1));
        plan.Instruction("ANDI R0, #255", Unit(9, 1, 0, 0), I32(255));
        plan.Instruction("OR R2, R3", Unit(10, 0, 2, 3));
        plan.Instruction("ORI R2, #1", Unit(11, 1, 2, 0), I32(1));
        plan.Instruction("XOR R4, R5", Unit(12, 0, 4, 5));
        plan.Instruction("XORI R4, #2", Unit(13, 1, 4, 0), I32(2));
        plan.Instruction("CMP R6, R7", Unit(14, 0, 6, 7));
        plan.Instruction("CMPI R6, #3", Unit(15, 1, 6, 0), I32(3));
        plan.Memory("LD8", 16);
        plan.Memory("LD16", 17);
        plan.Memory("LD32", 18);
        plan.Memory("LD64", 19);
        plan.Memory("ST8", 20);
        plan.Memory("ST16", 21);
        plan.Memory("ST32", 22);
        plan.Memory("ST64", 23);
        plan.Label("BACK");
        plan.Branch("B BACK", 24, "BACK");
        plan.Branch("BEQ FWD", 25, "FWD");
        plan.Branch("BNE BACK", 26, "BACK");
        plan.Branch("BCS BACK", 27, "BACK");
        plan.Branch("BCC BACK", 28, "BACK");
        plan.Branch("BMI BACK", 29, "BACK");
        plan.Branch("BPL BACK", 30, "BACK");
        plan.Branch("BVS BACK", 31, "BACK");
        plan.BranchStar("BVC *+6", 32, 6);
        plan.Label("FWD");
        plan.Instruction("JMP R3", Unit(33, 0, 0, 3));
        plan.Jump("JMP FWD", 33, "FWD");
        plan.Instruction("CALL R4", Unit(34, 0, 0, 4));
        plan.Jump("CALL FWD", 34, "FWD");
        plan.Implied("RET", 35);
        plan.Instruction("PUSH R5", Unit(36, 0, 0, 5));
        plan.Instruction("POP R6", Unit(37, 0, 6, 0));
        plan.Instruction("RDSYS R0, VBAR", Unit(38, 0, 0, 5));
        plan.Instruction("WRSYS VBAR, R0", Unit(39, 0, 5, 0));
        plan.Instruction("ENTERG R1", Unit(40, 0, 0, 1));
        plan.Implied("RETX", 41);
        plan.Instruction("INVTC R0", Unit(42, 0, 0, 0));
        plan.Implied("EI", 43);
        plan.Implied("DI", 44);
        plan.Implied("IRET", 45);
        plan.Implied("HVCALL", 46);
        plan.Implied("HALT", 47);
        plan.Instruction("LD8 R1, [R2+0]", Unit(16, 1, 1, 2), I32(0));
        plan.Instruction("ADDI R2, #-16", Unit(5, 1, 2, 0), I32(-16));

        byte[] payload = AssembleOk(plan.Source);
        Assert.That(payload, Is.EqualTo(plan.BuildExpected()));
    }

    /// <summary>
    /// Register aliases encode the same registers as R0, R1, R2, R3 and R15.
    /// </summary>
    [Test]
    public void RegisterAliases_MatchCanonicalRegisters()
    {
        byte[] aliases = AssembleOk(".CPU \"D64\"\nMOV A, X\nMOV Y, D\nMOV SP, A\nLD8 A, [D+$12]\n");
        byte[] canonical = AssembleOk(".CPU \"D64\"\nMOV R0, R1\nMOV R2, R3\nMOV R15, R0\nLD8 R0, [R3+$12]\n");
        Assert.That(aliases, Is.EqualTo(canonical));
    }

    /// <summary>
    /// A boot sample keeps eight .QUAD vectors and places the first instruction at offset 64.
    /// </summary>
    [Test]
    public void BootSample_PlacesFirstInstructionAtOffset64()
    {
        string source = ".CPU \"D64\"\n.ORG $1000\n"
            + ".QUAD $1040\n.QUAD $1040\n.QUAD $1040\n.QUAD $1040\n"
            + ".QUAD $1040\n.QUAD $1040\n.QUAD $1040\n.QUAD $1040\n"
            + "WRSYS VBAR, R0\nHVCALL\nHALT\n";
        byte[] payload = AssembleOk(source);
        Assert.That(payload.Length, Is.EqualTo(70));
        Assert.That(payload.AsSpan(64).ToArray(), Is.EqualTo(new byte[] { 0x50, 0x9C, 0x00, 0xB8, 0x00, 0xBC }));
    }

    /// <summary>
    /// LF and CRLF sources, and repeated assembly, produce identical bytes.
    /// </summary>
    [Test]
    public void DeterministicOutput_IsIndependentOfLineEndingsAndRepeats()
    {
        string lf = ".CPU \"D64\"\nSTART:\nNOP\n.BYTE 1, 2\n";
        string crlf = lf.Replace("\n", "\r\n", StringComparison.Ordinal);
        D64AssemblyResult first = Assemble(lf);
        D64AssemblyResult second = Assemble(lf);
        D64AssemblyResult windows = Assemble(crlf);
        Assert.That(first.Succeeded, Is.True);
        Assert.That(second.Payload, Is.EqualTo(first.Payload));
        Assert.That(second.SymbolBytes, Is.EqualTo(first.SymbolBytes));
        Assert.That(windows.Payload, Is.EqualTo(first.Payload));
        Assert.That(windows.SymbolBytes, Is.EqualTo(first.SymbolBytes));
    }

    /// <summary>
    /// The symbol file contains global labels, local labels and constants.
    /// </summary>
    [Test]
    public void SymbolFile_ContainsLabelsLocalsAndConstants()
    {
        D64AssemblyResult result = Assemble(".CPU \"D64\"\nCONST = 5\nNAME .EQU CONST+1\nSTART:\n10$:\nNOP\n");
        Assert.That(result.Succeeded, Is.True, string.Join('\n', result.Diagnostics));
        string symbols = Encoding.UTF8.GetString(result.SymbolBytes);
        Assert.That(symbols, Does.Contain("\tconstant\tCONST\n"));
        Assert.That(symbols, Does.Contain("\tconstant\tNAME\n"));
        Assert.That(symbols, Does.Contain("\tlabel\tSTART\n"));
        Assert.That(symbols, Does.Contain("\tlabel\tSTART.10$\n"));
    }

    /// <summary>
    /// Review regressions: constant branches, definition-time <c>*</c>, displacement precedence and OR.
    /// </summary>
    [Test]
    public void ReviewRegressions_MatchSpecifiedBehavior()
    {
        D64AssemblyResult constantBranch = Assemble(".CPU \"D64\"\nDEST = $1000\nBNE DEST\n");
        Assert.That(constantBranch.Succeeded, Is.False);
        Assert.That(constantBranch.Diagnostics[0].Message, Does.Contain("absolute branch"));

        byte[] star = AssembleOk(".CPU \"D64\"\n.QUAD HERE\nHERE = *\n");
        Assert.That(star, Is.EqualTo(new byte[] { 0x08, 0x10, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 }));

        byte[] displacement = AssembleOk(".CPU \"D64\"\nLD8 R1, [R2-4+2]\n");
        Assert.That(displacement[^4..], Is.EqualTo(new byte[] { 0xFE, 0xFF, 0xFF, 0xFF }));

        byte[] orValue = AssembleOk(".CPU \"D64\"\nFLAGS = $0F\nMASK = $F0\n.LONG FLAGS.MASK\n");
        Assert.That(orValue, Is.EqualTo(new byte[] { 0xFF, 0x00, 0x00, 0x00 }));
    }

    /// <summary>
    /// The old HCALL spelling is rejected.
    /// </summary>
    [Test]
    public void Hcall_IsRejected()
    {
        D64AssemblyResult result = Assemble(".CPU \"D64\"\nHCALL\n");
        Assert.That(result.Succeeded, Is.False);
        Assert.That(result.Diagnostics[0].Message, Does.Contain("HCALL"));
    }

    /// <summary>
    /// Forms owned by later stories produce an unsupported diagnostic.
    /// </summary>
    [Test]
    public void LaterStoryForms_AreUnsupported()
    {
        AssertUnsupported(".CPU \"D64\"\nLD8 A, [D+X]\n", "indexed");
        AssertUnsupported(".CPU \"D64\"\n    LEA R0, START\nSTART:\nNOP\n", "LEA");
        AssertUnsupported(".CPU \"D64\"\nJMP [R5]\n", "memory-indirect");
        AssertUnsupported(".CPU \"D64\"\nBNE $1000\n", "absolute branch");
        AssertUnsupported(".CPU \"D64\"\n    MOVE [R4], [R5], R6\n", "MOVE");
        AssertUnsupported(".CPU \"D64\"\n    FILL [R4], R5, R6\n", "FILL");
    }

    /// <summary>
    /// The shared instruction table describes every ISA §3 opcode.
    /// </summary>
    [Test]
    public void InstructionTable_DescribesEveryDefinedOpcode()
    {
        Assert.That(D64InstructionDefinitions.TryGetByOpcode(46, out D64InstructionDefinition hvcall), Is.True);
        Assert.That(hvcall.Mnemonic, Is.EqualTo("HVCALL"));
        Assert.That(D64InstructionDefinitions.TryGetByMnemonic("HCALL", out _), Is.False);
        for (byte opcode = 0; opcode <= 52; opcode++)
        {
            Assert.That(D64InstructionDefinitions.TryGetByOpcode(opcode, out D64InstructionDefinition definition), Is.True);
            Assert.That(definition.Opcode, Is.EqualTo(opcode));
            Assert.That(definition.Forms, Is.Not.Empty);
        }

        Assert.That(D64InstructionDefinitions.TryGetByOpcode(53, out _), Is.False);
        Assert.That(D64InstructionDefinitions.GetInstructionLength(3, 1, D64DecodingMode.D64), Is.EqualTo(10));
        Assert.That(D64InstructionDefinitions.TryGetByOpcode(3, out D64InstructionDefinition movi64), Is.True);
        Assert.That(movi64.TryGetForm(1, out D64FormMetadata form), Is.True);
        Assert.That(form.IsLegalInD32, Is.False);
    }

    private static void AssertUnsupported(string source, string fragment)
    {
        D64AssemblyResult result = Assemble(source);
        Assert.That(result.Succeeded, Is.False);
        Assert.That(result.Diagnostics[0].Message, Does.Contain(fragment).IgnoreCase);
    }

    private static byte[] AssembleOk(string source)
    {
        D64AssemblyResult result = Assemble(source);
        Assert.That(result.Succeeded, Is.True, string.Join('\n', result.Diagnostics));
        return result.Payload;
    }

    private static D64AssemblyResult Assemble(string source)
    {
        return D64Assembler.Assemble(source, "test.asm", new EmptyReader());
    }

    private static byte[] Unit(byte opcode, byte form, byte rd, byte rs)
    {
        ushort unit = (ushort)((opcode << 10) | (form << 8) | (rd << 4) | rs);
        return [(byte)unit, (byte)(unit >> 8)];
    }

    private static byte[] I32(int value) => U32(unchecked((uint)value));

    private static byte[] U32(uint value)
    {
        return [(byte)value, (byte)(value >> 8), (byte)(value >> 16), (byte)(value >> 24)];
    }

    private static byte[] U64(ulong value)
    {
        return [.. U32((uint)value), .. U32((uint)(value >> 32))];
    }

    private sealed class EmptyReader : ID64SourceReader
    {
        public bool TryRead(string path, out string sourceText)
        {
            sourceText = string.Empty;
            return false;
        }
    }

    private sealed class EncodingPlan
    {
        private readonly StringBuilder source = new();
        private readonly List<PlanItem> items = [];
        private readonly Dictionary<string, ulong> labels = new(StringComparer.Ordinal);

        public string Source => source.ToString();

        public void Line(string text)
        {
            source.Append(text);
            source.Append('\n');
        }

        public void Label(string name)
        {
            Line(name + ":");
            items.Add(new PlanItem(name, null, null, 0));
        }

        public void Implied(string mnemonic, byte opcode)
        {
            Instruction(mnemonic, Unit(opcode, 0, 0, 0));
        }

        public void Instruction(string text, params byte[][] parts)
        {
            Line(text);
            List<byte> bytes = [];
            foreach (byte[] part in parts)
            {
                bytes.AddRange(part);
            }

            items.Add(new PlanItem(null, bytes, null, 0));
        }

        public void Memory(string mnemonic, byte opcode)
        {
            Instruction(mnemonic + " R1, [R2]", Unit(opcode, 0, 1, 2));
            Instruction(mnemonic + " R1, [R2+$10]", Unit(opcode, 1, 1, 2), I32(0x10));
            Instruction(mnemonic + " R1, [R2-$10]", Unit(opcode, 1, 1, 2), I32(-0x10));
            Instruction(mnemonic + " R1, [$000C0000]", Unit(opcode, 2, 1, 0), U64(0x000C0000));
        }

        public void Branch(string text, byte opcode, string target)
        {
            Line(text);
            items.Add(new PlanItem(null, [.. Unit(opcode, 1, 0, 0)], target, 6));
        }

        public void BranchStar(string text, byte opcode, int offset)
        {
            Line(text);
            items.Add(new PlanItem(null, [.. Unit(opcode, 1, 0, 0)], "*", 6, offset));
        }

        public void Jump(string text, byte opcode, string target)
        {
            Line(text);
            items.Add(new PlanItem(null, [.. Unit(opcode, 2, 0, 0)], target, 10));
        }

        public byte[] BuildExpected()
        {
            ulong address = 0x1000;
            foreach (PlanItem item in items)
            {
                if (item.Label is not null)
                {
                    labels[item.Label] = address;
                    continue;
                }

                address += (ulong)item.Bytes!.Count + (item.Fixup is null ? 0UL : item.Width == 6 ? 4UL : 8UL);
            }

            List<byte> expected = [];
            address = 0x1000;
            foreach (PlanItem item in items)
            {
                if (item.Label is not null)
                {
                    continue;
                }

                expected.AddRange(item.Bytes!);
                if (item.Fixup is null)
                {
                    address += (ulong)item.Bytes!.Count;
                    continue;
                }

                if (item.Width == 6)
                {
                    int displacement = item.Fixup == "*"
                        ? item.StarOffset - 6
                        : (int)((long)labels[item.Fixup] - (long)(address + 6));
                    expected.AddRange(I32(displacement));
                    address += 6;
                }
                else
                {
                    expected.AddRange(U64(labels[item.Fixup]));
                    address += 10;
                }
            }

            return [.. expected];
        }

        private sealed class PlanItem
        {
            public PlanItem(string? label, List<byte>? bytes, string? fixup, int width)
            {
                Label = label;
                Bytes = bytes;
                Fixup = fixup;
                Width = width;
                StarOffset = width == 6 && fixup == "*" ? 0 : 0;
            }

            public PlanItem(string? label, List<byte>? bytes, string? fixup, int width, int starOffset)
            {
                Label = label;
                Bytes = bytes;
                Fixup = fixup;
                Width = width;
                StarOffset = starOffset;
            }

            public string? Label { get; }

            public List<byte>? Bytes { get; }

            public string? Fixup { get; }

            public int Width { get; }

            public int StarOffset { get; set; }
        }
    }
}