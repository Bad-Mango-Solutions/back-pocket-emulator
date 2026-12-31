// <copyright file="D64RegisterOperand.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Assembler;

/// <summary>General-register operand.</summary>
internal sealed class D64RegisterOperand : D64Operand
{
    /// <summary>
    /// Initializes a new instance of the <see cref="D64RegisterOperand"/> class.
    /// </summary>
    /// <param name="register">The register number, 0–15.</param>
    /// <param name="line">The 1-based line.</param>
    /// <param name="column">The 1-based column.</param>
    public D64RegisterOperand(byte register, int line, int column)
        : base(line, column)
    {
        Register = register;
    }

    /// <summary>Gets the register number.</summary>
    public byte Register { get; }
}