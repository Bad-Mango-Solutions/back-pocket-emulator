// <copyright file="D64LittleEndian.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

using System.Buffers.Binary;
using System.Runtime.CompilerServices;

/// <summary>
/// Shared little-endian access over a byte span. The helper holds no mutable state.
/// </summary>
internal static class D64LittleEndian
{
    /// <summary>
    /// Reads a little-endian value from <paramref name="span"/>.
    /// </summary>
    /// <param name="span">The source bytes.</param>
    /// <returns>The zero-extended value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ulong Read(ReadOnlySpan<byte> span) =>
        span.Length switch
        {
            1 => span[0],
            2 => BinaryPrimitives.ReadUInt16LittleEndian(span),
            4 => BinaryPrimitives.ReadUInt32LittleEndian(span),
            8 => BinaryPrimitives.ReadUInt64LittleEndian(span),
            _ => ReadSlow(span),
        };

    /// <summary>
    /// Writes the low bits of <paramref name="value"/> to <paramref name="span"/>.
    /// </summary>
    /// <param name="span">The destination bytes.</param>
    /// <param name="value">The value whose low bits are stored.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Write(Span<byte> span, ulong value)
    {
        switch (span.Length)
        {
            case 1:
                span[0] = (byte)value;
                break;
            case 2:
                BinaryPrimitives.WriteUInt16LittleEndian(span, (ushort)value);
                break;
            case 4:
                BinaryPrimitives.WriteUInt32LittleEndian(span, (uint)value);
                break;
            case 8:
                BinaryPrimitives.WriteUInt64LittleEndian(span, value);
                break;
            default:
                WriteSlow(span, value);
                break;
        }
    }

    private static ulong ReadSlow(ReadOnlySpan<byte> span)
    {
        ulong value = 0;
        for (int i = 0; i < span.Length; i++)
        {
            value |= (ulong)span[i] << (8 * i);
        }

        return value;
    }

    private static void WriteSlow(Span<byte> span, ulong value)
    {
        for (int i = 0; i < span.Length; i++)
        {
            span[i] = (byte)(value >> (8 * i));
        }
    }
}