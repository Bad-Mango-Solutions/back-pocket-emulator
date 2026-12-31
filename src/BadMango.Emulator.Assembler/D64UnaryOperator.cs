// <copyright file="D64UnaryOperator.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Assembler;

/// <summary>Unary operators.</summary>
internal enum D64UnaryOperator
{
    /// <summary>Unary plus.</summary>
    Plus,

    /// <summary>Unary minus.</summary>
    Minus,

    /// <summary>Low byte.</summary>
    LowByte,

    /// <summary>High byte.</summary>
    HighByte,
}