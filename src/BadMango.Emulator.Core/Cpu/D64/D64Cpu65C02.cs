// <copyright file="D64Cpu65C02.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

using System.Buffers.Binary;

using BadMango.Emulator.Core.Cpu;

/// <summary>
/// 65C02 execution state owned by a <see cref="CpuD64"/>.
/// </summary>
/// <remarks>
/// The contained <see cref="Cpu65C02"/> is the existing sealed core. Guest instructions
/// run through <see cref="Cpu65C02.Step"/> on the owning thread. Register copies into
/// and out of the firmware guest-state record happen only at entry and exit.
/// </remarks>
internal sealed class D64Cpu65C02
{
    /// <summary>
    /// Initializes a new instance of the <see cref="D64Cpu65C02"/> class.
    /// </summary>
    /// <param name="cpu">The 65C02 instance this state owns.</param>
    public D64Cpu65C02(Cpu65C02 cpu)
    {
        ArgumentNullException.ThrowIfNull(cpu);
        Cpu = cpu;
    }

    /// <summary>
    /// Gets the contained 65C02.
    /// </summary>
    internal Cpu65C02 Cpu { get; }

    /// <summary>
    /// Gets the stored 65C02 <c>MODE</c> value.
    /// </summary>
    internal byte Mode => D64Constants.Mode65C02;

    /// <summary>
    /// Copies 65C02 registers into a firmware §4 guest-state record.
    /// </summary>
    /// <param name="record">The 728-byte guest-state record.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="record"/> is not 728 bytes.</exception>
    internal void CopyToGuestState(Span<byte> record)
    {
        RequireGuestStateRecord(record.Length, nameof(record));
        ref Registers registers = ref Cpu.Registers;
        BinaryPrimitives.WriteUInt64LittleEndian(record.Slice(D64Constants.GuestStatePcOffset, 8), registers.PC.GetWord());
        BinaryPrimitives.WriteUInt32LittleEndian(record.Slice(D64Constants.GuestState65AOffset, 4), registers.A.GetByte());
        BinaryPrimitives.WriteUInt32LittleEndian(record.Slice(D64Constants.GuestState65XOffset, 4), registers.X.GetByte());
        BinaryPrimitives.WriteUInt32LittleEndian(record.Slice(D64Constants.GuestState65YOffset, 4), registers.Y.GetByte());
        BinaryPrimitives.WriteUInt16LittleEndian(record.Slice(D64Constants.GuestState65SOffset, 2), registers.SP.GetByte());
        BinaryPrimitives.WriteUInt16LittleEndian(record.Slice(D64Constants.GuestState65POffset, 2), (byte)registers.P);
    }

    /// <summary>
    /// Copies 65C02 registers from a firmware §4 guest-state record.
    /// </summary>
    /// <param name="record">The 728-byte guest-state record.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="record"/> is not 728 bytes.</exception>
    /// <remarks>
    /// The 65C02 <c>P</c> byte is restored exactly, including bit 5.
    /// </remarks>
    internal void CopyFromGuestState(ReadOnlySpan<byte> record)
    {
        RequireGuestStateRecord(record.Length, nameof(record));
        ref Registers registers = ref Cpu.Registers;
        registers.PC.SetAddr((Addr)(BinaryPrimitives.ReadUInt64LittleEndian(record.Slice(D64Constants.GuestStatePcOffset, 8)) & 0xFFFF));
        registers.A.SetByte((byte)BinaryPrimitives.ReadUInt32LittleEndian(record.Slice(D64Constants.GuestState65AOffset, 4)));
        registers.X.SetByte((byte)BinaryPrimitives.ReadUInt32LittleEndian(record.Slice(D64Constants.GuestState65XOffset, 4)));
        registers.Y.SetByte((byte)BinaryPrimitives.ReadUInt32LittleEndian(record.Slice(D64Constants.GuestState65YOffset, 4)));
        registers.SP.SetByte((byte)BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(D64Constants.GuestState65SOffset, 2)));
        registers.P = (ProcessorStatusFlags)(byte)BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(D64Constants.GuestState65POffset, 2));
    }

    /// <summary>
    /// Captures a side-effect-free snapshot of this 65C02 state.
    /// </summary>
    /// <returns>The snapshot.</returns>
    internal D64Cpu65C02Snapshot CaptureSnapshot()
    {
        ref Registers registers = ref Cpu.Registers;
        return new(
            Mode,
            registers.PC.GetWord(),
            registers.A.GetByte(),
            registers.X.GetByte(),
            registers.Y.GetByte(),
            registers.SP.GetByte(),
            (byte)registers.P);
    }

    private static void RequireGuestStateRecord(int length, string paramName)
    {
        if (length != D64Constants.GuestStateRecordSize)
        {
            throw new ArgumentException(
                "Guest-state record length must be 728 bytes.",
                paramName);
        }
    }
}