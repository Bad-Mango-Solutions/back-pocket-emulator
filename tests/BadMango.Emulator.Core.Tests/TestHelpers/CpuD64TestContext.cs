// <copyright file="CpuD64TestContext.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Tests.TestHelpers;

using System.Buffers.Binary;

using BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Shared fixture for <see cref="CpuD64"/> stories. Loads an in-memory firmware payload and resets the CPU.
/// </summary>
internal sealed class CpuD64TestContext : IDisposable
{
    /// <summary>Address of the first firmware instruction in the default payload.</summary>
    public const ulong CodeAddress = 0x1040;

    /// <summary>Start of writable test data.</summary>
    public const ulong DataAddress = 0xCA000;

    private static readonly ulong[] DefaultVectors =
    [
        0x1040,
        0x3100,
        0x3200,
        0x3300,
        0x3400,
        0x3500,
        0x3600,
        0x3700,
    ];

    /// <summary>
    /// Initializes a new instance of the <see cref="CpuD64TestContext"/> class.
    /// </summary>
    /// <param name="code">Instruction bytes placed at <see cref="CodeAddress"/>.</param>
    public CpuD64TestContext(ReadOnlySpan<byte> code)
        : this(new CpuD64(new D64FirmwareMemory()), code)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="CpuD64TestContext"/> class.
    /// </summary>
    /// <param name="cpu">The CPU to reset after loading firmware.</param>
    /// <param name="memory">The firmware memory owned by <paramref name="cpu"/>.</param>
    /// <param name="code">Instruction bytes placed at <see cref="CodeAddress"/>.</param>
    public CpuD64TestContext(CpuD64 cpu, D64FirmwareMemory memory, ReadOnlySpan<byte> code)
    {
        ArgumentNullException.ThrowIfNull(cpu);
        ArgumentNullException.ThrowIfNull(memory);
        Memory = memory;
        Cpu = cpu;
        byte[] payload = BuildPayload(code);
        Memory.Load(payload);
        Cpu.Reset();
        BootRootTicks = Cpu.RootTicks;
    }

    private CpuD64TestContext(CpuD64 cpu, ReadOnlySpan<byte> code)
        : this(cpu, cpu.Memory, code)
    {
    }

    /// <summary>Gets the firmware memory.</summary>
    public D64FirmwareMemory Memory { get; }

    /// <summary>Gets the CPU.</summary>
    public CpuD64 Cpu { get; }

    /// <summary>Gets the root-tick count immediately after the fixture reset.</summary>
    public ulong BootRootTicks { get; }

    /// <summary>
    /// Encodes a first opcode unit.
    /// </summary>
    /// <param name="opcode">The opcode.</param>
    /// <param name="form">The form.</param>
    /// <param name="rd">The <c>Rd</c> field.</param>
    /// <param name="rs">The <c>Rs</c> field.</param>
    /// <returns>The little-endian first unit as two bytes.</returns>
    public static byte[] FirstUnit(int opcode, int form, int rd, int rs)
    {
        ushort unit = (ushort)((opcode << 10) | (form << 8) | (rd << 4) | rs);
        var bytes = new byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, unit);
        return bytes;
    }

    /// <summary>
    /// Concatenates instruction fragments.
    /// </summary>
    /// <param name="parts">The fragments.</param>
    /// <returns>The concatenated bytes.</returns>
    public static byte[] Concat(params byte[][] parts)
    {
        int length = 0;
        foreach (byte[] part in parts)
        {
            length += part.Length;
        }

        var result = new byte[length];
        int offset = 0;
        foreach (byte[] part in parts)
        {
            part.CopyTo(result, offset);
            offset += part.Length;
        }

        return result;
    }

    /// <summary>
    /// Encodes a 32-bit little-endian payload.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>Four bytes.</returns>
    public static byte[] Imm32(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        return bytes;
    }

    /// <summary>
    /// Encodes a 64-bit little-endian payload.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>Eight bytes.</returns>
    public static byte[] Imm64(ulong value)
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, value);
        return bytes;
    }

    /// <summary>
    /// Builds a form-0 instruction.
    /// </summary>
    /// <param name="opcode">The opcode.</param>
    /// <param name="rd">The <c>Rd</c> field.</param>
    /// <param name="rs">The <c>Rs</c> field.</param>
    /// <returns>The instruction bytes.</returns>
    public static byte[] Form0(int opcode, int rd = 0, int rs = 0) => FirstUnit(opcode, 0, rd, rs);

    /// <summary>
    /// Builds a form-1 instruction with a 32-bit payload.
    /// </summary>
    /// <param name="opcode">The opcode.</param>
    /// <param name="rd">The <c>Rd</c> field.</param>
    /// <param name="rs">The <c>Rs</c> field.</param>
    /// <param name="payload">The payload.</param>
    /// <returns>The instruction bytes.</returns>
    public static byte[] Form1(int opcode, int rd, int rs, uint payload) =>
        Concat(FirstUnit(opcode, 1, rd, rs), Imm32(payload));

    /// <summary>
    /// Builds a form-2 instruction with a 64-bit payload.
    /// </summary>
    /// <param name="opcode">The opcode.</param>
    /// <param name="rd">The <c>Rd</c> field.</param>
    /// <param name="payload">The payload.</param>
    /// <returns>The instruction bytes.</returns>
    public static byte[] Form2(int opcode, int rd, ulong payload) =>
        Concat(FirstUnit(opcode, 2, rd, 0), Imm64(payload));

    /// <summary>
    /// Reads an 8-byte little-endian firmware value through the debugger peek path.
    /// </summary>
    /// <param name="address">The address.</param>
    /// <returns>The value.</returns>
    public ulong Peek64(ulong address)
    {
        Span<byte> buffer = stackalloc byte[8];
        Assert.That(Memory.DebugPeek(address, buffer), Is.True);
        return BinaryPrimitives.ReadUInt64LittleEndian(buffer);
    }

    /// <summary>
    /// Writes bytes through the debugger poke path.
    /// </summary>
    /// <param name="address">The address.</param>
    /// <param name="data">The bytes to write.</param>
    public void Poke(ulong address, ReadOnlySpan<byte> data) =>
        Assert.That(Memory.DebugPoke(address, data), Is.True);

    /// <summary>
    /// Writes an 8-byte little-endian value through the debugger poke path.
    /// </summary>
    /// <param name="address">The address.</param>
    /// <param name="value">The value.</param>
    public void Poke64(ulong address, ulong value)
    {
        Span<byte> buffer = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(buffer, value);
        Poke(address, buffer);
    }

    /// <summary>
    /// Reads one firmware byte through the debugger peek path.
    /// </summary>
    /// <param name="address">The address.</param>
    /// <returns>The byte.</returns>
    public byte Peek8(ulong address)
    {
        Span<byte> buffer = stackalloc byte[1];
        Assert.That(Memory.DebugPeek(address, buffer), Is.True);
        return buffer[0];
    }

    /// <inheritdoc />
    public void Dispose() => Cpu.Dispose();

    private static byte[] BuildPayload(ReadOnlySpan<byte> code)
    {
        int payloadLength = Math.Max(D64Constants.MinimumPayloadLength, 0x40 + Math.Max(code.Length, 0x2700));
        var payload = new byte[payloadLength];
        for (int i = 0; i < DefaultVectors.Length; i++)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(payload.AsSpan(i * 8, 8), DefaultVectors[i]);
        }

        code.CopyTo(payload.AsSpan(0x40));
        return payload;
    }
}