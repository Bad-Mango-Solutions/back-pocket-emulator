// <copyright file="ID64SourceReader.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Assembler;

/// <summary>
/// Reads included D64 assembly source files for <see cref="D64Assembler"/>.
/// </summary>
public interface ID64SourceReader
{
    /// <summary>
    /// Attempts to read an included source file.
    /// </summary>
    /// <param name="path">The resolved include path.</param>
    /// <param name="sourceText">The file text when the read succeeds.</param>
    /// <returns><see langword="true"/> when the file exists and can be read.</returns>
    bool TryRead(string path, out string sourceText);
}