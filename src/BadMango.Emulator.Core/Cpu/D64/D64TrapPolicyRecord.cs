// <copyright file="D64TrapPolicyRecord.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

using System.Buffers.Binary;

/// <summary>
/// Serializer for the firmware §4 trap-policy record.
/// </summary>
internal static class D64TrapPolicyRecord
{
    /// <summary>
    /// Writes the initial trap-policy record for a newly attached partition.
    /// </summary>
    /// <param name="record">The 1,032-byte trap-policy record.</param>
    internal static void Initialize(Span<byte> record)
    {
        D64RecordLength.Require(record.Length, D64Constants.TrapPolicyRecordSize, nameof(record), "Trap-policy record");
        record.Clear();
        BinaryPrimitives.WriteUInt16LittleEndian(record.Slice(D64Constants.TrapPolicyVersionOffset, 2), 1);
    }

    /// <summary>
    /// Copies a trap-policy record after validating its length.
    /// </summary>
    /// <param name="source">The source record.</param>
    /// <param name="destination">The destination record.</param>
    internal static void Copy(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        D64RecordLength.Require(source.Length, D64Constants.TrapPolicyRecordSize, nameof(source), "Trap-policy record");
        D64RecordLength.Require(destination.Length, D64Constants.TrapPolicyRecordSize, nameof(destination), "Trap-policy record");
        source.CopyTo(destination);
    }
}