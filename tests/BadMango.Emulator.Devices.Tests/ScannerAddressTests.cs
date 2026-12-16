// <copyright file="ScannerAddressTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Devices.Interfaces;

using Moq;

/// <summary>
/// Tests scanner-address computation and floating-bus reads.
/// </summary>
[TestFixture]
public sealed class ScannerAddressTests
{
    /// <summary>
    /// Verifies known scanner-address literals across display modes and blanking regions.
    /// </summary>
    /// <param name="vertical">Vertical line counter.</param>
    /// <param name="horizontal">Horizontal cycle within the line.</param>
    /// <param name="text">Whether text mode is on.</param>
    /// <param name="hires">Whether hi-res mode is on.</param>
    /// <param name="page2">Whether page 2 is selected.</param>
    /// <param name="mixed">Whether mixed mode is on.</param>
    /// <param name="expected">Expected scanner address.</param>
    [TestCase(0, 0, true, false, false, false, 0x1468)]
    [TestCase(0, 24, true, false, false, false, 0x147F)]
    [TestCase(0, 25, true, false, false, false, 0x0400)]
    [TestCase(0, 64, true, false, false, false, 0x0427)]
    [TestCase(8, 25, true, false, false, false, 0x0480)]
    [TestCase(64, 25, true, false, false, false, 0x0428)]
    [TestCase(0, 25, true, false, true, false, 0x0800)]
    [TestCase(0, 25, false, true, false, false, 0x2000)]
    [TestCase(0, 25, false, true, true, false, 0x4000)]
    [TestCase(191, 64, false, true, true, true, 0x0BF7)]
    public void Compute_KnownModesAndPositions_ReturnsExpectedAddress(
        int vertical,
        int horizontal,
        bool text,
        bool hires,
        bool page2,
        bool mixed,
        int expected)
    {
        DisplaySwitchState switches = DisplaySwitchState.Default
            .With(DisplaySwitch.Text, text)
            .With(DisplaySwitch.HiRes, hires)
            .With(DisplaySwitch.Page2, page2)
            .With(DisplaySwitch.Mixed, mixed);

        ushort address = ScannerAddress.Compute(vertical, horizontal, switches);

        Assert.That(address, Is.EqualTo((ushort)expected));
    }

    /// <summary>
    /// Verifies floating-bus reads return the byte at the scanner-computed address.
    /// </summary>
    [Test]
    public void FloatingBusRead_UsesComputedAddress()
    {
        var ram = new byte[65536];
        for (int i = 0; i < ram.Length; i++)
        {
            ram[i] = (byte)(i ^ 0x5A);
        }

        var scheduler = new Mock<IScheduler>();
        scheduler.SetupGet(s => s.Now).Returns(0ul);

        var context = new Mock<IEventContext>();
        context.SetupGet(c => c.Scheduler).Returns(scheduler.Object);
        context.SetupGet(c => c.Bus).Returns(Mock.Of<IMemoryBus>());
        context.Setup(c => c.GetComponent<IMainMemoryProvider>()).Returns(new FakeMainMemoryProvider(ram));

        var video = new VideoDevice();
        video.Initialize(context.Object);

        const ulong cycle = 25ul;
        ushort address = ScannerAddress.Compute(0, 25, DisplaySwitchState.Default);
        byte value = video.ReadFloatingBus(cycle);

        Assert.That(value, Is.EqualTo(ram[address]));
    }

    private sealed class FakeMainMemoryProvider(byte[] memory) : IMainMemoryProvider
    {
        public ReadOnlyMemory<byte> MainRam => memory;

        public byte ReadMainRam(ushort address) => memory[address];
    }
}