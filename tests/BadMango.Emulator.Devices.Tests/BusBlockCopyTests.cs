// <copyright file="BusBlockCopyTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using BadMango.Emulator.Core.Interfaces.Cpu;

using Moq;

/// <summary>
/// Tests CPU-mediated block-memory copies.
/// </summary>
[TestFixture]
public class BusBlockCopyTests
{
    /// <summary>
    /// Verifies every byte is written through ICpu.Write8.
    /// </summary>
    [Test]
    public void Write_Writes512BytesThroughCpu()
    {
        var cpu = new Mock<ICpu>();
        var written = new Dictionary<Addr, byte>();
        cpu.Setup(c => c.Write8(It.IsAny<Addr>(), It.IsAny<byte>()))
            .Callback<Addr, byte>((address, value) => written[address] = value);
        byte[] source = new byte[512];
        for (int index = 0; index < source.Length; index++)
        {
            source[index] = (byte)index;
        }

        BusBlockCopy.Write(cpu.Object, 0x0800, source);

        Assert.Multiple(() =>
        {
            Assert.That(written.Count, Is.EqualTo(512));
            Assert.That(written[0x0800], Is.EqualTo(0));
            Assert.That(written[0x09FF], Is.EqualTo(0xFF));
            cpu.Verify(c => c.Write8(It.IsAny<Addr>(), It.IsAny<byte>()), Times.Exactly(512));
        });
    }

    /// <summary>
    /// Verifies every byte is read through ICpu.Read8.
    /// </summary>
    [Test]
    public void Read_Reads512BytesThroughCpu()
    {
        var cpu = new Mock<ICpu>();
        byte[] memory = new byte[512];
        for (int index = 0; index < memory.Length; index++)
        {
            memory[index] = (byte)(index ^ 0xA5);
        }

        cpu.Setup(c => c.Read8(It.IsAny<Addr>()))
            .Returns<Addr>(address => memory[address - 0x0800]);
        byte[] destination = new byte[512];

        BusBlockCopy.Read(cpu.Object, 0x0800, destination);

        Assert.Multiple(() =>
        {
            Assert.That(destination, Is.EqualTo(memory));
            cpu.Verify(c => c.Read8(It.IsAny<Addr>()), Times.Exactly(512));
        });
    }

    /// <summary>
    /// Verifies 16-bit addresses wrap at FFFF.
    /// </summary>
    [Test]
    public void Write_AddressWrapping_WrapsAsUshort()
    {
        var cpu = new Mock<ICpu>();
        var addresses = new List<Addr>();
        cpu.Setup(c => c.Write8(It.IsAny<Addr>(), It.IsAny<byte>()))
            .Callback<Addr, byte>((address, _) => addresses.Add(address));

        BusBlockCopy.Write(cpu.Object, 0xFFFE, new byte[512]);

        Assert.Multiple(() =>
        {
            Assert.That(addresses[0], Is.EqualTo(0xFFFE));
            Assert.That(addresses[1], Is.EqualTo(0xFFFF));
            Assert.That(addresses[2], Is.EqualTo(0));
        });
    }
}