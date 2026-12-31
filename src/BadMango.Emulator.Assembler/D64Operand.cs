// <copyright file="D64Operand.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Assembler;

/// <summary>Base type for parsed operands.</summary>
internal abstract class D64Operand
{
    /// <summary>
    /// Initializes a new instance of the <see cref="D64Operand"/> class.
    /// </summary>
    /// <param name="line">The 1-based line.</param>
    /// <param name="column">The 1-based column.</param>
    protected D64Operand(int line, int column)
    {
        Line = line;
        Column = column;
    }

    /// <summary>Gets the 1-based line.</summary>
    public int Line { get; }

    /// <summary>Gets the 1-based column.</summary>
    public int Column { get; }
}