// <copyright file="D64CreateRecord.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

using System.Buffers.Binary;
using System.Text;

/// <summary>
/// Validator and reader for the firmware §4 create record.
/// </summary>
internal static class D64CreateRecord
{
    /// <summary>
    /// Validates a create record and reads its fields.
    /// </summary>
    /// <param name="record">The 128-byte create record.</param>
    /// <param name="guestMode">The guest <c>MODE</c>.</param>
    /// <param name="startPaused">Whether the partition starts paused on power-on.</param>
    /// <param name="profileAddress">The firmware address of the UTF-8 profile name.</param>
    /// <param name="profileLength">The profile-name length.</param>
    /// <returns><see langword="true"/> when the record is valid.</returns>
    internal static bool TryRead(
        ReadOnlySpan<byte> record,
        out byte guestMode,
        out bool startPaused,
        out ulong profileAddress,
        out ushort profileLength)
    {
        guestMode = 0;
        startPaused = false;
        profileAddress = 0;
        profileLength = 0;
        if (record.Length != D64Constants.CreateRecordSize)
        {
            return false;
        }

        if (BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(D64Constants.CreateVersionOffset, 2)) != 1)
        {
            return false;
        }

        guestMode = record[D64Constants.CreateModeOffset];
        byte startPausedValue = record[D64Constants.CreateStartPausedOffset];
        byte trapChecking = record[D64Constants.CreateTrapCheckingOffset];
        byte privilegePolicy = record[D64Constants.CreatePrivilegePolicyOffset];
        if (guestMode > D64Constants.ModeWdc65832
            || startPausedValue > 1
            || trapChecking > 1
            || privilegePolicy > 1)
        {
            return false;
        }

        if (BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(D64Constants.CreateReserved0Offset, 2)) != 0
            || BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(D64Constants.CreateReserved1Offset, 2)) != 0
            || !IsZero(record.Slice(D64Constants.CreateReserved2Offset, D64Constants.CreateReserved2Length)))
        {
            return false;
        }

        ulong grants = BinaryPrimitives.ReadUInt64LittleEndian(record.Slice(D64Constants.CreateGrantMaskOffset, 8));
        if ((grants & ~D64Constants.DefinedGrantMask) != 0)
        {
            return false;
        }

        startPaused = startPausedValue == 1;
        profileAddress = BinaryPrimitives.ReadUInt64LittleEndian(record.Slice(D64Constants.CreateProfileAddressOffset, 8));
        profileLength = BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(D64Constants.CreateProfileLengthOffset, 2));
        return profileLength > 0;
    }

    /// <summary>
    /// Decodes a UTF-8 profile name.
    /// </summary>
    /// <param name="bytes">The profile-name bytes.</param>
    /// <param name="profileName">The decoded name.</param>
    /// <returns><see langword="true"/> when the bytes are valid UTF-8 and nonempty.</returns>
    internal static bool TryDecodeProfileName(ReadOnlySpan<byte> bytes, out string profileName)
    {
        profileName = string.Empty;
        try
        {
            profileName = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (ArgumentException)
        {
            return false;
        }

        return profileName.Length > 0;
    }

    private static bool IsZero(ReadOnlySpan<byte> bytes)
    {
        foreach (byte value in bytes)
        {
            if (value != 0)
            {
                return false;
            }
        }

        return true;
    }
}