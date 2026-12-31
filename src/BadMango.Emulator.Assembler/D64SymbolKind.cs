// <copyright file="D64SymbolKind.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Assembler;

/// <summary>
/// Kind of a symbol written to the assembler symbol file.
/// </summary>
public enum D64SymbolKind
{
    /// <summary>A global or local label.</summary>
    Label,

    /// <summary>A constant defined with <c>=</c> or <c>.EQU</c>.</summary>
    Constant,
}