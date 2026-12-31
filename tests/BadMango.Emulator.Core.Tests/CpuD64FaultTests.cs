// <copyright file="CpuD64FaultTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Tests;

using BadMango.Emulator.Core.Cpu;
using BadMango.Emulator.Emulation.Cpu;
using BadMango.Emulator.Tests.TestHelpers;

/// <summary>
/// Firmware fault, vector-frame and failed-access tests.
/// </summary>
[TestFixture]
public sealed class CpuD64FaultTests
{
    /// <summary>
    /// An invalid encoding raises Fault with <c>FSC</c> = 2 and the faulting <c>PC</c> in <c>FAR</c>.
    /// </summary>
    [Test]
    public void InvalidEncoding_RaisesFaultWithPcInFar()
    {
        using var context = new CpuD64TestContext(CpuD64TestContext.Form0(53));
        ulong faultingPc = context.Cpu.PC;
        ushort stackedP = context.Cpu.P;
        context.Cpu.Step();
        AssertFaultFrame(context, faultingPc, stackedP, D64Constants.InvalidOpcode, faultingPc, 0x3400);
    }

    /// <summary>
    /// An unimplemented defined instruction raises Fault with <c>FSC</c> = 2 until its handler is installed.
    /// </summary>
    [Test]
    public void UnimplementedHvcall_RaisesInvalidOpcode()
    {
        using var context = new CpuD64TestContext(CpuD64TestContext.Form0(46));
        ulong faultingPc = context.Cpu.PC;
        context.Cpu.Step();
        Assert.Multiple(() =>
        {
            Assert.That(context.Cpu.FSC, Is.EqualTo(D64Constants.InvalidOpcode));
            Assert.That(context.Cpu.FAR, Is.EqualTo(faultingPc));
            Assert.That(context.Cpu.PC, Is.EqualTo(0x3400UL));
        });
    }

    /// <summary>
    /// An odd <c>PC</c> raises Fault with <c>FSC</c> = 3.
    /// </summary>
    [Test]
    public void OddPc_RaisesUnalignedPcFault()
    {
        byte[] code = CpuD64TestContext.Concat(
            CpuD64TestContext.Form1(2, 0, 0, 0x1041),
            CpuD64TestContext.Form0(33, 0, 0));
        using var context = new CpuD64TestContext(code);
        context.Cpu.Step();
        context.Cpu.Step();
        ushort stackedP = context.Cpu.P;
        context.Cpu.Step();
        AssertFaultFrame(context, 0x1041, stackedP, D64Constants.UnalignedPc, 0x1041, 0x3400);
    }

    /// <summary>
    /// An absolute access to <c>0x100000000</c> faults with <c>FSC</c> = 1 and that full address in <c>FAR</c>.
    /// </summary>
    [Test]
    public void AbsoluteAccess_NonCanonicalAddress_FaultsWithFullFar()
    {
        using var context = new CpuD64TestContext(CpuD64TestContext.Form2(19, 0, 0x100000000UL));
        ulong faultingPc = context.Cpu.PC;
        ushort stackedP = context.Cpu.P;
        context.Cpu.Step();
        AssertFaultFrame(context, faultingPc, stackedP, D64Constants.FirmwareAddressFault, 0x100000000UL, 0x3400);
        Assert.That(context.Cpu.A, Is.Zero);
    }

    /// <summary>
    /// An access that crosses <c>0xFFFFF</c> raises an address fault and leaves the destination unchanged.
    /// </summary>
    [Test]
    public void LoadCrossingRegionEnd_FaultsAndLeavesDestinationUnchanged()
    {
        using var context = new CpuD64TestContext(CpuD64TestContext.Form2(17, 0, 0xFFFFF));
        context.Cpu.Step();
        Assert.Multiple(() =>
        {
            Assert.That(context.Cpu.FSC, Is.EqualTo(D64Constants.FirmwareAddressFault));
            Assert.That(context.Cpu.FAR, Is.EqualTo(0xFFFFFUL));
            Assert.That(context.Cpu.A, Is.Zero);
        });
    }

    /// <summary>
    /// A store to write-protected firmware code raises <c>FSC</c> = 1 and changes no byte.
    /// </summary>
    [Test]
    public void StoreToFirmwareCode_FaultsAndChangesNoByte()
    {
        byte original = 0;
        byte[] code = CpuD64TestContext.Concat(
            CpuD64TestContext.Form1(2, 0, 0, 0x5A),
            CpuD64TestContext.Form2(20, 0, 0x1040));
        using var context = new CpuD64TestContext(code);
        original = context.Peek8(0x1040);
        context.Cpu.Step();
        context.Cpu.Step();
        Assert.Multiple(() =>
        {
            Assert.That(context.Cpu.FSC, Is.EqualTo(D64Constants.FirmwareAddressFault));
            Assert.That(context.Cpu.FAR, Is.EqualTo(0x1040UL));
            Assert.That(context.Peek8(0x1040), Is.EqualTo(original));
        });
    }

    /// <summary>
    /// A push below <c>0xB1000</c> raises <c>FSC</c> = 7 and enters Fault on the emergency stack.
    /// </summary>
    [Test]
    public void StackOverflow_SwitchesToEmergencyStackAndEntersFault()
    {
        byte[] code = CpuD64TestContext.Concat(
            CpuD64TestContext.Form1(2, 0, 0, 0xB1000),
            CpuD64TestContext.Form0(1, 15, 0),
            CpuD64TestContext.Form0(36, 0, 0));
        using var context = new CpuD64TestContext(code);
        context.Cpu.Step();
        context.Cpu.Step();
        ulong faultingPc = context.Cpu.PC;
        ushort stackedP = context.Cpu.P;
        context.Cpu.Step();
        Assert.Multiple(() =>
        {
            Assert.That(context.Cpu.FSC, Is.EqualTo(D64Constants.StackOverflow));
            Assert.That(context.Cpu.FAR, Is.EqualTo(0xB0FF8UL));
            Assert.That(context.Cpu.PC, Is.EqualTo(0x3400UL));
            Assert.That(context.Cpu.SP, Is.EqualTo(D64Constants.EmergencyStackTop - 16));
            Assert.That(context.Peek64(context.Cpu.SP), Is.EqualTo(faultingPc));
            Assert.That(context.Peek64(context.Cpu.SP + 8), Is.EqualTo(stackedP));
            Assert.That(context.Cpu.IsFailed, Is.False);
        });
    }

    /// <summary>
    /// A failed vector entry stops the CPU and leaves its state readable.
    /// </summary>
    [Test]
    public void FailedVectorEntry_StopsCpuAndKeepsStateReadable()
    {
        byte[] code = CpuD64TestContext.Concat(
            CpuD64TestContext.FirstUnit(3, 1, 0, 0),
            CpuD64TestContext.Imm64(0x100000),
            CpuD64TestContext.Form0(39, 5, 0),
            CpuD64TestContext.Form0(53));
        using var context = new CpuD64TestContext(code);
        context.Cpu.Step();
        context.Cpu.Step();
        CpuStepResult fault = context.Cpu.Step();
        CpuStepResult stopped = context.Cpu.Step();
        Assert.Multiple(() =>
        {
            Assert.That(fault.State, Is.EqualTo(CpuRunState.Stopped));
            Assert.That(context.Cpu.IsFailed, Is.True);
            Assert.That(stopped.State, Is.EqualTo(CpuRunState.Stopped));
            Assert.That(context.Cpu.VBAR, Is.EqualTo(0x100000UL));
            Assert.That(context.Cpu.FSC, Is.EqualTo(D64Constants.InvalidOpcode));
            Assert.That(context.Cpu.A, Is.EqualTo(0x100000UL));
        });
    }

    /// <summary>
    /// Firmware stack pointer at <c>0xB1000</c> still switches to the emergency stack on Fault entry.
    /// </summary>
    [Test]
    public void FaultEntry_AtFirmwareStackBottom_UsesEmergencyStack()
    {
        byte[] code = CpuD64TestContext.Concat(
            CpuD64TestContext.Form1(2, 0, 0, 0xB1000),
            CpuD64TestContext.Form0(1, 15, 0),
            CpuD64TestContext.Form0(53));
        using var context = new CpuD64TestContext(code);
        context.Cpu.Step();
        context.Cpu.Step();
        ulong faultingPc = context.Cpu.PC;
        context.Cpu.Step();
        Assert.Multiple(() =>
        {
            Assert.That(context.Cpu.IsFailed, Is.False);
            Assert.That(context.Cpu.FSC, Is.EqualTo(D64Constants.StackOverflow));
            Assert.That(context.Cpu.PC, Is.EqualTo(0x3400UL));
            Assert.That(context.Cpu.SP, Is.EqualTo(D64Constants.EmergencyStackTop - 16));
            Assert.That(context.Peek64(context.Cpu.SP), Is.EqualTo(faultingPc));
        });
    }

    /// <summary>
    /// An unimplemented handler is rejected before a payload that crosses the firmware region is fetched.
    /// </summary>
    [Test]
    public void UnimplementedLea_RejectsBeforePayloadFetch()
    {
        var code = new byte[0xFFFE - 0x1040 + 2];
        CpuD64TestContext.Form2(33, 0, 0xFFFE).CopyTo(code, 0);
        using var context = new CpuD64TestContext(code);
        context.Poke(0xFFFE, CpuD64TestContext.Form2(50, 0, 0)[..2]);
        context.Cpu.Step();
        ulong faultingPc = context.Cpu.PC;
        context.Cpu.Step();
        Assert.Multiple(() =>
        {
            Assert.That(context.Cpu.FSC, Is.EqualTo(D64Constants.InvalidOpcode));
            Assert.That(context.Cpu.FAR, Is.EqualTo(faultingPc));
            Assert.That(faultingPc, Is.EqualTo(0xFFFEUL));
        });
    }

    /// <summary>
    /// A firmware fetch outside the region charges the faulting-access cost plus Fault entry.
    /// </summary>
    [Test]
    public void FetchOutsideRegion_ChargesFaultingMemoryTicks()
    {
        using var context = new CpuD64TestContext(CpuD64TestContext.Form2(33, 0, 0x100000));
        context.Cpu.Step();
        CpuStepResult fault = context.Cpu.Step();
        Assert.Multiple(() =>
        {
            Assert.That(context.Cpu.FSC, Is.EqualTo(D64Constants.FirmwareAddressFault));
            Assert.That(context.Cpu.FAR, Is.EqualTo(0x100000UL));
            Assert.That(fault.CyclesConsumed.Value, Is.EqualTo(13));
        });
    }

    /// <summary>
    /// A failed <c>WRSYS</c> check raises Fault with <c>FSC</c> = 2 and leaves <c>SR</c> unchanged.
    /// </summary>
    [Test]
    public void WrSysSr_RejectsNonHypervisorValue()
    {
        byte[] code = CpuD64TestContext.Concat(
            CpuD64TestContext.Form1(2, 0, 0, 1),
            CpuD64TestContext.Form0(39, 2, 0));
        using var context = new CpuD64TestContext(code);
        context.Cpu.Step();
        context.Cpu.Step();
        Assert.Multiple(() =>
        {
            Assert.That(context.Cpu.SR, Is.EqualTo((ushort)PrivilegeLevel.Hypervisor));
            Assert.That(context.Cpu.FSC, Is.EqualTo(D64Constants.InvalidOpcode));
        });
    }

    private static void AssertFaultFrame(
        CpuD64TestContext context,
        ulong stackedPc,
        ushort stackedP,
        ulong fsc,
        ulong far,
        ulong handler)
    {
        Assert.Multiple(() =>
        {
            Assert.That(context.Cpu.FSC, Is.EqualTo(fsc));
            Assert.That(context.Cpu.FAR, Is.EqualTo(far));
            Assert.That(context.Cpu.PC, Is.EqualTo(handler));
            Assert.That(context.Cpu.SP, Is.EqualTo(D64Constants.FirmwareStackTop - 16));
            Assert.That(context.Peek64(context.Cpu.SP), Is.EqualTo(stackedPc));
            Assert.That(context.Peek64(context.Cpu.SP + 8), Is.EqualTo(stackedP));
            Assert.That(context.Cpu.P & D64Constants.InterruptDisableFlag, Is.Not.Zero);
        });
    }
}