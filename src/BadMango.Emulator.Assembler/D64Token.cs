// <copyright file="D64Token.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Assembler;

/// <summary>
/// One lexer token with a source location.
/// </summary>
internal sealed class D64Token
{
    /// <summary>
    /// Initializes a new instance of the <see cref="D64Token"/> class.
    /// </summary>
    /// <param name="kind">The token kind.</param>
    /// <param name="text">The token text as it appeared in source.</param>
    /// <param name="line">The 1-based line.</param>
    /// <param name="column">The 1-based column.</param>
    /// <param name="number">The numeric value for number, character and local-label tokens.</param>
    public D64Token(D64TokenKind kind, string text, int line, int column, Int128 number = default)
    {
        Kind = kind;
        Text = text;
        Line = line;
        Column = column;
        Number = number;
    }

    /// <summary>Gets the token kind.</summary>
    public D64TokenKind Kind { get; }

    /// <summary>Gets the token text as it appeared in source.</summary>
    public string Text { get; }

    /// <summary>Gets the 1-based line.</summary>
    public int Line { get; }

    /// <summary>Gets the 1-based column.</summary>
    public int Column { get; }

    /// <summary>Gets the numeric value for number, character and local-label tokens.</summary>
    public Int128 Number { get; }
}