// <copyright file="CpuD64Cpu65C02StateTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Tests;

using System.Buffers.Binary;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Cpu;
using BadMango.Emulator.Core.Signaling;
using BadMango.Emulator.Emulation.Cpu;
using BadMango.Emulator.Tests.TestHelpers;

/// <summary>
/// 65C02 state, guest-state copies, trap parity, isolation and allocation tests for <see cref="CpuD64"/>.
/// </summary>
[TestFixture]
public sealed class CpuD64Cpu65C02StateTests
{
    /// <summary>
    /// Creating a 65C02 state after disposal throws <see cref="ObjectDisposedException"/>.
    /// </summary>
    [Test]
    public void CreateCpu65C02State_AfterDispose_Throws()
    {
        using var guest = GuestBus.Create();
        var host = new CpuD64(new D64FirmwareMemory());
        host.Dispose();
        Assert.Throws<ObjectDisposedException>(() => host.CreateCpu65C02State(guest.Context));
        Assert.Throws<ObjectDisposedException>(() => host.WrapCpu65C02(new Cpu65C02(guest.Context)));
    }

    /// <summary>
    /// Wrapping a CPU that is already attached throws <see cref="ArgumentException"/>.
    /// </summary>
    [Test]
    public void WrapCpu65C02_AlreadyAttached_Throws()
    {
        using var guest = GuestBus.Create();
        using var host = new CpuD64(new D64FirmwareMemory());
        Cpu65C02 cpu = host.CreateCpu65C02State(guest.Context).Cpu;
        Assert.Throws<ArgumentException>(() => host.WrapCpu65C02(cpu));
    }

    /// <summary>
    /// <see cref="CpuD64.Reset"/> releases tracked 65C02 states so the same CPU can be wrapped again.
    /// </summary>
    [Test]
    public void Reset_ReleasesTrackedCpu65C02States()
    {
        using var context = new CpuD64TestContext([]);
        using var guest = GuestBus.Create();
        D64Cpu65C02 state = context.Cpu.CreateCpu65C02State(guest.Context);
        context.Cpu.Reset();
        D64Cpu65C02 wrapped = context.Cpu.WrapCpu65C02(state.Cpu);
        Assert.That(wrapped.Cpu, Is.SameAs(state.Cpu));
    }

    /// <summary>
    /// Wrapping an existing CPU leaves that instance unchanged.
    /// </summary>
    [Test]
    public void WrapCpu65C02_AttachesExistingCpuUnchanged()
    {
        using var guest = GuestBus.Create();
        using var host = new CpuD64(new D64FirmwareMemory());
        var cpu = new Cpu65C02(guest.Context);
        cpu.Reset();
        cpu.Registers.A.SetByte(0x5A);
        D64Cpu65C02 state = host.WrapCpu65C02(cpu);
        Assert.Multiple(() =>
        {
            Assert.That(state.Cpu, Is.SameAs(cpu));
            Assert.That(state.Mode, Is.EqualTo(D64Constants.Mode65C02));
            Assert.That(state.Cpu.Registers.A.GetByte(), Is.EqualTo(0x5A));
        });
    }

    /// <summary>
    /// Copying a 65C02 state into a guest-state record and back preserves every 65C02 register, including <c>P</c> bit 5.
    /// </summary>
    /// <param name="status">The status byte to preserve, including cases with bit 5 clear.</param>
    [TestCase((byte)0x00)]
    [TestCase((byte)0x20)]
    [TestCase((byte)0xFF)]
    [TestCase((byte)0xEF)]
    public void GuestStateCopy_RoundTripsEvery65C02RegisterIncludingPBit5(byte status)
    {
        using var guest = GuestBus.Create();
        using var host = new CpuD64(new D64FirmwareMemory());
        D64Cpu65C02 state = host.CreateCpu65C02State(guest.Context);
        state.Cpu.Reset();
        state.Cpu.Registers.PC.SetAddr(0x3456);
        state.Cpu.Registers.A.SetByte(0x11);
        state.Cpu.Registers.X.SetByte(0x22);
        state.Cpu.Registers.Y.SetByte(0x33);
        state.Cpu.Registers.SP.SetByte(0x44);
        state.Cpu.Registers.P = (ProcessorStatusFlags)status;

        var record = new byte[D64Constants.GuestStateRecordSize];
        record[0] = 0xA5;
        state.CopyToGuestState(record);

        Assert.Multiple(() =>
        {
            Assert.That(BinaryPrimitives.ReadUInt64LittleEndian(record.AsSpan(D64Constants.GuestStatePcOffset, 8)), Is.EqualTo(0x3456UL));
            Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(D64Constants.GuestState65AOffset, 4)), Is.EqualTo(0x11U));
            Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(D64Constants.GuestState65XOffset, 4)), Is.EqualTo(0x22U));
            Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(D64Constants.GuestState65YOffset, 4)), Is.EqualTo(0x33U));
            Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(D64Constants.GuestState65SOffset, 2)), Is.EqualTo((ushort)0x44));
            Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(D64Constants.GuestState65POffset, 2)), Is.EqualTo((ushort)status));
            Assert.That(record[0], Is.EqualTo(0xA5));
        });

        state.Cpu.Registers.PC.SetAddr(0);
        state.Cpu.Registers.A.SetByte(0);
        state.Cpu.Registers.X.SetByte(0);
        state.Cpu.Registers.Y.SetByte(0);
        state.Cpu.Registers.SP.SetByte(0);
        state.Cpu.Registers.P = 0;
        state.CopyFromGuestState(record);

        Assert.Multiple(() =>
        {
            Assert.That(state.Cpu.Registers.PC.GetWord(), Is.EqualTo(0x3456));
            Assert.That(state.Cpu.Registers.A.GetByte(), Is.EqualTo(0x11));
            Assert.That(state.Cpu.Registers.X.GetByte(), Is.EqualTo(0x22));
            Assert.That(state.Cpu.Registers.Y.GetByte(), Is.EqualTo(0x33));
            Assert.That(state.Cpu.Registers.SP.GetByte(), Is.EqualTo(0x44));
            Assert.That((byte)state.Cpu.Registers.P, Is.EqualTo(status));
        });
    }

    /// <summary>
    /// The debug snapshot reports mode 2 and the live 65C02 registers.
    /// </summary>
    [Test]
    public void CaptureCpu65C02Snapshot_ReportsMode2AndRegisters()
    {
        using var guest = GuestBus.Create();
        using var host = new CpuD64(new D64FirmwareMemory());
        D64Cpu65C02 state = host.CreateCpu65C02State(guest.Context);
        state.Cpu.Reset();
        state.Cpu.Registers.PC.SetAddr(0x2200);
        state.Cpu.Registers.A.SetByte(0x01);
        state.Cpu.Registers.X.SetByte(0x02);
        state.Cpu.Registers.Y.SetByte(0x03);
        state.Cpu.Registers.SP.SetByte(0x04);
        state.Cpu.Registers.P = (ProcessorStatusFlags)0x05;
        D64Cpu65C02Snapshot snapshot = host.CaptureCpu65C02Snapshot(state);
        Assert.Multiple(() =>
        {
            Assert.That(snapshot.Mode, Is.EqualTo((byte)2));
            Assert.That(snapshot.Pc, Is.EqualTo(0x2200));
            Assert.That(snapshot.A, Is.EqualTo(0x01));
            Assert.That(snapshot.X, Is.EqualTo(0x02));
            Assert.That(snapshot.Y, Is.EqualTo(0x03));
            Assert.That(snapshot.S, Is.EqualTo(0x04));
            Assert.That(snapshot.P, Is.EqualTo(0x05));
        });
    }

    /// <summary>
    /// Two 65C02 states keep separate registers and memory.
    /// </summary>
    [Test]
    public void TwoCpu65C02States_KeepSeparateRegistersAndMemory()
    {
        using var host = new CpuD64(new D64FirmwareMemory());
        using var leftGuest = GuestBus.Create();
        using var rightGuest = GuestBus.Create();
        D64Cpu65C02 left = host.CreateCpu65C02State(leftGuest.Context);
        D64Cpu65C02 right = host.CreateCpu65C02State(rightGuest.Context);

        leftGuest.Write(0x1000, 0xA9);
        leftGuest.Write(0x1001, 0x11);
        leftGuest.Write(0x1002, 0x8D);
        leftGuest.Write(0x1003, 0x00);
        leftGuest.Write(0x1004, 0x20);
        leftGuest.Write(0x1005, 0xDB);
        rightGuest.Write(0x1000, 0xA9);
        rightGuest.Write(0x1001, 0x22);
        rightGuest.Write(0x1002, 0x8D);
        rightGuest.Write(0x1003, 0x00);
        rightGuest.Write(0x1004, 0x20);
        rightGuest.Write(0x1005, 0xDB);

        left.Cpu.Reset();
        right.Cpu.Reset();
        left.Cpu.SetPC(0x1000);
        right.Cpu.SetPC(0x1000);
        left.Cpu.Step();
        left.Cpu.Step();
        right.Cpu.Step();
        right.Cpu.Step();

        Assert.Multiple(() =>
        {
            Assert.That(left.Cpu.Registers.A.GetByte(), Is.EqualTo(0x11));
            Assert.That(right.Cpu.Registers.A.GetByte(), Is.EqualTo(0x22));
            Assert.That(leftGuest.Read(0x2000), Is.EqualTo(0x11));
            Assert.That(rightGuest.Read(0x2000), Is.EqualTo(0x22));
        });
    }

    /// <summary>
    /// A call trap through <see cref="TrapRegistry"/> produces the same registers, memory and cycles as standalone <see cref="Cpu65C02"/>.
    /// </summary>
    /// <param name="returnMethod">The trap return method.</param>
    [TestCase(TrapReturnMethod.Rts)]
    [TestCase(TrapReturnMethod.Rti)]
    [TestCase(TrapReturnMethod.None)]
    public void CallTrap_MatchesStandaloneCpu65C02(TrapReturnMethod returnMethod)
    {
        GuestRun standalone = RunCallTrap(useCpuD64: false, returnMethod);
        GuestRun hosted = RunCallTrap(useCpuD64: true, returnMethod);
        AssertSameRun(standalone, hosted);
        Assert.That(standalone.HandlerCalls, Is.EqualTo(1));
    }

    /// <summary>
    /// A data read trap through <see cref="MainBus"/> produces the same registers, memory and cycles as standalone <see cref="Cpu65C02"/>.
    /// </summary>
    [Test]
    public void DataReadTrap_MatchesStandaloneCpu65C02()
    {
        GuestRun standalone = RunDataTrap(useCpuD64: false, write: false);
        GuestRun hosted = RunDataTrap(useCpuD64: true, write: false);
        AssertSameRun(standalone, hosted);
        Assert.That(standalone.HandlerCalls, Is.EqualTo(1));
    }

    /// <summary>
    /// A data write trap through <see cref="MainBus"/> produces the same registers, memory and cycles as standalone <see cref="Cpu65C02"/>.
    /// </summary>
    [Test]
    public void DataWriteTrap_MatchesStandaloneCpu65C02()
    {
        GuestRun standalone = RunDataTrap(useCpuD64: false, write: true);
        GuestRun hosted = RunDataTrap(useCpuD64: true, write: true);
        AssertSameRun(standalone, hosted);
        Assert.That(standalone.HandlerCalls, Is.EqualTo(1));
    }

    /// <summary>
    /// After warm-up, 10,000 guest 65C02 instructions allocate zero managed bytes.
    /// </summary>
    [Test]
    public void GuestInstructions_AllocateZeroBytes_For10000InstructionsAfterWarmup()
    {
        using var guest = GuestBus.Create();
        using var host = new CpuD64(new D64FirmwareMemory());
        D64Cpu65C02 state = host.CreateCpu65C02State(guest.Context);
        for (int i = 0; i < 10000; i++)
        {
            guest.Write((uint)(0x1000 + i), 0xEA);
        }

        guest.Write(0x3710, 0x4C);
        guest.Write(0x3711, 0x00);
        guest.Write(0x3712, 0x10);
        state.Cpu.Reset();
        state.Cpu.SetPC(0x1000);
        for (int i = 0; i < 10000; i++)
        {
            state.Cpu.Step();
        }

        state.Cpu.SetPC(0x1000);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10000; i++)
        {
            state.Cpu.Step();
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.That(allocated, Is.Zero);
        Assert.That(state.Cpu.Registers.PC.GetWord(), Is.EqualTo(0x3710));
    }

    private static GuestRun RunCallTrap(bool useCpuD64, TrapReturnMethod returnMethod)
    {
        using var guest = GuestBus.Create();
        using var host = useCpuD64 ? new CpuD64(new D64FirmwareMemory()) : null;
        Cpu65C02 cpu = useCpuD64 ? host!.CreateCpu65C02State(guest.Context).Cpu : new Cpu65C02(guest.Context);
        int handlerCalls = 0;
        var registry = new TrapRegistry();
        cpu.TrapRegistry = registry;

        const ushort trapAddress = 0xF800;
        const ushort continueAddress = 0x1006;
        if (returnMethod == TrapReturnMethod.Rts)
        {
            guest.Write(0x1000, 0x20);
            guest.Write(0x1001, 0x00);
            guest.Write(0x1002, 0xF8);
            guest.Write(0x1003, 0xA9);
            guest.Write(0x1004, 0x5A);
            guest.Write(0x1005, 0xDB);
        }
        else
        {
            guest.Write(0x1000, 0x4C);
            guest.Write(0x1001, 0x00);
            guest.Write(0x1002, 0xF8);
            guest.Write(continueAddress, 0xA9);
            guest.Write(continueAddress + 1, 0x5A);
            guest.Write(continueAddress + 2, 0xDB);
        }

        registry.Register(
            trapAddress,
            "CALL",
            TrapCategory.UserDefined,
            (trappedCpu, _, _) =>
            {
                handlerCalls++;
                trappedCpu.Registers.X.SetByte(0x77);
                if (returnMethod == TrapReturnMethod.Rti)
                {
                    trappedCpu.Write8(trappedCpu.PushByte(0x0100), (byte)(continueAddress >> 8));
                    trappedCpu.Write8(trappedCpu.PushByte(0x0100), (byte)(continueAddress & 0xFF));
                    trappedCpu.Write8(trappedCpu.PushByte(0x0100), (byte)(ProcessorStatusFlags.R | ProcessorStatusFlags.I));
                    return TrapResult.SuccessInterrupt(new Cycle(4));
                }

                if (returnMethod == TrapReturnMethod.None)
                {
                    return TrapResult.SuccessWithRedirect(new Cycle(4), continueAddress);
                }

                return TrapResult.Success(new Cycle(4));
            });

        cpu.Reset();
        cpu.Registers.SP.SetByte(0xF0);
        cpu.SetPC(0x1000);
        cpu.Step();
        cpu.Step();
        cpu.Step();
        cpu.Step();
        return GuestRun.Capture(cpu, guest, handlerCalls);
    }

    private static GuestRun RunDataTrap(bool useCpuD64, bool write)
    {
        using var guest = GuestBus.Create();
        using var host = useCpuD64 ? new CpuD64(new D64FirmwareMemory()) : null;
        Cpu65C02 cpu = useCpuD64 ? host!.CreateCpu65C02State(guest.Context).Cpu : new Cpu65C02(guest.Context);
        int handlerCalls = 0;
        var registry = new TrapRegistry();
        cpu.TrapRegistry = registry;
        guest.Bus.AttachTrapDispatch(registry, cpu, guest.Context);

        const ushort dataAddress = 0x2000;
        guest.Write(dataAddress, 0x3C);
        if (write)
        {
            guest.Write(0x1000, 0xA9);
            guest.Write(0x1001, 0x9B);
            guest.Write(0x1002, 0x8D);
            guest.Write(0x1003, 0x00);
            guest.Write(0x1004, 0x20);
            guest.Write(0x1005, 0xDB);
            registry.Register(
                dataAddress,
                TrapOperation.Write,
                "WRITE",
                TrapCategory.UserDefined,
                (trappedCpu, _, _) =>
                {
                    handlerCalls++;
                    trappedCpu.Registers.Y.SetByte(0x66);
                    return TrapResult.NotHandled;
                });
        }
        else
        {
            guest.Write(0x1000, 0xAD);
            guest.Write(0x1001, 0x00);
            guest.Write(0x1002, 0x20);
            guest.Write(0x1003, 0xDB);

            // RAM pages publish FastPathOps.Read, so a CPU LDA indexes the page and never
            // enters MainBus. Force the trapped page onto the slow path so the read trap runs.
            guest.Bus.SetMappingTraceRange(dataAddress, dataAddress);
            registry.Register(
                dataAddress,
                TrapOperation.Read,
                "READ",
                TrapCategory.UserDefined,
                (trappedCpu, _, _) =>
                {
                    handlerCalls++;
                    trappedCpu.Registers.Y.SetByte(0x66);
                    return TrapResult.NotHandled;
                });
        }

        cpu.Reset();
        cpu.SetPC(0x1000);
        cpu.Step();
        cpu.Step();
        if (write)
        {
            cpu.Step();
        }

        return GuestRun.Capture(cpu, guest, handlerCalls);
    }

    private static void AssertSameRun(GuestRun expected, GuestRun actual)
    {
        Assert.Multiple(() =>
        {
            Assert.That(actual.A, Is.EqualTo(expected.A));
            Assert.That(actual.X, Is.EqualTo(expected.X));
            Assert.That(actual.Y, Is.EqualTo(expected.Y));
            Assert.That(actual.S, Is.EqualTo(expected.S));
            Assert.That(actual.P, Is.EqualTo(expected.P));
            Assert.That(actual.Pc, Is.EqualTo(expected.Pc));
            Assert.That(actual.Cycles, Is.EqualTo(expected.Cycles));
            Assert.That(actual.Memory, Is.EqualTo(expected.Memory));
            Assert.That(actual.HandlerCalls, Is.EqualTo(expected.HandlerCalls));
        });
    }

    private readonly record struct GuestRun(
        byte A,
        byte X,
        byte Y,
        byte S,
        byte P,
        ushort Pc,
        ulong Cycles,
        byte[] Memory,
        int HandlerCalls)
    {
        public static GuestRun Capture(Cpu65C02 cpu, GuestBus guest, int handlerCalls) =>
            new(
                cpu.Registers.A.GetByte(),
                cpu.Registers.X.GetByte(),
                cpu.Registers.Y.GetByte(),
                cpu.Registers.SP.GetByte(),
                (byte)cpu.Registers.P,
                cpu.Registers.PC.GetWord(),
                cpu.GetCycles(),
                guest.Memory.AsSpan().ToArray(),
                handlerCalls);
    }

    private sealed class GuestBus : IDisposable
    {
        private GuestBus(MainBus bus, PhysicalMemory memory, EventContext context)
        {
            Bus = bus;
            Memory = memory;
            Context = context;
        }

        public MainBus Bus { get; }

        public PhysicalMemory Memory { get; }

        public EventContext Context { get; }

        public static GuestBus Create()
        {
            var bus = new MainBus(16);
            var memory = new PhysicalMemory(0x10000, "guest-ram");
            var target = new RamTarget(memory.Slice(0, 0x10000));
            bus.MapPageRange(
                startPage: 0,
                pageCount: 16,
                deviceId: 0,
                regionTag: RegionTag.Ram,
                perms: PagePerms.All,
                caps: target.Capabilities,
                target: target,
                physicalBase: 0);
            var context = new EventContext(new Scheduler(), new SignalBus(), bus);
            return new GuestBus(bus, memory, context);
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

        public byte Read(uint address)
        {
            var access = new BusAccess(
                Address: address,
                Value: 0,
                WidthBits: 8,
                Mode: BusAccessMode.Decomposed,
                EmulationFlag: true,
                Intent: AccessIntent.DataRead,
                SourceId: 0,
                Cycle: 0,
                Flags: AccessFlags.None);
            return Bus.TryRead8(access).Value;
        }

        public void Dispose()
        {
        }
    }
}