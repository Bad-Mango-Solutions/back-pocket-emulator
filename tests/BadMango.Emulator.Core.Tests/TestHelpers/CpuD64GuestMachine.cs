// <copyright file="CpuD64GuestMachine.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Tests.TestHelpers;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;

/// <summary>
/// In-memory 65C02 guest machine used by <c>CpuD64</c> partition tests.
/// </summary>
internal sealed class CpuD64GuestMachine : IDisposable
{
    private CpuD64GuestMachine(MainBus bus, PhysicalMemory memory, EventContext context)
    {
        Bus = bus;
        Memory = memory;
        Context = context;
    }

    /// <summary>Gets the guest bus.</summary>
    public MainBus Bus { get; }

    /// <summary>Gets the guest physical memory.</summary>
    public PhysicalMemory Memory { get; }

    /// <summary>Gets the guest event context.</summary>
    public EventContext Context { get; }

    /// <summary>
    /// Creates a guest machine with 64 KB of RAM.
    /// </summary>
    /// <returns>The guest machine.</returns>
    public static CpuD64GuestMachine Create()
    {
        CpuTestBase.SixteenBitRamBus ram = CpuTestBase.CreateSixteenBitRamBus("guest-ram");
        return new CpuD64GuestMachine(ram.Bus, ram.Memory, ram.Context);
    }

    /// <summary>
    /// Writes one guest-memory byte.
    /// </summary>
    /// <param name="address">The guest address.</param>
    /// <param name="value">The byte to write.</param>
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

    /// <inheritdoc />
    public void Dispose()
    {
    }
}