// <copyright file="BusBlockCopy.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using System.Buffers;

using BadMango.Emulator.Core.Interfaces.Cpu;

/// <summary>
/// Copies 512-byte block buffers through the CPU-visible memory banks.
/// </summary>
public static class BusBlockCopy
{
    private const int BlockSize = 512;

    /// <summary>
    /// Writes bytes to CPU-visible memory.
    /// </summary>
    /// <param name="cpu">The CPU used to perform each byte write.</param>
    /// <param name="address">The starting 16-bit address.</param>
    /// <param name="data">The data to write.</param>
    public static void Write(ICpu cpu, ushort address, ReadOnlySpan<byte> data)
    {
        ArgumentNullException.ThrowIfNull(cpu);

        byte[] buffer = ArrayPool<byte>.Shared.Rent(BlockSize);
        try
        {
            int length = Math.Min(data.Length, BlockSize);
            data[..length].CopyTo(buffer);
            ushort current = address;
            for (int index = 0; index < length; index++)
            {
                cpu.Write8(current, buffer[index]);
                current = (ushort)(current + 1);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>
    /// Reads bytes from CPU-visible memory.
    /// </summary>
    /// <param name="cpu">The CPU used to perform each byte read.</param>
    /// <param name="address">The starting 16-bit address.</param>
    /// <param name="data">The destination for the bytes.</param>
    public static void Read(ICpu cpu, ushort address, Span<byte> data)
    {
        ArgumentNullException.ThrowIfNull(cpu);

        byte[] buffer = ArrayPool<byte>.Shared.Rent(BlockSize);
        try
        {
            int length = Math.Min(data.Length, BlockSize);
            ushort current = address;
            for (int index = 0; index < length; index++)
            {
                buffer[index] = cpu.Read8(current);
                current = (ushort)(current + 1);
            }

            buffer.AsSpan(0, length).CopyTo(data);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}