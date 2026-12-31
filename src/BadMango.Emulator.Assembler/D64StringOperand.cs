// <copyright file="D64StringOperand.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Assembler;

/// <summary>String operand.</summary>
internal sealed class D64StringOperand : D64Operand
{
    /// <summary>
    /// Initializes a new instance of the <see cref="D64StringOperand"/> class.
    /// </summary>
    /// <param name="value">The string value.</param>
    /// <param name="line">The 1-based line.</param>
    /// <param name="column">The 1-based column.</param>
    public D64StringOperand(string value, int line, int column)
        : base(line, column)
    {
        Value = value;
    }

    /// <summary>Gets the string value.</summary>
    public string Value { get; }
}