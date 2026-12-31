// <copyright file="D64MemoryKind.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Assembler;

/// <summary>Memory operand kinds recognized by the parser.</summary>
internal enum D64MemoryKind
{
    /// <summary>Form 0, <c>[Rs]</c>.</summary>
    Register,

    /// <summary>Form 1, <c>[Rs+disp]</c> or <c>[Rs-disp]</c>.</summary>
    Displacement,

    /// <summary>Form 2, <c>[address]</c>.</summary>
    Absolute,

    /// <summary>Form 3 indexed memory, unsupported in this story.</summary>
    Indexed,
}