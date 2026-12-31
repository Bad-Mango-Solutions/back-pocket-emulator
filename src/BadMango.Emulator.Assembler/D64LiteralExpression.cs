// <copyright file="D64LiteralExpression.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Assembler;

/// <summary>Literal integer expression.</summary>
internal sealed class D64LiteralExpression : D64Expression
{
    /// <summary>
    /// Initializes a new instance of the <see cref="D64LiteralExpression"/> class.
    /// </summary>
    /// <param name="value">The literal value.</param>
    /// <param name="line">The 1-based line.</param>
    /// <param name="column">The 1-based column.</param>
    public D64LiteralExpression(Int128 value, int line, int column)
        : base(line, column)
    {
        Value = value;
    }

    /// <summary>Gets the literal value.</summary>
    public Int128 Value { get; }

    /// <inheritdoc />
    public override void InspectReferences(ref bool containsLabel, ref bool containsCurrentAddress)
    {
    }
}