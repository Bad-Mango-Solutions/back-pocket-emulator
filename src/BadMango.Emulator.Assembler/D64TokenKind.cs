// <copyright file="D64TokenKind.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Assembler;

/// <summary>
/// Lexical token kinds for D64 assembly source.
/// </summary>
internal enum D64TokenKind
{
    /// <summary>An identifier.</summary>
    Identifier,

    /// <summary>A directive beginning with '.'.</summary>
    Directive,

    /// <summary>A numeric literal.</summary>
    Number,

    /// <summary>A character literal.</summary>
    Character,

    /// <summary>A string literal.</summary>
    String,

    /// <summary>A local label such as 10$.</summary>
    LocalLabel,

    /// <summary>A comma.</summary>
    Comma,

    /// <summary>A colon.</summary>
    Colon,

    /// <summary>A hash that introduces an immediate.</summary>
    Hash,

    /// <summary>A left bracket.</summary>
    LeftBracket,

    /// <summary>A right bracket.</summary>
    RightBracket,

    /// <summary>A plus sign.</summary>
    Plus,

    /// <summary>A minus sign.</summary>
    Minus,

    /// <summary>An asterisk.</summary>
    Star,

    /// <summary>A slash.</summary>
    Slash,

    /// <summary>An ampersand.</summary>
    Ampersand,

    /// <summary>An exclamation mark.</summary>
    Bang,

    /// <summary>A dot used as bitwise OR.</summary>
    Dot,

    /// <summary>A left parenthesis.</summary>
    LeftParen,

    /// <summary>A right parenthesis.</summary>
    RightParen,

    /// <summary>An equals sign.</summary>
    Equals,

    /// <summary>A less-than sign.</summary>
    Less,

    /// <summary>A greater-than sign.</summary>
    Greater,

    /// <summary>A line ending.</summary>
    NewLine,

    /// <summary>The end of the token stream.</summary>
    End,
}