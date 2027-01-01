// <copyright file="D64FirmwareImageLoader.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Systems;

using System.Buffers.Binary;
using System.Text;

using BadMango.Emulator.Core;
using BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Applies the firmware-image loader checks in firmware design section 3.
/// </summary>
public static class D64FirmwareImageLoader
{
    /// <summary>
    /// Validates <paramref name="image"/> and extracts the header and payload.
    /// </summary>
    /// <param name="image">The firmware image bytes.</param>
    /// <param name="header">The 64-byte header when validation succeeds.</param>
    /// <param name="payload">The payload when validation succeeds.</param>
    /// <param name="failure">The named failure when validation fails.</param>
    /// <returns><see langword="true"/> when every loader check through the Reset entry succeeds.</returns>
    public static bool TryLoad(
        ReadOnlySpan<byte> image,
        out byte[] header,
        out byte[] payload,
        out D64FirmwareLoadFailure failure)
    {
        header = [];
        payload = [];
        if (image.Length < D64Constants.FirmwareImageHeaderSize
            || !image[..8].SequenceEqual(Encoding.ASCII.GetBytes(D64Constants.FirmwareImageMagic)))
        {
            failure = D64FirmwareLoadFailure.BadMagic;
            return false;
        }

        ushort formatVersion = BinaryPrimitives.ReadUInt16LittleEndian(image[8..]);
        ushort headerSize = BinaryPrimitives.ReadUInt16LittleEndian(image[10..]);
        if (formatVersion != D64Constants.FirmwareImageFormatVersion
            || headerSize != D64Constants.FirmwareImageHeaderSize)
        {
            failure = D64FirmwareLoadFailure.UnsupportedVersion;
            return false;
        }

        if (image[12] != D64Constants.ModeD64)
        {
            failure = D64FirmwareLoadFailure.InitialModeOtherThanD64;
            return false;
        }

        if (HasNonzeroReservedHeaderBytes(image))
        {
            failure = D64FirmwareLoadFailure.ReservedHeaderBytes;
            return false;
        }

        ulong loadAddress = BinaryPrimitives.ReadUInt64LittleEndian(image[16..]);
        if (loadAddress != D64Constants.FirmwareLoadAddress)
        {
            failure = D64FirmwareLoadFailure.LoadAddressOtherThan1000;
            return false;
        }

        uint payloadLength = BinaryPrimitives.ReadUInt32LittleEndian(image[24..]);
        if (payloadLength != (uint)(image.Length - D64Constants.FirmwareImageHeaderSize)
            || payloadLength < D64Constants.MinimumPayloadLength
            || payloadLength > D64Constants.MaximumPayloadLength)
        {
            failure = D64FirmwareLoadFailure.PayloadLength;
            return false;
        }

        payload = image[D64Constants.FirmwareImageHeaderSize..].ToArray();
        uint expectedCrc = BinaryPrimitives.ReadUInt32LittleEndian(image[28..]);
        if (Crc32.Compute(payload) != expectedCrc)
        {
            failure = D64FirmwareLoadFailure.CrcMismatch;
            payload = [];
            return false;
        }

        ulong resetEntry = BinaryPrimitives.ReadUInt64LittleEndian(payload);
        if ((resetEntry & 1) != 0
            || resetEntry < D64Constants.FirmwareResetEntryMinimum
            || resetEntry > D64Constants.FirmwareResetEntryMaximum)
        {
            failure = D64FirmwareLoadFailure.BadResetEntry;
            payload = [];
            return false;
        }

        header = image[..D64Constants.FirmwareImageHeaderSize].ToArray();
        failure = D64FirmwareLoadFailure.None;
        return true;
    }

    private static bool HasNonzeroReservedHeaderBytes(ReadOnlySpan<byte> image) =>
        image[13] != 0
        || image[14] != 0
        || image[15] != 0
        || image[32..D64Constants.FirmwareImageHeaderSize].ContainsAnyExcept((byte)0);
}