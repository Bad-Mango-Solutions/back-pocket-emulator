// <copyright file="CpuD64FirmwareEventTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Tests;

using BadMango.Emulator.Core.Cpu;
using BadMango.Emulator.Emulation.Cpu;
using BadMango.Emulator.Tests.TestHelpers;

using GuestMachine = BadMango.Emulator.Tests.TestHelpers.CpuD64GuestMachine;

/// <summary>
/// Firmware event delivery, <c>EI</c>, <c>DI</c>, <c>IRET</c>, <c>RETX</c> context restore and <c>HALT</c> tests.
/// </summary>
[TestFixture]
public sealed class CpuD64FirmwareEventTests
{
    private const ulong NmiHandler = 0x3200;
    private const ulong ExitHandler = 0x3300;
    private const ulong TimerHandler = 0x3600;
    private const ulong HostServiceHandler = 0x3700;
    private const ulong IrqHandler = 0x3100;
    private const ulong FaultHandler = 0x3400;

    /// <summary>
    /// Queuing one firmware event and stepping once enters the matching vector with the specified frame.
    /// </summary>
    /// <param name="kind">The event kind: 0 NMI, 1 Timer, 2 HostService, 3 IRQ.</param>
    /// <param name="vectorIndex">The expected vector index.</param>
    /// <param name="handler">The expected handler address.</param>
    /// <param name="partitionIndex">The expected event-context partition index.</param>
    /// <param name="timerId">The expected event-context timer id.</param>
    [TestCase(0, D64Constants.NmiVectorIndex, NmiHandler, 0, 0)]
    [TestCase(1, D64Constants.TimerVectorIndex, TimerHandler, 0, 7)]
    [TestCase(2, D64Constants.HostServiceVectorIndex, HostServiceHandler, 4, 0)]
    [TestCase(3, D64Constants.IrqVectorIndex, IrqHandler, 0, 0)]
    public void QueueEvent_StepOnce_EntersVectorWithFrameAndContext(
        int kind,
        int vectorIndex,
        ulong handler,
        int partitionIndex,
        int timerId)
    {
        using var context = new CpuD64TestContext(CpuD64TestContext.Concat(
            CpuD64TestContext.Form0(43),
            CpuD64TestContext.Form0(0)));
        if (kind == 3)
        {
            context.Cpu.Step();
        }

        ulong stackedPc = context.Cpu.PC;
        ushort stackedP = context.Cpu.P;
        ulong sp = context.Cpu.SP;
        QueueEvent(context.Cpu, kind, partitionIndex, timerId);
        CpuStepResult result = context.Cpu.Step();
        Assert.Multiple(() =>
        {
            Assert.That(result.CyclesConsumed.Value, Is.EqualTo(5));
            Assert.That(context.Cpu.SP, Is.EqualTo(sp - 16));
            Assert.That(context.Peek64(context.Cpu.SP), Is.EqualTo(stackedPc));
            Assert.That(context.Peek64(context.Cpu.SP + 8), Is.EqualTo(stackedP));
            Assert.That(context.Cpu.P & D64Constants.InterruptDisableFlag, Is.Not.Zero);
            Assert.That(context.Cpu.PC, Is.EqualTo(handler));
            Assert.That(context.Cpu.EventContext.VectorIndex, Is.EqualTo(vectorIndex));
            Assert.That(context.Cpu.EventContext.PartitionIndex, Is.EqualTo(partitionIndex));
            Assert.That(context.Cpu.EventContext.TimerId, Is.EqualTo(timerId));
        });
    }

    /// <summary>
    /// A pending IRQ stays masked until <c>EI</c>, then is delivered at the next <c>Step</c>.
    /// </summary>
    [Test]
    public void MaskedIrq_StaysPendingUntilEiThenDeliversOnNextStep()
    {
        using var context = new CpuD64TestContext(CpuD64TestContext.Concat(
            CpuD64TestContext.Form0(43),
            CpuD64TestContext.Form0(0)));
        context.Cpu.QueueFirmwareIrq();
        context.Cpu.Step();
        Assert.Multiple(() =>
        {
            Assert.That(context.Cpu.PC, Is.EqualTo(CpuD64TestContext.CodeAddress + 2));
            Assert.That(context.Cpu.EventContext.VectorIndex, Is.Zero);
            Assert.That(context.Cpu.P & D64Constants.InterruptDisableFlag, Is.Zero);
        });
        context.Cpu.Step();
        Assert.Multiple(() =>
        {
            Assert.That(context.Cpu.PC, Is.EqualTo(IrqHandler));
            Assert.That(context.Cpu.EventContext.VectorIndex, Is.EqualTo(D64Constants.IrqVectorIndex));
        });
    }

    /// <summary>
    /// A pending NMI is delivered while <c>I</c> is set.
    /// </summary>
    [Test]
    public void PendingNmi_DeliversWhileInterruptDisabled()
    {
        using var context = new CpuD64TestContext(CpuD64TestContext.Form0(0));
        Assert.That(context.Cpu.P & D64Constants.InterruptDisableFlag, Is.Not.Zero);
        context.Cpu.QueueFirmwareNmi();
        context.Cpu.Step();
        Assert.That(context.Cpu.PC, Is.EqualTo(NmiHandler));
        Assert.That(context.Cpu.EventContext.VectorIndex, Is.EqualTo(D64Constants.NmiVectorIndex));
    }

    /// <summary>
    /// Simultaneous pending events deliver NMI, Timer, HostService, then IRQ, one per step.
    /// </summary>
    [Test]
    public void PendingEvents_DeliverInPriorityOrderOnePerStep()
    {
        using var context = new CpuD64TestContext(CpuD64TestContext.Form0(43));
        CpuD64PartitionSupport.InstallIretHandler(context, HostServiceHandler);
        CpuD64PartitionSupport.InstallIretHandler(context, TimerHandler);
        CpuD64PartitionSupport.InstallIretHandler(context, NmiHandler);
        context.Cpu.Step();
        context.Cpu.QueueFirmwareIrq();
        context.Cpu.QueueFirmwareHostService(3);
        context.Cpu.QueueFirmwareTimer(2);
        context.Cpu.QueueFirmwareNmi();
        AssertDelivered(context, D64Constants.NmiVectorIndex, NmiHandler, 0, 0);
        AssertDelivered(context, D64Constants.TimerVectorIndex, TimerHandler, 0, 2);
        AssertDelivered(context, D64Constants.HostServiceVectorIndex, HostServiceHandler, 3, 0);
        context.Cpu.Step();
        context.Cpu.Step();
        context.Cpu.Step();
        Assert.That(context.Cpu.P & D64Constants.InterruptDisableFlag, Is.Zero);
        AssertDelivered(context, D64Constants.IrqVectorIndex, IrqHandler, 0, 0);
    }

    /// <summary>
    /// Two queued Timer events deliver in FIFO order with their own timer ids.
    /// </summary>
    [Test]
    public void QueuedTimers_DeliverInFifoOrderWithOwnTimerIds()
    {
        using var context = new CpuD64TestContext(CpuD64TestContext.Form0(0));
        context.Cpu.QueueFirmwareTimer(3);
        context.Cpu.QueueFirmwareTimer(9);
        context.Cpu.Step();
        Assert.That(context.Cpu.EventContext.TimerId, Is.EqualTo(3));
        context.Cpu.Step();
        Assert.That(context.Cpu.EventContext.TimerId, Is.EqualTo(9));
        Assert.That(context.Cpu.EventContext.VectorIndex, Is.EqualTo(D64Constants.TimerVectorIndex));
    }

    /// <summary>
    /// <c>EI</c> clears only <c>I</c>, and <c>DI</c> sets only <c>I</c>.
    /// </summary>
    [Test]
    public void EiAndDi_ChangeOnlyTheInterruptDisableBit()
    {
        ushort initial = (ushort)(D64Constants.CarryFlag | D64Constants.ZeroFlag | D64Constants.InterruptDisableFlag | D64Constants.NegativeFlag);
        byte[] code = CpuD64TestContext.Concat(
            CpuD64TestContext.Form1(2, 0, 0, initial),
            CpuD64TestContext.Form0(39, 0, 0),
            CpuD64TestContext.Form0(43),
            CpuD64TestContext.Form0(44));
        using var context = new CpuD64TestContext(code);
        context.Cpu.Step();
        context.Cpu.Step();
        Assert.That(context.Cpu.P, Is.EqualTo(initial));
        CpuStepResult ei = context.Cpu.Step();
        ushort afterEi = context.Cpu.P;
        CpuStepResult di = context.Cpu.Step();
        Assert.Multiple(() =>
        {
            Assert.That(ei.CyclesConsumed.Value, Is.EqualTo(1));
            Assert.That(afterEi, Is.EqualTo((ushort)(initial & ~D64Constants.InterruptDisableFlag)));
            Assert.That(di.CyclesConsumed.Value, Is.EqualTo(1));
            Assert.That(context.Cpu.P, Is.EqualTo(initial));
        });
    }

    /// <summary>
    /// <c>IRET</c> restores the stacked <c>PC</c>, defined <c>P</c> bits and the previous event context.
    /// </summary>
    [Test]
    public void Iret_RestoresStackedPcDefinedPAndPreviousContext()
    {
        using var context = new CpuD64TestContext(CpuD64TestContext.Form0(0));
        context.Cpu.QueueFirmwareNmi();
        context.Cpu.Step();
        ulong returnPc = context.Peek64(context.Cpu.SP);
        context.Poke64(context.Cpu.SP + 8, 0xFFFF);
        CpuD64PartitionSupport.InstallIretHandler(context, NmiHandler);
        CpuStepResult result = context.Cpu.Step();
        Assert.Multiple(() =>
        {
            Assert.That(result.CyclesConsumed.Value, Is.EqualTo(6));
            Assert.That(context.Cpu.PC, Is.EqualTo(returnPc));
            Assert.That(context.Cpu.P, Is.EqualTo(D64Constants.DefinedStatusMask));
            Assert.That(context.Cpu.SP, Is.EqualTo(D64Constants.FirmwareStackTop));
            Assert.That(context.Cpu.EventContext.VectorIndex, Is.Zero);
            Assert.That(context.Cpu.EventContext.PartitionIndex, Is.Zero);
            Assert.That(context.Cpu.EventContext.TimerId, Is.Zero);
        });
    }

    /// <summary>
    /// Nested Exit, NMI and Timer entries restore each previous context on <c>IRET</c>.
    /// </summary>
    [Test]
    public void NestedExitNmiAndTimer_IretRestoresEachPreviousContext()
    {
        using GuestMachine guest = GuestMachine.Create();
        guest.Write(CpuD64PartitionSupport.GuestPc, 0xEA);
        using var context = CpuD64PartitionSupport.CreateContext(
            CpuD64PartitionSupport.EnterPartition(1, D64Constants.Mode65C02));
        CpuD64PartitionSupport.InstallIretHandler(context, ExitHandler);
        CpuD64PartitionSupport.InstallIretHandler(context, NmiHandler);
        CpuD64PartitionSupport.InstallIretHandler(context, TimerHandler);
        CpuD64PartitionSupport.AttachCpu65C02(context, guest, 1, CpuD64PartitionSupport.GuestPc);
        CpuD64PartitionSupport.StepEnterG(context);
        context.Cpu.RequestExit(1, D64ExitReason.HostRequest, 1);
        context.Cpu.Step();
        AssertContext(context, D64Constants.ExitVectorIndex, 1, 0);
        context.Cpu.QueueFirmwareNmi();
        context.Cpu.Step();
        AssertContext(context, D64Constants.NmiVectorIndex, 0, 0);
        context.Cpu.QueueFirmwareTimer(5);
        context.Cpu.Step();
        AssertContext(context, D64Constants.TimerVectorIndex, 0, 5);
        context.Cpu.Step();
        AssertContext(context, D64Constants.NmiVectorIndex, 0, 0);
        context.Cpu.Step();
        AssertContext(context, D64Constants.ExitVectorIndex, 1, 0);
        context.Cpu.Step();
        AssertContext(context, 0, 0, 0);
    }

    /// <summary>
    /// A guest exit enters vector 3, and <c>RETX</c> resumes the guest and restores the previous context.
    /// </summary>
    [Test]
    public void GuestExit_RetxResumesGuestAndRestoresPreviousContext()
    {
        using GuestMachine guest = GuestMachine.Create();
        guest.Write(CpuD64PartitionSupport.GuestPc, 0xEA);
        using var context = CpuD64PartitionSupport.CreateContext(
            CpuD64PartitionSupport.EnterPartition(1, D64Constants.Mode65C02));
        CpuD64PartitionSupport.InstallRetxHandler(context);
        CpuD64PartitionSupport.AttachCpu65C02(context, guest, 1, CpuD64PartitionSupport.GuestPc);
        CpuD64PartitionSupport.StepEnterG(context);
        context.Cpu.RequestExit(1, D64ExitReason.HostRequest, 1);
        context.Cpu.Step();
        Assert.That(context.Cpu.EventContext.VectorIndex, Is.EqualTo(D64Constants.ExitVectorIndex));
        context.Cpu.Step();
        Assert.Multiple(() =>
        {
            Assert.That(context.Cpu.ActiveGuest?.Index, Is.EqualTo(1));
            Assert.That(context.Cpu.EventContext.VectorIndex, Is.Zero);
            Assert.That(context.Cpu.EventContext.PartitionIndex, Is.Zero);
            Assert.That(context.Cpu.EventContext.TimerId, Is.Zero);
        });
    }

    /// <summary>
    /// An Exit handler that ends with <c>IRET</c> continues after <c>ENTERG</c>, and a following <c>RETX</c> faults.
    /// </summary>
    [Test]
    public void ExitHandlerIret_ContinuesAfterEnterGAndFollowingRetxFaults()
    {
        using GuestMachine guest = GuestMachine.Create();
        guest.Write(CpuD64PartitionSupport.GuestPc, 0xEA);
        byte[] code = CpuD64TestContext.Concat(
            CpuD64PartitionSupport.EnterPartition(1, D64Constants.Mode65C02),
            CpuD64TestContext.Form0(41));
        using var context = CpuD64PartitionSupport.CreateContext(code);
        CpuD64PartitionSupport.InstallIretHandler(context, ExitHandler);
        CpuD64PartitionSupport.AttachCpu65C02(context, guest, 1, CpuD64PartitionSupport.GuestPc);
        var hypervisorLock = new Lock();
        context.Cpu.HypervisorLock = hypervisorLock;
        CpuD64PartitionSupport.StepEnterG(context);
        context.Cpu.RequestExit(1, D64ExitReason.HostRequest, 1);
        context.Cpu.Step();
        Assert.That(hypervisorLock.IsHeldByCurrentThread, Is.True);
        context.Cpu.QueueFirmwareNmi();
        context.Cpu.Step();
        CpuD64PartitionSupport.InstallIretHandler(context, NmiHandler);
        context.Cpu.Step();
        Assert.That(hypervisorLock.IsHeldByCurrentThread, Is.True);
        Assert.That(context.Cpu.CurrentExitPartition?.Index, Is.EqualTo(1));
        context.Cpu.Step();
        Assert.Multiple(() =>
        {
            Assert.That(context.Cpu.PC, Is.EqualTo(CpuD64TestContext.CodeAddress + 16));
            Assert.That(context.Cpu.CurrentExitPartition, Is.Null);
            Assert.That(hypervisorLock.IsHeldByCurrentThread, Is.False);
        });
        context.Cpu.Step();
        Assert.That(context.Cpu.FSC, Is.EqualTo(D64Constants.NoExitFrame));
    }

    /// <summary>
    /// <c>RETX</c> while a nested interrupt frame is above the Exit frame raises <c>FSC</c> = 4.
    /// </summary>
    [Test]
    public void Retx_NestedInterruptFrame_RaisesNoExitFrameAndLeavesSpUnchanged()
    {
        using GuestMachine guest = GuestMachine.Create();
        guest.Write(CpuD64PartitionSupport.GuestPc, 0xEA);
        using var context = CpuD64PartitionSupport.CreateContext(
            CpuD64PartitionSupport.EnterPartition(1, D64Constants.Mode65C02));
        CpuD64PartitionSupport.AttachCpu65C02(context, guest, 1, CpuD64PartitionSupport.GuestPc);
        CpuD64PartitionSupport.StepEnterG(context);
        context.Cpu.RequestExit(1, D64ExitReason.HostRequest, 1);
        context.Cpu.Step();
        context.Cpu.QueueFirmwareNmi();
        context.Cpu.Step();
        context.Poke(NmiHandler, CpuD64TestContext.Form0(41));
        ulong sp = context.Cpu.SP;
        context.Cpu.Step();
        Assert.Multiple(() =>
        {
            Assert.That(context.Cpu.FSC, Is.EqualTo(D64Constants.NoExitFrame));
            Assert.That(context.Cpu.SP, Is.EqualTo(sp));
        });
    }

    /// <summary>
    /// After <c>HALT</c>, firmware stays halted until a wake event; IRQ does not wake it.
    /// </summary>
    [Test]
    public void Halt_StaysHaltedUntilWakeEvent_IrqDoesNotWake()
    {
        using var context = new CpuD64TestContext(CpuD64TestContext.Concat(
            CpuD64TestContext.Form0(47),
            CpuD64TestContext.Form0(0)));
        CpuStepResult halt = context.Cpu.Step();
        Assert.Multiple(() =>
        {
            Assert.That(halt.State, Is.EqualTo(CpuRunState.Halted));
            Assert.That(halt.CyclesConsumed.Value, Is.EqualTo(1));
            Assert.That(context.Cpu.IsHalted, Is.True);
            Assert.That(context.Cpu.PC, Is.EqualTo(CpuD64TestContext.CodeAddress + 2));
        });
        CpuStepResult idle = context.Cpu.Step();
        Assert.That(idle.State, Is.EqualTo(CpuRunState.Halted));
        Assert.That(idle.CyclesConsumed.Value, Is.Zero);
        context.Cpu.QueueFirmwareIrq();
        CpuStepResult irq = context.Cpu.Step();
        Assert.That(irq.State, Is.EqualTo(CpuRunState.Halted));
        Assert.That(context.Cpu.IsHalted, Is.True);

        AssertHaltWake(timer: true);
        AssertHaltWake(timer: false);
        using var nmi = new CpuD64TestContext(CpuD64TestContext.Concat(
            CpuD64TestContext.Form0(47),
            CpuD64TestContext.Form0(0)));
        nmi.Cpu.Step();
        nmi.Cpu.QueueFirmwareNmi();
        CpuStepResult wake = nmi.Cpu.Step();
        Assert.Multiple(() =>
        {
            Assert.That(wake.State, Is.EqualTo(CpuRunState.Running));
            Assert.That(nmi.Cpu.IsHalted, Is.False);
            Assert.That(nmi.Cpu.PC, Is.EqualTo(NmiHandler));
            Assert.That(nmi.Peek64(nmi.Cpu.SP), Is.EqualTo(CpuD64TestContext.CodeAddress + 2));
        });
    }

    /// <summary>
    /// A Timer queued by posted work before <c>HALT</c> is delivered in the <c>HALT</c> step.
    /// </summary>
    [Test]
    public void Halt_PostedTimerBeforeHalt_DeliversInHaltStep()
    {
        using var context = new CpuD64TestContext(CpuD64TestContext.Concat(
            CpuD64TestContext.Form0(47),
            CpuD64TestContext.Form0(0)));
        context.Cpu.Post(() => context.Cpu.QueueFirmwareTimer(4));
        CpuStepResult result = context.Cpu.Step();
        Assert.Multiple(() =>
        {
            Assert.That(result.State, Is.EqualTo(CpuRunState.Running));
            Assert.That(context.Cpu.IsHalted, Is.False);
            Assert.That(context.Cpu.PC, Is.EqualTo(TimerHandler));
            Assert.That(context.Cpu.EventContext.TimerId, Is.EqualTo(4));
            Assert.That(context.Peek64(context.Cpu.SP), Is.EqualTo(CpuD64TestContext.CodeAddress + 2));
        });
    }

    /// <summary>
    /// A Timer posted from another thread while halted is delivered by a later <c>Step</c>.
    /// </summary>
    [Test]
    public void Halt_TimerPostedFromAnotherThread_DeliversOnLaterStep()
    {
        using var context = new CpuD64TestContext(CpuD64TestContext.Concat(
            CpuD64TestContext.Form0(47),
            CpuD64TestContext.Form0(0)));
        context.Cpu.Step();
        Assert.That(context.Cpu.IsHalted, Is.True);
        using var posted = new ManualResetEventSlim(false);
        var thread = new Thread(() =>
        {
            context.Cpu.Post(() => context.Cpu.QueueFirmwareTimer(8));
            posted.Set();
        });
        thread.Start();
        posted.Wait();
        thread.Join();
        CpuStepResult result = context.Cpu.Step();
        Assert.Multiple(() =>
        {
            Assert.That(result.State, Is.EqualTo(CpuRunState.Running));
            Assert.That(context.Cpu.PC, Is.EqualTo(TimerHandler));
            Assert.That(context.Cpu.EventContext.TimerId, Is.EqualTo(8));
            Assert.That(context.Peek64(context.Cpu.SP), Is.EqualTo(CpuD64TestContext.CodeAddress + 2));
        });
    }

    /// <summary>
    /// Unaligned stack slots add one tick to each firmware event stack access and to <c>IRET</c>.
    /// </summary>
    [Test]
    public void UnalignedStack_AddsOneTickPerEventAndIretAccess()
    {
        using var context = new CpuD64TestContext(CpuD64TestContext.Form0(0));
        context.Cpu.SetRegister(15, D64Constants.FirmwareStackTop - 1);
        context.Cpu.QueueFirmwareNmi();
        CpuStepResult entry = context.Cpu.Step();
        Assert.That(entry.CyclesConsumed.Value, Is.EqualTo(7));
        CpuD64PartitionSupport.InstallIretHandler(context, NmiHandler);
        CpuStepResult iret = context.Cpu.Step();
        Assert.That(iret.CyclesConsumed.Value, Is.EqualTo(8));
    }

    /// <summary>
    /// <c>IRET</c> whose return slots are outside firmware memory raises <c>FSC</c> = 1 without popping, then the Fault frame is pushed below the original <c>SP</c>.
    /// </summary>
    [Test]
    public void Iret_ReturnSlotOutsideFirmwareMemory_RaisesAddressFaultWithoutPopping()
    {
        using var firstSlot = new CpuD64TestContext(CpuD64TestContext.Form0(45));
        ulong firstSlotSp = 0x100000;
        ushort stackedP = firstSlot.Cpu.P;
        firstSlot.Cpu.SetRegister(15, firstSlotSp);
        firstSlot.Cpu.Step();
        Assert.Multiple(() =>
        {
            Assert.That(firstSlot.Cpu.FSC, Is.EqualTo(D64Constants.FirmwareAddressFault));
            Assert.That(firstSlot.Cpu.FAR, Is.EqualTo(firstSlotSp));
            Assert.That(firstSlot.Cpu.SP, Is.EqualTo(firstSlotSp - 16));
            Assert.That(firstSlot.Cpu.PC, Is.EqualTo(FaultHandler));
            Assert.That(firstSlot.Peek64(firstSlot.Cpu.SP), Is.EqualTo(CpuD64TestContext.CodeAddress));
            Assert.That(firstSlot.Peek64(firstSlot.Cpu.SP + 8), Is.EqualTo(stackedP));
        });

        using var secondSlot = new CpuD64TestContext(CpuD64TestContext.Form0(45));
        ulong secondSlotSp = 0xFFFF8;
        ushort secondStackedP = secondSlot.Cpu.P;
        secondSlot.Cpu.SetRegister(15, secondSlotSp);
        secondSlot.Cpu.Step();
        Assert.Multiple(() =>
        {
            Assert.That(secondSlot.Cpu.FSC, Is.EqualTo(D64Constants.FirmwareAddressFault));
            Assert.That(secondSlot.Cpu.FAR, Is.EqualTo(0x100000UL));
            Assert.That(secondSlot.Cpu.SP, Is.EqualTo(secondSlotSp - 16));
            Assert.That(secondSlot.Cpu.PC, Is.EqualTo(FaultHandler));
            Assert.That(secondSlot.Peek64(secondSlot.Cpu.SP), Is.EqualTo(CpuD64TestContext.CodeAddress));
            Assert.That(secondSlot.Peek64(secondSlot.Cpu.SP + 8), Is.EqualTo(secondStackedP));
        });
    }

    /// <summary>
    /// An unmasked IRQ pending before <c>HALT</c> is delivered first and stacks <c>HALT</c>'s address; <c>IRET</c> then lets <c>HALT</c> run.
    /// </summary>
    [Test]
    public void UnmaskedIrqBeforeHalt_DeliversBeforeHaltAndIretLetsHaltRun()
    {
        using var context = new CpuD64TestContext(CpuD64TestContext.Concat(
            CpuD64TestContext.Form0(43),
            CpuD64TestContext.Form0(47),
            CpuD64TestContext.Form0(0)));
        context.Cpu.Step();
        ulong haltPc = context.Cpu.PC;
        context.Cpu.QueueFirmwareIrq();
        CpuStepResult irq = context.Cpu.Step();
        Assert.Multiple(() =>
        {
            Assert.That(irq.State, Is.EqualTo(CpuRunState.Running));
            Assert.That(context.Cpu.IsHalted, Is.False);
            Assert.That(context.Cpu.PC, Is.EqualTo(IrqHandler));
            Assert.That(context.Cpu.EventContext.VectorIndex, Is.EqualTo(D64Constants.IrqVectorIndex));
            Assert.That(context.Peek64(context.Cpu.SP), Is.EqualTo(haltPc));
        });
        CpuD64PartitionSupport.InstallIretHandler(context, IrqHandler);
        context.Cpu.Step();
        Assert.That(context.Cpu.PC, Is.EqualTo(haltPc));
        CpuStepResult halt = context.Cpu.Step();
        Assert.Multiple(() =>
        {
            Assert.That(halt.State, Is.EqualTo(CpuRunState.Halted));
            Assert.That(context.Cpu.IsHalted, Is.True);
            Assert.That(context.Cpu.PC, Is.EqualTo(haltPc + 2));
        });
    }

    /// <summary>
    /// A nonzero register field in <c>EI</c>, <c>DI</c>, <c>IRET</c> or <c>HALT</c> raises <c>FSC</c> = 2.
    /// </summary>
    /// <param name="opcode">The hypervisor opcode.</param>
    [TestCase(43)]
    [TestCase(44)]
    [TestCase(45)]
    [TestCase(47)]
    public void NonzeroRegisterField_RaisesInvalidOpcode(int opcode)
    {
        using var context = new CpuD64TestContext(CpuD64TestContext.Form0(opcode, 1, 0));
        context.Cpu.Step();
        Assert.That(context.Cpu.FSC, Is.EqualTo(D64Constants.InvalidOpcode));
        Assert.That(context.Cpu.PC, Is.EqualTo(FaultHandler));
    }

    /// <summary>
    /// <c>Reset</c> after queued events and <c>HALT</c> clears pending events, halt and the event context.
    /// </summary>
    [Test]
    public void Reset_AfterQueuedEventsAndHalt_ClearsPendingEventsHaltAndContext()
    {
        using var context = new CpuD64TestContext(CpuD64TestContext.Concat(
            CpuD64TestContext.Form0(47),
            CpuD64TestContext.Form0(0)));
        context.Cpu.Step();
        context.Cpu.QueueFirmwareNmi();
        context.Cpu.QueueFirmwareTimer(1);
        context.Cpu.QueueFirmwareHostService(0);
        context.Cpu.QueueFirmwareIrq();
        context.Cpu.Reset();
        Assert.Multiple(() =>
        {
            Assert.That(context.Cpu.IsHalted, Is.False);
            Assert.That(context.Cpu.EventContext.VectorIndex, Is.Zero);
            Assert.That(context.Cpu.EventContext.PartitionIndex, Is.Zero);
            Assert.That(context.Cpu.EventContext.TimerId, Is.Zero);
            Assert.That(context.Cpu.NestedEventContexts, Is.Empty);
        });
        context.Cpu.Step();
        Assert.That(context.Cpu.PC, Is.EqualTo(CpuD64TestContext.CodeAddress + 2));
        Assert.That(context.Cpu.EventContext.VectorIndex, Is.Zero);
    }

    /// <summary>
    /// Timer ids and host-service partition indexes outside the legal ranges throw.
    /// </summary>
    [Test]
    public void QueueFirmware_RejectsOutOfRangeTimerAndPartition()
    {
        using var context = new CpuD64TestContext(CpuD64TestContext.Form0(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => context.Cpu.QueueFirmwareTimer(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => context.Cpu.QueueFirmwareTimer(17));
        Assert.Throws<ArgumentOutOfRangeException>(() => context.Cpu.QueueFirmwareHostService(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => context.Cpu.QueueFirmwareHostService(17));
    }

    /// <summary>
    /// Firmware events stay pending while a guest is active.
    /// </summary>
    [Test]
    public void PendingNmi_IsNotDeliveredWhileGuestIsActive()
    {
        using GuestMachine guest = GuestMachine.Create();
        guest.Write(CpuD64PartitionSupport.GuestPc, 0xEA);
        using var context = CpuD64PartitionSupport.CreateContext(
            CpuD64PartitionSupport.EnterPartition(1, D64Constants.Mode65C02));
        CpuD64PartitionSupport.AttachCpu65C02(context, guest, 1, CpuD64PartitionSupport.GuestPc);
        CpuD64PartitionSupport.StepEnterG(context);
        context.Cpu.QueueFirmwareNmi();
        context.Cpu.Step();
        Assert.That(context.Cpu.ActiveGuest?.Index, Is.EqualTo(1));
        Assert.That(context.Cpu.EventContext.VectorIndex, Is.Zero);
    }

    private static void QueueEvent(CpuD64 cpu, int kind, int partitionIndex, int timerId)
    {
        switch (kind)
        {
            case 0:
                cpu.QueueFirmwareNmi();
                break;
            case 1:
                cpu.QueueFirmwareTimer(timerId);
                break;
            case 2:
                cpu.QueueFirmwareHostService(partitionIndex);
                break;
            default:
                cpu.QueueFirmwareIrq();
                break;
        }
    }

    private static void AssertDelivered(
        CpuD64TestContext context,
        int vectorIndex,
        ulong handler,
        int partitionIndex,
        int timerId)
    {
        context.Cpu.Step();
        Assert.Multiple(() =>
        {
            Assert.That(context.Cpu.PC, Is.EqualTo(handler));
            Assert.That(context.Cpu.EventContext.VectorIndex, Is.EqualTo(vectorIndex));
            Assert.That(context.Cpu.EventContext.PartitionIndex, Is.EqualTo(partitionIndex));
            Assert.That(context.Cpu.EventContext.TimerId, Is.EqualTo(timerId));
        });
    }

    private static void AssertContext(CpuD64TestContext context, int vectorIndex, int partitionIndex, int timerId)
    {
        Assert.Multiple(() =>
        {
            Assert.That(context.Cpu.EventContext.VectorIndex, Is.EqualTo(vectorIndex));
            Assert.That(context.Cpu.EventContext.PartitionIndex, Is.EqualTo(partitionIndex));
            Assert.That(context.Cpu.EventContext.TimerId, Is.EqualTo(timerId));
        });
    }

    private static void AssertHaltWake(bool timer)
    {
        using var context = new CpuD64TestContext(CpuD64TestContext.Concat(
            CpuD64TestContext.Form0(47),
            CpuD64TestContext.Form0(0)));
        context.Cpu.Step();
        if (timer)
        {
            context.Cpu.QueueFirmwareTimer(6);
        }
        else
        {
            context.Cpu.QueueFirmwareHostService(2);
        }

        CpuStepResult wake = context.Cpu.Step();
        ulong handler = timer ? TimerHandler : HostServiceHandler;
        int vector = timer ? D64Constants.TimerVectorIndex : D64Constants.HostServiceVectorIndex;
        Assert.Multiple(() =>
        {
            Assert.That(wake.State, Is.EqualTo(CpuRunState.Running));
            Assert.That(context.Cpu.PC, Is.EqualTo(handler));
            Assert.That(context.Cpu.EventContext.VectorIndex, Is.EqualTo(vector));
            Assert.That(context.Peek64(context.Cpu.SP), Is.EqualTo(CpuD64TestContext.CodeAddress + 2));
        });
        CpuD64PartitionSupport.InstallIretHandler(context, handler);
        context.Cpu.Step();
        Assert.That(context.Cpu.PC, Is.EqualTo(CpuD64TestContext.CodeAddress + 2));
        Assert.That(context.Cpu.IsHalted, Is.False);
    }
}