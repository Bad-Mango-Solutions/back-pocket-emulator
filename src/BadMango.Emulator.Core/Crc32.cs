// <copyright file="Crc32.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core;

/// <summary>
/// CRC-32/ISO-HDLC used by PNG chunks and the D64 firmware image header.
/// </summary>
public static class Crc32
{
    private const uint Polynomial = 0xEDB88320;
    private const uint Seed = 0xFFFFFFFF;
    private static readonly uint[] Table = CreateTable();

    /// <summary>
    /// Computes CRC-32/ISO-HDLC over <paramref name="data"/>.
    /// </summary>
    /// <param name="data">The bytes to checksum.</param>
    /// <returns>The CRC-32 value.</returns>
    public static uint Compute(ReadOnlySpan<byte> data) => Compute(data, []);

    /// <summary>
    /// Computes CRC-32/ISO-HDLC over <paramref name="first"/> followed by <paramref name="second"/>.
    /// </summary>
    /// <param name="first">The first byte range.</param>
    /// <param name="second">The second byte range.</param>
    /// <returns>The CRC-32 value.</returns>
    public static uint Compute(ReadOnlySpan<byte> first, ReadOnlySpan<byte> second)
    {
        uint crc = Seed;
        crc = Update(crc, first);
        crc = Update(crc, second);
        return crc ^ Seed;
    }

    private static uint Update(uint crc, ReadOnlySpan<byte> data)
    {
        for (int i = 0; i < data.Length; i++)
        {
            crc = Table[(crc ^ data[i]) & 0xFF] ^ (crc >> 8);
        }

        return crc;
    }

    private static uint[] CreateTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            uint crc = i;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? Polynomial ^ (crc >> 1) : crc >> 1;
            }

            table[i] = crc;
        }

        return table;
    }
}