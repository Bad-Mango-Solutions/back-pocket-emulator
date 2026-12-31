// <copyright file="D64AssemblerIndexedTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Tests;

using BadMango.Emulator.Assembler;

/// <summary>
/// Tests for indexed addressing, LEA, indirect control flow and block instructions.
/// </summary>
[TestFixture]
public class D64AssemblerIndexedTests
{
    /// <summary>
    /// Every load and store width encodes the specified indexed operand.
    /// </summary>
    /// <param name="mnemonic">The load or store mnemonic.</param>
    /// <param name="opcode">The opcode number.</param>
    [TestCase("LD8", 16)]
    [TestCase("LD16", 17)]
    [TestCase("LD32", 18)]
    [TestCase("LD64", 19)]
    [TestCase("ST8", 20)]
    [TestCase("ST16", 21)]
    [TestCase("ST32", 22)]
    [TestCase("ST64", 23)]
    public void IndexedLoadStore_EncodesScaleAndDisplacement(string mnemonic, byte opcode)
    {
        byte[] scaled = AssembleOk($".CPU \"D64\"\n{mnemonic} R0, [D+X*8+$12]\n");
        Assert.That(scaled, Is.EqualTo(Concat(Unit(opcode, 3, 0, 3), [0x31, 0x00], I32(0x12))));
        Assert.That(scaled.Length, Is.EqualTo(8));

        byte[] unscaled = AssembleOk($".CPU \"D64\"\n{mnemonic} R4, [R15+R0]\n");
        Assert.That(unscaled, Is.EqualTo(Concat(Unit(opcode, 3, 4, 15), [0x00, 0x00], I32(0))));

        byte[] negative = AssembleOk($".CPU \"D64\"\n{mnemonic} R0, [D+X*8-$12]\n");
        Assert.That(negative, Is.EqualTo(Concat(Unit(opcode, 3, 0, 3), [0x31, 0x00], I32(-0x12))));
    }

    /// <summary>
    /// LEA forms 0 through 3 match independently written bytes.
    /// </summary>
    [Test]
    public void LeaForms_MatchIndependentEncodings()
    {
        Assert.That(AssembleOk(".CPU \"D64\"\nLEA R4, [R5]\n"), Is.EqualTo(Unit(50, 0, 4, 5)));
        Assert.That(AssembleOk(".CPU \"D64\"\nLEA R4, [R5+$10]\n"), Is.EqualTo(Concat(Unit(50, 1, 4, 5), I32(0x10))));
        Assert.That(AssembleOk(".CPU \"D64\"\nLEA R4, [R5-$10]\n"), Is.EqualTo(Concat(Unit(50, 1, 4, 5), I32(-0x10))));
        Assert.That(AssembleOk(".CPU \"D64\"\nLEA R4, [PC+16]\n"), Is.EqualTo(Concat(Unit(50, 2, 4, 0), I64(16))));
        Assert.That(AssembleOk(".CPU \"D64\"\nLEA R4, [PC-16]\n"), Is.EqualTo(Concat(Unit(50, 2, 4, 0), I64(-16))));
        Assert.That(
            AssembleOk(".CPU \"D64\"\nLEA R4, [D+X*8+$12]\n"),
            Is.EqualTo(Concat(Unit(50, 3, 4, 3), [0x31, 0x00], I32(0x12))));
        Assert.That(
            AssembleOk(".CPU \"D64\"\nLEA R4, TABLE\nTABLE:\nNOP\n"),
            Is.EqualTo(Concat(Unit(50, 2, 4, 0), I64(0), [0x00, 0x00])));
    }

    /// <summary>
    /// LEA of a label encodes the signed difference from the following PC.
    /// </summary>
    [Test]
    public void LeaLabel_EncodesNextPcDifference()
    {
        byte[] zero = AssembleOk(".CPU \"D64\"\n.SPACE $40\nLEA R4, TABLE\nTABLE:\nNOP\n");
        Assert.That(zero.AsSpan(64).ToArray(), Is.EqualTo(Concat(Unit(50, 2, 4, 0), I64(0), [0x00, 0x00])));

        byte[] back = AssembleOk(".CPU \"D64\"\n.SPACE $40\nTABLE:\nLEA R4, TABLE\n");
        Assert.That(back.AsSpan(64).ToArray(), Is.EqualTo(Concat(Unit(50, 2, 4, 0), I64(-10))));
    }

    /// <summary>
    /// Indirect JMP and CALL forms 0 through 3 match independently written bytes.
    /// </summary>
    [Test]
    public void IndirectJumpAndCall_MatchIndependentEncodings()
    {
        Assert.That(AssembleOk(".CPU \"D64\"\nJMP [R5]\n"), Is.EqualTo(Unit(48, 0, 0, 5)));
        Assert.That(AssembleOk(".CPU \"D64\"\nJMP [R5+$10]\n"), Is.EqualTo(Concat(Unit(48, 1, 0, 5), I32(0x10))));
        Assert.That(AssembleOk(".CPU \"D64\"\nJMP [$000C0000]\n"), Is.EqualTo(Concat(Unit(48, 2, 0, 0), U64(0x000C0000))));
        Assert.That(AssembleOk(".CPU \"D64\"\nJMP [R5+X*8]\n"), Is.EqualTo(Concat(Unit(48, 3, 0, 5), [0x31, 0x00], I32(0))));

        Assert.That(AssembleOk(".CPU \"D64\"\nCALL [R5]\n"), Is.EqualTo(Unit(49, 0, 0, 5)));
        Assert.That(AssembleOk(".CPU \"D64\"\nCALL [R5+$10]\n"), Is.EqualTo(Concat(Unit(49, 1, 0, 5), I32(0x10))));
        Assert.That(AssembleOk(".CPU \"D64\"\nCALL [$000C0000]\n"), Is.EqualTo(Concat(Unit(49, 2, 0, 0), U64(0x000C0000))));
        Assert.That(AssembleOk(".CPU \"D64\"\nCALL [R5+X*8]\n"), Is.EqualTo(Concat(Unit(49, 3, 0, 5), [0x31, 0x00], I32(0))));

        Assert.That(AssembleOk(".CPU \"D64\"\nJMP R3\n"), Is.EqualTo(Unit(33, 0, 0, 3)));
        Assert.That(AssembleOk(".CPU \"D64\"\nCALL R4\n"), Is.EqualTo(Unit(34, 0, 0, 4)));
    }

    /// <summary>
    /// Absolute forms of all nine branches encode a 64-bit address.
    /// </summary>
    /// <param name="mnemonic">The branch mnemonic.</param>
    /// <param name="opcode">The opcode number.</param>
    [TestCase("B", 24)]
    [TestCase("BEQ", 25)]
    [TestCase("BNE", 26)]
    [TestCase("BCS", 27)]
    [TestCase("BCC", 28)]
    [TestCase("BMI", 29)]
    [TestCase("BPL", 30)]
    [TestCase("BVS", 31)]
    [TestCase("BVC", 32)]
    public void AbsoluteBranch_EncodesForm2Address(string mnemonic, byte opcode)
    {
        byte[] payload = AssembleOk($".CPU \"D64\"\n{mnemonic} $00001000\n");
        Assert.That(payload, Is.EqualTo(Concat(Unit(opcode, 2, 0, 0), U64(0x00001000))));
        Assert.That(payload.Length, Is.EqualTo(10));
    }

    /// <summary>
    /// A label or <c>*</c> branch remains a relative form-1 encoding.
    /// </summary>
    [Test]
    public void RelativeBranch_KeepsForm1WhenTargetHasLabelOrStar()
    {
        byte[] star = AssembleOk(".CPU \"D64\"\nBNE *+6\n");
        Assert.That(star, Is.EqualTo(Concat(Unit(26, 1, 0, 0), I32(0))));

        byte[] labelled = AssembleOk(".CPU \"D64\"\nBNE DEST\nDEST:\nNOP\n");
        Assert.That(labelled, Is.EqualTo(Concat(Unit(26, 1, 0, 0), I32(0), [0x00, 0x00])));
    }

    /// <summary>
    /// MOVE and FILL encode Rc in the form-1 payload.
    /// </summary>
    [Test]
    public void MoveAndFill_MatchIndependentEncodings()
    {
        Assert.That(AssembleOk(".CPU \"D64\"\nMOVE [R4], [R5], R6\n"), Is.EqualTo(Concat(Unit(51, 1, 4, 5), I32(6))));
        Assert.That(AssembleOk(".CPU \"D64\"\nMOVE [R4], [R4], R6\n"), Is.EqualTo(Concat(Unit(51, 1, 4, 4), I32(6))));
        Assert.That(AssembleOk(".CPU \"D64\"\nFILL [R4], R5, R6\n"), Is.EqualTo(Concat(Unit(52, 1, 4, 5), I32(6))));
        Assert.That(AssembleOk(".CPU \"D64\"\nMOVE [A], [X], Y\n"), Is.EqualTo(Concat(Unit(51, 1, 0, 1), I32(2))));
        Assert.That(AssembleOk(".CPU \"D64\"\nFILL [D], SP, A\n"), Is.EqualTo(Concat(Unit(52, 1, 3, 15), I32(0))));
    }

    /// <summary>
    /// Register aliases remain valid as indexed base and index registers.
    /// </summary>
    [Test]
    public void IndexedAliases_MatchCanonicalRegisters()
    {
        byte[] aliases = AssembleOk(".CPU \"D64\"\nLD8 A, [D+X*8+$12]\n");
        byte[] canonical = AssembleOk(".CPU \"D64\"\nLD8 R0, [R3+R1*8+$12]\n");
        Assert.That(aliases, Is.EqualTo(canonical));
    }

    /// <summary>
    /// Assembling the same extended source twice produces identical bytes and symbols.
    /// </summary>
    [Test]
    public void ExtendedSource_IsDeterministic()
    {
        string source = ".CPU \"D64\"\nLD8 A, [D+X*8+$12]\nLEA R4, TABLE\nJMP [R5+X*8]\nBNE $1000\nMOVE [R4], [R5], R6\nFILL [R4], R5, R6\nTABLE:\nNOP\n";
        D64AssemblyResult first = Assemble(source);
        D64AssemblyResult second = Assemble(source);
        Assert.That(first.Succeeded, Is.True, string.Join('\n', first.Diagnostics));
        Assert.That(second.Payload, Is.EqualTo(first.Payload));
        Assert.That(second.SymbolBytes, Is.EqualTo(first.SymbolBytes));
    }

    /// <summary>
    /// An invalid index scale reports file, line and column.
    /// </summary>
    [Test]
    public void InvalidScale_ReportsLocation()
    {
        AssertDiagnostic(".CPU \"D64\"\nLD8 A, [D+X*3]\n", 2, 13, "scale");
    }

    /// <summary>
    /// Form 3 on an opcode that does not list it reports file, line and column.
    /// </summary>
    [Test]
    public void Form3OnUnsupportedOpcode_ReportsLocation()
    {
        AssertDiagnostic(".CPU \"D64\"\nMOVE [R4+R1], [R5], R6\n", 2, 6, "Form 3");
    }

    /// <summary>
    /// An odd absolute branch target reports file, line and column.
    /// </summary>
    [Test]
    public void OddAbsoluteBranchTarget_ReportsLocation()
    {
        AssertDiagnostic(".CPU \"D64\"\nBNE $1001\n", 2, 5, "even");
    }

    /// <summary>
    /// An out-of-range indexed displacement reports file, line and column.
    /// </summary>
    [Test]
    public void OutOfRangeIndexedDisplacement_ReportsLocation()
    {
        AssertDiagnostic(".CPU \"D64\"\nLD8 A, [D+X+$80000000]\n", 2, 8, "out of range");
    }

    /// <summary>
    /// An absolute LEA memory operand reports file, line and column.
    /// </summary>
    [Test]
    public void AbsoluteLeaMemory_ReportsLocation()
    {
        AssertDiagnostic(".CPU \"D64\"\nLEA R4, [$1000]\n", 2, 9, "absolute");
    }

    /// <summary>
    /// Overlapping MOVE registers report file, line and column.
    /// </summary>
    [Test]
    public void OverlappingMove_ReportsLocation()
    {
        AssertDiagnostic(".CPU \"D64\"\nMOVE [R4], [R5], R4\n", 2, 1, "Overlapping");
    }

    /// <summary>
    /// Overlapping FILL registers report file, line and column.
    /// </summary>
    [Test]
    public void OverlappingFill_ReportsLocation()
    {
        AssertDiagnostic(".CPU \"D64\"\nFILL [R4], R4, R6\n", 2, 1, "Overlapping");
    }

    private static void AssertDiagnostic(string source, int line, int column, string fragment)
    {
        D64AssemblyResult result = Assemble(source);
        Assert.That(result.Succeeded, Is.False);
        Assert.That(result.Diagnostics, Is.Not.Empty);
        Assert.That(result.Diagnostics[0].File, Is.EqualTo("test.asm"));
        Assert.That(result.Diagnostics[0].Line, Is.EqualTo(line));
        Assert.That(result.Diagnostics[0].Column, Is.EqualTo(column));
        Assert.That(result.Diagnostics[0].Message, Does.Contain(fragment).IgnoreCase);
        Assert.That(result.Diagnostics[0].ToString(), Does.StartWith($"test.asm:{line}:{column}: error:"));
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

    private static byte[] I64(long value) => U64(unchecked((ulong)value));

    private static byte[] U64(ulong value)
    {
        return [.. U32((uint)value), .. U32((uint)(value >> 32))];
    }

    private static byte[] Concat(params byte[][] parts)
    {
        List<byte> bytes = [];
        foreach (byte[] part in parts)
        {
            bytes.AddRange(part);
        }

        return [.. bytes];
    }

    private sealed class EmptyReader : ID64SourceReader
    {
        public bool TryRead(string path, out string sourceText)
        {
            sourceText = string.Empty;
            return false;
        }
    }
}