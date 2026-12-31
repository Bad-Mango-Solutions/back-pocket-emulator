// <copyright file="D64DecodingMode.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Selects the D64 or D32 payload widths and instruction lengths in ISA §1–§2.
/// </summary>
public enum D64DecodingMode : byte
{
    /// <summary>D64 decoding: 64-bit addresses and the wider form-1 payloads.</summary>
    D64 = 0,

    /// <summary>D32 decoding: the narrower immediate, displacement and address forms.</summary>
    D32 = 1,
}