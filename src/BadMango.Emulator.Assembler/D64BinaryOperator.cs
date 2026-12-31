// <copyright file="D64BinaryOperator.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Assembler;

/// <summary>Binary operators.</summary>
internal enum D64BinaryOperator
{
    /// <summary>Multiplication.</summary>
    Multiply,

    /// <summary>Division.</summary>
    Divide,

    /// <summary>Addition.</summary>
    Add,

    /// <summary>Subtraction.</summary>
    Subtract,

    /// <summary>Bitwise AND.</summary>
    And,

    /// <summary>Bitwise XOR.</summary>
    Xor,

    /// <summary>Bitwise OR.</summary>
    Or,
}