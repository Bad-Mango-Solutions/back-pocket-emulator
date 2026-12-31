// <copyright file="D64SystemRegisterOperand.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Assembler;

/// <summary>System-register operand.</summary>
internal sealed class D64SystemRegisterOperand : D64Operand
{
    /// <summary>
    /// Initializes a new instance of the <see cref="D64SystemRegisterOperand"/> class.
    /// </summary>
    /// <param name="id">The system-register id.</param>
    /// <param name="line">The 1-based line.</param>
    /// <param name="column">The 1-based column.</param>
    public D64SystemRegisterOperand(byte id, int line, int column)
        : base(line, column)
    {
        Id = id;
    }

    /// <summary>Gets the system-register id.</summary>
    public byte Id { get; }
}