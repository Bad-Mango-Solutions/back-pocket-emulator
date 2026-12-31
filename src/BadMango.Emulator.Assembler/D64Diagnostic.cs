// <copyright file="D64Diagnostic.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Assembler;

/// <summary>
/// One assembler diagnostic with a source location.
/// </summary>
/// <param name="file">The source file path used in the diagnostic.</param>
/// <param name="line">The 1-based line number.</param>
/// <param name="column">The 1-based column counted in Unicode characters.</param>
/// <param name="message">The diagnostic message.</param>
public sealed class D64Diagnostic(string file, int line, int column, string message)
{
    /// <summary>Gets the source file path used in the diagnostic.</summary>
    public string File { get; } = file;

    /// <summary>Gets the 1-based line number.</summary>
    public int Line { get; } = line;

    /// <summary>Gets the 1-based column counted in Unicode characters.</summary>
    public int Column { get; } = column;

    /// <summary>Gets the diagnostic message.</summary>
    public string Message { get; } = message;

    /// <summary>
    /// Formats the diagnostic as <c>file:line:column: error: message</c>.
    /// </summary>
    /// <returns>The formatted diagnostic line.</returns>
    public override string ToString()
    {
        return $"{File}:{Line}:{Column}: error: {Message}";
    }
}