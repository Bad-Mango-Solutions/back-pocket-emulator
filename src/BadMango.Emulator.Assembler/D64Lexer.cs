// <copyright file="D64Lexer.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Assembler;

using System.Globalization;
using System.Text;

/// <summary>
/// Tokenizes D64 assembly source.
/// </summary>
internal sealed class D64Lexer
{
    private readonly string source;
    private readonly string file;
    private readonly List<D64Diagnostic> diagnostics;
    private int index;
    private int line = 1;
    private int column = 1;

    /// <summary>
    /// Initializes a new instance of the <see cref="D64Lexer"/> class.
    /// </summary>
    /// <param name="sourceText">The source text.</param>
    /// <param name="filePath">The diagnostic file path.</param>
    /// <param name="diagnosticList">The diagnostic sink.</param>
    public D64Lexer(string sourceText, string filePath, List<D64Diagnostic> diagnosticList)
    {
        source = sourceText.Length > 0 && sourceText[0] == '\uFEFF' ? sourceText[1..] : sourceText;
        file = filePath;
        diagnostics = diagnosticList;
    }

    /// <summary>
    /// Tokenizes the source.
    /// </summary>
    /// <returns>The token list, ending with an end token.</returns>
    public List<D64Token> Tokenize()
    {
        List<D64Token> tokens = [];
        while (index < source.Length)
        {
            char current = source[index];
            if (current is ' ' or '\t')
            {
                Advance();
                continue;
            }

            if (current == '\r')
            {
                Advance();
                if (index < source.Length && source[index] == '\n')
                {
                    Advance();
                }

                tokens.Add(new D64Token(D64TokenKind.NewLine, string.Empty, line - 1, column));
                continue;
            }

            if (current == '\n')
            {
                int newlineColumn = column;
                Advance();
                tokens.Add(new D64Token(D64TokenKind.NewLine, string.Empty, line - 1, newlineColumn));
                continue;
            }

            if (current == ';')
            {
                SkipComment();
                continue;
            }

            tokens.Add(ReadToken());
        }

        tokens.Add(new D64Token(D64TokenKind.End, string.Empty, line, column));
        return tokens;
    }

    private static bool IsExpressionValueChar(char value)
    {
        return IsIdentifierPart(value) || value is ')' or ']' or '*' or '$' or '\'' or '"';
    }

    private static bool IsIdentifierStart(char value) => char.IsAsciiLetter(value) || value == '_';

    private static bool IsIdentifierPart(char value) => char.IsAsciiLetterOrDigit(value) || value == '_';

    private static bool IsHexDigit(char value) => char.IsAsciiHexDigit(value);

    private static bool IsOctalDigit(char value) => value is >= '0' and <= '7';

    private static bool IsBinaryDigit(char value) => value is '0' or '1';

    private static int HexValue(char value)
    {
        return value switch
        {
            >= '0' and <= '9' => value - '0',
            >= 'A' and <= 'F' => value - 'A' + 10,
            >= 'a' and <= 'f' => value - 'a' + 10,
            _ => 0,
        };
    }

    private D64Token ReadToken()
    {
        int startLine = line;
        int startColumn = column;
        char current = source[index];

        if (IsIdentifierStart(current))
        {
            return ReadIdentifier(startLine, startColumn);
        }

        if (char.IsAsciiDigit(current))
        {
            return ReadNumberOrLocalLabel(startLine, startColumn);
        }

        return current switch
        {
            '$' => ReadRadixNumber(startLine, startColumn, 16, IsHexDigit),
            '@' => ReadRadixNumber(startLine, startColumn, 8, IsOctalDigit),
            '%' => ReadRadixNumber(startLine, startColumn, 2, IsBinaryDigit),
            '\'' => ReadCharacter(startLine, startColumn),
            '"' => ReadString(startLine, startColumn),
            '.' => ReadDot(startLine, startColumn),
            ',' => Single(D64TokenKind.Comma, startLine, startColumn),
            ':' => Single(D64TokenKind.Colon, startLine, startColumn),
            '#' => Single(D64TokenKind.Hash, startLine, startColumn),
            '[' => Single(D64TokenKind.LeftBracket, startLine, startColumn),
            ']' => Single(D64TokenKind.RightBracket, startLine, startColumn),
            '+' => Single(D64TokenKind.Plus, startLine, startColumn),
            '-' => Single(D64TokenKind.Minus, startLine, startColumn),
            '*' => Single(D64TokenKind.Star, startLine, startColumn),
            '/' => Single(D64TokenKind.Slash, startLine, startColumn),
            '&' => Single(D64TokenKind.Ampersand, startLine, startColumn),
            '!' => Single(D64TokenKind.Bang, startLine, startColumn),
            '(' => Single(D64TokenKind.LeftParen, startLine, startColumn),
            ')' => Single(D64TokenKind.RightParen, startLine, startColumn),
            '=' => Single(D64TokenKind.Equals, startLine, startColumn),
            '<' => Single(D64TokenKind.Less, startLine, startColumn),
            '>' => Single(D64TokenKind.Greater, startLine, startColumn),
            _ => Unexpected(startLine, startColumn),
        };
    }

    private D64Token ReadIdentifier(int startLine, int startColumn)
    {
        int start = index;
        Advance();
        while (index < source.Length && IsIdentifierPart(source[index]))
        {
            Advance();
        }

        return new D64Token(D64TokenKind.Identifier, source[start..index], startLine, startColumn);
    }

    private D64Token ReadNumberOrLocalLabel(int startLine, int startColumn)
    {
        int start = index;
        while (index < source.Length && char.IsAsciiDigit(source[index]))
        {
            Advance();
        }

        if (index < source.Length && source[index] == '$' && (index + 1 >= source.Length || !IsHexDigit(source[index + 1])))
        {
            string digits = source[start..index];
            Advance();
            if (!int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out int localNumber))
            {
                diagnostics.Add(new D64Diagnostic(file, startLine, startColumn, "Local label number is out of range."));
                localNumber = 0;
            }

            return new D64Token(D64TokenKind.LocalLabel, digits + "$", startLine, startColumn, localNumber);
        }

        string text = source[start..index];
        if (!Int128.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out Int128 value))
        {
            diagnostics.Add(new D64Diagnostic(file, startLine, startColumn, "Integer literal is out of range."));
            value = 0;
        }

        return new D64Token(D64TokenKind.Number, text, startLine, startColumn, value);
    }

    private D64Token ReadRadixNumber(int startLine, int startColumn, int radix, Func<char, bool> isDigit)
    {
        Advance();
        int start = index;
        while (index < source.Length && isDigit(source[index]))
        {
            Advance();
        }

        if (start == index)
        {
            diagnostics.Add(new D64Diagnostic(file, startLine, startColumn, "Expected digits after the radix prefix."));
            return new D64Token(D64TokenKind.Number, source[(start - 1)..index], startLine, startColumn, 0);
        }

        Int128 value = 0;
        bool overflow = false;
        for (int i = start; i < index; i++)
        {
            int digit = HexValue(source[i]);
            try
            {
                checked
                {
                    value = (value * radix) + digit;
                }
            }
            catch (OverflowException)
            {
                overflow = true;
                break;
            }
        }

        if (overflow)
        {
            diagnostics.Add(new D64Diagnostic(file, startLine, startColumn, "Integer literal is out of range."));
            value = 0;
        }

        return new D64Token(D64TokenKind.Number, source[(start - 1)..index], startLine, startColumn, value);
    }

    private D64Token ReadCharacter(int startLine, int startColumn)
    {
        Advance();
        StringBuilder builder = new();
        while (index < source.Length && source[index] != '\'' && source[index] is not '\r' and not '\n')
        {
            builder.Append(source[index]);
            Advance();
        }

        if (index >= source.Length || source[index] != '\'')
        {
            diagnostics.Add(new D64Diagnostic(file, line, column, "Unterminated character literal."));
            return new D64Token(D64TokenKind.Character, builder.ToString(), startLine, startColumn, 0);
        }

        Advance();
        string text = builder.ToString();
        if (text.Length is < 1 or > 2)
        {
            diagnostics.Add(new D64Diagnostic(file, startLine, startColumn, "Character literals contain one or two characters."));
            return new D64Token(D64TokenKind.Character, text, startLine, startColumn, 0);
        }

        foreach (char character in text)
        {
            if (character > 0x7F)
            {
                diagnostics.Add(new D64Diagnostic(file, startLine, startColumn, "Character literals must be ASCII."));
                return new D64Token(D64TokenKind.Character, text, startLine, startColumn, 0);
            }
        }

        Int128 value = text[0];
        if (text.Length == 2)
        {
            value |= (Int128)text[1] << 8;
        }

        return new D64Token(D64TokenKind.Character, text, startLine, startColumn, value);
    }

    private D64Token ReadString(int startLine, int startColumn)
    {
        Advance();
        StringBuilder builder = new();
        while (index < source.Length && source[index] != '"' && source[index] is not '\r' and not '\n')
        {
            builder.Append(source[index]);
            if (char.IsHighSurrogate(source[index]) && index + 1 < source.Length && char.IsLowSurrogate(source[index + 1]))
            {
                builder.Append(source[index + 1]);
            }

            Advance();
        }

        if (index >= source.Length || source[index] != '"')
        {
            diagnostics.Add(new D64Diagnostic(file, line, column, "Unterminated string literal."));
            return new D64Token(D64TokenKind.String, builder.ToString(), startLine, startColumn);
        }

        Advance();
        return new D64Token(D64TokenKind.String, builder.ToString(), startLine, startColumn);
    }

    private D64Token ReadDot(int startLine, int startColumn)
    {
        bool precededByValue = index > 0 && IsExpressionValueChar(source[index - 1]);
        if (!precededByValue && index + 1 < source.Length && IsIdentifierStart(source[index + 1]))
        {
            int start = index;
            Advance();
            while (index < source.Length && IsIdentifierPart(source[index]))
            {
                Advance();
            }

            return new D64Token(D64TokenKind.Directive, source[start..index], startLine, startColumn);
        }

        return Single(D64TokenKind.Dot, startLine, startColumn);
    }

    private D64Token Single(D64TokenKind kind, int startLine, int startColumn)
    {
        string text = source[index].ToString();
        Advance();
        return new D64Token(kind, text, startLine, startColumn);
    }

    private D64Token Unexpected(int startLine, int startColumn)
    {
        diagnostics.Add(new D64Diagnostic(file, startLine, startColumn, $"Unexpected character '{source[index]}'."));
        Advance();
        return new D64Token(D64TokenKind.Identifier, string.Empty, startLine, startColumn);
    }

    private void SkipComment()
    {
        while (index < source.Length && source[index] is not '\r' and not '\n')
        {
            Advance();
        }
    }

    private void Advance()
    {
        if (index >= source.Length)
        {
            return;
        }

        char current = source[index];
        index++;
        if (current == '\n' || (current == '\r' && (index >= source.Length || source[index] != '\n')))
        {
            line++;
            column = 1;
            return;
        }

        if (current == '\r')
        {
            return;
        }

        if (char.IsHighSurrogate(current) && index < source.Length && char.IsLowSurrogate(source[index]))
        {
            index++;
        }

        column++;
    }
}