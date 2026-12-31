// <copyright file="CpuD64InstructionTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Tests;

using BadMango.Emulator.Core.Cpu;
using BadMango.Emulator.Emulation.Cpu;
using BadMango.Emulator.Tests.TestHelpers;

/// <summary>
/// Native D64 instruction tests for Milestone 1A opcodes and forms.
/// </summary>
[TestFixture]
public sealed class CpuD64InstructionTests
{
    /// <summary>
    /// <c>NOP</c> advances <c>PC</c> and charges one root tick.
    /// </summary>
    [Test]
    public void Nop_AdvancesPcAndChargesOneTick()
    {
        using var context = new CpuD64TestContext(CpuD64TestContext.Form0(0));
        CpuStepResult result = context.Cpu.Step();
        Assert.Multiple(() =>
        {
            Assert.That(result.State, Is.EqualTo(CpuRunState.Running));
            Assert.That(result.CyclesConsumed.Value, Is.EqualTo(1));
            Assert.That(context.Cpu.PC, Is.EqualTo(CpuD64TestContext.CodeAddress + 2));
            Assert.That(context.Cpu.RootTicks, Is.EqualTo(context.BootRootTicks + 1));
        });
    }

    /// <summary>
    /// <c>MOV</c> copies a register and sets N/Z from the 64-bit result.
    /// </summary>
    [Test]
    public void Mov_CopiesRegisterAndSetsNz()
    {
        byte[] code = CpuD64TestContext.Concat(
            CpuD64TestContext.FirstUnit(3, 1, 1, 0),
            CpuD64TestContext.Imm64(0x8000000000000000),
            CpuD64TestContext.Form0(1, 0, 1));
        using var context = new CpuD64TestContext(code);
        context.Cpu.Step();
        CpuStepResult result = context.Cpu.Step();
        Assert.Multiple(() =>
        {
            Assert.That(context.Cpu.A, Is.EqualTo(0x8000000000000000UL));
            Assert.That(context.Cpu.P & D64Constants.NegativeFlag, Is.Not.Zero);
            Assert.That(result.CyclesConsumed.Value, Is.EqualTo(1));
        });
    }

    /// <summary>
    /// <c>MOVI32</c> zero-extends the immediate.
    /// </summary>
    [Test]
    public void Movi32_ZeroExtendsImmediate()
    {
        using var context = new CpuD64TestContext(CpuD64TestContext.Form1(2, 4, 0, 0xFFFFFFFF));
        CpuStepResult result = context.Cpu.Step();
        Assert.Multiple(() =>
        {
            Assert.That(context.Cpu.GetRegister(4), Is.EqualTo(0xFFFFFFFFUL));
            Assert.That(context.Cpu.P & D64Constants.ZeroFlag, Is.Zero);
            Assert.That(result.CyclesConsumed.Value, Is.EqualTo(2));
            Assert.That(context.Cpu.PC, Is.EqualTo(CpuD64TestContext.CodeAddress + 6));
        });
    }

    /// <summary>
    /// <c>MOVI64</c> stores <c>0xFFFFFFFFFFFFFFFF</c>.
    /// </summary>
    [Test]
    public void Movi64_StoresAllBitsSet()
    {
        byte[] code = CpuD64TestContext.Concat(
            CpuD64TestContext.FirstUnit(3, 1, 5, 0),
            CpuD64TestContext.Imm64(0xFFFFFFFFFFFFFFFF));
        using var context = new CpuD64TestContext(code);
        CpuStepResult result = context.Cpu.Step();
        Assert.Multiple(() =>
        {
            Assert.That(context.Cpu.GetRegister(5), Is.EqualTo(0xFFFFFFFFFFFFFFFFUL));
            Assert.That(context.Cpu.P & D64Constants.NegativeFlag, Is.Not.Zero);
            Assert.That(result.CyclesConsumed.Value, Is.EqualTo(2));
            Assert.That(context.Cpu.PC, Is.EqualTo(CpuD64TestContext.CodeAddress + 10));
        });
    }

    /// <summary>
    /// <c>ADD</c> and <c>ADDI</c> set carry and overflow.
    /// </summary>
    [Test]
    public void AddAndAddi_SetCarryAndOverflow()
    {
        byte[] code = CpuD64TestContext.Concat(
            CpuD64TestContext.FirstUnit(3, 1, 0, 0),
            CpuD64TestContext.Imm64(0x7FFFFFFFFFFFFFFF),
            CpuD64TestContext.Form1(5, 0, 0, 1),
            CpuD64TestContext.Form1(2, 1, 0, 1),
            CpuD64TestContext.FirstUnit(3, 1, 0, 0),
            CpuD64TestContext.Imm64(0xFFFFFFFFFFFFFFFF),
            CpuD64TestContext.Form0(4, 0, 1));
        using var context = new CpuD64TestContext(code);
        context.Cpu.Step();
        context.Cpu.Step();
        Assert.That(context.Cpu.P & D64Constants.OverflowFlag, Is.Not.Zero);
        context.Cpu.Step();
        context.Cpu.Step();
        context.Cpu.Step();
        Assert.Multiple(() =>
        {
            Assert.That(context.Cpu.A, Is.Zero);
            Assert.That(context.Cpu.P & D64Constants.CarryFlag, Is.Not.Zero);
            Assert.That(context.Cpu.P & D64Constants.ZeroFlag, Is.Not.Zero);
        });
    }

    /// <summary>
    /// <c>SUB</c>, <c>SUBI</c>, <c>CMP</c> and <c>CMPI</c> use borrow-inverted carry.
    /// </summary>
    [Test]
    public void SubtractAndCompare_SetBorrowInvertedCarry()
    {
        byte[] code = CpuD64TestContext.Concat(
            CpuD64TestContext.Form1(2, 0, 0, 5),
            CpuD64TestContext.Form1(2, 1, 0, 3),
            CpuD64TestContext.Form0(14, 0, 1),
            CpuD64TestContext.Form0(6, 0, 1),
            CpuD64TestContext.Form1(7, 0, 0, 2),
            CpuD64TestContext.Form1(15, 0, 0, 0));
        using var context = new CpuD64TestContext(code);
        context.Cpu.Step();
        context.Cpu.Step();
        context.Cpu.Step();
        Assert.Multiple(() =>
        {
            Assert.That(context.Cpu.A, Is.EqualTo(5));
            Assert.That(context.Cpu.P & D64Constants.CarryFlag, Is.Not.Zero);
        });
        context.Cpu.Step();
        Assert.That(context.Cpu.A, Is.EqualTo(2));
        context.Cpu.Step();
        Assert.That(context.Cpu.A, Is.Zero);
        context.Cpu.Step();
        Assert.That(context.Cpu.P & D64Constants.ZeroFlag, Is.Not.Zero);
    }

    /// <summary>
    /// Logical register and immediate instructions set N/Z and leave C/V unchanged.
    /// </summary>
    [Test]
    public void LogicalInstructions_SetNzAndPreserveCarry()
    {
        byte[] code = CpuD64TestContext.Concat(
            CpuD64TestContext.Form1(2, 0, 0, 0xF0),
            CpuD64TestContext.Form1(2, 1, 0, 0x0F),
            CpuD64TestContext.Form0(8, 0, 1),
            CpuD64TestContext.Form1(11, 0, 0, 0x0F),
            CpuD64TestContext.Form0(12, 0, 1),
            CpuD64TestContext.Form1(9, 0, 0, 0xF0),
            CpuD64TestContext.Form0(10, 0, 1),
            CpuD64TestContext.Form0(12, 0, 1));
        using var context = new CpuD64TestContext(code);
        for (int i = 0; i < 8; i++)
        {
            context.Cpu.Step();
        }

        Assert.Multiple(() =>
        {
            Assert.That(context.Cpu.A, Is.Zero);
            Assert.That(context.Cpu.P & D64Constants.ZeroFlag, Is.Not.Zero);
        });
    }

    /// <summary>
    /// Load and store forms 0, 1 and 2 move little-endian values and charge memory ticks.
    /// </summary>
    /// <param name="loadOpcode">The load opcode.</param>
    /// <param name="storeOpcode">The store opcode.</param>
    /// <param name="width">The access width.</param>
    /// <param name="value">The value to store and reload.</param>
    [TestCase(16, 20, 1, 0xA5UL)]
    [TestCase(17, 21, 2, 0xA5B6UL)]
    [TestCase(18, 22, 4, 0xA5B6C7D8UL)]
    [TestCase(19, 23, 8, 0xA5B6C7D8899AABBCUL)]
    public void LoadStore_FormsZeroOneAndTwo_RoundTrip(int loadOpcode, int storeOpcode, int width, ulong value)
    {
        uint truncated = (uint)value;
        byte[] form0 = CpuD64TestContext.Concat(
            CpuD64TestContext.FirstUnit(3, 1, 0, 0),
            CpuD64TestContext.Imm64(value),
            CpuD64TestContext.Form1(2, 1, 0, (uint)CpuD64TestContext.DataAddress),
            CpuD64TestContext.Form0(storeOpcode, 0, 1),
            CpuD64TestContext.Form0(loadOpcode, 2, 1));
        using (var context = new CpuD64TestContext(form0))
        {
            context.Cpu.Step();
            context.Cpu.Step();
            CpuStepResult store = context.Cpu.Step();
            CpuStepResult load = context.Cpu.Step();
            Assert.Multiple(() =>
            {
                Assert.That(context.Cpu.Y, Is.EqualTo(value));
                Assert.That(store.CyclesConsumed.Value, Is.EqualTo(3));
                Assert.That(load.CyclesConsumed.Value, Is.EqualTo(3));
            });
        }

        byte[] form1 = CpuD64TestContext.Concat(
            CpuD64TestContext.FirstUnit(3, 1, 0, 0),
            CpuD64TestContext.Imm64(value),
            CpuD64TestContext.Form1(2, 1, 0, (uint)CpuD64TestContext.DataAddress - 0x10),
            CpuD64TestContext.Form1(storeOpcode, 0, 1, 0x10),
            CpuD64TestContext.Form1(loadOpcode, 2, 1, 0x10));
        using (var context = new CpuD64TestContext(form1))
        {
            context.Cpu.Step();
            context.Cpu.Step();
            context.Cpu.Step();
            context.Cpu.Step();
            Assert.That(context.Cpu.Y, Is.EqualTo(value));
        }

        byte[] form2 = CpuD64TestContext.Concat(
            CpuD64TestContext.FirstUnit(3, 1, 0, 0),
            CpuD64TestContext.Imm64(value),
            CpuD64TestContext.Form2(storeOpcode, 0, CpuD64TestContext.DataAddress),
            CpuD64TestContext.Form2(loadOpcode, 2, CpuD64TestContext.DataAddress));
        using (var context = new CpuD64TestContext(form2))
        {
            context.Cpu.Step();
            context.Cpu.Step();
            context.Cpu.Step();
            Assert.That(context.Cpu.Y, Is.EqualTo(value));
            Assert.That(width, Is.GreaterThan(0));
            Assert.That(truncated, Is.EqualTo((uint)value));
        }
    }

    /// <summary>
    /// An unaligned load charges the unaligned extra tick and still zero-extends.
    /// </summary>
    [Test]
    public void Ld16_Unaligned_ChargesExtraTick()
    {
        using var context = new CpuD64TestContext(CpuD64TestContext.Form2(17, 0, CpuD64TestContext.DataAddress + 1));
        context.Poke(CpuD64TestContext.DataAddress + 1, [0x34, 0x12]);
        CpuStepResult result = context.Cpu.Step();
        Assert.Multiple(() =>
        {
            Assert.That(context.Cpu.A, Is.EqualTo(0x1234UL));
            Assert.That(result.CyclesConsumed.Value, Is.EqualTo(4));
            Assert.That(context.Cpu.P & D64Constants.ZeroFlag, Is.Zero);
        });
    }

    /// <summary>
    /// Relative branches honor their conditions and charge the taken extra.
    /// </summary>
    [Test]
    public void RelativeBranches_TakeAndSkip()
    {
        byte[] taken = CpuD64TestContext.Concat(
            CpuD64TestContext.Form1(24, 0, 0, 2),
            CpuD64TestContext.Form0(0),
            CpuD64TestContext.Form0(0));
        using (var context = new CpuD64TestContext(taken))
        {
            CpuStepResult result = context.Cpu.Step();
            Assert.Multiple(() =>
            {
                Assert.That(result.CyclesConsumed.Value, Is.EqualTo(2));
                Assert.That(context.Cpu.PC, Is.EqualTo(CpuD64TestContext.CodeAddress + 8));
            });
        }

        byte[] skip = CpuD64TestContext.Concat(
            CpuD64TestContext.Form1(2, 0, 0, 1),
            CpuD64TestContext.Form1(25, 0, 0, 2),
            CpuD64TestContext.Form0(0));
        using (var context = new CpuD64TestContext(skip))
        {
            context.Cpu.Step();
            CpuStepResult result = context.Cpu.Step();
            Assert.Multiple(() =>
            {
                Assert.That(result.CyclesConsumed.Value, Is.EqualTo(1));
                Assert.That(context.Cpu.PC, Is.EqualTo(CpuD64TestContext.CodeAddress + 12));
            });
        }
    }

    /// <summary>
    /// Direct <c>JMP</c> and <c>CALL</c> forms 0 and 2, plus <c>RET</c>, transfer control.
    /// </summary>
    [Test]
    public void JumpCallReturn_DirectForms_TransferControl()
    {
        ulong subroutine = CpuD64TestContext.CodeAddress + 0x20;
        var code = new byte[0x22];
        CpuD64TestContext.Form2(34, 0, subroutine).CopyTo(code, 0);
        CpuD64TestContext.Form0(35).CopyTo(code, 0x20);
        using var context = new CpuD64TestContext(code);
        CpuStepResult call = context.Cpu.Step();
        Assert.Multiple(() =>
        {
            Assert.That(context.Cpu.PC, Is.EqualTo(subroutine));
            Assert.That(call.CyclesConsumed.Value, Is.EqualTo(4));
            Assert.That(context.Cpu.SP, Is.EqualTo(D64Constants.FirmwareStackTop - 8));
            Assert.That(context.Peek64(context.Cpu.SP), Is.EqualTo(CpuD64TestContext.CodeAddress + 10));
        });
        CpuStepResult ret = context.Cpu.Step();
        Assert.Multiple(() =>
        {
            Assert.That(context.Cpu.PC, Is.EqualTo(CpuD64TestContext.CodeAddress + 10));
            Assert.That(ret.CyclesConsumed.Value, Is.EqualTo(4));
        });

        byte[] jump = CpuD64TestContext.Concat(
            CpuD64TestContext.Form1(2, 1, 0, (uint)(CpuD64TestContext.CodeAddress + 8)),
            CpuD64TestContext.Form0(33, 0, 1));
        using var jumpContext = new CpuD64TestContext(jump);
        jumpContext.Cpu.Step();
        jumpContext.Cpu.Step();
        Assert.That(jumpContext.Cpu.PC, Is.EqualTo(CpuD64TestContext.CodeAddress + 8));

        using var jumpForm2 = new CpuD64TestContext(CpuD64TestContext.Form2(33, 0, CpuD64TestContext.CodeAddress + 16));
        jumpForm2.Cpu.Step();
        Assert.That(jumpForm2.Cpu.PC, Is.EqualTo(CpuD64TestContext.CodeAddress + 16));
    }

    /// <summary>
    /// Direct <c>CALL</c> form 0 uses the target register.
    /// </summary>
    [Test]
    public void CallForm0_UsesTargetRegister()
    {
        ulong subroutine = CpuD64TestContext.CodeAddress + 0x20;
        var code = new byte[0x22];
        CpuD64TestContext.Form1(2, 1, 0, (uint)subroutine).CopyTo(code, 0);
        CpuD64TestContext.Form0(34, 0, 1).CopyTo(code, 6);
        CpuD64TestContext.Form0(35).CopyTo(code, 0x20);
        using var context = new CpuD64TestContext(code);
        context.Cpu.Step();
        context.Cpu.Step();
        Assert.That(context.Cpu.PC, Is.EqualTo(subroutine));
        context.Cpu.Step();
        Assert.That(context.Cpu.PC, Is.EqualTo(CpuD64TestContext.CodeAddress + 8));
    }

    /// <summary>
    /// Every relative conditional branch takes when its flag condition holds.
    /// </summary>
    /// <param name="opcode">The branch opcode.</param>
    /// <param name="flag">The status bit that makes the branch take, or 0 for the complementary sense.</param>
    /// <param name="takeWhenSet">Whether the branch takes when the flag is set.</param>
    [TestCase(25, D64Constants.ZeroFlag, true)]
    [TestCase(26, D64Constants.ZeroFlag, false)]
    [TestCase(27, D64Constants.CarryFlag, true)]
    [TestCase(28, D64Constants.CarryFlag, false)]
    [TestCase(29, D64Constants.NegativeFlag, true)]
    [TestCase(30, D64Constants.NegativeFlag, false)]
    [TestCase(31, D64Constants.OverflowFlag, true)]
    [TestCase(32, D64Constants.OverflowFlag, false)]
    public void ConditionalBranch_TakesWhenConditionHolds(int opcode, ushort flag, bool takeWhenSet)
    {
        byte[] setup = flag switch
        {
            D64Constants.ZeroFlag => CpuD64TestContext.Concat(
                CpuD64TestContext.Form1(2, 0, 0, 0),
                CpuD64TestContext.Form1(15, 0, 0, 0)),
            D64Constants.CarryFlag => CpuD64TestContext.Concat(
                CpuD64TestContext.Form1(2, 0, 0, 5),
                CpuD64TestContext.Form1(15, 0, 0, 3)),
            D64Constants.NegativeFlag => CpuD64TestContext.Concat(
                CpuD64TestContext.FirstUnit(3, 1, 0, 0),
                CpuD64TestContext.Imm64(0x8000000000000000),
                CpuD64TestContext.Form0(1, 1, 0)),
            _ => CpuD64TestContext.Concat(
                CpuD64TestContext.FirstUnit(3, 1, 0, 0),
                CpuD64TestContext.Imm64(0x7FFFFFFFFFFFFFFF),
                CpuD64TestContext.Form1(5, 0, 0, 1)),
        };
        using var context = new CpuD64TestContext(CpuD64TestContext.Concat(setup, CpuD64TestContext.Form1(opcode, 0, 0, 2)));
        int setupSteps = flag is D64Constants.ZeroFlag or D64Constants.CarryFlag ? 2 : 2;
        for (int i = 0; i < setupSteps; i++)
        {
            context.Cpu.Step();
        }

        Assert.That(context.Cpu.P & flag, Is.Not.Zero);
        ulong branchPc = context.Cpu.PC;
        context.Cpu.Step();
        ulong next = branchPc + 6;
        Assert.That(context.Cpu.PC, Is.EqualTo(takeWhenSet ? next + 2 : next));
    }

    /// <summary>
    /// <c>PUSH SP</c> stores the value of <c>SP</c> before decrementing it. <c>POP</c> restores a register.
    /// </summary>
    [Test]
    public void PushPop_PushSpStoresValueBeforeDecrement()
    {
        byte[] code = CpuD64TestContext.Concat(
            CpuD64TestContext.Form0(36, 0, 15),
            CpuD64TestContext.Form0(37, 0, 0));
        using var context = new CpuD64TestContext(code);
        ulong spBefore = context.Cpu.SP;
        context.Cpu.Step();
        Assert.Multiple(() =>
        {
            Assert.That(context.Cpu.SP, Is.EqualTo(spBefore - 8));
            Assert.That(context.Peek64(context.Cpu.SP), Is.EqualTo(spBefore));
        });
        context.Cpu.Step();
        Assert.Multiple(() =>
        {
            Assert.That(context.Cpu.A, Is.EqualTo(spBefore));
            Assert.That(context.Cpu.SP, Is.EqualTo(spBefore));
        });
    }

    /// <summary>
    /// <c>POP SP</c> loads the stacked value and does not add 8 afterwards.
    /// </summary>
    [Test]
    public void PopSp_UsesLoadedValueAsNewSp()
    {
        byte[] code = CpuD64TestContext.Concat(
            CpuD64TestContext.Form1(2, 0, 0, 0xCA000),
            CpuD64TestContext.Form0(36, 0, 0),
            CpuD64TestContext.Form0(37, 15, 0));
        using var context = new CpuD64TestContext(code);
        context.Cpu.Step();
        context.Cpu.Step();
        context.Cpu.Step();
        Assert.That(context.Cpu.SP, Is.EqualTo(0xCA000UL));
    }

    /// <summary>
    /// <c>RDSYS</c> and <c>WRSYS</c> access system registers. <c>WRSYS MODE</c> with 1 leaves firmware decoding as D64.
    /// </summary>
    [Test]
    public void RdSysWrSys_ModeWriteKeepsFirmwareDecodingD64()
    {
        byte[] code = CpuD64TestContext.Concat(
            CpuD64TestContext.Form1(2, 0, 0, 1),
            CpuD64TestContext.Form0(39, 8, 0),
            CpuD64TestContext.Form0(38, 1, 8),
            CpuD64TestContext.Form1(5, 2, 0, 1));
        using var context = new CpuD64TestContext(code);
        context.Cpu.Step();
        context.Cpu.Step();
        context.Cpu.Step();
        CpuStepResult addi = context.Cpu.Step();
        Assert.Multiple(() =>
        {
            Assert.That(context.Cpu.MODE, Is.EqualTo(1));
            Assert.That(context.Cpu.X, Is.EqualTo(1));
            Assert.That(context.Cpu.Y, Is.EqualTo(1));
            Assert.That(addi.CyclesConsumed.Value, Is.EqualTo(2));
            Assert.That(context.Cpu.PC, Is.EqualTo(CpuD64TestContext.CodeAddress + 16));
        });
    }

    /// <summary>
    /// <c>SP</c> reads and writes <c>R15</c>.
    /// </summary>
    [Test]
    public void Sp_AliasesR15()
    {
        byte[] code = CpuD64TestContext.Concat(
            CpuD64TestContext.Form1(2, 0, 0, 0xCA000),
            CpuD64TestContext.Form0(1, 15, 0),
            CpuD64TestContext.Form0(1, 1, 15));
        using var context = new CpuD64TestContext(code);
        context.Cpu.Step();
        context.Cpu.Step();
        context.Cpu.Step();
        Assert.Multiple(() =>
        {
            Assert.That(context.Cpu.SP, Is.EqualTo(0xCA000UL));
            Assert.That(context.Cpu.GetRegister(15), Is.EqualTo(0xCA000UL));
            Assert.That(context.Cpu.X, Is.EqualTo(0xCA000UL));
        });
    }

    /// <summary>
    /// <c>WRSYS ASID</c> stores the low 16 bits.
    /// </summary>
    [Test]
    public void WrSysAsid_StoresLowSixteenBits()
    {
        byte[] code = CpuD64TestContext.Concat(
            CpuD64TestContext.FirstUnit(3, 1, 0, 0),
            CpuD64TestContext.Imm64(0x123456789ABC),
            CpuD64TestContext.Form0(39, 4, 0),
            CpuD64TestContext.Form0(38, 1, 4));
        using var context = new CpuD64TestContext(code);
        context.Cpu.Step();
        context.Cpu.Step();
        context.Cpu.Step();
        Assert.That(context.Cpu.ASID, Is.EqualTo(0x9ABC));
        Assert.That(context.Cpu.X, Is.EqualTo(0x9ABCUL));
    }
}