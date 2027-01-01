// <copyright file="D64ExitReason.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Firmware §4 exit-reason values written to the partition exit-frame record.
/// </summary>
internal enum D64ExitReason : ushort
{
    /// <summary>A partition attempted a hypervisor-level operation.</summary>
    PrivilegeViolation = 0,

    /// <summary>Guest-stage translation failed, including a non-canonical address.</summary>
    MmuFault = 1,

    /// <summary>Trap policy marked this intercept as a full exit.</summary>
    FirmwareIntercept = 2,

    /// <summary>The firmware must inject or complete a virtual interrupt.</summary>
    VirtualInterrupt = 3,

    /// <summary>The guest executed <c>STP</c>.</summary>
    GuestHalt = 4,

    /// <summary>The partition reported an invalid encoding, odd <c>PC</c> or contained fault.</summary>
    PartitionFault = 5,

    /// <summary>A debugger stop that the firmware must observe.</summary>
    DebugBreak = 6,

    /// <summary>A host request delivered at an instruction boundary.</summary>
    HostRequest = 7,
}