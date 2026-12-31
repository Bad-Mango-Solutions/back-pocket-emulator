// <copyright file="D64StatementKind.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Assembler;

/// <summary>Statement kinds.</summary>
internal enum D64StatementKind
{
    /// <summary>A blank or comment-only line, or a label-only line.</summary>
    Empty,

    /// <summary>An instruction.</summary>
    Instruction,

    /// <summary>A directive.</summary>
    Directive,

    /// <summary>A constant definition.</summary>
    Equate,
}