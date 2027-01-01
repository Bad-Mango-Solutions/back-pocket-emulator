// <copyright file="D64ExitFrameRecord.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

using System.Buffers.Binary;

/// <summary>
/// Serializer for the firmware §4 exit-frame record.
/// </summary>
internal static class D64ExitFrameRecord
{
    /// <summary>
    /// Writes one exit-frame record.
    /// </summary>
    /// <param name="record">The 780-byte exit-frame record.</param>
    /// <param name="reason">The exit reason.</param>
    /// <param name="partitionIndex">The exiting partition index.</param>
    /// <param name="guestMode">The guest <c>MODE</c>.</param>
    /// <param name="guestPrivilege">The guest privilege.</param>
    /// <param name="faultingAddress">The faulting address.</param>
    /// <param name="faultingPc">The faulting <c>PC</c>.</param>
    /// <param name="followingPc">The following instruction <c>PC</c>.</param>
    /// <param name="cycleStamp">The guest cycle stamp.</param>
    /// <param name="attemptedOperation">The attempted operation.</param>
    /// <param name="interruptMask">The guest <c>P</c> at exit.</param>
    /// <param name="guestState">The guest-state record saved at exit.</param>
    internal static void Write(
        Span<byte> record,
        D64ExitReason reason,
        int partitionIndex,
        byte guestMode,
        byte guestPrivilege,
        ulong faultingAddress,
        ulong faultingPc,
        ulong followingPc,
        ulong cycleStamp,
        ulong attemptedOperation,
        ushort interruptMask,
        ReadOnlySpan<byte> guestState)
    {
        RequireLength(record.Length, nameof(record));
        if (guestState.Length != D64Constants.GuestStateRecordSize)
        {
            throw new ArgumentException("Guest-state record length must be 728 bytes.", nameof(guestState));
        }

        record.Clear();
        BinaryPrimitives.WriteUInt16LittleEndian(record.Slice(D64Constants.ExitFrameVersionOffset, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(record.Slice(D64Constants.ExitFrameReasonOffset, 2), (ushort)reason);
        BinaryPrimitives.WriteUInt16LittleEndian(record.Slice(D64Constants.ExitFramePartitionIndexOffset, 2), (ushort)partitionIndex);
        record[D64Constants.ExitFrameModeOffset] = guestMode;
        record[D64Constants.ExitFramePrivilegeOffset] = guestPrivilege;
        BinaryPrimitives.WriteUInt64LittleEndian(record.Slice(D64Constants.ExitFrameFaultingAddressOffset, 8), faultingAddress);
        BinaryPrimitives.WriteUInt64LittleEndian(record.Slice(D64Constants.ExitFrameFaultingPcOffset, 8), faultingPc);
        BinaryPrimitives.WriteUInt64LittleEndian(record.Slice(D64Constants.ExitFrameFollowingPcOffset, 8), followingPc);
        BinaryPrimitives.WriteUInt64LittleEndian(record.Slice(D64Constants.ExitFrameCycleStampOffset, 8), cycleStamp);
        BinaryPrimitives.WriteUInt64LittleEndian(record.Slice(D64Constants.ExitFrameAttemptedOperationOffset, 8), attemptedOperation);
        BinaryPrimitives.WriteUInt16LittleEndian(record.Slice(D64Constants.ExitFrameInterruptMaskOffset, 2), interruptMask);
        guestState.CopyTo(record.Slice(D64Constants.ExitFrameGuestStateOffset, D64Constants.GuestStateRecordSize));
    }

    /// <summary>
    /// Reads the exit reason.
    /// </summary>
    /// <param name="record">The exit-frame record.</param>
    /// <returns>The exit reason.</returns>
    internal static D64ExitReason ReadReason(ReadOnlySpan<byte> record) =>
        (D64ExitReason)BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(D64Constants.ExitFrameReasonOffset, 2));

    /// <summary>
    /// Reads the following instruction <c>PC</c>.
    /// </summary>
    /// <param name="record">The exit-frame record.</param>
    /// <returns>The following instruction <c>PC</c>.</returns>
    internal static ulong ReadFollowingPc(ReadOnlySpan<byte> record) =>
        BinaryPrimitives.ReadUInt64LittleEndian(record.Slice(D64Constants.ExitFrameFollowingPcOffset, 8));

    /// <summary>
    /// Reads the faulting <c>PC</c>.
    /// </summary>
    /// <param name="record">The exit-frame record.</param>
    /// <returns>The faulting <c>PC</c>.</returns>
    internal static ulong ReadFaultingPc(ReadOnlySpan<byte> record) =>
        BinaryPrimitives.ReadUInt64LittleEndian(record.Slice(D64Constants.ExitFrameFaultingPcOffset, 8));

    private static void RequireLength(int length, string paramName)
    {
        if (length != D64Constants.ExitFrameRecordSize)
        {
            throw new ArgumentException("Exit-frame record length must be 780 bytes.", paramName);
        }
    }
}