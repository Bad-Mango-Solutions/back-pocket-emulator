// <copyright file="BusBlockCopySectorTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using BadMango.Emulator.Core.Interfaces.Cpu;

using Moq;

/// <summary>
/// Tests the 256-byte sector copy on <see cref="BusBlockCopy"/>.
/// </summary>
[TestFixture]
public class BusBlockCopySectorTests
{
    /// <summary>
    /// Verifies a sector is written through <see cref="ICpu.Write8"/>.
    /// </summary>
    [Test]
    public void WriteSector_Writes256BytesThroughCpu()
    {
        var cpu = new Mock<ICpu>();
        var written = new Dictionary<Addr, byte>();
        cpu.Setup(c => c.Write8(It.IsAny<Addr>(), It.IsAny<byte>()))
            .Callback<Addr, byte>((address, value) => written[address] = value);
        byte[] source = new byte[256];
        for (int index = 0; index < source.Length; index++)
        {
            source[index] = (byte)index;
        }

        BusBlockCopy.WriteSector(cpu.Object, 0x0800, source);

        Assert.Multiple(() =>
        {
            Assert.That(written.Count, Is.EqualTo(256));
            Assert.That(written[0x0800], Is.EqualTo(0));
            Assert.That(written[0x08FF], Is.EqualTo(0xFF));
            cpu.Verify(c => c.Write8(It.IsAny<Addr>(), It.IsAny<byte>()), Times.Exactly(256));
        });
    }

    /// <summary>
    /// Verifies a sector is read through <see cref="ICpu.Read8"/>.
    /// </summary>
    [Test]
    public void ReadSector_Reads256BytesThroughCpu()
    {
        var cpu = new Mock<ICpu>();
        cpu.Setup(c => c.Read8(It.IsAny<Addr>()))
            .Returns((Addr address) => (byte)(address - 0x0800));

        byte[] destination = new byte[256];
        BusBlockCopy.ReadSector(cpu.Object, 0x0800, destination);

        Assert.Multiple(() =>
        {
            Assert.That(destination[0], Is.EqualTo(0));
            Assert.That(destination[255], Is.EqualTo(255));
            cpu.Verify(c => c.Read8(It.IsAny<Addr>()), Times.Exactly(256));
        });
    }

    /// <summary>
    /// Verifies a sector copy rejects a 512-byte buffer.
    /// </summary>
    [Test]
    public void WriteSector_BlockLength_ThrowsArgumentException()
    {
        var cpu = new Mock<ICpu>();

        Assert.That(
            () => BusBlockCopy.WriteSector(cpu.Object, 0x0800, new byte[512]),
            Throws.ArgumentException.With.Property("ParamName").EqualTo("data"));
    }
}