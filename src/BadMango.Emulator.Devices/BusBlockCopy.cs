// <copyright file="BusBlockCopy.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using BadMango.Emulator.Core.Interfaces.Cpu;

/// <summary>
/// Copies sector and block buffers through the CPU-visible memory banks.
/// </summary>
public static class BusBlockCopy
{
    private const int SectorSize = 256;
    private const int BlockSize = 512;

    /// <summary>
    /// Writes a 512-byte block to CPU-visible memory.
    /// </summary>
    /// <param name="cpu">The CPU used to perform each byte write.</param>
    /// <param name="address">The starting 16-bit address.</param>
    /// <param name="data">The block to write.</param>
    public static void Write(ICpu cpu, ushort address, ReadOnlySpan<byte> data)
    {
        ArgumentNullException.ThrowIfNull(cpu);
        if (data.Length != BlockSize)
        {
            throw new ArgumentException("A block copy must contain exactly 512 bytes.", nameof(data));
        }

        WriteBytes(cpu, address, data);
    }

    /// <summary>
    /// Writes a 256-byte sector to CPU-visible memory.
    /// </summary>
    /// <param name="cpu">The CPU used to perform each byte write.</param>
    /// <param name="address">The starting 16-bit address.</param>
    /// <param name="data">The sector to write.</param>
    public static void WriteSector(ICpu cpu, ushort address, ReadOnlySpan<byte> data)
    {
        ArgumentNullException.ThrowIfNull(cpu);
        if (data.Length != SectorSize)
        {
            throw new ArgumentException("A sector copy must contain exactly 256 bytes.", nameof(data));
        }

        WriteBytes(cpu, address, data);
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
        if (data.Length != BlockSize)
        {
            throw new ArgumentException("A block copy must contain exactly 512 bytes.", nameof(data));
        }

        ushort current = address;
        for (int index = 0; index < data.Length; index++)
        {
            data[index] = cpu.Read8(current);
            current = (ushort)(current + 1);
        }
    }

    /// <summary>
    /// Reads a 256-byte sector from CPU-visible memory.
    /// </summary>
    /// <param name="cpu">The CPU used to perform each byte read.</param>
    /// <param name="address">The starting 16-bit address.</param>
    /// <param name="data">The destination for the sector bytes.</param>
    public static void ReadSector(ICpu cpu, ushort address, Span<byte> data)
    {
        ArgumentNullException.ThrowIfNull(cpu);
        if (data.Length != SectorSize)
        {
            throw new ArgumentException("A sector copy must contain exactly 256 bytes.", nameof(data));
        }

        ushort current = address;
        for (int index = 0; index < data.Length; index++)
        {
            data[index] = cpu.Read8(current);
            current = (ushort)(current + 1);
        }
    }

    private static void WriteBytes(ICpu cpu, ushort address, ReadOnlySpan<byte> data)
    {
        ushort current = address;
        for (int index = 0; index < data.Length; index++)
        {
            cpu.Write8(current, data[index]);
            current = (ushort)(current + 1);
        }
    }
}