// <copyright file="D64UsedRegisterFields.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// First-unit register fields that a legal form reads or writes.
/// </summary>
/// <remarks>
/// Unused fields are encoded as 0. For <c>RDSYS</c> the <c>Rs</c> field holds a system-register id.
/// For <c>WRSYS</c> the <c>Rd</c> field holds a system-register id.
/// </remarks>
[Flags]
public enum D64UsedRegisterFields : byte
{
    /// <summary>Neither first-unit register field is live.</summary>
    None = 0,

    /// <summary>The <c>Rd</c> field (bits 7:4) is live.</summary>
    Rd = 1 << 0,

    /// <summary>The <c>Rs</c> field (bits 3:0) is live.</summary>
    Rs = 1 << 1,
}