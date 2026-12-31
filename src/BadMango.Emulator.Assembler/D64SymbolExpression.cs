// <copyright file="D64SymbolExpression.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Assembler;

/// <summary>Symbol reference expression.</summary>
internal sealed class D64SymbolExpression : D64Expression
{
    /// <summary>
    /// Initializes a new instance of the <see cref="D64SymbolExpression"/> class.
    /// </summary>
    /// <param name="name">The symbol name.</param>
    /// <param name="localNumber">The local label number, or 0 when the symbol is global.</param>
    /// <param name="line">The 1-based line.</param>
    /// <param name="column">The 1-based column.</param>
    public D64SymbolExpression(string name, int localNumber, int line, int column)
        : base(line, column)
    {
        Name = name;
        LocalNumber = localNumber;
    }

    /// <summary>Gets the symbol name.</summary>
    public string Name { get; }

    /// <summary>Gets the local label number, or 0 when the symbol is global.</summary>
    public int LocalNumber { get; }

    /// <inheritdoc />
    public override void InspectReferences(ref bool containsLabel, ref bool containsCurrentAddress)
    {
        containsLabel = true;
    }
}