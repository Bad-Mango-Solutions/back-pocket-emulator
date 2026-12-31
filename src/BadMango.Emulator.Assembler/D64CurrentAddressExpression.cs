// <copyright file="D64CurrentAddressExpression.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Assembler;

/// <summary>Current-address expression.</summary>
internal sealed class D64CurrentAddressExpression : D64Expression
{
    /// <summary>
    /// Initializes a new instance of the <see cref="D64CurrentAddressExpression"/> class.
    /// </summary>
    /// <param name="line">The 1-based line.</param>
    /// <param name="column">The 1-based column.</param>
    public D64CurrentAddressExpression(int line, int column)
        : base(line, column)
    {
    }

    /// <inheritdoc />
    public override void InspectReferences(ref bool containsLabel, ref bool containsCurrentAddress)
    {
        containsCurrentAddress = true;
    }
}