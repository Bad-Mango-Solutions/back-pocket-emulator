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
    /// <param name="indexRegister">The index register for form 3, or 0 when unused.</param>
    /// <param name="scale">The form-3 scale expression, or <see langword="null"/> when the scale is omitted.</param>
    public D64MemoryOperand(
        D64MemoryKind kind,
        byte baseRegister,
        D64Expression? displacement,
        int line,
        int column,
        byte indexRegister = 0,
        D64Expression? scale = null)
        : base(line, column)
    {
        Kind = kind;
        BaseRegister = baseRegister;
        Displacement = displacement;
        IndexRegister = indexRegister;
        Scale = scale;
    }

    /// <summary>Gets the memory form kind.</summary>
    public D64MemoryKind Kind { get; }

    /// <summary>Gets the base register.</summary>
    public byte BaseRegister { get; }

    /// <summary>Gets the displacement or absolute address expression.</summary>
    public D64Expression? Displacement { get; }

    /// <summary>Gets the index register for form 3.</summary>
    public byte IndexRegister { get; }

    /// <summary>Gets the form-3 scale expression, or <see langword="null"/> when the scale is omitted.</summary>
    public D64Expression? Scale { get; }
}