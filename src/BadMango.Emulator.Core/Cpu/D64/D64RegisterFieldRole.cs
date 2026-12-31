// <copyright file="D64RegisterFieldRole.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Role of a first-unit register field in one D64 instruction form.
/// </summary>
public enum D64RegisterFieldRole : byte
{
    /// <summary>The field is unused and must be encoded as zero.</summary>
    Unused = 0,

    /// <summary>The field names a general register <c>R0</c>–<c>R15</c>.</summary>
    General = 1,

    /// <summary>The field names a system-register id.</summary>
    System = 2,
}