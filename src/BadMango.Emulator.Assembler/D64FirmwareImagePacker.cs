// <copyright file="D64FirmwareImagePacker.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Assembler;

using System.Buffers.Binary;
using System.Text;

using BadMango.Emulator.Core;
using BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Packs a D64 firmware payload into the 64-byte header plus payload image.
/// </summary>
public static class D64FirmwareImagePacker
{
    /// <summary>ASCII magic written at header offset 0.</summary>
    public const string Magic = D64Constants.FirmwareImageMagic;

    /// <summary>
    /// Packs <paramref name="payload"/> into a firmware image.
    /// </summary>
    /// <param name="payload">The raw payload produced by <see cref="D64Assembler"/>.</param>
    /// <returns>The header followed by the payload.</returns>
    /// <exception cref="ArgumentException">Thrown when the payload length is outside the legal range.</exception>
    public static byte[] Pack(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < D64Constants.MinimumPayloadLength || payload.Length > D64Constants.MaximumPayloadLength)
        {
            throw new ArgumentException(
                "Firmware payload length must be between 64 and 520192 bytes.",
                nameof(payload));
        }

        var image = new byte[D64Constants.FirmwareImageHeaderSize + payload.Length];
        Encoding.ASCII.GetBytes(Magic, image);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(8), D64Constants.FirmwareImageFormatVersion);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(10), D64Constants.FirmwareImageHeaderSize);
        image[12] = D64Constants.ModeD64;
        BinaryPrimitives.WriteUInt64LittleEndian(image.AsSpan(16), D64Constants.FirmwareLoadAddress);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(24), (uint)payload.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(28), Crc32.Compute(payload));
        payload.CopyTo(image.AsSpan(D64Constants.FirmwareImageHeaderSize));
        return image;
    }
}