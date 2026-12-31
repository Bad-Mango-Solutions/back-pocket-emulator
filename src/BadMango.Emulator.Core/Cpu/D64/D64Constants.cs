// <copyright file="D64Constants.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Architectural constants for the PocketCore D64 processor and Milestone 1 firmware region.
/// </summary>
public static class D64Constants
{
    /// <summary>Size of the Milestone 1 firmware region in bytes.</summary>
    public const int FirmwareRegionSize = 0x100000;

    /// <summary>Last inclusive address of the Milestone 1 firmware region.</summary>
    public const ulong FirmwareRegionEnd = 0xFFFFF;

    /// <summary>Load address of the firmware payload.</summary>
    public const ulong FirmwareLoadAddress = 0x1000;

    /// <summary>First address of write-protected firmware code.</summary>
    public const ulong FirmwareCodeStart = 0x1000;

    /// <summary>Last inclusive address of write-protected firmware code.</summary>
    public const ulong FirmwareCodeEnd = 0x7FFFF;

    /// <summary>Minimum firmware payload length, including the eight vector entries.</summary>
    public const int MinimumPayloadLength = 64;

    /// <summary>Maximum firmware payload length that fits the code range.</summary>
    public const int MaximumPayloadLength = 520192;

    /// <summary>Top of the firmware stack. Reset loads this value into <c>SP</c>.</summary>
    public const ulong FirmwareStackTop = 0xC0000;

    /// <summary>Lowest address a firmware-stack push may occupy.</summary>
    public const ulong FirmwareStackBottom = 0xB1000;

    /// <summary>Top of the emergency fault stack.</summary>
    public const ulong EmergencyStackTop = 0xB1000;

    /// <summary>Lowest address an emergency-stack push may occupy.</summary>
    public const ulong EmergencyStackBottom = 0xB0000;

    /// <summary>Width of one stack slot in bytes.</summary>
    public const int StackSlotSize = 8;

    /// <summary>Reset vector index.</summary>
    public const int ResetVectorIndex = 0;

    /// <summary>Firmware Fault vector index.</summary>
    public const int FaultVectorIndex = 4;

    /// <summary>Number of host vector-table entries.</summary>
    public const int VectorCount = 8;

    /// <summary><c>FSC</c> value for a firmware address fault.</summary>
    public const ulong FirmwareAddressFault = 1;

    /// <summary><c>FSC</c> value for an invalid or reserved encoding.</summary>
    public const ulong InvalidOpcode = 2;

    /// <summary><c>FSC</c> value for an odd firmware <c>PC</c> at fetch.</summary>
    public const ulong UnalignedPc = 3;

    /// <summary><c>FSC</c> value for a firmware stack overflow.</summary>
    public const ulong StackOverflow = 7;

    /// <summary>Stored <c>MODE</c> value for D64.</summary>
    public const byte ModeD64 = 0;

    /// <summary>Stored <c>MODE</c> value for D32.</summary>
    public const byte ModeD32 = 1;

    /// <summary>Stored <c>MODE</c> value for 65C02.</summary>
    public const byte Mode65C02 = 2;

    /// <summary>Highest legal stored <c>MODE</c> value.</summary>
    public const byte ModeWdc65832 = 4;

    /// <summary>Firmware §4 guest-state record size in bytes.</summary>
    public const int GuestStateRecordSize = 728;

    /// <summary>Guest-state record offset of <c>PC</c>.</summary>
    public const int GuestStatePcOffset = 8;

    /// <summary>Guest-state record offset of 65xx <c>A</c>.</summary>
    public const int GuestState65AOffset = 188;

    /// <summary>Guest-state record offset of 65xx <c>X</c>.</summary>
    public const int GuestState65XOffset = 192;

    /// <summary>Guest-state record offset of 65xx <c>Y</c>.</summary>
    public const int GuestState65YOffset = 196;

    /// <summary>Guest-state record offset of 65xx <c>S</c>.</summary>
    public const int GuestState65SOffset = 202;

    /// <summary>Guest-state record offset of 65xx <c>P</c>.</summary>
    public const int GuestState65POffset = 204;

    /// <summary>Defined <c>P</c> bits: C, Z, I, D, B, V and N.</summary>
    public const ushort DefinedStatusMask = 0b0000_0000_1101_1111;

    /// <summary>Interrupt-disable bit in <c>P</c>.</summary>
    public const ushort InterruptDisableFlag = 1 << 2;

    /// <summary>Carry bit in <c>P</c>.</summary>
    public const ushort CarryFlag = 1 << 0;

    /// <summary>Zero bit in <c>P</c>.</summary>
    public const ushort ZeroFlag = 1 << 1;

    /// <summary>Overflow bit in <c>P</c>.</summary>
    public const ushort OverflowFlag = 1 << 6;

    /// <summary>Negative bit in <c>P</c>.</summary>
    public const ushort NegativeFlag = 1 << 7;

    /// <summary>Reset cost in root ticks, excluding the vector read.</summary>
    public const ulong ResetBaseTicks = 2;

    /// <summary>Firmware vector-entry base cost in root ticks.</summary>
    public const ulong VectorEntryBaseTicks = 2;

    /// <summary>Memory cost of an aligned firmware-region access.</summary>
    public const ulong FirmwareMemoryTicks = 1;

    /// <summary>Memory cost of a faulting access.</summary>
    public const ulong FaultingMemoryTicks = 8;

    /// <summary>Extra root tick for an unaligned access.</summary>
    public const ulong UnalignedExtraTicks = 1;
}