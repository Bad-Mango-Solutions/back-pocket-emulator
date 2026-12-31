// <copyright file="D64BinaryExpression.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Assembler;

/// <summary>Binary expression.</summary>
internal sealed class D64BinaryExpression : D64Expression
{
    /// <summary>
    /// Initializes a new instance of the <see cref="D64BinaryExpression"/> class.
    /// </summary>
    /// <param name="binaryOperator">The binary operator.</param>
    /// <param name="left">The left operand.</param>
    /// <param name="right">The right operand.</param>
    /// <param name="line">The 1-based line.</param>
    /// <param name="column">The 1-based column.</param>
    public D64BinaryExpression(D64BinaryOperator binaryOperator, D64Expression left, D64Expression right, int line, int column)
        : base(line, column)
    {
        Operator = binaryOperator;
        Left = left;
        Right = right;
    }

    /// <summary>Gets the binary operator.</summary>
    public D64BinaryOperator Operator { get; }

    /// <summary>Gets the left operand.</summary>
    public D64Expression Left { get; }

    /// <summary>Gets the right operand.</summary>
    public D64Expression Right { get; }

    /// <inheritdoc />
    public override void InspectReferences(ref bool containsLabel, ref bool containsCurrentAddress)
    {
        Left.InspectReferences(ref containsLabel, ref containsCurrentAddress);
        Right.InspectReferences(ref containsLabel, ref containsCurrentAddress);
    }
}