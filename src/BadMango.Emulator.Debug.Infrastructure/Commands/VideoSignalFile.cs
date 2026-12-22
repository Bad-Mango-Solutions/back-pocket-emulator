// <copyright file="VideoSignalFile.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Commands;

using System.Buffers.Binary;

using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Writes the version 1 <c>video signal</c> file: magic <c>BPEVSIG1</c>, a 48-byte header,
/// then the composite or RGB payload.
/// </summary>
public static class VideoSignalFile
{
    /// <summary>
    /// Header size in bytes.
    /// </summary>
    public const int HeaderBytes = 48;

    /// <summary>
    /// Format version written at offset 8.
    /// </summary>
    public const ushort FormatVersion = 1;

    /// <summary>
    /// Kind 1: composite dots and line flags.
    /// </summary>
    public const ushort CompositeKind = 1;

    /// <summary>
    /// Kind 2: RGB BGRA pixels.
    /// </summary>
    public const ushort RgbKind = 2;

    private const int MagicBytes = 8;
    private const int VersionOffset = 8;
    private const int KindOffset = 10;
    private const int HeaderSizeOffset = 12;
    private const int SequenceOffset = 16;
    private const int CycleOffset = 24;
    private const int WidthOffset = 32;
    private const int HeightOffset = 36;
    private const int StrideOffset = 40;
    private const int PayloadSizeOffset = 44;
    private const int BytesPerDotWord = 8;
    private const int BytesPerRgbPixel = 4;
    private const int FlagBytesPerLine = 1;

    private static readonly byte[] Magic = "BPEVSIG1"u8.ToArray();

    /// <summary>
    /// Serializes a composite signal.
    /// </summary>
    /// <param name="signal">The leased composite signal.</param>
    /// <returns>The file bytes.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="signal"/> is <see langword="null"/>.</exception>
    /// <exception cref="NotSupportedException">Thrown when the host is not little-endian.</exception>
    public static byte[] Encode(ICompositeSignal signal)
    {
        ArgumentNullException.ThrowIfNull(signal);
        EnsureLittleEndian();
        int height = signal.Lines;
        int stride = signal.StrideWords;
        int payloadSize = checked(height * ((stride * BytesPerDotWord) + FlagBytesPerLine));
        var file = new byte[HeaderBytes + payloadSize];
        WriteHeader(file, CompositeKind, signal.Sequence, signal.Cycle, signal.DotsPerLine, height, stride, payloadSize);
        ReadOnlySpan<ulong> dots = signal.Dots.Span;
        ReadOnlySpan<ScanlineFlags> flags = signal.LineFlags.Span;
        int offset = HeaderBytes;
        for (int y = 0; y < height; y++)
        {
            int word = y * stride;
            for (int index = 0; index < stride; index++)
            {
                BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(offset, BytesPerDotWord), dots[word + index]);
                offset += BytesPerDotWord;
            }

            file[offset++] = (byte)flags[y];
        }

        return file;
    }

    /// <summary>
    /// Serializes an RGB signal.
    /// </summary>
    /// <param name="signal">The leased RGB signal.</param>
    /// <returns>The file bytes.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="signal"/> is <see langword="null"/>.</exception>
    /// <exception cref="NotSupportedException">Thrown when the host is not little-endian.</exception>
    public static byte[] Encode(IRgbSignal signal)
    {
        ArgumentNullException.ThrowIfNull(signal);
        EnsureLittleEndian();
        int height = signal.Height;
        int stride = signal.Stride;
        int payloadSize = checked(height * stride * BytesPerRgbPixel);
        var file = new byte[HeaderBytes + payloadSize];
        WriteHeader(file, RgbKind, signal.Sequence, signal.Cycle, signal.Width, height, stride, payloadSize);
        ReadOnlySpan<uint> pixels = signal.Pixels.Span;
        int offset = HeaderBytes;
        for (int y = 0; y < height; y++)
        {
            int row = y * stride;
            for (int x = 0; x < stride; x++)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(offset, BytesPerRgbPixel), pixels[row + x]);
                offset += BytesPerRgbPixel;
            }
        }

        return file;
    }

    private static void WriteHeader(
        byte[] file,
        ushort kind,
        ulong sequence,
        ulong cycle,
        int width,
        int height,
        int stride,
        int payloadSize)
    {
        Magic.CopyTo(file.AsSpan(0, MagicBytes));
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(VersionOffset, 2), FormatVersion);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(KindOffset, 2), kind);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(HeaderSizeOffset, 4), HeaderBytes);
        BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(SequenceOffset, 8), sequence);
        BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(CycleOffset, 8), cycle);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(WidthOffset, 4), (uint)width);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(HeightOffset, 4), (uint)height);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(StrideOffset, 4), (uint)stride);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(PayloadSizeOffset, 4), (uint)payloadSize);
    }

    private static void EnsureLittleEndian()
    {
        if (!BitConverter.IsLittleEndian)
        {
            throw new NotSupportedException("video signal files require a little-endian host.");
        }
    }
}