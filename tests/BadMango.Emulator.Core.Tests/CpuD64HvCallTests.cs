// <copyright file="CpuD64HvCallTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Tests;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Cpu;
using BadMango.Emulator.Core.Signaling;
using BadMango.Emulator.Emulation.Cpu;
using BadMango.Emulator.Tests.TestHelpers;

using Moq;

using static BadMango.Emulator.Tests.TestHelpers.CpuD64HvCallSupport;
using static BadMango.Emulator.Tests.TestHelpers.CpuD64PartitionSupport;

using GuestMachine = BadMango.Emulator.Tests.TestHelpers.CpuD64GuestMachine;

/// <summary>
/// Firmware <c>HVCALL</c> dispatcher and hypervisor services 10–12.
/// </summary>
[TestFixture]
public sealed class CpuD64HvCallTests
{
    /// <summary>
    /// Every defined operation of services 10–12 succeeds with the §3.1 result registers when given valid arguments.
    /// </summary>
    [Test]
    public void HvCall_EveryDefinedOperation_ReturnsSuccessRegistersFlagsPcAndTicks()
    {
        var timebase = new D64ManualRootTimebase();
        var receiver = new RecordingHostNotificationReceiver();
        using D64Hypervisor hypervisor = CreateHypervisor(timebase, receiver, new TestPartitionFactory());
        using var context = CreateHvCallContext(hypervisor);
        WriteCreateRecord(context, "simple-65c02");
        WriteGuestStateRecord(context, D64Constants.GuestPrivilegeKernel, D64Constants.Mode65C02);
        WritePolicyRecord(context);

        AssertSuccess(Call(context, 12, 0), context, 0x1042);
        Assert.That(hypervisor.IsReady, Is.True);

        CpuStepResult create = Call(context, 11, 0, CreateRecordAddress);
        AssertSuccess(create, context, 0x1042);
        Assert.That(context.Cpu.GetRegister(1), Is.EqualTo(1UL));

        byte[] guest = new byte[0x2000];
        guest[0x10] = 0x5A;
        context.Cpu.AttachD64Partition(2, guest);

        AssertSuccess(Call(context, 10, 2, 2, 0x1000, 0x1000, 0b1111), context, 0x1042);
        context.Poke(0xCD000, [0x5A]);
        AssertSuccess(Call(context, 10, 1, 2, 0x10, 0xCD000, 1), context, 0x1042);
        AssertSuccess(Call(context, 10, 0, 2, 0x10, 0xCD000, 1), context, 0x1042);
        Assert.That(context.Peek8(0xCD000), Is.EqualTo(0x5A));
        AssertSuccess(Call(context, 10, 5, 2, RecordAddress), context, 0x1042);
        AssertSuccess(Call(context, 10, 4, 2, RecordAddress), context, 0x1042);
        AssertSuccess(Call(context, 10, 3, 2, 0x1000), context, 0x1042);

        using GuestMachine exitGuest = GuestMachine.Create();
        exitGuest.Write(GuestPc, 0xDB);
        AttachCpu65C02(context, exitGuest, 3, GuestPc);
        AssertSuccess(Call(context, 11, 1, 3), context, 0x1042);
        context.Poke(CpuD64TestContext.CodeAddress, EnterPartition(3, D64Constants.Mode65C02));
        context.Cpu.SetPc(CpuD64TestContext.CodeAddress);
        StepEnterG(context);
        context.Cpu.Step();
        AssertSuccess(Call(context, 10, 6, 3, RecordAddress), context, 0x1042);
        var savedExit = new byte[D64Constants.ExitFrameRecordSize];
        context.Cpu.CopyExitFrameRecord(3, savedExit);
        var readExit = new byte[D64Constants.ExitFrameRecordSize];
        Assert.That(context.Memory.DebugPeek(RecordAddress, readExit), Is.True);
        Assert.That(readExit, Is.EqualTo(savedExit));
        AssertSuccess(Call(context, 11, 10, 3), context, 0x1042);
        var faultRecord = new byte[D64Constants.ExitFrameRecordSize];
        context.Cpu.CopyFaultRecord(3, faultRecord);
        Assert.That(faultRecord, Is.EqualTo(savedExit));
        AssertSuccess(Call(context, 11, 13, 3), context, 0x1042);
        context.Poke(0x3300, CpuD64TestContext.Form0(45));
        context.Cpu.SetPc(0x3300);
        context.Cpu.Step();

        AssertSuccess(Call(context, 11, 7, 1, 0x3FF), context, 0x1042);
        AssertSuccess(Call(context, 11, 6, 1, PolicyAddress, D64Constants.TrapPolicyRecordSize), context, 0x1042);
        AssertSuccess(Call(context, 11, 11, 1), context, 0x1042);
        AssertSuccess(Call(context, 11, 2, 1), context, 0x1042);
        AssertSuccess(Call(context, 11, 14, 1), context, 0x1042);
        AssertSuccess(Call(context, 11, 8, 1, 0, 1), context, 0x1042);
        AssertSuccess(Call(context, 11, 9, 1), context, 0x1042);
        AssertSuccess(Call(context, 11, 4, 1), context, 0x1042);
        AssertSuccess(Call(context, 11, 3, 1), context, 0x1042);
        AssertSuccess(Call(context, 11, 1, 1), context, 0x1042);
        AssertSuccess(Call(context, 11, 12, 1), context, 0x1042);
        AssertSuccess(Call(context, 11, 5, 1), context, 0x1042);

        timebase.SetNow(50);
        AssertSuccess(Call(context, 12, 1), context, 0x1042);
        Assert.That(context.Cpu.GetRegister(1), Is.EqualTo(50UL));
        AssertSuccess(Call(context, 12, 2, 1, 80), context, 0x1042);
        AssertSuccess(Call(context, 12, 3, 1), context, 0x1042);
        context.Cpu.EventContext = new D64FirmwareEventContext(6, 0, 4);
        AssertSuccess(Call(context, 12, 4), context, 0x1042);
        Assert.That(context.Cpu.GetRegister(1), Is.EqualTo(6UL));
        Assert.That(context.Cpu.GetRegister(2), Is.EqualTo(0UL));
        Assert.That(context.Cpu.GetRegister(3), Is.EqualTo(4UL));
        AssertSuccess(Call(context, 12, 5), context, 0x1042);
        Assert.That(context.Cpu.GetRegister(1), Is.EqualTo(1UL));
        Assert.That(context.Cpu.GetRegister(2), Is.EqualTo(0x3FFUL));
        AssertSuccess(Call(context, 12, 6, 1, 0, 3), context, 0x1042);
        Assert.That(receiver.TimerNotices, Has.Count.EqualTo(1));
    }

    /// <summary>
    /// High bits of <c>R0</c> and <c>R1</c> are ignored. Unknown services return 1 and unknown operations return 2.
    /// </summary>
    [Test]
    public void HvCall_HighBitsIgnored_UnknownServiceAndOperationReturnErrors()
    {
        using D64Hypervisor hypervisor = CreateHypervisor(new D64ManualRootTimebase(), new RecordingHostNotificationReceiver());
        using var context = CreateHvCallContext(hypervisor);
        Call(context, 12UL | (1UL << 16), 0UL | (1UL << 20));
        Assert.That(context.Cpu.A, Is.Zero);
        Call(context, 99, 0);
        Assert.That(context.Cpu.A, Is.EqualTo(1UL));
        Call(context, 12, 99);
        Assert.That(context.Cpu.A, Is.EqualTo(2UL));
        Assert.That(context.Cpu.P & D64Constants.CarryFlag, Is.Not.Zero);
        Assert.That(context.Cpu.P & D64Constants.ZeroFlag, Is.Zero);
    }

    /// <summary>
    /// <c>HVCALL</c> at <c>Kernel</c> and <c>User</c> exits with <c>PrivilegeViolation</c>. Guest lookup of services 10–12 returns 3.
    /// </summary>
    /// <param name="privilege">The guest privilege.</param>
    [TestCase(D64Constants.GuestPrivilegeKernel)]
    [TestCase(D64Constants.GuestPrivilegeUser)]
    public void HvCall_GuestPrivilege_ExitsPrivilegeViolationWithoutHostSideEffects(byte privilege)
    {
        var receiver = new RecordingHostNotificationReceiver();
        using D64Hypervisor hypervisor = CreateHypervisor(new D64ManualRootTimebase(), receiver);
        using var context = CreateHvCallContext(hypervisor);
        byte[] memory = new byte[0x10000];
        WriteD64(memory, GuestPc, CpuD64TestContext.Form0(46));
        context.Cpu.AttachD64Partition(1, memory);
        var record = new byte[D64Constants.GuestStateRecordSize];
        context.Cpu.CopyGuestStateRecord(1, record);
        record[D64Constants.GuestStatePrivilegeOffset] = privilege;
        WriteGuestPc(record, GuestPc);
        context.Cpu.WriteGuestStateRecord(1, record);
        context.Poke(CpuD64TestContext.CodeAddress, EnterPartition(1, D64Constants.ModeD64));
        context.Cpu.SetPc(CpuD64TestContext.CodeAddress);
        StepEnterG(context);
        context.Cpu.Step();
        Assert.That(context.Cpu.HasExitFrame(1), Is.True);
        var frame = new byte[D64Constants.ExitFrameRecordSize];
        context.Cpu.CopyExitFrameRecord(1, frame);
        Assert.That(BitConverter.ToUInt16(frame, D64Constants.ExitFrameReasonOffset), Is.EqualTo((ushort)D64ExitReason.PrivilegeViolation));
        Assert.That(hypervisor.IsReady, Is.False);
        Assert.That(receiver.Notices, Is.Empty);
        Assert.That(hypervisor.GuestLookup(10, 0), Is.EqualTo(D64HvCallError.CapabilityDenied));
        Assert.That(hypervisor.GuestLookup(12, 5), Is.EqualTo(D64HvCallError.CapabilityDenied));
    }

    /// <summary>
    /// A registered services 1–8 backend receives <c>R2</c>–<c>R7</c>. Missing grants return 3. Unregistered defined operations return 7.
    /// </summary>
    [Test]
    public void Catalog_GrantAndBackendRules_AreEnforced()
    {
        using D64Hypervisor hypervisor = CreateHypervisor(new D64ManualRootTimebase(), new RecordingHostNotificationReceiver());
        using var context = CreateHvCallContext(hypervisor);
        byte[] guest = new byte[0x1000];
        context.Cpu.AttachD64Partition(1, guest);
        var backend = new RecordingHostServiceBackend();
        hypervisor.Catalog.Register(1, 2, backend);

        Call(context, 1, 2, 4, 1);
        Assert.That(context.Cpu.A, Is.EqualTo(3UL));
        Assert.That(backend.LastCall, Is.Null);

        Call(context, 11, 7, 1, 1);
        Call(context, 1, 2, 4, 1, 9, 8, 7, 6);
        Assert.That(context.Cpu.A, Is.Zero);
        Assert.That(backend.LastCall, Is.Not.Null);
        Assert.That(backend.LastCall!.R2, Is.EqualTo(4UL));
        Assert.That(backend.LastCall.R3, Is.EqualTo(1UL));
        Assert.That(backend.LastCall.R4, Is.EqualTo(9UL));
        Assert.That(backend.LastCall.R5, Is.EqualTo(8UL));
        Assert.That(backend.LastCall.R6, Is.EqualTo(7UL));
        Assert.That(backend.LastCall.R7, Is.EqualTo(6UL));

        Call(context, 11, 7, 1, 0x5);
        Call(context, 2, 0, 1);
        Assert.That(context.Cpu.A, Is.EqualTo(7UL));

        backend.ThrowOnExecute = true;
        Call(context, 1, 2, 4, 1);
        Assert.That(context.Cpu.A, Is.EqualTo(7UL));
    }

    /// <summary>
    /// Two <c>Create</c> calls return 1 and 2. Listed lifecycle transitions succeed and unlisted ones return 6.
    /// </summary>
    [Test]
    public void CreateAndLifecycle_ListedTransitionsSucceed_UnlistedReturnBusy()
    {
        using D64Hypervisor hypervisor = CreateHypervisor(new D64ManualRootTimebase(), new RecordingHostNotificationReceiver(), new TestPartitionFactory());
        using var context = CreateHvCallContext(hypervisor);
        WriteCreateRecord(context, "simple-65c02");
        Call(context, 11, 0, CreateRecordAddress);
        Assert.That(context.Cpu.GetRegister(1), Is.EqualTo(1UL));
        Call(context, 11, 0, CreateRecordAddress);
        Assert.That(context.Cpu.GetRegister(1), Is.EqualTo(2UL));

        Assert.That(hypervisor.TryGetPartitionState(1, out D64PartitionPowerState power, out D64PartitionRunState run, out ulong grants, out _), Is.True);
        Assert.That(power, Is.EqualTo(D64PartitionPowerState.Off));
        Assert.That(run, Is.EqualTo(D64PartitionRunState.Created));
        Assert.That(grants, Is.Zero);

        Call(context, 11, 2, 1);
        Assert.That(context.Cpu.A, Is.EqualTo(6UL));
        hypervisor.TryGetPartitionState(1, out power, out run, out _, out _);
        Assert.That(run, Is.EqualTo(D64PartitionRunState.Created));

        Call(context, 11, 1, 1);
        hypervisor.TryGetPartitionState(1, out power, out run, out _, out _);
        Assert.That(power, Is.EqualTo(D64PartitionPowerState.On));
        Assert.That(run, Is.EqualTo(D64PartitionRunState.Running));

        Call(context, 11, 2, 1);
        hypervisor.TryGetPartitionState(1, out _, out run, out _, out _);
        Assert.That(run, Is.EqualTo(D64PartitionRunState.Paused));

        Call(context, 11, 1, 1);
        hypervisor.TryGetPartitionState(1, out _, out run, out _, out _);
        Assert.That(run, Is.EqualTo(D64PartitionRunState.Running));

        Call(context, 11, 4, 1);
        hypervisor.TryGetPartitionState(1, out _, out run, out _, out _);
        Assert.That(run, Is.EqualTo(D64PartitionRunState.Stopped));

        Call(context, 11, 3, 1);
        hypervisor.TryGetPartitionState(1, out _, out run, out _, out _);
        Assert.That(run, Is.EqualTo(D64PartitionRunState.Stopped));

        Call(context, 11, 1, 1);
        hypervisor.TryGetPartitionState(1, out _, out run, out _, out _);
        Assert.That(run, Is.EqualTo(D64PartitionRunState.Running));

        Call(context, 11, 3, 1);
        hypervisor.TryGetPartitionState(1, out _, out run, out _, out _);
        Assert.That(run, Is.EqualTo(D64PartitionRunState.Running));
    }

    /// <summary>
    /// Service 10 copies, including a range that ends at <c>0xFFFFF</c>, and rejects invalid ranges without changing memory.
    /// </summary>
    [Test]
    public void PartitionMemory_ReadWriteAndInvalidRanges_MatchTheSpec()
    {
        using D64Hypervisor hypervisor = CreateHypervisor(new D64ManualRootTimebase(), new RecordingHostNotificationReceiver());
        using var context = CreateHvCallContext(hypervisor);
        byte[] guest = new byte[0x1000];
        guest[0] = 0xA1;
        guest[1] = 0xB2;
        context.Cpu.AttachD64Partition(1, guest);

        context.Poke(0xCD000, [0xA1, 0xB2]);
        Call(context, 10, 1, 1, 0, 0xCD000, 2);
        Assert.That(guest[0], Is.EqualTo(0xA1));
        Call(context, 10, 0, 1, 0, 0xFFFFE, 2);
        Assert.That(context.Peek8(0xFFFFE), Is.EqualTo(0xA1));
        Assert.That(context.Peek8(0xFFFFF), Is.EqualTo(0xB2));

        byte before = guest[0];
        Call(context, 10, 0, 1, 0, 0xFFFFF, 2);
        Assert.That(context.Cpu.A, Is.EqualTo(4UL));
        Assert.That(guest[0], Is.EqualTo(before));

        Call(context, 10, 1, 1, ulong.MaxValue, 0xCA000, 2);
        Assert.That(context.Cpu.A, Is.EqualTo(4UL));

        Call(context, 10, 0, 1, 0, 0x2000, 1);
        Assert.That(context.Cpu.A, Is.EqualTo(4UL));
        Assert.That(guest[0], Is.EqualTo(before));

        Call(context, 10, 3, 1, 0);
        Call(context, 10, 0, 1, 0, 0xCA000, 1);
        Assert.That(context.Cpu.A, Is.EqualTo(4UL));
    }

    /// <summary>
    /// <c>Map</c> makes a guest page readable, remapping changes the bytes, and <c>Unmap</c> removes access.
    /// </summary>
    [Test]
    public void MapRemapUnmap_ChangesGuestReads()
    {
        using D64Hypervisor hypervisor = CreateHypervisor(new D64ManualRootTimebase(), new RecordingHostNotificationReceiver());
        using var context = CreateHvCallContext(hypervisor);
        byte[] guest = new byte[0x2000];
        guest[0] = 0x11;
        guest[0x1000] = 0x22;
        context.Cpu.AttachD64Partition(1, guest);

        Call(context, 10, 0, 1, 0, 0xCA000, 1);
        Assert.That(context.Peek8(0xCA000), Is.EqualTo(0x11));

        Call(context, 10, 2, 1, 0, 0x1000, 0b1111);
        Call(context, 10, 0, 1, 0, 0xCA000, 1);
        Assert.That(context.Peek8(0xCA000), Is.EqualTo(0x22));

        Call(context, 10, 3, 1, 0);
        Call(context, 10, 0, 1, 0, 0xCA000, 1);
        Assert.That(context.Cpu.A, Is.EqualTo(4UL));
    }

    /// <summary>
    /// Guest-state round-trips, illegal privilege is rejected, and <c>ReadExitFrame</c> returns a guest exit.
    /// </summary>
    [Test]
    public void GuestStateAndExitFrame_RoundTripAndRejectIllegalPrivilege()
    {
        using D64Hypervisor hypervisor = CreateHypervisor(new D64ManualRootTimebase(), new RecordingHostNotificationReceiver());
        using var context = CreateHvCallContext(hypervisor);
        using GuestMachine guest = GuestMachine.Create();
        guest.Write(GuestPc, 0xDB);
        AttachCpu65C02(context, guest, 1, GuestPc);
        WriteGuestStateRecord(context, D64Constants.GuestPrivilegeKernel, D64Constants.Mode65C02);
        Call(context, 10, 5, 1, RecordAddress);
        Assert.That(context.Cpu.A, Is.Zero);
        Call(context, 10, 4, 1, RecordAddress);
        Assert.That(context.Peek8(RecordAddress + D64Constants.GuestStatePrivilegeOffset), Is.EqualTo(D64Constants.GuestPrivilegeKernel));

        WriteGuestStateRecord(context, 2, D64Constants.Mode65C02);
        Call(context, 10, 5, 1, RecordAddress);
        Assert.That(context.Cpu.A, Is.EqualTo(4UL));
        Call(context, 10, 4, 1, RecordAddress);
        Assert.That(context.Peek8(RecordAddress + D64Constants.GuestStatePrivilegeOffset), Is.EqualTo(D64Constants.GuestPrivilegeKernel));

        WriteGuestStateRecord(context, 3, D64Constants.Mode65C02);
        Call(context, 10, 5, 1, RecordAddress);
        Assert.That(context.Cpu.A, Is.EqualTo(4UL));

        WriteGuestPc(context.Cpu, 1, GuestPc);
        context.Poke(CpuD64TestContext.CodeAddress, EnterPartition(1, D64Constants.Mode65C02));
        context.Cpu.SetPc(CpuD64TestContext.CodeAddress);
        StepEnterG(context);
        context.Cpu.Step();
        Call(context, 10, 6, 1, RecordAddress);
        Assert.That(context.Cpu.A, Is.Zero);
        var savedExit = new byte[D64Constants.ExitFrameRecordSize];
        var readExit = new byte[D64Constants.ExitFrameRecordSize];
        context.Cpu.CopyExitFrameRecord(1, savedExit);
        Assert.That(context.Memory.DebugPeek(RecordAddress, readExit), Is.True);
        Assert.That(readExit, Is.EqualTo(savedExit));
    }

    /// <summary>
    /// <c>SetGrants</c> changes <c>Capabilities.Query</c>. Bit 10 is rejected and the old mask is preserved.
    /// </summary>
    [Test]
    public void SetGrants_UpdatesQuery_AndRejectsUndefinedBits()
    {
        using D64Hypervisor hypervisor = CreateHypervisor(new D64ManualRootTimebase(), new RecordingHostNotificationReceiver());
        using var context = CreateHvCallContext(hypervisor);
        context.Cpu.AttachD64Partition(1, new byte[0x1000]);
        Call(context, 11, 7, 1, 0x5);
        Call(context, 9, 0, 1);
        Assert.That(context.Cpu.GetRegister(1), Is.EqualTo(1UL));
        Assert.That(context.Cpu.GetRegister(2), Is.EqualTo(0x5UL));
        Call(context, 11, 7, 1, 1UL << 10);
        Assert.That(context.Cpu.A, Is.EqualTo(4UL));
        Call(context, 9, 0, 1);
        Assert.That(context.Cpu.GetRegister(2), Is.EqualTo(0x5UL));
        Call(context, 9, 0, 0);
        Assert.That(context.Cpu.GetRegister(2), Is.EqualTo(0x3FFUL));
    }

    /// <summary>
    /// <c>SetSignal</c> asserts and withdraws lines on only the named partition. Policy and notices work.
    /// </summary>
    [Test]
    public void SetSignalPolicyAndNotice_AffectOnlyTheNamedPartition()
    {
        var receiver = new RecordingHostNotificationReceiver();
        using D64Hypervisor hypervisor = CreateHypervisor(new D64ManualRootTimebase(), receiver);
        using var context = CreateHvCallContext(hypervisor);
        using GuestMachine first = GuestMachine.Create();
        using GuestMachine second = GuestMachine.Create();
        AttachCpu65C02(context, first, 1, GuestPc);
        AttachCpu65C02(context, second, 2, GuestPc);

        Call(context, 11, 8, 1, 0, 1);
        Call(context, 11, 8, 1, 1, 1);
        Call(context, 11, 8, 1, 2, 1);
        Assert.That(first.Context.Signals.IsAsserted(SignalLine.IRQ), Is.True);
        Assert.That(first.Context.Signals.IsAsserted(SignalLine.NMI), Is.True);
        Assert.That(first.Context.Signals.IsAsserted(SignalLine.Reset), Is.True);
        Assert.That(second.Context.Signals.IsAsserted(SignalLine.IRQ), Is.False);

        Call(context, 11, 8, 1, 0, 0);
        Call(context, 11, 8, 1, 1, 0);
        Call(context, 11, 8, 1, 2, 0);
        Assert.That(first.Context.Signals.IsAsserted(SignalLine.IRQ), Is.False);

        WritePolicyRecord(context);
        Call(context, 11, 6, 1, PolicyAddress, D64Constants.TrapPolicyRecordSize);
        var policy = new byte[D64Constants.TrapPolicyRecordSize];
        context.Cpu.CopyTrapPolicyRecord(1, policy);
        Assert.That(policy[2], Is.EqualTo(1));

        Call(context, 11, 9, 1);
        Assert.That(receiver.Notices, Has.Count.EqualTo(1));
        Assert.That(receiver.Notices[0].PartitionIndex, Is.EqualTo(1));
        Assert.That(receiver.Notices[0].ExitReason, Is.Null);
    }

    /// <summary>
    /// Ready, root time, timers, reset event context, and host failure behave as specified.
    /// </summary>
    [Test]
    public void HostControl_ReadyTimersEventsAndFailure_MatchTheSpec()
    {
        var timebase = new D64ManualRootTimebase();
        var receiver = new RecordingHostNotificationReceiver();
        using D64Hypervisor hypervisor = CreateHypervisor(timebase, receiver, new TestPartitionFactory());
        using var context = CreateHvCallContext(hypervisor);
        Assert.That(hypervisor.IsReady, Is.False);
        Call(context, 12, 0);
        Assert.That(hypervisor.IsReady, Is.True);
        Call(context, 12, 0);
        Assert.That(hypervisor.IsReady, Is.True);

        timebase.SetNow(10);
        Call(context, 12, 1);
        Assert.That(context.Cpu.GetRegister(1), Is.EqualTo(10UL));
        Call(context, 12, 2, 1, 20);
        Call(context, 12, 2, 2, 20);
        Call(context, 12, 3, 2);
        timebase.SetNow(20);
        hypervisor.CheckTimers();
        context.Cpu.Step();
        Assert.That(context.Cpu.EventContext.TimerId, Is.EqualTo(1));
        context.Cpu.EventContext = default;
        hypervisor.CheckTimers();
        context.Cpu.Step();
        Assert.That(context.Cpu.EventContext.TimerId, Is.Zero);

        context.Cpu.EventContext = new D64FirmwareEventContext(3, 2, 0);
        Call(context, 12, 4);
        Assert.That(context.Cpu.GetRegister(1), Is.EqualTo(3UL));
        Assert.That(context.Cpu.GetRegister(2), Is.EqualTo(2UL));

        WriteCreateRecord(context, "simple-65c02");
        Call(context, 11, 0, CreateRecordAddress);
        Call(context, 11, 1, 1);
        Call(context, 12, 7, 0x100000, 1);
        Assert.That(hypervisor.IsHostFailed, Is.True);
        Assert.That(hypervisor.RecordedFar, Is.EqualTo(0x100000UL));
        Assert.That(hypervisor.RecordedFsc, Is.EqualTo(1UL));
        Assert.That(context.Cpu.FAR, Is.EqualTo(0x100000UL));
        Assert.That(context.Cpu.FSC, Is.EqualTo(1UL));
        hypervisor.TryGetPartitionState(1, out _, out D64PartitionRunState run, out _, out _);
        Assert.That(run, Is.EqualTo(D64PartitionRunState.Paused));
        Assert.That(receiver.Failures, Has.Count.EqualTo(1));
        Assert.That(context.Cpu.Step().State, Is.EqualTo(CpuRunState.Stopped));

        context.Cpu.Reset();
        Assert.That(hypervisor.IsHostFailed, Is.False);
        Assert.That(hypervisor.IsReady, Is.False);
        Call(context, 12, 4);
        Assert.That(context.Cpu.GetRegister(1), Is.Zero);
        Assert.That(context.Cpu.GetRegister(2), Is.Zero);
        Assert.That(context.Cpu.GetRegister(3), Is.Zero);
        Assert.That(hypervisor.TryGetPartitionState(1, out _, out _, out _, out _), Is.False);

        hypervisor.Dispose();
        hypervisor.Dispose();
    }

    /// <summary>
    /// New service 11 operations follow the listed power and run-state rules.
    /// </summary>
    [Test]
    public void FaultPowerAndResume_FollowListedTransitions()
    {
        using D64Hypervisor hypervisor = CreateHypervisor(new D64ManualRootTimebase(), new RecordingHostNotificationReceiver(), new TestPartitionFactory());
        using var context = CreateHvCallContext(hypervisor);
        WriteCreateRecord(context, "simple-65c02", startPaused: true);
        Call(context, 11, 0, CreateRecordAddress);
        Call(context, 11, 11, 1);
        hypervisor.TryGetPartitionState(1, out D64PartitionPowerState power, out D64PartitionRunState run, out _, out ulong epoch);
        Assert.That(power, Is.EqualTo(D64PartitionPowerState.On));
        Assert.That(run, Is.EqualTo(D64PartitionRunState.Paused));

        Call(context, 11, 14, 1);
        hypervisor.TryGetPartitionState(1, out _, out run, out _, out _);
        Assert.That(run, Is.EqualTo(D64PartitionRunState.Running));

        Call(context, 11, 10, 1);
        Assert.That(context.Cpu.A, Is.EqualTo(5UL));

        using GuestMachine guest = GuestMachine.Create();
        guest.Write(GuestPc, 0xDB);
        AttachCpu65C02(context, guest, 2, GuestPc);
        Call(context, 11, 1, 2);
        context.Poke(CpuD64TestContext.CodeAddress, EnterPartition(2, D64Constants.Mode65C02));
        context.Cpu.SetPc(CpuD64TestContext.CodeAddress);
        StepEnterG(context);
        context.Cpu.Step();
        Call(context, 11, 10, 2);
        hypervisor.TryGetPartitionState(2, out power, out run, out _, out _);
        Assert.That(power, Is.EqualTo(D64PartitionPowerState.On));
        Assert.That(run, Is.EqualTo(D64PartitionRunState.Faulted));

        Call(context, 11, 4, 1);
        Call(context, 11, 14, 1);
        hypervisor.TryGetPartitionState(1, out _, out run, out _, out _);
        Assert.That(run, Is.EqualTo(D64PartitionRunState.Running));

        hypervisor.TryGetPartitionState(1, out _, out _, out _, out epoch);
        Call(context, 11, 12, 1);
        hypervisor.TryGetPartitionState(1, out power, out run, out _, out ulong afterOff);
        Assert.That(power, Is.EqualTo(D64PartitionPowerState.Off));
        Assert.That(run, Is.EqualTo(D64PartitionRunState.Created));
        Assert.That(afterOff, Is.EqualTo(epoch + 1));

        Call(context, 11, 11, 1);
        hypervisor.TryGetPartitionState(1, out _, out _, out _, out epoch);
        Call(context, 11, 13, 1);
        hypervisor.TryGetPartitionState(1, out power, out run, out _, out afterOff);
        Assert.That(power, Is.EqualTo(D64PartitionPowerState.Off));
        Assert.That(run, Is.EqualTo(D64PartitionRunState.Created));
        Assert.That(afterOff, Is.EqualTo(epoch + 1));
    }

    /// <summary>
    /// <c>QueryCatalog</c> and <c>ReportTimerNotice</c> match the firmware grant mask and notice rules.
    /// </summary>
    [Test]
    public void QueryCatalogAndTimerNotice_DeliverExpectedResults()
    {
        var receiver = new RecordingHostNotificationReceiver();
        using D64Hypervisor hypervisor = CreateHypervisor(new D64ManualRootTimebase(), receiver);
        using var context = CreateHvCallContext(hypervisor);
        using GuestMachine guest = GuestMachine.Create();
        AttachCpu65C02(context, guest, 1, GuestPc);
        Call(context, 12, 5);
        Assert.That(context.Cpu.GetRegister(1), Is.EqualTo(1UL));
        Assert.That(context.Cpu.GetRegister(2), Is.EqualTo(0x3FFUL));
        Call(context, 12, 6, 2, 1, 3);
        Call(context, 12, 6, 3, 0, 3);
        Assert.That(receiver.TimerNotices, Has.Count.EqualTo(2));
        Assert.That(guest.Context.Signals.IsAsserted(SignalLine.IRQ), Is.False);
        Call(context, 12, 6, 0, 0, 3);
        Assert.That(context.Cpu.A, Is.EqualTo(4UL));
        Call(context, 12, 6, 2, 9, 3);
        Assert.That(context.Cpu.A, Is.EqualTo(5UL));
    }

    /// <summary>
    /// An <c>HVCALL</c> in an Exit handler leaves the hypervisor lock held until <c>IRET</c>.
    /// </summary>
    [Test]
    public void HvCall_InExitHandler_KeepsHypervisorLockHeld()
    {
        using D64Hypervisor hypervisor = CreateHypervisor(new D64ManualRootTimebase(), new RecordingHostNotificationReceiver());
        using var context = CreateHvCallContext(hypervisor);
        using GuestMachine guest = GuestMachine.Create();
        guest.Write(GuestPc, 0xDB);
        AttachCpu65C02(context, guest, 1, GuestPc);
        context.Poke(CpuD64TestContext.CodeAddress, EnterPartition(1, D64Constants.Mode65C02));
        context.Cpu.SetPc(CpuD64TestContext.CodeAddress);
        StepEnterG(context);
        context.Cpu.Step();
        Assert.That(context.Cpu.HypervisorLock!.IsHeldByCurrentThread, Is.True);
        context.Poke(0x3300, CpuD64TestContext.Form0(46));
        context.Cpu.SetRegister(0, 12);
        context.Cpu.SetRegister(1, 0);
        context.Cpu.Step();
        Assert.That(context.Cpu.A, Is.Zero);
        Assert.That(context.Cpu.HypervisorLock.IsHeldByCurrentThread, Is.True);
    }

    /// <summary>
    /// Firmware <c>SetSignal</c> withdraw does not clear Reset asserted by the keyboard source.
    /// </summary>
    [Test]
    public void SetSignal_WithdrawReset_LeavesKeyboardResetAsserted()
    {
        using D64Hypervisor hypervisor = CreateHypervisor(new D64ManualRootTimebase(), new RecordingHostNotificationReceiver());
        using var context = CreateHvCallContext(hypervisor);
        using GuestMachine guest = GuestMachine.Create();
        AttachCpu65C02(context, guest, 1, GuestPc);
        const int keyboardResetSourceId = int.MinValue + 2;
        guest.Context.Signals.Assert(SignalLine.Reset, keyboardResetSourceId, 0);
        Call(context, 11, 8, 1, 2, 0);
        Assert.That(context.Cpu.A, Is.Zero);
        Assert.That(guest.Context.Signals.IsAsserted(SignalLine.Reset), Is.True);
        Assert.That(D64Hypervisor.FirmwareSignalSourceId, Is.Not.EqualTo(keyboardResetSourceId));
    }

    /// <summary>
    /// Service 10 <c>Write</c> across a read-only page returns 4 and leaves guest bytes unchanged.
    /// </summary>
    [Test]
    public void PartitionWrite_ReadOnlyPage_ReturnsBadArgumentWithoutChangingBytes()
    {
        using D64Hypervisor hypervisor = CreateHypervisor(new D64ManualRootTimebase(), new RecordingHostNotificationReceiver());
        using var context = CreateHvCallContext(hypervisor);
        byte[] guest = new byte[0x2000];
        guest[0x0FFF] = 0x11;
        guest[0x1000] = 0x22;
        context.Cpu.AttachD64Partition(1, guest);
        Call(context, 10, 2, 1, 0x1000, 0x1000, 0b0001);
        context.Poke(0xCD000, [0xAA, 0xBB]);
        Call(context, 10, 1, 1, 0x0FFF, 0xCD000, 2);
        Assert.That(context.Cpu.A, Is.EqualTo(4UL));
        Assert.That(guest[0x0FFF], Is.EqualTo(0x11));
        Assert.That(guest[0x1000], Is.EqualTo(0x22));
    }

    /// <summary>
    /// A throwing lifecycle callout returns Failed and leaves the host running.
    /// </summary>
    [Test]
    public void LifecycleCallout_WhenMachineThrows_ReturnsFailed()
    {
        var factory = new TestPartitionFactory();
        using D64Hypervisor hypervisor = CreateHypervisor(new D64ManualRootTimebase(), new RecordingHostNotificationReceiver(), factory);
        using var context = CreateHvCallContext(hypervisor);
        WriteCreateRecord(context, "simple-65c02");
        Call(context, 11, 0, CreateRecordAddress);
        Call(context, 11, 1, 1);
        factory.Machines[0].Dispose();
        Call(context, 11, 12, 1);
        Assert.That(context.Cpu.A, Is.EqualTo(7UL));
        Assert.That(context.Cpu.Step().State, Is.EqualTo(CpuRunState.Running));
    }

    /// <summary>
    /// A throwing notice receiver returns Failed and leaves the host running.
    /// </summary>
    [Test]
    public void NoticeReceiver_WhenThrowing_ReturnsFailed()
    {
        var receiver = new RecordingHostNotificationReceiver { ThrowOnNotice = true };
        using D64Hypervisor hypervisor = CreateHypervisor(new D64ManualRootTimebase(), receiver);
        using var context = CreateHvCallContext(hypervisor);
        context.Cpu.AttachD64Partition(1, new byte[0x1000]);
        Call(context, 11, 9, 1);
        Assert.That(context.Cpu.A, Is.EqualTo(7UL));
        Assert.That(context.Cpu.Step().State, Is.EqualTo(CpuRunState.Running));
    }

    /// <summary>
    /// Destroyed partition indices are not reused, and disposal releases live machines.
    /// </summary>
    [Test]
    public void DestroyThenCreate_DoesNotReuseIndex_AndDisposeReleasesMachines()
    {
        var factory = new TestPartitionFactory();
        using D64Hypervisor hypervisor = CreateHypervisor(new D64ManualRootTimebase(), new RecordingHostNotificationReceiver(), factory);
        using var context = CreateHvCallContext(hypervisor);
        WriteCreateRecord(context, "simple-65c02");
        Call(context, 11, 0, CreateRecordAddress);
        Assert.That(context.Cpu.GetRegister(1), Is.EqualTo(1UL));
        Call(context, 11, 5, 1);
        Assert.That(context.Cpu.A, Is.Zero);
        Call(context, 11, 0, CreateRecordAddress);
        Assert.That(context.Cpu.GetRegister(1), Is.EqualTo(2UL));
        Assert.That(hypervisor.TryGetPartitionState(1, out _, out _, out _, out _), Is.False);

        IMachine live = factory.Machines[1];
        context.Cpu.Dispose();
        Assert.That(hypervisor.TryGetPartitionState(2, out _, out _, out _, out _), Is.False);
        Assert.Throws<ObjectDisposedException>(() => live.Step());
    }

    /// <summary>
    /// A notice raised inside an Exit handler is delivered once after the hypervisor lock is released.
    /// </summary>
    [Test]
    public void ReportNotice_InExitHandler_DeliversOnceAfterLockRelease()
    {
        var receiver = new RecordingHostNotificationReceiver();
        using D64Hypervisor hypervisor = CreateHypervisor(new D64ManualRootTimebase(), receiver);
        using var context = CreateHvCallContext(hypervisor);
        receiver.LockHeldProbe = () => context.Cpu.HypervisorLock!.IsHeldByCurrentThread;
        using GuestMachine guest = GuestMachine.Create();
        guest.Write(GuestPc, 0xDB);
        AttachCpu65C02(context, guest, 1, GuestPc);
        context.Poke(CpuD64TestContext.CodeAddress, EnterPartition(1, D64Constants.Mode65C02));
        context.Cpu.SetPc(CpuD64TestContext.CodeAddress);
        StepEnterG(context);
        context.Cpu.Step();
        context.Poke(0x3300, CpuD64TestContext.Concat(CpuD64TestContext.Form0(46), CpuD64TestContext.Form0(45)));
        context.Cpu.SetRegister(0, 11);
        context.Cpu.SetRegister(1, 9);
        context.Cpu.SetRegister(2, 1);
        context.Cpu.Step();
        Assert.That(receiver.Notices, Is.Empty);
        context.Cpu.Step();
        Assert.That(receiver.Notices, Has.Count.EqualTo(1));
        Assert.That(receiver.LockWasHeld, Is.False);
        Assert.That(context.Cpu.HypervisorLock!.IsHeldByCurrentThread, Is.False);
    }

    /// <summary>
    /// A throwing pause on the first running partition still pauses the second partition.
    /// </summary>
    [Test]
    public void ReportHostFailure_ThrowingPauseOnFirstPartition_StillPausesTheSecond()
    {
        var factory = new TestPartitionFactory();
        using D64Hypervisor hypervisor = CreateHypervisor(new D64ManualRootTimebase(), new RecordingHostNotificationReceiver(), factory);
        using var context = CreateHvCallContext(hypervisor);
        WriteCreateRecord(context, "simple-65c02");
        Call(context, 11, 0, CreateRecordAddress);
        Call(context, 11, 0, CreateRecordAddress);
        Call(context, 11, 1, 1);
        Call(context, 11, 1, 2);
        var throwing = new Mock<IMachine>();
        throwing.Setup(machine => machine.Pause()).Throws(new InvalidOperationException("pause failed"));
        context.Cpu.FindPartition(1)!.Machine = throwing.Object;
        Call(context, 12, 7, 0x100000, 1);
        hypervisor.TryGetPartitionState(1, out _, out D64PartitionRunState first, out _, out _);
        hypervisor.TryGetPartitionState(2, out _, out D64PartitionRunState second, out _, out _);
        Assert.That(first, Is.EqualTo(D64PartitionRunState.Paused));
        Assert.That(second, Is.EqualTo(D64PartitionRunState.Paused));
        Assert.That(context.Cpu.Step().State, Is.EqualTo(CpuRunState.Stopped));
    }

    /// <summary>
    /// A throwing destroy returns Failed and leaves the host running.
    /// </summary>
    [Test]
    public void Destroy_WhenDisposeThrows_ReturnsFailed()
    {
        using D64Hypervisor hypervisor = CreateHypervisor(
            new D64ManualRootTimebase(),
            new RecordingHostNotificationReceiver(),
            new ThrowingDestroyPartitionFactory());
        using var context = CreateHvCallContext(hypervisor);
        WriteCreateRecord(context, "simple-65c02");
        Call(context, 11, 0, CreateRecordAddress);
        Call(context, 11, 5, 1);
        Assert.That(context.Cpu.A, Is.EqualTo(7UL));
        Assert.That(context.Cpu.Step().State, Is.EqualTo(CpuRunState.Running));
    }

    /// <summary>
    /// A throwing signal callout returns Failed and leaves the host running.
    /// </summary>
    [Test]
    public void SetSignal_WhenPostThrows_ReturnsFailed()
    {
        var factory = new TestPartitionFactory();
        using D64Hypervisor hypervisor = CreateHypervisor(new D64ManualRootTimebase(), new RecordingHostNotificationReceiver(), factory);
        using var context = CreateHvCallContext(hypervisor);
        WriteCreateRecord(context, "simple-65c02");
        Call(context, 11, 0, CreateRecordAddress);
        var throwing = new Mock<IMachine>();
        throwing.SetupGet(machine => machine.Now).Returns(BadMango.Emulator.Core.Cycle.Zero);
        throwing.Setup(machine => machine.Post(It.IsAny<Action>())).Throws(new InvalidOperationException("signal failed"));
        throwing.SetupGet(machine => machine.Signals).Returns(factory.Machines[0].Signals);
        context.Cpu.FindPartition(1)!.Machine = throwing.Object;
        Call(context, 11, 8, 1, 0, 1);
        Assert.That(context.Cpu.A, Is.EqualTo(7UL));
        Assert.That(context.Cpu.Step().State, Is.EqualTo(CpuRunState.Running));
    }

    private static void AssertSuccess(CpuStepResult result, CpuD64TestContext context, ulong nextPc)
    {
        Assert.That(result.CyclesConsumed.Value, Is.EqualTo(8));
        Assert.That(context.Cpu.PC, Is.EqualTo(nextPc));
        Assert.That(context.Cpu.A, Is.Zero);
        Assert.That(context.Cpu.GetRegister(6), Is.Zero);
        Assert.That(context.Cpu.GetRegister(7), Is.Zero);
        Assert.That(context.Cpu.P & D64Constants.CarryFlag, Is.Zero);
        Assert.That(context.Cpu.P & D64Constants.ZeroFlag, Is.Not.Zero);
        Assert.That(result.State, Is.EqualTo(CpuRunState.Running));
    }
}