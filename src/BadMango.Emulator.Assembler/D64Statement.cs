// <copyright file="D64Statement.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Assembler;

/// <summary>
/// One parsed source statement.
/// </summary>
internal sealed class D64Statement
{
    /// <summary>
    /// Initializes a new instance of the <see cref="D64Statement"/> class.
    /// </summary>
    /// <param name="file">The diagnostic file path.</param>
    /// <param name="line">The 1-based line.</param>
    /// <param name="column">The 1-based column of the first token.</param>
    public D64Statement(string file, int line, int column)
    {
        File = file;
        Line = line;
        Column = column;
    }

    /// <summary>Gets the diagnostic file path.</summary>
    public string File { get; }

    /// <summary>Gets the 1-based line.</summary>
    public int Line { get; }

    /// <summary>Gets or sets the 1-based column of the operator or first token.</summary>
    public int Column { get; set; }

    /// <summary>Gets or sets the label defined on this line.</summary>
    public D64LabelDefinition? Label { get; set; }

    /// <summary>Gets or sets the statement kind.</summary>
    public D64StatementKind Kind { get; set; }

    /// <summary>Gets or sets the mnemonic or directive text.</summary>
    public string Operator { get; set; } = string.Empty;

    /// <summary>Gets the operands.</summary>
    public List<D64Operand> Operands { get; } = [];

    /// <summary>Gets or sets the equate expression.</summary>
    public D64Expression? EquateExpression { get; set; }

    /// <summary>Gets or sets the include path.</summary>
    public string? IncludePath { get; set; }

    /// <summary>Gets or sets the resolved include path.</summary>
    public string? ResolvedIncludePath { get; set; }

    /// <summary>Gets or sets the included statements.</summary>
    public List<D64Statement>? IncludedStatements { get; set; }
}