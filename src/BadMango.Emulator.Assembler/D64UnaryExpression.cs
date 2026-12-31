// <copyright file="D64UnaryExpression.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Assembler;

/// <summary>Unary expression.</summary>
internal sealed class D64UnaryExpression : D64Expression
{
    /// <summary>
    /// Initializes a new instance of the <see cref="D64UnaryExpression"/> class.
    /// </summary>
    /// <param name="unaryOperator">The unary operator.</param>
    /// <param name="operand">The operand.</param>
    /// <param name="line">The 1-based line.</param>
    /// <param name="column">The 1-based column.</param>
    public D64UnaryExpression(D64UnaryOperator unaryOperator, D64Expression operand, int line, int column)
        : base(line, column)
    {
        Operator = unaryOperator;
        Operand = operand;
    }

    /// <summary>Gets the unary operator.</summary>
    public D64UnaryOperator Operator { get; }

    /// <summary>Gets the operand.</summary>
    public D64Expression Operand { get; }

    /// <inheritdoc />
    public override void InspectReferences(ref bool containsLabel, ref bool containsCurrentAddress)
    {
        Operand.InspectReferences(ref containsLabel, ref containsCurrentAddress);
    }
}