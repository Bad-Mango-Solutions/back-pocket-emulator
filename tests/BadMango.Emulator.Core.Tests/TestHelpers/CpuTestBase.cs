// <copyright file="CpuTestBase.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Tests.TestHelpers;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Signaling;
using BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Base class for CPU tests that provides a bus-based memory infrastructure.
/// </summary>
public abstract class CpuTestBase
{
    private CpuD64? cpuD64;

    /// <summary>
    /// Initializes a new instance of the <see cref="CpuTestBase"/> class with a standalone 65C02.
    /// </summary>
    protected CpuTestBase()
        : this(CpuTestCpuKind.Standalone)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="CpuTestBase"/> class.
    /// </summary>
    /// <param name="cpuKind">Whether the CPU is standalone or created by <see cref="CpuD64.CreateCpu65C02State"/>.</param>
    protected CpuTestBase(CpuTestCpuKind cpuKind)
    {
        CpuKind = cpuKind;
    }

    /// <summary>
    /// Gets how this fixture constructs the 65C02.
    /// </summary>
    protected CpuTestCpuKind CpuKind { get; }

    /// <summary>
    /// Gets the memory bus.
    /// </summary>
    protected IMemoryBus Bus { get; private set; } = null!;

    /// <summary>
    /// Gets the physical memory for direct access in tests.
    /// </summary>
    protected PhysicalMemory PhysicalMemory { get; private set; } = null!;

    /// <summary>
    /// Gets the CPU.
    /// </summary>
    protected Cpu65C02 Cpu { get; private set; } = null!;

    /// <summary>
    /// Gets the scheduler.
    /// </summary>
    protected Scheduler Scheduler { get; private set; } = null!;

    /// <summary>
    /// Gets the signal bus.
    /// </summary>
    protected SignalBus Signals { get; private set; } = null!;

    /// <summary>
    /// Sets up the bus-based test infrastructure.
    /// </summary>
    [SetUp]
    public void SetUpBusInfrastructure()
    {
        SixteenBitRamBus ram = CreateSixteenBitRamBus("test-ram");
        PhysicalMemory = ram.Memory;
        Bus = ram.Bus;
        Scheduler = ram.Scheduler;
        Signals = ram.Signals;
        EventContext eventContext = ram.Context;
        if (CpuKind == CpuTestCpuKind.CpuD64)
        {
            cpuD64 = new CpuD64(new D64FirmwareMemory());
            Cpu = cpuD64.CreateCpu65C02State(eventContext).Cpu;
        }
        else
        {
            Cpu = new(eventContext);
        }
    }

    /// <summary>
    /// Releases a <see cref="CpuD64"/> created for the 65C02-state fixture.
    /// </summary>
    [TearDown]
    public void TearDownCpuD64()
    {
        cpuD64?.Dispose();
        cpuD64 = null;
    }

    /// <summary>
    /// Builds the 16-bit RAM bus used by 65C02 tests.
    /// </summary>
    /// <param name="memoryName">The physical-memory name.</param>
    /// <returns>The mapped bus, memory and event context.</returns>
    internal static SixteenBitRamBus CreateSixteenBitRamBus(string memoryName)
    {
        var mainBus = new MainBus(16);
        var memory = new PhysicalMemory(0x10000, memoryName);
        var target = new RamTarget(memory.Slice(0, 0x10000));
        mainBus.MapPageRange(
            startPage: 0,
            pageCount: 16,
            deviceId: 0,
            regionTag: RegionTag.Ram,
            perms: PagePerms.All,
            caps: target.Capabilities,
            target: target,
            physicalBase: 0);
        var scheduler = new Scheduler();
        var signals = new SignalBus();
        return new SixteenBitRamBus(mainBus, memory, scheduler, signals, new EventContext(scheduler, signals, mainBus));
    }

    /// <summary>
    /// Writes a byte to memory using the bus.
    /// </summary>
    /// <param name="address">The address to write to.</param>
    /// <param name="value">The value to write.</param>
    protected void Write(uint address, byte value)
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

    /// <summary>
    /// Writes a 16-bit word to memory using the bus.
    /// </summary>
    /// <param name="address">The address to write to.</param>
    /// <param name="value">The value to write.</param>
    protected void WriteWord(uint address, ushort value)
    {
        var access = new BusAccess(
            Address: address,
            Value: value,
            WidthBits: 16,
            Mode: BusAccessMode.Decomposed,
            EmulationFlag: true,
            Intent: AccessIntent.DataWrite,
            SourceId: 0,
            Cycle: 0,
            Flags: AccessFlags.None);
        Bus.TryWrite16(access, value);
    }

    /// <summary>
    /// Reads a byte from memory using the bus.
    /// </summary>
    /// <param name="address">The address to read from.</param>
    /// <returns>The byte value at the address.</returns>
    protected byte Read(uint address)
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
        var result = Bus.TryRead8(access);
        return result.Value;
    }

    /// <summary>
    /// One 16-bit RAM bus and its event-context services.
    /// </summary>
    /// <param name="Bus">The mapped main bus.</param>
    /// <param name="Memory">The physical RAM.</param>
    /// <param name="Scheduler">The scheduler.</param>
    /// <param name="Signals">The signal bus.</param>
    /// <param name="Context">The event context.</param>
    internal readonly record struct SixteenBitRamBus(
        MainBus Bus,
        PhysicalMemory Memory,
        Scheduler Scheduler,
        SignalBus Signals,
        EventContext Context);
}