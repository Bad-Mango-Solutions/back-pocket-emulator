// <copyright file="D64Expression.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Assembler;

/// <summary>
/// Base type for assembler expressions.
/// </summary>
internal abstract class D64Expression
{
    /// <summary>
    /// Initializes a new instance of the <see cref="D64Expression"/> class.
    /// </summary>
    /// <param name="line">The 1-based line.</param>
    /// <param name="column">The 1-based column.</param>
    protected D64Expression(int line, int column)
    {
        Line = line;
        Column = column;
    }

    /// <summary>Gets the 1-based line.</summary>
    public int Line { get; }

    /// <summary>Gets the 1-based column.</summary>
    public int Column { get; }

    /// <summary>
    /// Gets a value indicating whether the expression contains a label or <c>*</c>.
    /// </summary>
    /// <param name="containsLabel">Receives whether a label or local label is present.</param>
    /// <param name="containsCurrentAddress">Receives whether <c>*</c> is present.</param>
    public abstract void InspectReferences(ref bool containsLabel, ref bool containsCurrentAddress);
}