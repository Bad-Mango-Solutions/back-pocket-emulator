// <copyright file="PngWriter.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

using System.Buffers.Binary;
using System.IO.Compression;

/// <summary>
/// Writes an 8-bit RGBA PNG from BGRA8888 pixels.
/// </summary>
/// <remarks>
/// <para>
/// Each pixel is an <c>0xAARRGGBB</c> word, the framebuffer layout. On a little-endian
/// host those words occupy memory as B, G, R, A. The file stores R, G, B, A with filter
/// None and a zlib-compressed image. Padding past <c>width</c> is not encoded.
/// </para>
/// <para>
/// The encoder uses <see cref="ZLibStream"/> and has no Avalonia types. Frame goldens and
/// the later screenshot command share it.
/// </para>
/// </remarks>
public static class PngWriter
{
    private const int BitDepth = 8;
    private const int ColorTypeRgba = 6;
    private const int BytesPerPixel = 4;
    private const uint CrcSeed = 0xFFFFFFFFu;

    private static readonly byte[] SignatureBytes =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
    ];

    private static readonly uint[] CrcTable = BuildCrcTable();

    /// <summary>
    /// Encodes a tightly packed frame.
    /// </summary>
    /// <param name="pixels">The BGRA8888 pixels, <paramref name="width"/> of them per row.</param>
    /// <param name="width">The number of pixels in one row.</param>
    /// <param name="height">The number of rows.</param>
    /// <returns>A PNG file.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="width"/> or <paramref name="height"/> is negative.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="pixels"/> is shorter than the frame.</exception>
    public static byte[] Encode(ReadOnlySpan<uint> pixels, int width, int height) =>
        Encode(pixels, width, height, width);

    /// <summary>
    /// Encodes a frame whose rows are separated by <paramref name="stride"/> pixels.
    /// </summary>
    /// <param name="pixels">The BGRA8888 pixels.</param>
    /// <param name="width">The number of pixels in one row that are encoded.</param>
    /// <param name="height">The number of rows.</param>
    /// <param name="stride">The number of pixels from one row to the next. Pixels past <paramref name="width"/> are skipped.</param>
    /// <returns>A PNG file.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when a size is negative or <paramref name="stride"/> is shorter than <paramref name="width"/>.
    /// </exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="pixels"/> is shorter than stride times height.</exception>
    public static byte[] Encode(ReadOnlySpan<uint> pixels, int width, int height, int stride)
    {
        using var output = new MemoryStream();
        Write(output, pixels, width, height, stride);
        return output.ToArray();
    }

    /// <summary>
    /// Writes a PNG to <paramref name="destination"/>.
    /// </summary>
    /// <param name="destination">The stream that receives the file. It is left open.</param>
    /// <param name="pixels">The BGRA8888 pixels.</param>
    /// <param name="width">The number of pixels in one row that are encoded.</param>
    /// <param name="height">The number of rows.</param>
    /// <param name="stride">The number of pixels from one row to the next.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="destination"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when a size is negative or <paramref name="stride"/> is shorter than <paramref name="width"/>.
    /// </exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="pixels"/> is shorter than stride times height.</exception>
    public static void Write(Stream destination, ReadOnlySpan<uint> pixels, int width, int height, int stride)
    {
        ArgumentNullException.ThrowIfNull(destination);
        Validate(pixels, width, height, stride);
        destination.Write(SignatureBytes);
        Span<byte> ihdr = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr[4..], height);
        ihdr[8] = BitDepth;
        ihdr[9] = ColorTypeRgba;
        WriteChunk(destination, "IHDR"u8, ihdr);
        WriteChunk(destination, "IDAT"u8, CompressRows(pixels, width, height, stride));
        WriteChunk(destination, "IEND"u8, ReadOnlySpan<byte>.Empty);
    }

    private static void Validate(ReadOnlySpan<uint> pixels, int width, int height, int stride)
    {
        if (width < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "Width must be non-negative.");
        }

        if (height < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(height), "Height must be non-negative.");
        }

        if (stride < width)
        {
            throw new ArgumentOutOfRangeException(nameof(stride), "Stride must be at least the width.");
        }

        long required = (long)stride * height;
        if (pixels.Length < required)
        {
            throw new ArgumentException(
                $"Pixel length {pixels.Length} is shorter than stride {stride} times height {height}.",
                nameof(pixels));
        }
    }

    private static byte[] CompressRows(ReadOnlySpan<uint> pixels, int width, int height, int stride)
    {
        int rowBytes = checked(1 + (width * BytesPerPixel));
        byte[] row = new byte[rowBytes];
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            for (int y = 0; y < height; y++)
            {
                int source = y * stride;
                int dest = 1;
                for (int x = 0; x < width; x++)
                {
                    uint pixel = pixels[source + x];
                    row[dest++] = (byte)(pixel >> 16);
                    row[dest++] = (byte)(pixel >> 8);
                    row[dest++] = (byte)pixel;
                    row[dest++] = (byte)(pixel >> 24);
                }

                zlib.Write(row);
            }
        }

        return compressed.ToArray();
    }

    private static void WriteChunk(Stream destination, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> header = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(header, data.Length);
        destination.Write(header);
        destination.Write(type);
        destination.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(header, Crc32(type, data));
        destination.Write(header);
    }

    private static uint Crc32(ReadOnlySpan<byte> first, ReadOnlySpan<byte> second)
    {
        uint crc = CrcSeed;
        crc = UpdateCrc(crc, first);
        crc = UpdateCrc(crc, second);
        return crc ^ CrcSeed;
    }

    private static uint UpdateCrc(uint crc, ReadOnlySpan<byte> data)
    {
        for (int i = 0; i < data.Length; i++)
        {
            crc = CrcTable[(crc ^ data[i]) & byte.MaxValue] ^ (crc >> 8);
        }

        return crc;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint entry = 0; entry < table.Length; entry++)
        {
            uint crc = entry;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1u) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
            }

            table[entry] = crc;
        }

        return table;
    }
}