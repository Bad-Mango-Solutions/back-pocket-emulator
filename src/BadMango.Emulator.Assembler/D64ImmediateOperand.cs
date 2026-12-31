// <copyright file="D64ImmediateOperand.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Assembler;

/// <summary>Immediate operand.</summary>
internal sealed class D64ImmediateOperand : D64Operand
{
    /// <summary>
    /// Initializes a new instance of the <see cref="D64ImmediateOperand"/> class.
    /// </summary>
    /// <param name="expression">The immediate expression.</param>
    /// <param name="line">The 1-based line.</param>
    /// <param name="column">The 1-based column.</param>
    public D64ImmediateOperand(D64Expression expression, int line, int column)
        : base(line, column)
    {
        Expression = expression;
    }

    /// <summary>Gets the immediate expression.</summary>
    public D64Expression Expression { get; }
}