// <copyright file="D64Parser.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Assembler;

using BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Parses tokenized D64 assembly source into statements.
/// </summary>
internal sealed class D64Parser
{
    private readonly List<D64Token> tokens;
    private readonly string file;
    private readonly List<D64Diagnostic> diagnostics;
    private int index;

    /// <summary>
    /// Initializes a new instance of the <see cref="D64Parser"/> class.
    /// </summary>
    /// <param name="tokenList">The tokens.</param>
    /// <param name="filePath">The diagnostic file path.</param>
    /// <param name="diagnosticList">The diagnostic sink.</param>
    public D64Parser(List<D64Token> tokenList, string filePath, List<D64Diagnostic> diagnosticList)
    {
        tokens = tokenList;
        file = filePath;
        diagnostics = diagnosticList;
    }

    private D64Token Current => tokens[index];

    /// <summary>
    /// Parses the token stream.
    /// </summary>
    /// <returns>The parsed statements.</returns>
    public List<D64Statement> Parse()
    {
        List<D64Statement> statements = [];
        while (!Is(D64TokenKind.End))
        {
            if (Is(D64TokenKind.NewLine))
            {
                Advance();
                continue;
            }

            statements.Add(ParseStatement());
        }

        return statements;
    }

    /// <summary>
    /// Attempts to parse a general register or alias.
    /// </summary>
    /// <param name="text">The candidate text.</param>
    /// <param name="register">The register number when parsing succeeds.</param>
    /// <returns><see langword="true"/> when the text names a general register.</returns>
    internal static bool TryParseRegister(string text, out byte register)
    {
        if (text.Equals("A", StringComparison.OrdinalIgnoreCase))
        {
            register = 0;
            return true;
        }

        if (text.Equals("X", StringComparison.OrdinalIgnoreCase))
        {
            register = 1;
            return true;
        }

        if (text.Equals("Y", StringComparison.OrdinalIgnoreCase))
        {
            register = 2;
            return true;
        }

        if (text.Equals("D", StringComparison.OrdinalIgnoreCase))
        {
            register = 3;
            return true;
        }

        if (text.Equals("SP", StringComparison.OrdinalIgnoreCase))
        {
            register = 15;
            return true;
        }

        if (text.Length >= 2 && (text[0] is 'R' or 'r'))
        {
            string digits = text[1..];
            if ((digits == "0" || (digits[0] != '0' && digits.Length <= 2))
                && byte.TryParse(digits, out byte number)
                && number <= 15)
            {
                register = number;
                return true;
            }
        }

        register = 0;
        return false;
    }

    /// <summary>
    /// Attempts to parse a system register.
    /// </summary>
    /// <param name="text">The candidate text.</param>
    /// <param name="id">The system-register id when parsing succeeds.</param>
    /// <returns><see langword="true"/> when the text names a system register.</returns>
    internal static bool TryParseSystemRegister(string text, out byte id)
    {
        id = text.ToUpperInvariant() switch
        {
            "P" => 0,
            "SR" => 2,
            "PTBR" => 3,
            "ASID" => 4,
            "VBAR" => 5,
            "FAR" => 6,
            "FSC" => 7,
            "MODE" => 8,
            _ => 255,
        };
        return id != 255;
    }

    private static bool IsOperandTerminator(D64TokenKind kind)
    {
        return kind is D64TokenKind.Comma or D64TokenKind.NewLine or D64TokenKind.End;
    }

    private D64Statement ParseStatement()
    {
        D64Token first = Current;
        D64Statement statement = new(file, first.Line, first.Column);
        ParseLabel(statement);
        if (Is(D64TokenKind.NewLine) || Is(D64TokenKind.End))
        {
            statement.Kind = D64StatementKind.Empty;
            return statement;
        }

        if (Is(D64TokenKind.Identifier) && IsEqualsAhead())
        {
            ParseEqualsEquate(statement);
            FinishLine();
            return statement;
        }

        if (Is(D64TokenKind.Directive))
        {
            ParseDirective(statement);
            FinishLine();
            return statement;
        }

        if (Is(D64TokenKind.Identifier))
        {
            ParseInstruction(statement);
            FinishLine();
            return statement;
        }

        Error(Current, "Expected an instruction, directive or constant definition.");
        SkipToLineEnd();
        statement.Kind = D64StatementKind.Empty;
        return statement;
    }

    private void ParseLabel(D64Statement statement)
    {
        if (Is(D64TokenKind.LocalLabel))
        {
            D64Token token = Advance();
            bool colon = Match(D64TokenKind.Colon);
            statement.Label = CreateLocalLabel(token, colon);
            return;
        }

        if (!Is(D64TokenKind.Identifier))
        {
            return;
        }

        D64Token identifier = Current;
        if (Peek(1).Kind == D64TokenKind.Colon)
        {
            Advance();
            Advance();
            statement.Label = new D64LabelDefinition(identifier.Text, 0, identifier.Line, identifier.Column);
            return;
        }

        if (IsKnownOperator(identifier.Text) || Peek(1).Kind == D64TokenKind.Equals)
        {
            return;
        }

        Advance();
        statement.Label = new D64LabelDefinition(identifier.Text, 0, identifier.Line, identifier.Column);
    }

    private D64LabelDefinition CreateLocalLabel(D64Token token, bool colon)
    {
        _ = colon;
        int number = (int)token.Number;
        if (number is < 1 or > 255)
        {
            Error(token, "Local labels are decimal 1 through 255 followed by '$'.");
        }

        return new D64LabelDefinition(token.Text, number, token.Line, token.Column);
    }

    private void ParseEqualsEquate(D64Statement statement)
    {
        D64Token name = Advance();
        Advance();
        statement.Kind = D64StatementKind.Equate;
        statement.Operator = name.Text;
        statement.EquateExpression = ParseExpression(allowByteSelectors: true);
        statement.Label = new D64LabelDefinition(name.Text, 0, name.Line, name.Column);
    }

    private void ParseDirective(D64Statement statement)
    {
        D64Token directive = Advance();
        statement.Kind = D64StatementKind.Directive;
        statement.Operator = directive.Text;
        statement.Column = directive.Column;
        string name = directive.Text.ToUpperInvariant();
        if (name is ".EQU")
        {
            if (statement.Label is null || statement.Label.LocalNumber != 0)
            {
                Error(directive, "A constant name must precede .EQU.");
            }
            else
            {
                statement.Kind = D64StatementKind.Equate;
                statement.Operator = statement.Label.Name;
                statement.EquateExpression = ParseExpression(allowByteSelectors: true);
            }

            return;
        }

        if (name is ".INCLUDE" or ".CPU")
        {
            if (!Is(D64TokenKind.String))
            {
                Error(Current, $"Expected a quoted string after {directive.Text}.");
                return;
            }

            D64Token text = Advance();
            if (name == ".INCLUDE")
            {
                statement.IncludePath = text.Text;
            }
            else
            {
                statement.Operands.Add(new D64StringOperand(text.Text, text.Line, text.Column));
            }

            return;
        }

        ParseOperandList(statement, allowStrings: name is ".BYTE" or ".DB");
    }

    private void ParseInstruction(D64Statement statement)
    {
        D64Token mnemonic = Advance();
        statement.Kind = D64StatementKind.Instruction;
        statement.Operator = mnemonic.Text;
        statement.Column = mnemonic.Column;
        if (Is(D64TokenKind.NewLine) || Is(D64TokenKind.End))
        {
            return;
        }

        ParseOperandList(statement, allowStrings: false);
    }

    private void ParseOperandList(D64Statement statement, bool allowStrings)
    {
        if (Is(D64TokenKind.NewLine) || Is(D64TokenKind.End))
        {
            return;
        }

        statement.Operands.Add(ParseOperand(allowStrings));
        while (Match(D64TokenKind.Comma))
        {
            statement.Operands.Add(ParseOperand(allowStrings));
        }
    }

    private D64Operand ParseOperand(bool allowStrings)
    {
        D64Token start = Current;
        if (allowStrings && Is(D64TokenKind.String))
        {
            D64Token text = Advance();
            return new D64StringOperand(text.Text, text.Line, text.Column);
        }

        if (Match(D64TokenKind.Hash))
        {
            D64Expression expression = ParseExpression(allowByteSelectors: true);
            return new D64ImmediateOperand(expression, start.Line, start.Column);
        }

        if (Match(D64TokenKind.LeftBracket))
        {
            return ParseMemory(start);
        }

        if (Is(D64TokenKind.Identifier) && TryParseRegister(Current.Text, out byte register) && IsOperandTerminator(Peek(1).Kind))
        {
            D64Token token = Advance();
            return new D64RegisterOperand(register, token.Line, token.Column);
        }

        if (Is(D64TokenKind.Identifier) && TryParseSystemRegister(Current.Text, out byte systemId) && IsOperandTerminator(Peek(1).Kind))
        {
            D64Token token = Advance();
            return new D64SystemRegisterOperand(systemId, token.Line, token.Column);
        }

        D64Expression value = ParseExpression(allowByteSelectors: true);
        return new D64ExpressionOperand(value, start.Line, start.Column);
    }

    private D64Operand ParseMemory(D64Token start)
    {
        if (Is(D64TokenKind.Identifier) && Current.Text.Equals("PC", StringComparison.OrdinalIgnoreCase))
        {
            Advance();
            if (!Is(D64TokenKind.Plus) && !Is(D64TokenKind.Minus))
            {
                Error(Current, "Expected '+' or '-' after PC.");
                SkipMemoryRemainder();
                return new D64MemoryOperand(D64MemoryKind.PcRelative, 0, new D64LiteralExpression(0, start.Line, start.Column), start.Line, start.Column);
            }

            D64Expression pcDisplacement = ParseExpression(allowByteSelectors: false);
            Expect(D64TokenKind.RightBracket, "Expected ']' after the memory operand.");
            return new D64MemoryOperand(D64MemoryKind.PcRelative, 0, pcDisplacement, start.Line, start.Column);
        }

        if (Is(D64TokenKind.Identifier) && TryParseRegister(Current.Text, out byte baseRegister))
        {
            Advance();
            if (Match(D64TokenKind.RightBracket))
            {
                return new D64MemoryOperand(D64MemoryKind.Register, baseRegister, null, start.Line, start.Column);
            }

            if (Is(D64TokenKind.Plus) || Is(D64TokenKind.Minus))
            {
                if (Is(D64TokenKind.Plus) && Peek(1).Kind == D64TokenKind.Identifier && TryParseRegister(Peek(1).Text, out byte indexRegister))
                {
                    return ParseIndexedMemory(start, baseRegister, indexRegister);
                }

                if (Is(D64TokenKind.Minus) && Peek(1).Kind == D64TokenKind.Identifier && TryParseRegister(Peek(1).Text, out _))
                {
                    Error(Current, "Indexed memory requires '+' before the index register.");
                    SkipMemoryRemainder();
                    return new D64MemoryOperand(D64MemoryKind.Indexed, baseRegister, null, start.Line, start.Column);
                }

                D64Expression displacement = ParseExpression(allowByteSelectors: false);
                Expect(D64TokenKind.RightBracket, "Expected ']' after the memory operand.");
                return new D64MemoryOperand(D64MemoryKind.Displacement, baseRegister, displacement, start.Line, start.Column);
            }

            Error(Current, "Expected ']', '+' or '-' in the memory operand.");
            SkipMemoryRemainder();
            return new D64MemoryOperand(D64MemoryKind.Register, baseRegister, null, start.Line, start.Column);
        }

        D64Expression address = ParseExpression(allowByteSelectors: false);
        Expect(D64TokenKind.RightBracket, "Expected ']' after the memory operand.");
        return new D64MemoryOperand(D64MemoryKind.Absolute, 0, address, start.Line, start.Column);
    }

    private D64MemoryOperand ParseIndexedMemory(D64Token start, byte baseRegister, byte indexRegister)
    {
        Advance();
        Advance();
        D64Expression? scale = null;
        if (Match(D64TokenKind.Star))
        {
            scale = ParseUnary(allowByteSelectors: false);
        }

        D64Expression? displacement = null;
        if (Is(D64TokenKind.Plus) || Is(D64TokenKind.Minus))
        {
            displacement = ParseExpression(allowByteSelectors: false);
        }

        Expect(D64TokenKind.RightBracket, "Expected ']' after the memory operand.");
        return new D64MemoryOperand(D64MemoryKind.Indexed, baseRegister, displacement, start.Line, start.Column, indexRegister, scale);
    }

    private D64Expression ParseExpression(bool allowByteSelectors)
    {
        return ParseOr(allowByteSelectors);
    }

    private D64Expression ParseOr(bool allowByteSelectors)
    {
        D64Expression left = ParseXor(allowByteSelectors);
        while (Is(D64TokenKind.Dot))
        {
            D64Token op = Advance();
            D64Expression right = ParseXor(allowByteSelectors: false);
            left = new D64BinaryExpression(D64BinaryOperator.Or, left, right, op.Line, op.Column);
        }

        return left;
    }

    private D64Expression ParseXor(bool allowByteSelectors)
    {
        D64Expression left = ParseAnd(allowByteSelectors);
        while (Is(D64TokenKind.Bang))
        {
            D64Token op = Advance();
            D64Expression right = ParseAnd(allowByteSelectors: false);
            left = new D64BinaryExpression(D64BinaryOperator.Xor, left, right, op.Line, op.Column);
        }

        return left;
    }

    private D64Expression ParseAnd(bool allowByteSelectors)
    {
        D64Expression left = ParseAdd(allowByteSelectors);
        while (Is(D64TokenKind.Ampersand))
        {
            D64Token op = Advance();
            D64Expression right = ParseAdd(allowByteSelectors: false);
            left = new D64BinaryExpression(D64BinaryOperator.And, left, right, op.Line, op.Column);
        }

        return left;
    }

    private D64Expression ParseAdd(bool allowByteSelectors)
    {
        D64Expression left = ParseMul(allowByteSelectors);
        while (Is(D64TokenKind.Plus) || Is(D64TokenKind.Minus))
        {
            D64Token op = Advance();
            D64Expression right = ParseMul(allowByteSelectors: false);
            D64BinaryOperator binary = op.Kind == D64TokenKind.Plus ? D64BinaryOperator.Add : D64BinaryOperator.Subtract;
            left = new D64BinaryExpression(binary, left, right, op.Line, op.Column);
        }

        return left;
    }

    private D64Expression ParseMul(bool allowByteSelectors)
    {
        D64Expression left = ParseUnary(allowByteSelectors);
        while (Is(D64TokenKind.Star) || Is(D64TokenKind.Slash))
        {
            D64Token op = Advance();
            D64Expression right = ParseUnary(allowByteSelectors: false);
            D64BinaryOperator binary = op.Kind == D64TokenKind.Star ? D64BinaryOperator.Multiply : D64BinaryOperator.Divide;
            left = new D64BinaryExpression(binary, left, right, op.Line, op.Column);
        }

        return left;
    }

    private D64Expression ParseUnary(bool allowByteSelectors)
    {
        if (Is(D64TokenKind.Plus) || Is(D64TokenKind.Minus) || (allowByteSelectors && (Is(D64TokenKind.Less) || Is(D64TokenKind.Greater))))
        {
            D64Token op = Advance();
            D64Expression operand = ParseUnary(allowByteSelectors: false);
            D64UnaryOperator unary = op.Kind switch
            {
                D64TokenKind.Plus => D64UnaryOperator.Plus,
                D64TokenKind.Minus => D64UnaryOperator.Minus,
                D64TokenKind.Less => D64UnaryOperator.LowByte,
                _ => D64UnaryOperator.HighByte,
            };
            return new D64UnaryExpression(unary, operand, op.Line, op.Column);
        }

        if (!allowByteSelectors && (Is(D64TokenKind.Less) || Is(D64TokenKind.Greater)))
        {
            Error(Current, "Byte selectors are allowed only at the start of an operand.");
        }

        return ParsePrimary();
    }

    private D64Expression ParsePrimary()
    {
        D64Token token = Current;
        if (Match(D64TokenKind.LeftParen))
        {
            D64Expression inner = ParseExpression(allowByteSelectors: true);
            Expect(D64TokenKind.RightParen, "Expected ')'.");
            return inner;
        }

        if (Is(D64TokenKind.Number) || Is(D64TokenKind.Character))
        {
            Advance();
            return new D64LiteralExpression(token.Number, token.Line, token.Column);
        }

        if (Is(D64TokenKind.Star))
        {
            Advance();
            return new D64CurrentAddressExpression(token.Line, token.Column);
        }

        if (Is(D64TokenKind.Identifier))
        {
            Advance();
            return new D64SymbolExpression(token.Text, 0, token.Line, token.Column);
        }

        if (Is(D64TokenKind.LocalLabel))
        {
            Advance();
            return new D64SymbolExpression(token.Text, (int)token.Number, token.Line, token.Column);
        }

        Error(token, "Expected an expression.");
        if (!Is(D64TokenKind.NewLine) && !Is(D64TokenKind.End) && !Is(D64TokenKind.Comma) && !Is(D64TokenKind.RightBracket) && !Is(D64TokenKind.RightParen))
        {
            Advance();
        }

        return new D64LiteralExpression(0, token.Line, token.Column);
    }

    private void FinishLine()
    {
        if (!Is(D64TokenKind.NewLine) && !Is(D64TokenKind.End))
        {
            Error(Current, "Unexpected token at the end of the line.");
            SkipToLineEnd();
        }
    }

    private void SkipToLineEnd()
    {
        while (!Is(D64TokenKind.NewLine) && !Is(D64TokenKind.End))
        {
            Advance();
        }
    }

    private void SkipMemoryRemainder()
    {
        while (!Is(D64TokenKind.RightBracket) && !Is(D64TokenKind.NewLine) && !Is(D64TokenKind.End))
        {
            Advance();
        }

        Match(D64TokenKind.RightBracket);
    }

    private bool IsEqualsAhead()
    {
        return Peek(1).Kind == D64TokenKind.Equals;
    }

    private bool IsKnownOperator(string text)
    {
        if (D64MnemonicLookup.TryGetByMnemonic(text, out _))
        {
            return true;
        }

        return text.Equals("HCALL", StringComparison.OrdinalIgnoreCase)
            || text.Equals("VMCALL", StringComparison.OrdinalIgnoreCase)
            || text.Equals("KCALL", StringComparison.OrdinalIgnoreCase)
            || text.Equals("COP", StringComparison.OrdinalIgnoreCase)
            || text.Equals("LEA", StringComparison.OrdinalIgnoreCase)
            || text.Equals("MOVE", StringComparison.OrdinalIgnoreCase)
            || text.Equals("FILL", StringComparison.OrdinalIgnoreCase);
    }

    private D64Token Peek(int offset)
    {
        int target = Math.Min(index + offset, tokens.Count - 1);
        return tokens[target];
    }

    private bool Is(D64TokenKind kind) => Current.Kind == kind;

    private D64Token Advance()
    {
        D64Token token = Current;
        if (index < tokens.Count - 1)
        {
            index++;
        }

        return token;
    }

    private bool Match(D64TokenKind kind)
    {
        if (!Is(kind))
        {
            return false;
        }

        Advance();
        return true;
    }

    private void Expect(D64TokenKind kind, string message)
    {
        if (!Match(kind))
        {
            Error(Current, message);
        }
    }

    private void Error(D64Token token, string message)
    {
        diagnostics.Add(new D64Diagnostic(file, token.Line, token.Column, message));
    }
}