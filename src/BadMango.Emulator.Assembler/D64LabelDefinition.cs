// <copyright file="D64LabelDefinition.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Assembler;

/// <summary>A label definition.</summary>
/// <param name="name">The label spelling.</param>
/// <param name="localNumber">The local number, or 0 for a global label.</param>
/// <param name="line">The 1-based line.</param>
/// <param name="column">The 1-based column.</param>
internal sealed class D64LabelDefinition(string name, int localNumber, int line, int column)
{
    /// <summary>Gets the label spelling.</summary>
    public string Name { get; } = name;

    /// <summary>Gets the local number, or 0 for a global label.</summary>
    public int LocalNumber { get; } = localNumber;

    /// <summary>Gets the 1-based line.</summary>
    public int Line { get; } = line;

    /// <summary>Gets the 1-based column.</summary>
    public int Column { get; } = column;
}