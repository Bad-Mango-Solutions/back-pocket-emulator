// <copyright file="D64GuestStateRecord.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

using System.Buffers.Binary;

/// <summary>
/// Serializer for the firmware §4 guest-state record.
/// </summary>
internal static class D64GuestStateRecord
{
    /// <summary>
    /// Writes the initial guest-state record for a newly attached partition.
    /// </summary>
    /// <param name="record">The 728-byte guest-state record.</param>
    /// <param name="guestMode">The attached guest <c>MODE</c>.</param>
    internal static void Initialize(Span<byte> record, byte guestMode)
    {
        RequireLength(record.Length, nameof(record));
        record.Clear();
        BinaryPrimitives.WriteUInt16LittleEndian(record.Slice(D64Constants.GuestStateVersionOffset, 2), 1);
        record[D64Constants.GuestStateModeOffset] = guestMode;
        record[D64Constants.GuestStatePrivilegeOffset] = D64Constants.GuestPrivilegeKernel;
    }

    /// <summary>
    /// Reads the guest <c>MODE</c> byte.
    /// </summary>
    /// <param name="record">The guest-state record.</param>
    /// <returns>The guest <c>MODE</c>.</returns>
    internal static byte ReadMode(ReadOnlySpan<byte> record) => record[D64Constants.GuestStateModeOffset];

    /// <summary>
    /// Reads the guest privilege byte.
    /// </summary>
    /// <param name="record">The guest-state record.</param>
    /// <returns>The guest privilege.</returns>
    internal static byte ReadPrivilege(ReadOnlySpan<byte> record) => record[D64Constants.GuestStatePrivilegeOffset];

    /// <summary>
    /// Writes the guest <c>PC</c>.
    /// </summary>
    /// <param name="record">The guest-state record.</param>
    /// <param name="pc">The program counter.</param>
    internal static void WritePc(Span<byte> record, ulong pc) =>
        BinaryPrimitives.WriteUInt64LittleEndian(record.Slice(D64Constants.GuestStatePcOffset, 8), pc);

    /// <summary>
    /// Reads the guest <c>PC</c>.
    /// </summary>
    /// <param name="record">The guest-state record.</param>
    /// <returns>The program counter.</returns>
    internal static ulong ReadPc(ReadOnlySpan<byte> record) =>
        BinaryPrimitives.ReadUInt64LittleEndian(record.Slice(D64Constants.GuestStatePcOffset, 8));

    /// <summary>
    /// Writes D64 guest registers from the live firmware-visible register file.
    /// </summary>
    /// <param name="record">The guest-state record.</param>
    /// <param name="cpu">The CPU whose live registers are stored.</param>
    /// <param name="faultingPc">The faulting <c>PC</c> stored in the record.</param>
    internal static void WriteD64Registers(Span<byte> record, CpuD64 cpu, ulong faultingPc)
    {
        RequireLength(record.Length, nameof(record));
        WritePc(record, faultingPc);
        BinaryPrimitives.WriteUInt64LittleEndian(record.Slice(D64Constants.GuestStateSpOffset, 8), cpu.SP);
        BinaryPrimitives.WriteUInt16LittleEndian(record.Slice(D64Constants.GuestStatePD64Offset, 2), cpu.P);
        BinaryPrimitives.WriteUInt16LittleEndian(record.Slice(D64Constants.GuestStateSrOffset, 2), cpu.SR);
        record[D64Constants.GuestStatePrivilegeOffset] = (byte)(cpu.SR & 0b11);
        record[D64Constants.GuestStateModeOffset] = D64Constants.ModeD64;
        for (int index = 0; index < 15; index++)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(
                record.Slice(D64Constants.GuestStateR0Offset + (index * 8), 8),
                cpu.GetRegister(index));
        }

        BinaryPrimitives.WriteUInt64LittleEndian(record.Slice(D64Constants.GuestStatePtbrOffset, 8), cpu.PTBR);
        BinaryPrimitives.WriteUInt16LittleEndian(record.Slice(D64Constants.GuestStateAsidOffset, 2), cpu.ASID);
        BinaryPrimitives.WriteUInt64LittleEndian(record.Slice(D64Constants.GuestStateVbarOffset, 8), cpu.VBAR);
        BinaryPrimitives.WriteUInt64LittleEndian(record.Slice(D64Constants.GuestStateFarOffset, 8), cpu.FAR);
        BinaryPrimitives.WriteUInt64LittleEndian(record.Slice(D64Constants.GuestStateFscOffset, 8), cpu.FSC);
    }

    /// <summary>
    /// Reads one D64 general register from the record. Index 15 is <c>SP</c>.
    /// </summary>
    /// <param name="record">The guest-state record.</param>
    /// <param name="index">The register index, 0–15.</param>
    /// <returns>The register value.</returns>
    internal static ulong ReadRegister(ReadOnlySpan<byte> record, int index) =>
        index == 15
            ? BinaryPrimitives.ReadUInt64LittleEndian(record.Slice(D64Constants.GuestStateSpOffset, 8))
            : BinaryPrimitives.ReadUInt64LittleEndian(record.Slice(D64Constants.GuestStateR0Offset + (index * 8), 8));

    /// <summary>
    /// Reads D64 <c>P</c>.
    /// </summary>
    /// <param name="record">The guest-state record.</param>
    /// <returns>The D64 status register.</returns>
    internal static ushort ReadPD64(ReadOnlySpan<byte> record) =>
        BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(D64Constants.GuestStatePD64Offset, 2));

    /// <summary>
    /// Reads <c>PTBR</c>.
    /// </summary>
    /// <param name="record">The guest-state record.</param>
    /// <returns>The page-table base.</returns>
    internal static ulong ReadPtbr(ReadOnlySpan<byte> record) =>
        BinaryPrimitives.ReadUInt64LittleEndian(record.Slice(D64Constants.GuestStatePtbrOffset, 8));

    /// <summary>
    /// Reads <c>ASID</c>.
    /// </summary>
    /// <param name="record">The guest-state record.</param>
    /// <returns>The address-space id.</returns>
    internal static ushort ReadAsid(ReadOnlySpan<byte> record) =>
        BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(D64Constants.GuestStateAsidOffset, 2));

    /// <summary>
    /// Reads partition <c>VBAR</c>.
    /// </summary>
    /// <param name="record">The guest-state record.</param>
    /// <returns>The partition vector base.</returns>
    internal static ulong ReadVbar(ReadOnlySpan<byte> record) =>
        BinaryPrimitives.ReadUInt64LittleEndian(record.Slice(D64Constants.GuestStateVbarOffset, 8));

    /// <summary>
    /// Reads <c>FAR</c>.
    /// </summary>
    /// <param name="record">The guest-state record.</param>
    /// <returns>The faulting address.</returns>
    internal static ulong ReadFar(ReadOnlySpan<byte> record) =>
        BinaryPrimitives.ReadUInt64LittleEndian(record.Slice(D64Constants.GuestStateFarOffset, 8));

    /// <summary>
    /// Reads <c>FSC</c>.
    /// </summary>
    /// <param name="record">The guest-state record.</param>
    /// <returns>The fault status.</returns>
    internal static ulong ReadFsc(ReadOnlySpan<byte> record) =>
        BinaryPrimitives.ReadUInt64LittleEndian(record.Slice(D64Constants.GuestStateFscOffset, 8));

    /// <summary>
    /// Reads 65xx <c>P</c>.
    /// </summary>
    /// <param name="record">The guest-state record.</param>
    /// <returns>The 65xx status byte, zero-extended.</returns>
    internal static ushort ReadP65(ReadOnlySpan<byte> record) =>
        BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(D64Constants.GuestState65POffset, 2));

    private static void RequireLength(int length, string paramName)
    {
        if (length != D64Constants.GuestStateRecordSize)
        {
            throw new ArgumentException("Guest-state record length must be 728 bytes.", paramName);
        }
    }
}