// <copyright file="D64FileSourceReader.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Assembler;

using System.Text;

/// <summary>
/// Reads included source files from the host file system as UTF-8.
/// </summary>
public sealed class D64FileSourceReader : ID64SourceReader
{
    /// <inheritdoc />
    public bool TryRead(string path, out string sourceText)
    {
        if (!File.Exists(path))
        {
            sourceText = string.Empty;
            return false;
        }

        sourceText = File.ReadAllText(path, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true));
        return true;
    }
}