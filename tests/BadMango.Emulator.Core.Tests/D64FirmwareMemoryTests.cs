// <copyright file="D64FirmwareMemoryTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Tests;

using System.Reflection;

using BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Firmware-memory copy and debugger peek coverage after removing the unused public reader.
/// </summary>
[TestFixture]
public sealed class D64FirmwareMemoryTests
{
    /// <summary>
    /// The unused public <c>TryReadBytes</c> reader is gone.
    /// </summary>
    [Test]
    public void TryReadBytes_IsNotDeclared()
    {
        Assert.That(
            typeof(D64FirmwareMemory).GetMethod(
                "TryReadBytes",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic),
            Is.Null);
    }

    /// <summary>
    /// <c>TryCopyOut</c> and <c>DebugPeek</c> still copy firmware bytes and reject a range outside the region.
    /// </summary>
    [Test]
    public void TryCopyOut_AndDebugPeek_CopyLoadedBytesAndRejectOutOfRange()
    {
        var memory = new D64FirmwareMemory();
        byte[] payload = new byte[64];
        payload[0] = 0x40;
        payload[1] = 0x10;
        payload[63] = 0x5A;
        memory.Load(payload);

        Span<byte> copied = stackalloc byte[2];
        Span<byte> peeked = stackalloc byte[2];
        Span<byte> last = stackalloc byte[1];
        Assert.That(memory.TryCopyOut(0x1000, copied), Is.True);
        Assert.That(memory.DebugPeek(0x1000, peeked), Is.True);
        Assert.That(memory.TryCopyOut(0x103F, last), Is.True);
        byte copied0 = copied[0];
        byte copied1 = copied[1];
        byte peeked0 = peeked[0];
        byte peeked1 = peeked[1];
        byte lastByte = last[0];

        Span<byte> outside = stackalloc byte[2];
        bool copyOutside = memory.TryCopyOut(0x100000, outside);
        bool peekOutside = memory.DebugPeek(0x100000, outside);
        bool copyEmpty = memory.TryCopyOut(0x1000, Span<byte>.Empty);
        Assert.Multiple(() =>
        {
            Assert.That(copied0, Is.EqualTo(0x40));
            Assert.That(copied1, Is.EqualTo(0x10));
            Assert.That(peeked0, Is.EqualTo(0x40));
            Assert.That(peeked1, Is.EqualTo(0x10));
            Assert.That(lastByte, Is.EqualTo(0x5A));
            Assert.That(copyOutside, Is.False);
            Assert.That(peekOutside, Is.False);
            Assert.That(copyEmpty, Is.True);
        });
    }
}