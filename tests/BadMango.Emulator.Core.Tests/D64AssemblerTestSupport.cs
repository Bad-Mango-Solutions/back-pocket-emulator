// <copyright file="D64AssemblerTestSupport.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Tests;

using BadMango.Emulator.Assembler;

/// <summary>
/// Shared helpers for D64 assembler tests. Encodings are written independently of the production encoder.
/// </summary>
internal static class D64AssemblerTestSupport
{
    /// <summary>
    /// Assembles source that is expected to succeed.
    /// </summary>
    /// <param name="source">The assembly source.</param>
    /// <returns>The payload bytes.</returns>
    public static byte[] AssembleOk(string source)
    {
        D64AssemblyResult result = Assemble(source);
        Assert.That(result.Succeeded, Is.True, string.Join('\n', result.Diagnostics));
        return result.Payload;
    }

    /// <summary>
    /// Assembles source against the in-memory assembler API.
    /// </summary>
    /// <param name="source">The assembly source.</param>
    /// <returns>The assembly result.</returns>
    public static D64AssemblyResult Assemble(string source)
    {
        return D64Assembler.Assemble(source, "test.asm", new EmptyReader());
    }

    /// <summary>
    /// Asserts that assembly fails with a diagnostic at the expected location.
    /// </summary>
    /// <param name="source">The assembly source.</param>
    /// <param name="file">The expected diagnostic file.</param>
    /// <param name="line">The expected 1-based line.</param>
    /// <param name="column">The expected 1-based column.</param>
    /// <param name="fragment">A fragment of the expected message.</param>
    public static void AssertDiagnostic(string source, string file, int line, int column, string fragment)
    {
        D64AssemblyResult result = Assemble(source);
        Assert.That(result.Succeeded, Is.False);
        Assert.That(result.Diagnostics, Is.Not.Empty);
        Assert.That(result.Diagnostics[0].File, Is.EqualTo(file));
        Assert.That(result.Diagnostics[0].Line, Is.EqualTo(line));
        Assert.That(result.Diagnostics[0].Column, Is.EqualTo(column));
        Assert.That(result.Diagnostics[0].Message, Does.Contain(fragment).IgnoreCase);
        Assert.That(result.Diagnostics[0].ToString(), Does.StartWith($"{file}:{line}:{column}: error:"));
    }

    /// <summary>
    /// Encodes a first opcode unit independently of the production encoder.
    /// </summary>
    /// <param name="opcode">The opcode.</param>
    /// <param name="form">The form.</param>
    /// <param name="rd">The Rd field.</param>
    /// <param name="rs">The Rs field.</param>
    /// <returns>The little-endian unit bytes.</returns>
    public static byte[] Unit(byte opcode, byte form, byte rd, byte rs)
    {
        ushort unit = (ushort)((opcode << 10) | (form << 8) | (rd << 4) | rs);
        return [(byte)unit, (byte)(unit >> 8)];
    }

    /// <summary>
    /// Encodes a signed 32-bit little-endian value.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>The encoded bytes.</returns>
    public static byte[] I32(int value) => U32(unchecked((uint)value));

    /// <summary>
    /// Encodes an unsigned 32-bit little-endian value.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>The encoded bytes.</returns>
    public static byte[] U32(uint value)
    {
        return [(byte)value, (byte)(value >> 8), (byte)(value >> 16), (byte)(value >> 24)];
    }

    /// <summary>
    /// Encodes a signed 64-bit little-endian value.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>The encoded bytes.</returns>
    public static byte[] I64(long value) => U64(unchecked((ulong)value));

    /// <summary>
    /// Encodes an unsigned 64-bit little-endian value.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>The encoded bytes.</returns>
    public static byte[] U64(ulong value)
    {
        return [.. U32((uint)value), .. U32((uint)(value >> 32))];
    }

    /// <summary>
    /// Concatenates independently written encoding parts.
    /// </summary>
    /// <param name="parts">The parts to join.</param>
    /// <returns>The combined bytes.</returns>
    public static byte[] Concat(params byte[][] parts)
    {
        List<byte> bytes = [];
        foreach (byte[] part in parts)
        {
            bytes.AddRange(part);
        }

        return [.. bytes];
    }

    private sealed class EmptyReader : ID64SourceReader
    {
        public bool TryRead(string path, out string sourceText)
        {
            sourceText = string.Empty;
            return false;
        }
    }
}