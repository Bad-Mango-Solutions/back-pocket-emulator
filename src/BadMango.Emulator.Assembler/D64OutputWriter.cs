// <copyright file="D64OutputWriter.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Assembler;

using System.Text;

/// <summary>
/// Writes assembler payload and symbol bytes.
/// </summary>
public static class D64OutputWriter
{
    /// <summary>
    /// Encodes symbols as UTF-8 without BOM and with LF endings.
    /// </summary>
    /// <param name="symbols">The symbols to write.</param>
    /// <returns>The symbol file bytes.</returns>
    public static byte[] WriteSymbols(IReadOnlyList<D64Symbol> symbols)
    {
        ArgumentNullException.ThrowIfNull(symbols);

        D64Symbol[] ordered = [.. symbols];
        Array.Sort(ordered, CompareSymbols);

        StringBuilder builder = new();
        foreach (D64Symbol symbol in ordered)
        {
            builder.Append("0x");
            builder.Append(symbol.Value.ToString("X16"));
            builder.Append('\t');
            builder.Append(symbol.Kind == D64SymbolKind.Label ? "label" : "constant");
            builder.Append('\t');
            builder.Append(symbol.Name);
            builder.Append('\n');
        }

        return Encoding.UTF8.GetBytes(builder.ToString());
    }

    /// <summary>
    /// Writes the payload and symbol files after both byte arrays are complete.
    /// </summary>
    /// <param name="payloadPath">The payload output path.</param>
    /// <param name="payload">The payload bytes.</param>
    /// <param name="symbolPath">The symbol output path.</param>
    /// <param name="symbolBytes">The symbol file bytes.</param>
    public static void WriteFiles(string payloadPath, byte[] payload, string symbolPath, byte[] symbolBytes)
    {
        ArgumentException.ThrowIfNullOrEmpty(payloadPath);
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentException.ThrowIfNullOrEmpty(symbolPath);
        ArgumentNullException.ThrowIfNull(symbolBytes);

        bool payloadCreated = !File.Exists(payloadPath);
        bool symbolsCreated = !File.Exists(symbolPath);
        try
        {
            File.WriteAllBytes(payloadPath, payload);
            File.WriteAllBytes(symbolPath, symbolBytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDeleteCreated(payloadPath, payloadCreated);
            TryDeleteCreated(symbolPath, symbolsCreated);
            throw;
        }
    }

    private static int CompareSymbols(D64Symbol left, D64Symbol right)
    {
        int valueCompare = left.Value.CompareTo(right.Value);
        return valueCompare != 0
            ? valueCompare
            : string.Compare(left.Name.ToUpperInvariant(), right.Name.ToUpperInvariant(), StringComparison.Ordinal);
    }

    private static void TryDeleteCreated(string path, bool created)
    {
        if (!created || !File.Exists(path))
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The original write failure is already being reported by the caller.
            _ = ex.Message;
        }
    }
}