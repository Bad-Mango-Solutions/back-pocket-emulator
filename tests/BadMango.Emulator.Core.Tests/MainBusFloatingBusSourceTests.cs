// <copyright file="MainBusFloatingBusSourceTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Bus.Tests;

using BadMango.Emulator.Bus.Interfaces;

/// <summary>
/// Tests floating-bus source routing on unmapped main-bus reads.
/// </summary>
[TestFixture]
public sealed class MainBusFloatingBusSourceTests
{
    /// <summary>
    /// Verifies unmapped reads use the configured floating-bus source.
    /// </summary>
    [Test]
    public void Read8_Unmapped_WithFloatingBusSource_UsesSourceByte()
    {
        var bus = new MainBus();
        bus.SetFloatingBusSource(new StubFloatingBusSource(0x3C));

        var access = new BusAccess(
            Address: 0xC123,
            Value: 0,
            WidthBits: 8,
            Mode: BusAccessMode.Atomic,
            EmulationFlag: true,
            Intent: AccessIntent.DataRead,
            SourceId: 0,
            Cycle: 42,
            Flags: AccessFlags.None);

        byte value = bus.Read8(access);

        Assert.That(value, Is.EqualTo(0x3C));
    }

    private sealed class StubFloatingBusSource(byte value) : IFloatingBusSource
    {
        public byte ReadFloatingBus(ulong cycle) => value;
    }
}