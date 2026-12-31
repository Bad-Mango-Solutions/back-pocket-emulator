// <copyright file="D64MemoryOperand.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Assembler;

/// <summary>Memory operand.</summary>
internal sealed class D64MemoryOperand : D64Operand
{
    /// <summary>
    /// Initializes a new instance of the <see cref="D64MemoryOperand"/> class.
    /// </summary>
    /// <param name="kind">The memory form kind.</param>
    /// <param name="baseRegister">The base register, or 0 when unused.</param>
    /// <param name="displacement">The displacement or absolute address expression.</param>
    /// <param name="line">The 1-based line.</param>
    /// <param name="column">The 1-based column.</param>
    public D64MemoryOperand(
        D64MemoryKind kind,
        byte baseRegister,
        D64Expression? displacement,
        int line,
        int column)
        : base(line, column)
    {
        Kind = kind;
        BaseRegister = baseRegister;
        Displacement = displacement;
    }

    /// <summary>Gets the memory form kind.</summary>
    public D64MemoryKind Kind { get; }

    /// <summary>Gets the base register.</summary>
    public byte BaseRegister { get; }

    /// <summary>Gets the displacement or absolute address expression.</summary>
    public D64Expression? Displacement { get; }
}