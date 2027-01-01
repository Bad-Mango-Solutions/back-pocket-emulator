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

    /// <summary>Firmware IRQ vector index.</summary>
    public const int IrqVectorIndex = 1;

    /// <summary>Firmware NMI vector index.</summary>
    public const int NmiVectorIndex = 2;

    /// <summary>Firmware Exit vector index.</summary>
    public const int ExitVectorIndex = 3;

    /// <summary>Firmware Fault vector index.</summary>
    public const int FaultVectorIndex = 4;

    /// <summary>Firmware Privilege vector index.</summary>
    public const int PrivilegeVectorIndex = 5;

    /// <summary>Firmware Timer vector index.</summary>
    public const int TimerVectorIndex = 6;

    /// <summary>Firmware HostService vector index.</summary>
    public const int HostServiceVectorIndex = 7;

    /// <summary>Number of host vector-table entries.</summary>
    public const int VectorCount = 8;

    /// <summary><c>FSC</c> value for a firmware address fault.</summary>
    public const ulong FirmwareAddressFault = 1;

    /// <summary><c>FSC</c> value for an invalid or reserved encoding.</summary>
    public const ulong InvalidOpcode = 2;

    /// <summary><c>FSC</c> value for an odd firmware <c>PC</c> at fetch.</summary>
    public const ulong UnalignedPc = 3;

    /// <summary><c>FSC</c> value for <c>RETX</c> with no current Exit frame.</summary>
    public const ulong NoExitFrame = 4;

    /// <summary><c>FSC</c> value for <c>ENTERG</c> or <c>INVTC</c> with a bad partition index.</summary>
    public const ulong BadPartition = 5;

    /// <summary><c>FSC</c> value for IRQ, NMI or Privilege entry with no Milestone 1 source.</summary>
    public const ulong UnexpectedVector = 6;

    /// <summary><c>FSC</c> value for a firmware stack overflow.</summary>
    public const ulong StackOverflow = 7;

    /// <summary>Firmware image header size in bytes.</summary>
    public const int FirmwareImageHeaderSize = 64;

    /// <summary>Firmware image header-copy address.</summary>
    public const ulong FirmwareHeaderCopyAddress = 0x40;

    /// <summary>Firmware ready-flag address.</summary>
    public const ulong FirmwareReadyFlagAddress = 0x80;

    /// <summary>First firmware instruction address after the payload vector table.</summary>
    public const ulong FirmwareResetEntryMinimum = 0x1040;

    /// <summary>Last inclusive firmware instruction address in the code range.</summary>
    public const ulong FirmwareResetEntryMaximum = 0x7FFFF;

    /// <summary>Boot bound in root ticks. One root tick is one nanosecond.</summary>
    public const ulong FirmwareBootBoundNanoseconds = 1_000_000_000;

    /// <summary>Firmware image format version.</summary>
    public const ushort FirmwareImageFormatVersion = 1;

    /// <summary>Firmware image magic ASCII <c>PCD64FW1</c>.</summary>
    public const string FirmwareImageMagic = "PCD64FW1";

    /// <summary>Lowest legal partition index.</summary>
    public const int MinimumPartitionIndex = 1;

    /// <summary>Highest legal partition index.</summary>
    public const int MaximumPartitionIndex = 16;

    /// <summary>Guest privilege value for <c>User</c>.</summary>
    public const byte GuestPrivilegeUser = 0;

    /// <summary>Guest privilege value for <c>Kernel</c>.</summary>
    public const byte GuestPrivilegeKernel = 1;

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

    /// <summary>Firmware §4 exit-frame record size in bytes.</summary>
    public const int ExitFrameRecordSize = 780;

    /// <summary>Firmware §4 trap-policy record size in bytes.</summary>
    public const int TrapPolicyRecordSize = 1032;

    /// <summary>Firmware §4 create record size in bytes.</summary>
    public const int CreateRecordSize = 128;

    /// <summary>Host-service catalog version returned by <c>Capabilities.Query</c>.</summary>
    public const ulong CatalogVersion = 1;

    /// <summary>Firmware grant mask with all ten defined grants, bits 0–9.</summary>
    public const ulong FirmwareGrantMask = 0x3FF;

    /// <summary>Defined grant-mask bits. Any other bit is rejected.</summary>
    public const ulong DefinedGrantMask = 0x3FF;

    /// <summary><c>HVCALL</c> cost in root ticks.</summary>
    public const ulong HvCallTicks = 8;

    /// <summary>4 KB guest and host page size used by <c>Map</c> and <c>Unmap</c>.</summary>
    public const int MappingPageSize = 4096;

    /// <summary>Lowest firmware timer id.</summary>
    public const int MinimumTimerId = 1;

    /// <summary>Highest firmware timer id.</summary>
    public const int MaximumTimerId = 16;

    /// <summary>Notice code accepted by <c>ReportTimerNotice</c>.</summary>
    public const ulong TimerNoticeCode = 3;

    /// <summary>Guest-state record offset of Version.</summary>
    public const int GuestStateVersionOffset = 0;

    /// <summary>Guest-state record offset of guest <c>MODE</c>.</summary>
    public const int GuestStateModeOffset = 2;

    /// <summary>Guest-state record offset of guest privilege.</summary>
    public const int GuestStatePrivilegeOffset = 3;

    /// <summary>Guest-state record offset of <c>PC</c>.</summary>
    public const int GuestStatePcOffset = 8;

    /// <summary>Guest-state record offset of <c>SP</c>.</summary>
    public const int GuestStateSpOffset = 16;

    /// <summary>Guest-state record offset of D64 <c>P</c>.</summary>
    public const int GuestStatePD64Offset = 24;

    /// <summary>Guest-state record offset of <c>SR</c>.</summary>
    public const int GuestStateSrOffset = 26;

    /// <summary>Guest-state record offset of <c>R0</c>.</summary>
    public const int GuestStateR0Offset = 32;

    /// <summary>Guest-state record offset of <c>PTBR</c>.</summary>
    public const int GuestStatePtbrOffset = 152;

    /// <summary>Guest-state record offset of <c>ASID</c>.</summary>
    public const int GuestStateAsidOffset = 160;

    /// <summary>Guest-state record offset of partition <c>VBAR</c>.</summary>
    public const int GuestStateVbarOffset = 164;

    /// <summary>Guest-state record offset of <c>FAR</c>.</summary>
    public const int GuestStateFarOffset = 172;

    /// <summary>Guest-state record offset of <c>FSC</c>.</summary>
    public const int GuestStateFscOffset = 180;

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

    /// <summary>Exit-frame record offset of Version.</summary>
    public const int ExitFrameVersionOffset = 0;

    /// <summary>Exit-frame record offset of the exit reason.</summary>
    public const int ExitFrameReasonOffset = 2;

    /// <summary>Exit-frame record offset of the partition index.</summary>
    public const int ExitFramePartitionIndexOffset = 4;

    /// <summary>Exit-frame record offset of guest <c>MODE</c>.</summary>
    public const int ExitFrameModeOffset = 6;

    /// <summary>Exit-frame record offset of guest privilege.</summary>
    public const int ExitFramePrivilegeOffset = 7;

    /// <summary>Exit-frame record offset of the faulting address.</summary>
    public const int ExitFrameFaultingAddressOffset = 8;

    /// <summary>Exit-frame record offset of the faulting <c>PC</c>.</summary>
    public const int ExitFrameFaultingPcOffset = 16;

    /// <summary>Exit-frame record offset of the following instruction <c>PC</c>.</summary>
    public const int ExitFrameFollowingPcOffset = 24;

    /// <summary>Exit-frame record offset of the cycle stamp.</summary>
    public const int ExitFrameCycleStampOffset = 32;

    /// <summary>Exit-frame record offset of the attempted operation.</summary>
    public const int ExitFrameAttemptedOperationOffset = 40;

    /// <summary>Exit-frame record offset of the interrupt-mask state.</summary>
    public const int ExitFrameInterruptMaskOffset = 48;

    /// <summary>Exit-frame record offset of the saved guest-state record.</summary>
    public const int ExitFrameGuestStateOffset = 52;

    /// <summary>Trap-policy record offset of Version.</summary>
    public const int TrapPolicyVersionOffset = 0;

    /// <summary>Create record offset of Version.</summary>
    public const int CreateVersionOffset = 0;

    /// <summary>Create record offset of guest <c>MODE</c>.</summary>
    public const int CreateModeOffset = 2;

    /// <summary>Create record offset of the start-paused flag.</summary>
    public const int CreateStartPausedOffset = 3;

    /// <summary>Create record offset of trap checking.</summary>
    public const int CreateTrapCheckingOffset = 4;

    /// <summary>Create record offset of privilege-violation policy.</summary>
    public const int CreatePrivilegePolicyOffset = 5;

    /// <summary>Create record offset of the first reserved field.</summary>
    public const int CreateReserved0Offset = 6;

    /// <summary>Create record offset of the initial grant mask.</summary>
    public const int CreateGrantMaskOffset = 8;

    /// <summary>Create record offset of the profile-name firmware address.</summary>
    public const int CreateProfileAddressOffset = 16;

    /// <summary>Create record offset of the profile-name length.</summary>
    public const int CreateProfileLengthOffset = 24;

    /// <summary>Create record offset of the second reserved field.</summary>
    public const int CreateReserved1Offset = 26;

    /// <summary>Create record offset of the trailing reserved bytes.</summary>
    public const int CreateReserved2Offset = 28;

    /// <summary>Create record trailing reserved length.</summary>
    public const int CreateReserved2Length = 100;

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