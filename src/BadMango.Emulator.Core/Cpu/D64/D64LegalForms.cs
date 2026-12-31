// <copyright file="D64LegalForms.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Legal first-unit form bits for a D64 opcode, as a flags mask.
/// </summary>
[Flags]
public enum D64LegalForms : byte
{
    /// <summary>No legal form.</summary>
    None = 0,

    /// <summary>Form 0: register, implied, system-register, stack or <c>[Rs]</c>.</summary>
    Form0 = 1 << 0,

    /// <summary>Form 1: immediate, base displacement, PC-relative branch, <c>MOVE</c> or <c>FILL</c>.</summary>
    Form1 = 1 << 1,

    /// <summary>Form 2: absolute address, absolute branch or <c>LEA</c> PC-relative.</summary>
    Form2 = 1 << 2,

    /// <summary>Form 3: scaled indexed memory.</summary>
    Form3 = 1 << 3,
}