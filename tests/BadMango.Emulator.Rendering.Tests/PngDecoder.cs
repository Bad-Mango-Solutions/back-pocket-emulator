// <copyright file="PngDecoder.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering.Tests;

using System.Buffers.Binary;
using System.IO.Compression;

/// <summary>
/// Decodes the 8-bit RGB and RGBA PNGs this slice writes, and checks the signature, header, and CRCs.
/// </summary>
internal static class PngDecoder
{
    private static readonly byte[] Signature =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
    ];

    private static readonly uint[] CrcTable = BuildCrcTable();

    /// <summary>
    /// Decodes a PNG.
    /// </summary>
    /// <param name="png">The file bytes.</param>
    /// <returns>The header fields and the tightly packed <c>0xAARRGGBB</c> pixels.</returns>
    /// <exception cref="InvalidDataException">Thrown when the signature, header, filter, or a CRC is wrong.</exception>
    internal static DecodedPng Decode(ReadOnlySpan<byte> png)
    {
        if (png.Length < Signature.Length || !png[..Signature.Length].SequenceEqual(Signature))
        {
            throw new InvalidDataException("PNG signature is missing.");
        }

        int width = 0;
        int height = 0;
        byte bitDepth = 0;
        byte colorType = 0;
        bool sawHeader = false;
        bool sawEnd = false;
        using var idat = new MemoryStream();
        int offset = Signature.Length;
        while (offset < png.Length)
        {
            if (sawEnd)
            {
                throw new InvalidDataException("PNG data follows IEND.");
            }

            if (png.Length - offset < 12)
            {
                throw new InvalidDataException("PNG chunk is truncated.");
            }

            int length = BinaryPrimitives.ReadInt32BigEndian(png[offset..]);
            if (length < 0 || png.Length - (offset + 12) < length)
            {
                throw new InvalidDataException("PNG chunk length is out of range.");
            }

            ReadOnlySpan<byte> type = png.Slice(offset + 4, 4);
            ReadOnlySpan<byte> data = png.Slice(offset + 8, length);
            uint stored = BinaryPrimitives.ReadUInt32BigEndian(png[(offset + 8 + length)..]);
            uint computed = Crc32(png.Slice(offset + 4, 4 + length));
            if (stored != computed)
            {
                throw new InvalidDataException("PNG chunk CRC mismatch.");
            }

            if (!sawHeader)
            {
                if (!type.SequenceEqual("IHDR"u8) || length != 13)
                {
                    throw new InvalidDataException("PNG IHDR is missing.");
                }

                width = BinaryPrimitives.ReadInt32BigEndian(data);
                height = BinaryPrimitives.ReadInt32BigEndian(data[4..]);
                bitDepth = data[8];
                colorType = data[9];
                if (width < 0 || height < 0 || bitDepth != 8 || data[10] != 0 || data[11] != 0 || data[12] != 0)
                {
                    throw new InvalidDataException("PNG IHDR is not an 8-bit non-interlaced image.");
                }

                if (colorType is not (2 or 6))
                {
                    throw new InvalidDataException("PNG color type is not 8-bit RGB or RGBA.");
                }

                sawHeader = true;
            }
            else if (type.SequenceEqual("IDAT"u8))
            {
                idat.Write(data);
            }
            else if (type.SequenceEqual("IEND"u8))
            {
                if (length != 0)
                {
                    throw new InvalidDataException("PNG IEND is not empty.");
                }

                sawEnd = true;
            }
            else if ((type[0] & 0x20) == 0)
            {
                throw new InvalidDataException("PNG contains an unsupported critical chunk.");
            }

            offset += 12 + length;
        }

        if (!sawHeader || !sawEnd)
        {
            throw new InvalidDataException("PNG is missing IHDR or IEND.");
        }

        uint[] pixels = Unfilter(Inflate(idat.ToArray()), width, height, colorType == 6 ? 4 : 3);
        return new DecodedPng(width, height, bitDepth, colorType, pixels);
    }

    /// <summary>
    /// Computes the PNG CRC of <paramref name="data"/>.
    /// </summary>
    /// <param name="data">The bytes to hash.</param>
    /// <returns>The ISO-HDLC CRC used by PNG.</returns>
    internal static uint Crc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFFu;
        for (int i = 0; i < data.Length; i++)
        {
            crc = CrcTable[(crc ^ data[i]) & byte.MaxValue] ^ (crc >> 8);
        }

        return crc ^ 0xFFFFFFFFu;
    }

    private static byte[] Inflate(byte[] idat)
    {
        using var source = new MemoryStream(idat);
        using var zlib = new ZLibStream(source, CompressionMode.Decompress);
        using var raw = new MemoryStream();
        zlib.CopyTo(raw);
        return raw.ToArray();
    }

    private static uint[] Unfilter(byte[] raw, int width, int height, int bytesPerPixel)
    {
        int rowBytes = checked(1 + (width * bytesPerPixel));
        if (raw.Length != checked(rowBytes * height))
        {
            throw new InvalidDataException("PNG image data length does not match the header.");
        }

        var pixels = new uint[checked(width * height)];
        for (int y = 0; y < height; y++)
        {
            int row = y * rowBytes;
            if (raw[row] != 0)
            {
                throw new InvalidDataException("PNG filter is not None.");
            }

            int source = row + 1;
            int dest = y * width;
            for (int x = 0; x < width; x++)
            {
                byte red = raw[source++];
                byte green = raw[source++];
                byte blue = raw[source++];
                byte alpha = bytesPerPixel == 4 ? raw[source++] : (byte)0xFF;
                pixels[dest + x] = (uint)((alpha << 24) | (red << 16) | (green << 8) | blue);
            }
        }

        return pixels;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint entry = 0; entry < table.Length; entry++)
        {
            uint crc = entry;
            for (int bit = 0; bit < 8; bit++)
            {
                uint mixed = (crc & 1u) != 0 ? 0xEDB88320u : 0u;
                crc = mixed ^ (crc >> 1);
            }

            table[entry] = crc;
        }

        return table;
    }

    /// <summary>
    /// One decoded PNG.
    /// </summary>
    /// <param name="Width">The IHDR width.</param>
    /// <param name="Height">The IHDR height.</param>
    /// <param name="BitDepth">The IHDR bit depth.</param>
    /// <param name="ColorType">The IHDR color type.</param>
    /// <param name="Pixels">The tightly packed <c>0xAARRGGBB</c> pixels.</param>
    internal readonly record struct DecodedPng(int Width, int Height, byte BitDepth, byte ColorType, uint[] Pixels);
}