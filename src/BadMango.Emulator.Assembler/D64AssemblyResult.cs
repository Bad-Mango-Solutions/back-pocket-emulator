// <copyright file="D64AssemblyResult.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Assembler;

/// <summary>
/// Result of one in-memory D64 assembly.
/// </summary>
public sealed class D64AssemblyResult
{
    /// <summary>
    /// Initializes a new instance of the <see cref="D64AssemblyResult"/> class.
    /// </summary>
    /// <param name="succeeded">Whether assembly succeeded.</param>
    /// <param name="payload">The raw payload bytes. Empty when assembly failed.</param>
    /// <param name="symbolBytes">The UTF-8 symbol file bytes. Empty when assembly failed.</param>
    /// <param name="diagnostics">The diagnostics produced by the failing pass, or an empty list on success.</param>
    public D64AssemblyResult(
        bool succeeded,
        byte[] payload,
        byte[] symbolBytes,
        IReadOnlyList<D64Diagnostic> diagnostics)
    {
        Succeeded = succeeded;
        Payload = payload;
        SymbolBytes = symbolBytes;
        Diagnostics = diagnostics;
    }

    /// <summary>Gets a value indicating whether assembly succeeded.</summary>
    public bool Succeeded { get; }

    /// <summary>Gets the raw payload bytes.</summary>
    public byte[] Payload { get; }

    /// <summary>Gets the UTF-8 symbol file bytes.</summary>
    public byte[] SymbolBytes { get; }

    /// <summary>Gets the diagnostics produced by the failing pass.</summary>
    public IReadOnlyList<D64Diagnostic> Diagnostics { get; }
}