// <copyright file="D64InstructionDefinitionsTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Tests;

using BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Tests for the shared D64 instruction definition table.
/// </summary>
[TestFixture]
public sealed class D64InstructionDefinitionsTests
{
    /// <summary>
    /// Every ISA opcode 0–52 is defined, and opcodes 53–63 are undefined.
    /// </summary>
    [Test]
    public void Table_DefinesOpcodesZeroThroughFiftyTwo()
    {
        Assert.Multiple(() =>
        {
            for (byte opcode = 0; opcode <= 52; opcode++)
            {
                Assert.That(D64InstructionDefinitions.TryGet(opcode, out D64InstructionDefinition definition), Is.True, $"opcode {opcode}");
                Assert.That(definition.Opcode, Is.EqualTo(opcode));
                Assert.That(definition.Mnemonic, Is.Not.Empty);
            }

            for (byte opcode = 53; opcode <= 63; opcode++)
            {
                Assert.That(D64InstructionDefinitions.TryGet(opcode, out _), Is.False, $"opcode {opcode}");
            }
        });
    }

    /// <summary>
    /// <c>MOVI64</c> is 10 bytes in D64 and illegal in D32. <c>HVCALL</c> is firmware-only.
    /// </summary>
    [Test]
    public void Table_RecordsMovi64AndHvcallMetadata()
    {
        D64InstructionDefinition movi64 = D64InstructionDefinitions.Get(3);
        D64InstructionDefinition hvcall = D64InstructionDefinitions.Get(46);
        Assert.That(movi64.TryGetForm(1, out D64FormDefinition movi64Form), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(movi64.Mnemonic, Is.EqualTo("MOVI64"));
            Assert.That(movi64Form.D64Length, Is.EqualTo(10));
            Assert.That(movi64Form.D64PayloadWidth, Is.EqualTo(8));
            Assert.That(movi64Form.D32Legal, Is.False);
            Assert.That(hvcall.Mnemonic, Is.EqualTo("HVCALL"));
            Assert.That(hvcall.Privilege, Is.EqualTo(PrivilegeLevel.Hypervisor));
        });
    }

    /// <summary>
    /// Load and store opcodes list forms 0–3, and form-3 D64 length is 8.
    /// </summary>
    [Test]
    public void Table_LoadStoreFormsIncludeIndexedForm()
    {
        D64InstructionDefinition ld8 = D64InstructionDefinitions.Get(16);
        Assert.That(ld8.TryGetForm(3, out D64FormDefinition form3), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(ld8.LegalFormsMask, Is.EqualTo(0b1111));
            Assert.That(form3.D64Length, Is.EqualTo(8));
            Assert.That(form3.D32Length, Is.EqualTo(6));
        });
    }

    /// <summary>
    /// Mutating the constructor array does not change the stored forms or legal-form mask.
    /// </summary>
    [Test]
    public void Constructor_CopiesFormsArray()
    {
        D64FormDefinition[] forms =
        [
            new(0, D64RegisterFieldRole.Unused, D64RegisterFieldRole.Unused, 2, 2, 0, 0, false, false, true),
        ];
        var definition = new D64InstructionDefinition("NOP", 0, PrivilegeLevel.User, forms);
        forms[0] = new(1, D64RegisterFieldRole.General, D64RegisterFieldRole.Unused, 6, 4, 4, 2, false, false, true);
        Assert.Multiple(() =>
        {
            Assert.That(definition.LegalFormsMask, Is.EqualTo(0b0001));
            Assert.That(definition.IsLegalForm(0), Is.True);
            Assert.That(definition.IsLegalForm(1), Is.False);
            Assert.That(definition.TryGetForm(0, out _), Is.True);
        });
    }
}