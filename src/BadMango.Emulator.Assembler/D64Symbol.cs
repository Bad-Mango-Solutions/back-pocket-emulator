// <copyright file="D64Symbol.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Assembler;

/// <summary>
/// One assembled symbol written to the symbol file.
/// </summary>
/// <param name="name">The name as first defined, with local labels written as <c>GLOBAL.10$</c>.</param>
/// <param name="value">The numeric value.</param>
/// <param name="kind">The symbol kind.</param>
public sealed class D64Symbol(string name, ulong value, D64SymbolKind kind)
{
    /// <summary>Gets the name as first defined.</summary>
    public string Name { get; } = name;

    /// <summary>Gets the numeric value.</summary>
    public ulong Value { get; } = value;

    /// <summary>Gets the symbol kind.</summary>
    public D64SymbolKind Kind { get; } = kind;
}