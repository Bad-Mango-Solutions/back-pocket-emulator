// <copyright file="D64DecodingMode.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Decoding mode used for D64 and D32 instruction length, payload width and dispatch.
/// </summary>
public enum D64DecodingMode : byte
{
    /// <summary>D64 native decoding. Firmware at <see cref="PrivilegeLevel.Hypervisor"/> always uses this mode.</summary>
    D64 = 0,

    /// <summary>D32 decoding, selected from the stored <c>MODE</c> at Kernel or User privilege.</summary>
    D32 = 1,
}