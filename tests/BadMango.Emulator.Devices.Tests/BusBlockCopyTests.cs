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

    /// <summary>
    /// Verifies that block copies require exactly 512 bytes.
    /// </summary>
    [Test]
    public void Write_InvalidLength_ThrowsArgumentException()
    {
        var cpu = new Mock<ICpu>();

        Assert.That(
            () => BusBlockCopy.Write(cpu.Object, 0x0800, new byte[511]),
            Throws.ArgumentException.With.Property("ParamName").EqualTo("data"));
    }

    /// <summary>
    /// Verifies that block copies require exactly 512 bytes for reads.
    /// </summary>
    [Test]
    public void Read_InvalidLength_ThrowsArgumentException()
    {
        var cpu = new Mock<ICpu>();

        Assert.That(
            () => BusBlockCopy.Read(cpu.Object, 0x0800, new byte[511]),
            Throws.ArgumentException.With.Property("ParamName").EqualTo("data"));
    }

    /// <summary>
    /// Verifies writes and reads target main memory at $0800 when auxiliary write/read are disabled.
    /// </summary>
    [Test]
    public void WriteAndRead_MainMemory0800_DoesNotChangeAuxiliaryMemory()
    {
        var bankMemory = new BankAwareMemory();
        bankMemory.FillAuxiliary0800(0xCC);
        byte[] source = CreatePattern(0);

        BusBlockCopy.Write(bankMemory.Cpu.Object, 0x0800, source);
        byte[] destination = new byte[512];
        BusBlockCopy.Read(bankMemory.Cpu.Object, 0x0800, destination);

        Assert.Multiple(() =>
        {
            Assert.That(destination, Is.EqualTo(source));
            Assert.That(bankMemory.GetMain0800(), Is.EqualTo(source));
            Assert.That(bankMemory.GetAuxiliary0800(), Is.All.EqualTo(0xCC));
        });
    }

    /// <summary>
    /// Verifies writes and reads target auxiliary memory at $0800 when auxiliary write/read are enabled.
    /// </summary>
    [Test]
    public void WriteAndRead_AuxiliaryMemory0800_DoesNotChangeMainMemory()
    {
        var bankMemory = new BankAwareMemory();
        bankMemory.AuxiliaryReadEnabled = true;
        bankMemory.AuxiliaryWriteEnabled = true;
        bankMemory.FillMain0800(0x33);
        byte[] source = CreatePattern(0x40);

        BusBlockCopy.Write(bankMemory.Cpu.Object, 0x0800, source);
        byte[] destination = new byte[512];
        BusBlockCopy.Read(bankMemory.Cpu.Object, 0x0800, destination);

        Assert.Multiple(() =>
        {
            Assert.That(destination, Is.EqualTo(source));
            Assert.That(bankMemory.GetAuxiliary0800(), Is.EqualTo(source));
            Assert.That(bankMemory.GetMain0800(), Is.All.EqualTo(0x33));
        });
    }

    /// <summary>
    /// Verifies writes and reads target language-card RAM at $D000 when RAM write/read are enabled.
    /// </summary>
    [Test]
    public void WriteAndRead_LanguageCardRamD000_DoesNotChangeMainMemory()
    {
        var bankMemory = new BankAwareMemory();
        bankMemory.LanguageCardReadEnabled = true;
        bankMemory.LanguageCardWriteEnabled = true;
        bankMemory.FillMainD000(0x66);
        byte[] source = CreatePattern(0x80);

        BusBlockCopy.Write(bankMemory.Cpu.Object, 0xD000, source);
        byte[] destination = new byte[512];
        BusBlockCopy.Read(bankMemory.Cpu.Object, 0xD000, destination);

        Assert.Multiple(() =>
        {
            Assert.That(destination, Is.EqualTo(source));
            Assert.That(bankMemory.GetLanguageCardD000(), Is.EqualTo(source));
            Assert.That(bankMemory.GetMainD000(), Is.All.EqualTo(0x66));
        });
    }

    private static byte[] CreatePattern(byte seed)
    {
        byte[] pattern = new byte[512];
        for (int index = 0; index < pattern.Length; index++)
        {
            pattern[index] = (byte)(seed + index);
        }

        return pattern;
    }

    private sealed class BankAwareMemory
    {
        private readonly byte[] mainMemory = new byte[0x10000];
        private readonly byte[] auxiliaryMemory = new byte[0x10000];
        private readonly byte[] languageCardMemory = new byte[0x10000];

        public BankAwareMemory()
        {
            Cpu.Setup(c => c.Write8(It.IsAny<Addr>(), It.IsAny<byte>()))
                .Callback<Addr, byte>(Write8);
            Cpu.Setup(c => c.Read8(It.IsAny<Addr>()))
                .Returns<Addr>(Read8);
        }

        public Mock<ICpu> Cpu { get; } = new();

        public bool AuxiliaryReadEnabled { get; set; }

        public bool AuxiliaryWriteEnabled { get; set; }

        public bool LanguageCardReadEnabled { get; set; }

        public bool LanguageCardWriteEnabled { get; set; }

        public void FillMain0800(byte value) => Fill(mainMemory, 0x0800, value);

        public void FillAuxiliary0800(byte value) => Fill(auxiliaryMemory, 0x0800, value);

        public void FillMainD000(byte value) => Fill(mainMemory, 0xD000, value);

        public byte[] GetMain0800() => mainMemory.AsSpan(0x0800, 512).ToArray();

        public byte[] GetAuxiliary0800() => auxiliaryMemory.AsSpan(0x0800, 512).ToArray();

        public byte[] GetMainD000() => mainMemory.AsSpan(0xD000, 512).ToArray();

        public byte[] GetLanguageCardD000() => languageCardMemory.AsSpan(0xD000, 512).ToArray();

        private static void Fill(byte[] memory, int address, byte value)
        {
            memory.AsSpan(address, 512).Fill(value);
        }

        private void Write8(Addr address, byte value)
        {
            int offset = (int)address;
            if (address is >= 0x0200 and <= 0xBFFF && AuxiliaryWriteEnabled)
            {
                auxiliaryMemory[offset] = value;
            }
            else if (address is >= 0xD000 && address <= 0xFFFF && LanguageCardWriteEnabled)
            {
                languageCardMemory[offset] = value;
            }
            else
            {
                mainMemory[offset] = value;
            }
        }

        private byte Read8(Addr address)
        {
            int offset = (int)address;
            if (address is >= 0x0200 and <= 0xBFFF && AuxiliaryReadEnabled)
            {
                return auxiliaryMemory[offset];
            }

            if (address is >= 0xD000 && address <= 0xFFFF && LanguageCardReadEnabled)
            {
                return languageCardMemory[offset];
            }

            return mainMemory[offset];
        }
    }
}