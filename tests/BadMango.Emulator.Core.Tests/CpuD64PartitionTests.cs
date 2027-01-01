// <copyright file="CpuD64PartitionTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Tests;

using System.Buffers.Binary;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Cpu;
using BadMango.Emulator.Core.Signaling;
using BadMango.Emulator.Emulation.Cpu;
using BadMango.Emulator.Tests.TestHelpers;

/// <summary>
/// Partition storage, guest entry and exit, <c>RETX</c> and <c>INVTC</c> tests for <see cref="CpuD64"/>.
/// </summary>
[TestFixture]
public sealed class CpuD64PartitionTests
{
    private const ushort GuestPc = 0x1000;

    /// <summary>
    /// <c>ENTERG R1</c> makes a 65C02 partition the active guest, and the next step runs the record <c>PC</c>.
    /// </summary>
    [Test]
    public void EnterG_Cpu65C02Guest_RunsInstructionAtRecordPc()
    {
        using GuestMachine guest = GuestMachine.Create();
        guest.Write(GuestPc, 0xA9);
        guest.Write(GuestPc + 1, 0x5A);
        using var context = CreateContext(EnterPartition(1, D64Constants.Mode65C02));
        D64Cpu65C02 state = AttachCpu65C02(context, guest, 1, GuestPc);
        StepEnterG(context);
        Assert.That(context.Cpu.ActiveGuest?.Index, Is.EqualTo(1));
        context.Cpu.Step();
        Assert.That(state.Cpu.Registers.A.GetByte(), Is.EqualTo(0x5A));
        Assert.That(state.Cpu.Registers.PC.GetWord(), Is.EqualTo((ushort)(GuestPc + 2)));
    }

    /// <summary>
    /// <c>ENTERG R1</c> makes a D64 partition the active guest, and the next step runs guest memory.
    /// </summary>
    [Test]
    public void EnterG_D64Guest_RunsInstructionFromGuestMemory()
    {
        byte[] memory = new byte[0x10000];
        WriteD64(memory, GuestPc, CpuD64TestContext.Form1(2, 0, 0, 0x44));
        using var context = CreateContext(EnterPartition(1, D64Constants.ModeD64));
        context.Cpu.AttachD64Partition(1, memory);
        WriteGuestPc(context.Cpu, 1, GuestPc);
        StepEnterG(context);
        Assert.That(context.Cpu.ActiveGuest?.Index, Is.EqualTo(1));
        context.Cpu.Step();
        Assert.That(context.Cpu.A, Is.EqualTo(0x44UL));
        Assert.That(context.Cpu.PC, Is.EqualTo((ulong)(GuestPc + 6)));
    }

    /// <summary>
    /// Each exit reason saves both records, enters vector 3, and <c>RETX</c> resumes the guest.
    /// </summary>
    /// <param name="reasonValue">The exit reason value.</param>
    [TestCase((ushort)0)]
    [TestCase((ushort)1)]
    [TestCase((ushort)2)]
    [TestCase((ushort)3)]
    [TestCase((ushort)4)]
    [TestCase((ushort)5)]
    [TestCase((ushort)6)]
    [TestCase((ushort)7)]
    public void Exit_EachReason_SavesRecordsAndRetxResumesChangedGuestState(ushort reasonValue)
    {
        var reason = (D64ExitReason)reasonValue;
        using GuestMachine guest = GuestMachine.Create();
        guest.Write(GuestPc, 0xA9);
        guest.Write(GuestPc + 1, 0x11);
        guest.Write(GuestPc + 2, 0xDB);
        byte[] memory = new byte[0x10000];
        WriteD64(memory, GuestPc, CpuD64TestContext.Form0(39, 8, 0));
        WriteD64(memory, GuestPc + 2, CpuD64TestContext.Form2(19, 0, 0x20000));
        WriteD64(memory, GuestPc + 14, CpuD64TestContext.Form0(0));
        bool d64 = reason is D64ExitReason.PrivilegeViolation or D64ExitReason.MmuFault or D64ExitReason.PartitionFault;
        byte mode = d64 ? D64Constants.ModeD64 : D64Constants.Mode65C02;
        using var context = CreateContext(EnterPartition(1, mode));
        InstallRetxHandler(context);
        D64Cpu65C02? state = null;
        if (d64)
        {
            context.Cpu.AttachD64Partition(1, memory);
            ulong pc = reason == D64ExitReason.PartitionFault ? GuestPc + 1UL : GuestPc;
            if (reason == D64ExitReason.MmuFault)
            {
                pc = GuestPc + 2;
            }

            WriteGuestPc(context.Cpu, 1, pc);
        }
        else
        {
            if (reason == D64ExitReason.GuestHalt)
            {
                guest.Write(GuestPc, 0xDB);
            }

            state = AttachCpu65C02(context, guest, 1, GuestPc);
        }

        StepEnterG(context);
        if (!d64 && reason != D64ExitReason.GuestHalt)
        {
            context.Cpu.RequestExit(1, reason, 0x55);
        }

        context.Cpu.Step();
        AssertExitEntered(context, 1, reason);
        var changed = new byte[D64Constants.GuestStateRecordSize];
        context.Cpu.CopyGuestStateRecord(1, changed);
        if (d64)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(changed.AsSpan(D64Constants.GuestStateR0Offset, 8), 0x99);
            WriteGuestPc(changed, GuestPc + 14);
        }
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(changed.AsSpan(D64Constants.GuestState65AOffset, 4), 0x77);
            WriteGuestPc(changed, GuestPc + 2);
        }

        context.Cpu.WriteGuestStateRecord(1, changed);
        ushort stackedP = (ushort)context.Peek64(context.Cpu.SP + 8);
        context.Cpu.Step();
        Assert.That(context.Cpu.ActiveGuest?.Index, Is.EqualTo(1));
        if (!d64)
        {
            Assert.That(context.Cpu.P, Is.EqualTo((ushort)(stackedP & D64Constants.DefinedStatusMask)));
        }

        context.Cpu.Step();
        if (d64)
        {
            Assert.That(context.Cpu.A, Is.EqualTo(0x99UL));
        }
        else
        {
            Assert.That(state!.Cpu.Registers.A.GetByte(), Is.EqualTo(0x77));
        }
    }

    /// <summary>
    /// After <c>RETX</c>, a second exit stacks the instruction after that <c>RETX</c>.
    /// </summary>
    [Test]
    public void Retx_SecondExit_StacksInstructionAfterRetx()
    {
        using GuestMachine guest = GuestMachine.Create();
        guest.Write(GuestPc, 0xEA);
        guest.Write(GuestPc + 1, 0xEA);
        using var context = CreateContext(EnterPartition(1, D64Constants.Mode65C02));
        InstallRetxHandler(context);
        AttachCpu65C02(context, guest, 1, GuestPc);
        StepEnterG(context);
        context.Cpu.RequestExit(1, D64ExitReason.HostRequest, 1);
        context.Cpu.Step();
        ulong retxAddress = context.Cpu.PC;
        context.Cpu.Step();
        context.Cpu.RequestExit(1, D64ExitReason.HostRequest, 2);
        context.Cpu.Step();
        Assert.That(context.Peek64(context.Cpu.SP), Is.EqualTo(retxAddress + 2));
    }

    /// <summary>
    /// Two partitions keep separate guest state and restore the firmware registers saved at entry.
    /// </summary>
    [Test]
    public void TwoPartitions_KeepSeparateGuestStateAndRestoreFirmwareRegisters()
    {
        using GuestMachine left = GuestMachine.Create();
        using GuestMachine right = GuestMachine.Create();
        left.Write(GuestPc, 0xA9);
        left.Write(GuestPc + 1, 0x11);
        right.Write(GuestPc, 0xA9);
        right.Write(GuestPc + 1, 0x22);
        byte[] code = CpuD64TestContext.Concat(
            EnterPartition(1, D64Constants.Mode65C02),
            CpuD64TestContext.Form0(0),
            EnterPartition(2, D64Constants.Mode65C02));
        using var context = CreateContext(code);
        D64Cpu65C02 first = AttachCpu65C02(context, left, 1, GuestPc);
        D64Cpu65C02 second = AttachCpu65C02(context, right, 2, GuestPc);
        StepEnterG(context);
        context.Cpu.Step();
        context.Cpu.RequestExit(1, D64ExitReason.HostRequest, 1);
        context.Cpu.Step();
        ulong firmwareR2 = context.Cpu.Y;
        Assert.That(first.Cpu.Registers.A.GetByte(), Is.EqualTo(0x11));
        context.Poke(0x3300, EnterPartition(2, D64Constants.Mode65C02));
        StepEnterG(context);
        context.Cpu.Step();
        context.Cpu.RequestExit(2, D64ExitReason.HostRequest, 2);
        context.Cpu.Step();
        Assert.Multiple(() =>
        {
            Assert.That(second.Cpu.Registers.A.GetByte(), Is.EqualTo(0x22));
            Assert.That(first.Cpu.Registers.A.GetByte(), Is.EqualTo(0x11));
            Assert.That(context.Cpu.Y, Is.EqualTo(firmwareR2));
            Assert.That(context.Cpu.EventContext.PartitionIndex, Is.EqualTo(2));
        });
    }

    /// <summary>
    /// Bad <c>ENTERG</c> operands raise <c>FSC</c> = 5 and leave guest state unchanged.
    /// </summary>
    /// <param name="index">The partition index in <c>R1</c>.</param>
    /// <param name="mode">The stored <c>MODE</c>.</param>
    /// <param name="privilege">The guest-state privilege byte.</param>
    /// <param name="recordMode">The guest-state <c>MODE</c> byte.</param>
    [TestCase(0UL, D64Constants.Mode65C02, D64Constants.GuestPrivilegeKernel, D64Constants.Mode65C02)]
    [TestCase(3UL, D64Constants.Mode65C02, D64Constants.GuestPrivilegeKernel, D64Constants.Mode65C02)]
    [TestCase(1UL, D64Constants.ModeD64, D64Constants.GuestPrivilegeKernel, D64Constants.Mode65C02)]
    [TestCase(1UL, D64Constants.ModeD32, D64Constants.GuestPrivilegeKernel, D64Constants.ModeD32)]
    [TestCase(1UL, (byte)3, D64Constants.GuestPrivilegeKernel, (byte)3)]
    [TestCase(1UL, D64Constants.ModeWdc65832, D64Constants.GuestPrivilegeKernel, D64Constants.ModeWdc65832)]
    [TestCase(1UL, D64Constants.Mode65C02, (byte)2, D64Constants.Mode65C02)]
    [TestCase(1UL, D64Constants.Mode65C02, (byte)3, D64Constants.Mode65C02)]
    public void EnterG_BadPartition_RaisesFaultAndLeavesGuestStateUnchanged(ulong index, byte mode, byte privilege, byte recordMode)
    {
        using GuestMachine guest = GuestMachine.Create();
        using var context = CreateContext(EnterPartition(index, mode));
        D64Cpu65C02 state = AttachCpu65C02(context, guest, 1, GuestPc);
        var record = new byte[D64Constants.GuestStateRecordSize];
        context.Cpu.CopyGuestStateRecord(1, record);
        record[D64Constants.GuestStateModeOffset] = recordMode;
        record[D64Constants.GuestStatePrivilegeOffset] = privilege;
        context.Cpu.WriteGuestStateRecord(1, record);
        byte[] before = record.ToArray();
        ushort pc = state.Cpu.Registers.PC.GetWord();
        StepUntilFaultOrEnter(context);
        var after = new byte[D64Constants.GuestStateRecordSize];
        context.Cpu.CopyGuestStateRecord(1, after);
        Assert.Multiple(() =>
        {
            Assert.That(context.Cpu.FSC, Is.EqualTo(D64Constants.BadPartition));
            Assert.That(context.Cpu.ActiveGuest, Is.Null);
            Assert.That(after, Is.EqualTo(before));
            Assert.That(state.Cpu.Registers.PC.GetWord(), Is.EqualTo(pc));
            Assert.That(context.Cpu.FindPartition(1), Is.Not.Null);
        });
    }

    /// <summary>
    /// <c>RETX</c> without a current exit raises <c>FSC</c> = 4 and leaves the stack unchanged.
    /// </summary>
    [Test]
    public void Retx_WithoutCurrentExit_RaisesNoExitFrame()
    {
        using var context = CreateContext(CpuD64TestContext.Form0(41));
        ulong sp = context.Cpu.SP;
        context.Cpu.Step();
        Assert.Multiple(() =>
        {
            Assert.That(context.Cpu.FSC, Is.EqualTo(D64Constants.NoExitFrame));
            Assert.That(context.Cpu.SP, Is.EqualTo(sp));
        });
    }

    /// <summary>
    /// <c>RETX</c> when <c>R15</c> does not point at the Exit frame raises <c>FSC</c> = 4.
    /// </summary>
    [Test]
    public void Retx_WrongStackPointer_RaisesNoExitFrameAndLeavesStackUnchanged()
    {
        using GuestMachine guest = GuestMachine.Create();
        guest.Write(GuestPc, 0xEA);
        using var context = CreateContext(EnterPartition(1, D64Constants.Mode65C02));
        context.Poke(0x3300, CpuD64TestContext.Concat(
            CpuD64TestContext.Form1(2, 0, 0, 0),
            CpuD64TestContext.Form0(1, 15, 0),
            CpuD64TestContext.Form0(41)));
        AttachCpu65C02(context, guest, 1, GuestPc);
        StepEnterG(context);
        context.Cpu.RequestExit(1, D64ExitReason.HostRequest, 1);
        context.Cpu.Step();
        context.Cpu.Step();
        context.Cpu.Step();
        ulong sp = context.Cpu.SP;
        context.Cpu.Step();
        Assert.Multiple(() =>
        {
            Assert.That(context.Cpu.FSC, Is.EqualTo(D64Constants.NoExitFrame));
            Assert.That(context.Cpu.SP, Is.EqualTo(sp));
        });
    }

    /// <summary>
    /// A D64 guest hypervisor-only instruction exits with <c>PrivilegeViolation</c>.
    /// </summary>
    /// <param name="opcode">The hypervisor-only opcode.</param>
    [TestCase(38)]
    [TestCase(39)]
    [TestCase(40)]
    [TestCase(41)]
    [TestCase(42)]
    [TestCase(43)]
    [TestCase(44)]
    [TestCase(45)]
    [TestCase(46)]
    [TestCase(47)]
    public void D64Guest_HypervisorOnlyInstruction_ExitsPrivilegeViolation(int opcode)
    {
        byte[] memory = new byte[0x10000];
        WriteD64(memory, GuestPc, CpuD64TestContext.Form0(opcode, opcode == 39 ? 8 : 0, 0));
        using var context = CreateContext(EnterPartition(1, D64Constants.ModeD64));
        context.Cpu.AttachD64Partition(1, memory);
        WriteGuestPc(context.Cpu, 1, GuestPc);
        StepEnterG(context);
        context.Cpu.Step();
        Assert.That(ReadExitReason(context.Cpu, 1), Is.EqualTo(D64ExitReason.PrivilegeViolation));
    }

    /// <summary>
    /// An invalid D64 encoding or odd guest <c>PC</c> exits with <c>PartitionFault</c>.
    /// </summary>
    [Test]
    public void D64Guest_InvalidEncodingOrOddPc_ExitsPartitionFault()
    {
        byte[] memory = new byte[0x10000];
        WriteD64(memory, GuestPc, CpuD64TestContext.Form0(53));
        using var context = CreateContext(EnterPartition(1, D64Constants.ModeD64));
        context.Cpu.AttachD64Partition(1, memory);
        WriteGuestPc(context.Cpu, 1, GuestPc);
        StepEnterG(context);
        context.Cpu.Step();
        Assert.That(ReadExitReason(context.Cpu, 1), Is.EqualTo(D64ExitReason.PartitionFault));

        using var odd = CreateContext(EnterPartition(1, D64Constants.ModeD64));
        odd.Cpu.AttachD64Partition(1, memory);
        WriteGuestPc(odd.Cpu, 1, GuestPc + 1);
        StepEnterG(odd);
        odd.Cpu.Step();
        Assert.That(ReadExitReason(odd.Cpu, 1), Is.EqualTo(D64ExitReason.PartitionFault));
    }

    /// <summary>
    /// Non-canonical or out-of-range guest fetch, data and stack accesses exit with <c>MmuFault</c>.
    /// </summary>
    [Test]
    public void D64Guest_BadFetchDataOrStack_ExitsMmuFaultAndDoesNotTouchFirmwareMemory()
    {
        byte[] fetch = new byte[0x10000];
        using var fetchContext = CreateContext(EnterPartition(1, D64Constants.ModeD64));
        fetchContext.Cpu.AttachD64Partition(1, fetch);
        WriteGuestPc(fetchContext.Cpu, 1, 0x10000);
        StepEnterG(fetchContext);
        fetchContext.Cpu.Step();
        AssertMmuFault(fetchContext, 0x10000);

        byte[] data = new byte[0x10000];
        WriteD64(data, GuestPc, CpuD64TestContext.Form2(19, 0, 0x100000000UL));
        using var dataContext = CreateContext(EnterPartition(1, D64Constants.ModeD64));
        dataContext.Cpu.AttachD64Partition(1, data);
        WriteGuestPc(dataContext.Cpu, 1, GuestPc);
        dataContext.Poke64(0xCA000, 0x1111);
        StepEnterG(dataContext);
        dataContext.Cpu.Step();
        AssertMmuFault(dataContext, 0x100000000UL);
        Assert.That(dataContext.Peek64(0xCA000), Is.EqualTo(0x1111UL));

        byte[] stack = new byte[0x10000];
        WriteD64(stack, GuestPc, CpuD64TestContext.Form0(36, 0, 0));
        using var stackContext = CreateContext(EnterPartition(1, D64Constants.ModeD64));
        stackContext.Cpu.AttachD64Partition(1, stack);
        WriteGuestPc(stackContext.Cpu, 1, GuestPc);
        WriteGuestSp(stackContext.Cpu, 1, 0);
        StepEnterG(stackContext);
        stackContext.Cpu.Step();
        Assert.That(ReadExitReason(stackContext.Cpu, 1), Is.EqualTo(D64ExitReason.MmuFault));
        Assert.That(stack[0], Is.Zero);
    }

    /// <summary>
    /// A 65C02 <c>STP</c> exits with <c>GuestHalt</c>; <c>WAI</c> does not exit.
    /// </summary>
    [Test]
    public void Cpu65C02_StpExitsGuestHalt_WaiDoesNotExit()
    {
        using GuestMachine stpGuest = GuestMachine.Create();
        stpGuest.Write(GuestPc, 0xDB);
        using var stp = CreateContext(EnterPartition(1, D64Constants.Mode65C02));
        AttachCpu65C02(stp, stpGuest, 1, GuestPc);
        StepEnterG(stp);
        stp.Cpu.Step();
        Assert.That(ReadExitReason(stp.Cpu, 1), Is.EqualTo(D64ExitReason.GuestHalt));
        Assert.That(ReadFaultingPc(stp.Cpu, 1), Is.EqualTo((ulong)GuestPc));

        using GuestMachine waiGuest = GuestMachine.Create();
        waiGuest.Write(GuestPc, 0xCB);
        using var wai = CreateContext(EnterPartition(1, D64Constants.Mode65C02));
        AttachCpu65C02(wai, waiGuest, 1, GuestPc);
        StepEnterG(wai);
        wai.Cpu.Step();
        Assert.That(wai.Cpu.ActiveGuest, Is.Not.Null);
        wai.Cpu.Step();
        Assert.That(wai.Cpu.ActiveGuest, Is.Not.Null);
    }

    /// <summary>
    /// A taken 65C02 branch uses address plus length as the following <c>PC</c>, and <c>$FFFF</c> wraps.
    /// </summary>
    [Test]
    public void Cpu65C02_TakenBranchAndWrap_ComputeFollowingPcFromOpcodeLength()
    {
        using GuestMachine guest = GuestMachine.Create();
        guest.Write(GuestPc, 0x80);
        guest.Write(GuestPc + 1, 0x10);
        using var context = CreateContext(EnterPartition(1, D64Constants.Mode65C02));
        D64Cpu65C02 state = AttachCpu65C02(context, guest, 1, GuestPc);
        StepEnterG(context);
        context.Cpu.Step();
        Assert.That(state.Cpu.Registers.PC.GetWord(), Is.EqualTo((ushort)(GuestPc + 0x12)));
        Assert.That(context.Cpu.ComputeCpu65C02FollowingPc(state, GuestPc), Is.EqualTo((ushort)(GuestPc + 2)));

        using GuestMachine wrapGuest = GuestMachine.Create();
        wrapGuest.Write(0xFFFF, 0xDB);
        using var wrap = CreateContext(EnterPartition(1, D64Constants.Mode65C02));
        AttachCpu65C02(wrap, wrapGuest, 1, 0xFFFF);
        StepEnterG(wrap);
        wrap.Cpu.Step();
        Assert.That(ReadFollowingPc(wrap.Cpu, 1), Is.Zero);
    }

    /// <summary>
    /// <c>INVTC</c> calls the named callbacks, and an unknown index raises <c>FSC</c> = 5.
    /// </summary>
    [Test]
    public void Invtc_CallsPartitionCallbacks()
    {
        using GuestMachine left = GuestMachine.Create();
        using GuestMachine right = GuestMachine.Create();
        byte[] code = CpuD64TestContext.Concat(
            CpuD64TestContext.Form1(2, 1, 0, 0),
            CpuD64TestContext.Form0(42, 0, 1),
            CpuD64TestContext.Form1(2, 1, 0, 2),
            CpuD64TestContext.Form0(42, 0, 1),
            CpuD64TestContext.Form1(2, 1, 0, 9),
            CpuD64TestContext.Form0(42, 0, 1));
        using var context = CreateContext(code);
        context.Cpu.AttachCpu65C02Partition(1, context.Cpu.CreateCpu65C02State(left.Context));
        context.Cpu.AttachCpu65C02Partition(2, context.Cpu.CreateCpu65C02State(right.Context));
        int first = 0;
        int second = 0;
        context.Cpu.SetTranslationInvalidation(1, () => first++);
        context.Cpu.SetTranslationInvalidation(2, () => second++);
        context.Cpu.Step();
        context.Cpu.Step();
        Assert.That(first, Is.EqualTo(1));
        Assert.That(second, Is.EqualTo(1));
        context.Cpu.Step();
        context.Cpu.Step();
        Assert.That(first, Is.EqualTo(1));
        Assert.That(second, Is.EqualTo(2));
        context.Cpu.Step();
        context.Cpu.Step();
        Assert.That(context.Cpu.FSC, Is.EqualTo(D64Constants.BadPartition));
    }

    /// <summary>
    /// A 65C02 call trap stays on the fast path and does not exit.
    /// </summary>
    [Test]
    public void Cpu65C02_CallTrap_StaysOnFastPath()
    {
        using GuestMachine guest = GuestMachine.Create();
        guest.Write(GuestPc, 0x20);
        guest.Write(GuestPc + 1, 0x00);
        guest.Write(GuestPc + 2, 0xF8);
        using var context = CreateContext(EnterPartition(1, D64Constants.Mode65C02));
        D64Cpu65C02 state = AttachCpu65C02(context, guest, 1, GuestPc);
        int calls = 0;
        var registry = new TrapRegistry();
        registry.Register(
            0xF800,
            "CALL",
            TrapCategory.UserDefined,
            (cpu, _, _) =>
            {
                calls++;
                return TrapResult.Success(new Cycle(4));
            });
        state.Cpu.TrapRegistry = registry;
        StepEnterG(context);
        context.Cpu.Step();
        context.Cpu.Step();
        Assert.That(calls, Is.EqualTo(1));
        Assert.That(context.Cpu.ActiveGuest, Is.Not.Null);
    }

    /// <summary>
    /// A requested exit is delivered before the next guest instruction, and a second request throws.
    /// </summary>
    [Test]
    public void RequestExit_DeliversBeforeNextInstruction_AndSecondRequestThrows()
    {
        using GuestMachine guest = GuestMachine.Create();
        guest.Write(GuestPc, 0xA9);
        guest.Write(GuestPc + 1, 0x5A);
        using var context = CreateContext(EnterPartition(1, D64Constants.Mode65C02));
        D64Cpu65C02 state = AttachCpu65C02(context, guest, 1, GuestPc);
        StepEnterG(context);
        context.Cpu.RequestExit(1, D64ExitReason.DebugBreak, 0x42);
        Assert.Throws<InvalidOperationException>(() => context.Cpu.RequestExit(1, D64ExitReason.HostRequest, 1));
        context.Cpu.Step();
        Assert.Multiple(() =>
        {
            Assert.That(state.Cpu.Registers.A.GetByte(), Is.Zero);
            Assert.That(ReadExitReason(context.Cpu, 1), Is.EqualTo(D64ExitReason.DebugBreak));
            Assert.That(ReadFaultingPc(context.Cpu, 1), Is.EqualTo((ulong)GuestPc));
            Assert.That(ReadFollowingPc(context.Cpu, 1), Is.EqualTo((ulong)GuestPc));
            Assert.That(ReadAttempted(context.Cpu, 1), Is.EqualTo(0x42UL));
        });
    }

    /// <summary>
    /// A cross-thread <c>RequestExit</c> is ordered with a barrier rather than timing.
    /// </summary>
    [Test]
    public void RequestExit_FromOtherThread_IsDeliveredOnNextGuestStep()
    {
        using GuestMachine guest = GuestMachine.Create();
        guest.Write(GuestPc, 0xEA);
        using var context = CreateContext(EnterPartition(1, D64Constants.Mode65C02));
        AttachCpu65C02(context, guest, 1, GuestPc);
        StepEnterG(context);
        using var requested = new ManualResetEventSlim(false);
        var thread = new Thread(() =>
        {
            context.Cpu.RequestExit(1, D64ExitReason.HostRequest, 7);
            requested.Set();
        });
        thread.Start();
        requested.Wait();
        thread.Join();
        context.Cpu.Step();
        Assert.That(ReadExitReason(context.Cpu, 1), Is.EqualTo(D64ExitReason.HostRequest));
    }

    /// <summary>
    /// With a hypervisor lock set, the lock is held after an exit and released by <c>RETX</c>.
    /// </summary>
    [Test]
    public void HypervisorLock_HeldAfterExitAndReleasedByRetx()
    {
        using GuestMachine guest = GuestMachine.Create();
        guest.Write(GuestPc, 0xEA);
        using var context = CreateContext(EnterPartition(1, D64Constants.Mode65C02));
        InstallRetxHandler(context);
        AttachCpu65C02(context, guest, 1, GuestPc);
        var hypervisorLock = new Lock();
        context.Cpu.HypervisorLock = hypervisorLock;
        StepEnterG(context);
        Assert.That(hypervisorLock.IsHeldByCurrentThread, Is.False);
        context.Cpu.RequestExit(1, D64ExitReason.HostRequest, 1);
        context.Cpu.Step();
        Assert.That(hypervisorLock.IsHeldByCurrentThread, Is.True);
        context.Cpu.Step();
        Assert.That(hypervisorLock.IsHeldByCurrentThread, Is.False);
    }

    /// <summary>
    /// <c>INVTC</c> does not take the hypervisor lock.
    /// </summary>
    [Test]
    public void Invtc_DoesNotHoldHypervisorLock()
    {
        using var context = CreateContext(CpuD64TestContext.Form0(42));
        var hypervisorLock = new Lock();
        context.Cpu.HypervisorLock = hypervisorLock;
        context.Cpu.Step();
        Assert.That(hypervisorLock.IsHeldByCurrentThread, Is.False);
    }

    /// <summary>
    /// A successful <c>ENTERG</c> does not leave the hypervisor lock held.
    /// </summary>
    [Test]
    public void EnterG_Success_DoesNotHoldHypervisorLock()
    {
        using GuestMachine guest = GuestMachine.Create();
        guest.Write(GuestPc, 0xEA);
        using var context = CreateContext(EnterPartition(1, D64Constants.Mode65C02));
        AttachCpu65C02(context, guest, 1, GuestPc);
        var hypervisorLock = new Lock();
        context.Cpu.HypervisorLock = hypervisorLock;
        StepEnterG(context);
        Assert.That(context.Cpu.ActiveGuest?.Index, Is.EqualTo(1));
        Assert.That(hypervisorLock.IsHeldByCurrentThread, Is.False);
    }

    /// <summary>
    /// A faulting <c>ENTERG</c> does not leave the hypervisor lock held.
    /// </summary>
    [Test]
    public void EnterG_Fault_DoesNotHoldHypervisorLock()
    {
        using var context = CreateContext(EnterPartition(0, D64Constants.ModeD64));
        var hypervisorLock = new Lock();
        context.Cpu.HypervisorLock = hypervisorLock;
        StepUntilFaultOrEnter(context);
        Assert.That(context.Cpu.FSC, Is.EqualTo(D64Constants.BadPartition));
        Assert.That(hypervisorLock.IsHeldByCurrentThread, Is.False);
    }

    /// <summary>
    /// <c>ENTERG</c> costs 8, <c>INVTC</c> costs 4, and <c>RETX</c> costs 8 plus two stack reads.
    /// </summary>
    [Test]
    public void RootTicks_EnterGInvtcAndRetx_MatchIsaCosts()
    {
        using GuestMachine guest = GuestMachine.Create();
        guest.Write(GuestPc, 0xEA);
        using var enter = CreateContext(EnterPartition(1, D64Constants.Mode65C02));
        AttachCpu65C02(enter, guest, 1, GuestPc);
        enter.Cpu.Step();
        enter.Cpu.Step();
        enter.Cpu.Step();
        CpuStepResult enterResult = enter.Cpu.Step();
        Assert.That(enterResult.CyclesConsumed.Value, Is.EqualTo(8));

        using var invtc = CreateContext(CpuD64TestContext.Form0(42));
        CpuStepResult invtcResult = invtc.Cpu.Step();
        Assert.That(invtcResult.CyclesConsumed.Value, Is.EqualTo(4));

        using var retx = CreateContext(EnterPartition(1, D64Constants.Mode65C02));
        InstallRetxHandler(retx);
        AttachCpu65C02(retx, guest, 1, GuestPc);
        StepEnterG(retx);
        retx.Cpu.RequestExit(1, D64ExitReason.HostRequest, 1);
        retx.Cpu.Step();
        CpuStepResult retxResult = retx.Cpu.Step();
        Assert.That(retxResult.CyclesConsumed.Value, Is.EqualTo(10));
    }

    /// <summary>
    /// Reset and disposal clear the partition store, and disposing twice succeeds.
    /// </summary>
    [Test]
    public void ResetAndDispose_ClearPartitionStore()
    {
        using GuestMachine guest = GuestMachine.Create();
        using var context = CreateContext([]);
        context.Cpu.AttachCpu65C02Partition(1, context.Cpu.CreateCpu65C02State(guest.Context));
        context.Cpu.Reset();
        Assert.That(context.Cpu.FindPartition(1), Is.Null);
        context.Cpu.AttachCpu65C02Partition(1, context.Cpu.CreateCpu65C02State(guest.Context));
        context.Cpu.Dispose();
        context.Cpu.Dispose();
        Assert.Throws<ObjectDisposedException>(() => context.Cpu.AttachD64Partition(1, new byte[16]));
        Assert.Throws<ObjectDisposedException>(() => context.Cpu.DetachPartition(1));
        Assert.Throws<ObjectDisposedException>(() => context.Cpu.StepPartition(1));
        Assert.Throws<ObjectDisposedException>(() => context.Cpu.RequestExit(1, D64ExitReason.HostRequest, 0));
        Assert.Throws<ObjectDisposedException>(() => context.Cpu.SetTranslationInvalidation(1, null));
    }

    /// <summary>
    /// Attach rejects a bad index, a duplicate index, a null array and an untracked 65C02 state.
    /// </summary>
    [Test]
    public void Attach_RejectsInvalidArgumentsWithoutChangingTheStore()
    {
        using GuestMachine guest = GuestMachine.Create();
        using var host = new CpuD64(new D64FirmwareMemory());
        D64Cpu65C02 state = host.CreateCpu65C02State(guest.Context);
        Assert.Throws<ArgumentOutOfRangeException>(() => host.AttachCpu65C02Partition(0, state));
        Assert.Throws<ArgumentOutOfRangeException>(() => host.AttachD64Partition(17, new byte[16]));
        Assert.Throws<ArgumentNullException>(() => host.AttachD64Partition(1, null!));
        host.AttachCpu65C02Partition(1, state);
        Assert.Throws<ArgumentException>(() => host.AttachD64Partition(1, new byte[16]));
        Assert.Throws<ArgumentException>(() => host.AttachCpu65C02Partition(2, state));
        Assert.That(host.FindPartition(1), Is.Not.Null);
        Assert.That(host.DetachPartition(2), Is.False);
        host.Dispose();
    }

    private static CpuD64TestContext CreateContext(byte[] code)
    {
        var context = new CpuD64TestContext(code);
        InstallLoopStub(context, 0x3100, 1);
        InstallLoopStub(context, 0x3200, 2);
        InstallLoopStub(context, 0x3300, 3);
        InstallLoopStub(context, 0x3400, 4);
        InstallLoopStub(context, 0x3500, 5);
        InstallLoopStub(context, 0x3600, 6);
        InstallLoopStub(context, 0x3700, 7);
        return context;
    }

    private static void InstallLoopStub(CpuD64TestContext context, ulong address, int vector)
    {
        byte[] stub = CpuD64TestContext.Concat(
            CpuD64TestContext.Form1(2, 0, 0, (uint)vector),
            CpuD64TestContext.Form2(3, 1, CpuD64TestContext.DataAddress + (ulong)(8 * vector)),
            CpuD64TestContext.Form0(23, 0, 1),
            CpuD64TestContext.Form1(24, 0, 0, unchecked((uint)-6)));
        context.Poke(address, stub);
    }

    private static void InstallRetxHandler(CpuD64TestContext context) =>
        context.Poke(0x3300, CpuD64TestContext.Form0(41));

    private static byte[] EnterPartition(ulong index, byte mode) =>
        CpuD64TestContext.Concat(
            CpuD64TestContext.Form1(2, 0, 0, mode),
            CpuD64TestContext.Form0(39, 8, 0),
            CpuD64TestContext.Form1(2, 1, 0, (uint)index),
            CpuD64TestContext.Form0(40, 0, 1));

    private static void StepEnterG(CpuD64TestContext context)
    {
        context.Cpu.Step();
        context.Cpu.Step();
        context.Cpu.Step();
        context.Cpu.Step();
    }

    private static void StepUntilFaultOrEnter(CpuD64TestContext context)
    {
        for (int i = 0; i < 4; i++)
        {
            context.Cpu.Step();
            if (context.Cpu.FSC == D64Constants.BadPartition)
            {
                return;
            }
        }
    }

    private static D64Cpu65C02 AttachCpu65C02(CpuD64TestContext context, GuestMachine guest, int index, ushort pc)
    {
        D64Cpu65C02 state = context.Cpu.CreateCpu65C02State(guest.Context);
        state.Cpu.Reset();
        context.Cpu.AttachCpu65C02Partition(index, state);
        WriteGuestPc(context.Cpu, index, pc);
        return state;
    }

    private static void WriteGuestPc(CpuD64 cpu, int index, ulong pc)
    {
        var record = new byte[D64Constants.GuestStateRecordSize];
        cpu.CopyGuestStateRecord(index, record);
        WriteGuestPc(record, pc);
        cpu.WriteGuestStateRecord(index, record);
    }

    private static void WriteGuestPc(byte[] record, ulong pc) =>
        BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(D64Constants.GuestStatePcOffset, 8), pc);

    private static void WriteGuestSp(CpuD64 cpu, int index, ulong sp)
    {
        var record = new byte[D64Constants.GuestStateRecordSize];
        cpu.CopyGuestStateRecord(index, record);
        BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(D64Constants.GuestStateSpOffset, 8), sp);
        cpu.WriteGuestStateRecord(index, record);
    }

    private static void WriteD64(byte[] memory, int address, byte[] instruction) =>
        instruction.CopyTo(memory, address);

    private static void AssertExitEntered(CpuD64TestContext context, int partitionIndex, D64ExitReason reason)
    {
        var exitFrame = new byte[D64Constants.ExitFrameRecordSize];
        var guestState = new byte[D64Constants.GuestStateRecordSize];
        context.Cpu.CopyExitFrameRecord(partitionIndex, exitFrame);
        context.Cpu.CopyGuestStateRecord(partitionIndex, guestState);
        Assert.Multiple(() =>
        {
            Assert.That(context.Cpu.HasExitFrame(partitionIndex), Is.True);
            Assert.That(D64ExitFrameRecord.ReadReason(exitFrame), Is.EqualTo(reason));
            Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(exitFrame.AsSpan(D64Constants.ExitFramePartitionIndexOffset, 2)), Is.EqualTo((ushort)partitionIndex));
            Assert.That(exitFrame.AsSpan(D64Constants.ExitFrameGuestStateOffset, D64Constants.GuestStateRecordSize).ToArray(), Is.EqualTo(guestState));
            Assert.That(context.Cpu.MODE, Is.Zero);
            Assert.That(context.Cpu.Privilege, Is.EqualTo(PrivilegeLevel.Hypervisor));
            Assert.That(context.Cpu.EventContext.VectorIndex, Is.EqualTo(D64Constants.ExitVectorIndex));
            Assert.That(context.Cpu.EventContext.PartitionIndex, Is.EqualTo(partitionIndex));
            Assert.That(context.Cpu.PC, Is.EqualTo(0x3300UL));
            Assert.That(context.Cpu.ActiveGuest, Is.Null);
        });
    }

    private static void AssertMmuFault(CpuD64TestContext context, ulong faultingAddress)
    {
        var exitFrame = new byte[D64Constants.ExitFrameRecordSize];
        context.Cpu.CopyExitFrameRecord(1, exitFrame);
        Assert.That(D64ExitFrameRecord.ReadReason(exitFrame), Is.EqualTo(D64ExitReason.MmuFault));
        Assert.That(BinaryPrimitives.ReadUInt64LittleEndian(exitFrame.AsSpan(D64Constants.ExitFrameFaultingAddressOffset, 8)), Is.EqualTo(faultingAddress));
    }

    private static D64ExitReason ReadExitReason(CpuD64 cpu, int index)
    {
        var exitFrame = new byte[D64Constants.ExitFrameRecordSize];
        cpu.CopyExitFrameRecord(index, exitFrame);
        return D64ExitFrameRecord.ReadReason(exitFrame);
    }

    private static ulong ReadFaultingPc(CpuD64 cpu, int index)
    {
        var exitFrame = new byte[D64Constants.ExitFrameRecordSize];
        cpu.CopyExitFrameRecord(index, exitFrame);
        return D64ExitFrameRecord.ReadFaultingPc(exitFrame);
    }

    private static ulong ReadFollowingPc(CpuD64 cpu, int index)
    {
        var exitFrame = new byte[D64Constants.ExitFrameRecordSize];
        cpu.CopyExitFrameRecord(index, exitFrame);
        return D64ExitFrameRecord.ReadFollowingPc(exitFrame);
    }

    private static ulong ReadAttempted(CpuD64 cpu, int index)
    {
        var exitFrame = new byte[D64Constants.ExitFrameRecordSize];
        cpu.CopyExitFrameRecord(index, exitFrame);
        return BinaryPrimitives.ReadUInt64LittleEndian(exitFrame.AsSpan(D64Constants.ExitFrameAttemptedOperationOffset, 8));
    }

    private sealed class GuestMachine : IDisposable
    {
        private GuestMachine(MainBus bus, PhysicalMemory memory, EventContext context)
        {
            Bus = bus;
            Memory = memory;
            Context = context;
        }

        public MainBus Bus { get; }

        public PhysicalMemory Memory { get; }

        public EventContext Context { get; }

        public static GuestMachine Create()
        {
            CpuTestBase.SixteenBitRamBus ram = CpuTestBase.CreateSixteenBitRamBus("guest-ram");
            return new GuestMachine(ram.Bus, ram.Memory, ram.Context);
        }

        public void Write(uint address, byte value)
        {
            var access = new BusAccess(
                Address: address,
                Value: value,
                WidthBits: 8,
                Mode: BusAccessMode.Decomposed,
                EmulationFlag: true,
                Intent: AccessIntent.DataWrite,
                SourceId: 0,
                Cycle: 0,
                Flags: AccessFlags.None);
            Bus.TryWrite8(access, value);
        }

        public void Dispose()
        {
        }
    }
}