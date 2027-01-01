// <copyright file="D64RecordValidation.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

using System.Buffers.Binary;

/// <summary>
/// Shared reserved-field and range checks for firmware §4 records and <c>HVCALL</c> pointers.
/// </summary>
internal static class D64RecordValidation
{
    /// <summary>
    /// Determines whether a firmware source range is entirely inside the firmware region.
    /// </summary>
    /// <param name="address">The starting address.</param>
    /// <param name="length">The byte length.</param>
    /// <returns><see langword="true"/> when the range is usable, including a zero length.</returns>
    internal static bool IsFirmwareSourceRange(ulong address, ulong length)
    {
        if (length == 0)
        {
            return true;
        }

        if (!D64FirmwareMemory.IsCanonical(address) || length > int.MaxValue)
        {
            return false;
        }

        ulong last = address + length - 1;
        return last >= address && last <= D64Constants.FirmwareRegionEnd;
    }

    /// <summary>
    /// Determines whether a firmware destination range is inside the region and outside firmware code.
    /// </summary>
    /// <param name="address">The starting address.</param>
    /// <param name="length">The byte length.</param>
    /// <returns><see langword="true"/> when the range is usable, including a zero length.</returns>
    internal static bool IsFirmwareDestinationRange(ulong address, ulong length)
    {
        if (!IsFirmwareSourceRange(address, length) || length == 0)
        {
            return length == 0 || IsFirmwareSourceRange(address, length);
        }

        ulong last = address + length - 1;
        return last < D64Constants.FirmwareCodeStart || address > D64Constants.FirmwareCodeEnd;
    }

    /// <summary>
    /// Determines whether a guest copy range is canonical and does not wrap.
    /// </summary>
    /// <param name="address">The starting guest address.</param>
    /// <param name="length">The byte length.</param>
    /// <returns><see langword="true"/> when the range is usable, including a zero length.</returns>
    internal static bool IsGuestRange(ulong address, ulong length)
    {
        if (length == 0)
        {
            return true;
        }

        ulong last = address + length - 1;
        return last >= address;
    }

    /// <summary>
    /// Validates a guest-state record for <c>WriteGuestState</c>.
    /// </summary>
    /// <param name="record">The 728-byte guest-state record.</param>
    /// <returns><see langword="true"/> when privilege, mode and reserved fields are legal.</returns>
    internal static bool IsValidGuestState(ReadOnlySpan<byte> record)
    {
        if (record.Length != D64Constants.GuestStateRecordSize)
        {
            return false;
        }

        byte mode = record[D64Constants.GuestStateModeOffset];
        byte privilege = record[D64Constants.GuestStatePrivilegeOffset];
        if (mode > D64Constants.ModeWdc65832
            || privilege is not (D64Constants.GuestPrivilegeUser or D64Constants.GuestPrivilegeKernel))
        {
            return false;
        }

        if (!IsZero(record.Slice(4, 4))
            || !IsZero(record.Slice(28, 4))
            || !IsZero(record.Slice(162, 2))
            || !IsZero(record.Slice(212, 4)))
        {
            return false;
        }

        byte frameCount = record[211];
        if (frameCount > 16)
        {
            return false;
        }

        for (int slot = 0; slot < 16; slot++)
        {
            int offset = 216 + (slot * 32);
            if (!IsZero(record.Slice(offset + 10, 2)) || !IsZero(record.Slice(offset + 20, 12)))
            {
                return false;
            }
        }

        return BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(D64Constants.GuestStateVersionOffset, 2)) == 1;
    }

    /// <summary>
    /// Validates a trap-policy record.
    /// </summary>
    /// <param name="record">The 1,032-byte policy record.</param>
    /// <returns><see langword="true"/> when the record is legal.</returns>
    internal static bool IsValidTrapPolicy(ReadOnlySpan<byte> record)
    {
        if (record.Length != D64Constants.TrapPolicyRecordSize)
        {
            return false;
        }

        if (BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(D64Constants.TrapPolicyVersionOffset, 2)) != 1)
        {
            return false;
        }

        if (record[2] > 1 || record[3] > 1 || record[4] > 1 || record[5] != 0)
        {
            return false;
        }

        ushort entryCount = BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(6, 2));
        if (entryCount > 64)
        {
            return false;
        }

        for (int index = 0; index < 64; index++)
        {
            ReadOnlySpan<byte> entry = record.Slice(8 + (index * 16), 16);
            if (index >= entryCount)
            {
                if (!IsZero(entry))
                {
                    return false;
                }

                continue;
            }

            if (entry[0] > 2 || entry[1] > 1 || !IsZero(entry.Slice(2, 2)) || !IsZero(entry.Slice(12, 4)))
            {
                return false;
            }

            if (entry[0] != 2 && BinaryPrimitives.ReadUInt32LittleEndian(entry.Slice(8, 4)) != 0)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Determines whether every byte is zero.
    /// </summary>
    /// <param name="bytes">The bytes to test.</param>
    /// <returns><see langword="true"/> when every byte is zero.</returns>
    internal static bool IsZero(ReadOnlySpan<byte> bytes)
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