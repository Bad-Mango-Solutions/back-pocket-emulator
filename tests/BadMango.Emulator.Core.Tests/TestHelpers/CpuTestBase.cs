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
        // Create bus and physical memory
        var mainBus = new MainBus(16); // 16-bit address space = 64KB
        PhysicalMemory = new(0x10000, "test-ram");
        var target = new RamTarget(PhysicalMemory.Slice(0, 0x10000));
        mainBus.MapPageRange(
            startPage: 0,
            pageCount: 16,
            deviceId: 0,
            regionTag: RegionTag.Ram,
            perms: PagePerms.All,
            caps: target.Capabilities,
            target: target,
            physicalBase: 0);

        Bus = mainBus;

        // Create event context and CPU
        Scheduler = new Scheduler();
        Signals = new SignalBus();
        var eventContext = new EventContext(Scheduler, Signals, mainBus);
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
}