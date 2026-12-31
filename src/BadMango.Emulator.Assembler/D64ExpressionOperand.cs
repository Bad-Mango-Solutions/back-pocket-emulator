// <copyright file="D64ExpressionOperand.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Assembler;

/// <summary>Expression operand.</summary>
internal sealed class D64ExpressionOperand : D64Operand
{
    /// <summary>
    /// Initializes a new instance of the <see cref="D64ExpressionOperand"/> class.
    /// </summary>
    /// <param name="expression">The expression.</param>
    /// <param name="line">The 1-based line.</param>
    /// <param name="column">The 1-based column.</param>
    public D64ExpressionOperand(D64Expression expression, int line, int column)
        : base(line, column)
    {
        Expression = expression;
    }

    /// <summary>Gets the expression.</summary>
    public D64Expression Expression { get; }
}