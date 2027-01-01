// <copyright file="D64AssemblerIndexedTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Tests;

using BadMango.Emulator.Assembler;

using static BadMango.Emulator.Tests.D64AssemblerTestSupport;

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
        Assert.That(AssembleOk(".CPU \"D64\"\nLEA R4, [PC+-16]\n"), Is.EqualTo(Concat(Unit(50, 2, 4, 0), I64(-16))));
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
        AssertDiagnostic(".CPU \"D64\"\nLD8 A, [D+X*3]\n", "test.asm", 2, 13, "scale");
    }

    /// <summary>
    /// Form 3 on an opcode that does not list it reports file, line and column.
    /// </summary>
    [Test]
    public void Form3OnUnsupportedOpcode_ReportsLocation()
    {
        AssertDiagnostic(".CPU \"D64\"\nMOVE [R4+R1], [R5], R6\n", "test.asm", 2, 6, "Form 3");
    }

    /// <summary>
    /// An odd absolute branch target reports file, line and column.
    /// </summary>
    [Test]
    public void OddAbsoluteBranchTarget_ReportsLocation()
    {
        AssertDiagnostic(".CPU \"D64\"\nBNE $1001\n", "test.asm", 2, 5, "even");
    }

    /// <summary>
    /// An out-of-range indexed displacement reports file, line and column.
    /// </summary>
    [Test]
    public void OutOfRangeIndexedDisplacement_ReportsLocation()
    {
        AssertDiagnostic(".CPU \"D64\"\nLD8 A, [D+X+$80000000]\n", "test.asm", 2, 8, "out of range");
    }

    /// <summary>
    /// An absolute LEA memory operand reports file, line and column.
    /// </summary>
    [Test]
    public void AbsoluteLeaMemory_ReportsLocation()
    {
        AssertDiagnostic(".CPU \"D64\"\nLEA R4, [$1000]\n", "test.asm", 2, 9, "absolute");
    }

    /// <summary>
    /// Overlapping MOVE registers report file, line and column.
    /// </summary>
    [Test]
    public void OverlappingMove_ReportsLocation()
    {
        AssertDiagnostic(".CPU \"D64\"\nMOVE [R4], [R5], R4\n", "test.asm", 2, 1, "Overlapping");
    }

    /// <summary>
    /// Overlapping FILL registers report file, line and column.
    /// </summary>
    [Test]
    public void OverlappingFill_ReportsLocation()
    {
        AssertDiagnostic(".CPU \"D64\"\nFILL [R4], R4, R6\n", "test.asm", 2, 1, "Overlapping");
    }

    /// <summary>
    /// <c>LEA Rd, [PC-disp]</c> is shorthand for <c>[PC+(-disp)]</c>, and the rest of the operand reads as arithmetic after <c>PC</c>.
    /// </summary>
    [Test]
    public void LeaPcMinusDisplacement_MatchesNegativeDisplacement()
    {
        Assert.Multiple(() =>
        {
            Assert.That(AssembleOk(".CPU \"D64\"\nLEA R4, [PC-16]\n"), Is.EqualTo(AssembleOk(".CPU \"D64\"\nLEA R4, [PC+-16]\n")));
            Assert.That(AssembleOk(".CPU \"D64\"\nLEA R4, [PC-16+4]\n"), Is.EqualTo(Concat(Unit(50, 2, 4, 0), I64(-12))));
        });
    }

    /// <summary>
    /// A token other than <c>+</c> or <c>-</c> after <c>PC</c> is rejected at its location.
    /// </summary>
    [Test]
    public void LeaPcWithoutSign_ReportsLocation()
    {
        AssertDiagnostic(".CPU \"D64\"\nLEA R4, [PC*2]\n", "test.asm", 2, 12, "Expected '+' or '-' after PC.");
    }

    /// <summary>
    /// Unbracketed LEA encodes a target address expression as the offset from the next PC.
    /// </summary>
    [Test]
    public void LeaExpression_EncodesNextPcOffset()
    {
        byte[] labelOffset = AssembleOk(".CPU \"D64\"\nLEA R4, TABLE+2\nTABLE:\nNOP\n");
        Assert.That(labelOffset, Is.EqualTo(Concat(Unit(50, 2, 4, 0), I64(2), [0x00, 0x00])));

        byte[] star = AssembleOk(".CPU \"D64\"\nLEA R4, *+10\n");
        Assert.That(star, Is.EqualTo(Concat(Unit(50, 2, 4, 0), I64(0))));

        byte[] absolute = AssembleOk(".CPU \"D64\"\nLEA R4, $2000\n");
        Assert.That(absolute, Is.EqualTo(Concat(Unit(50, 2, 4, 0), I64(0x2000 - 0x100A))));
    }
}