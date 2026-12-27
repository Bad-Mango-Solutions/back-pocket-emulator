// <copyright file="PackedBufferLease.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

using System.Buffers;

/// <summary>
/// Owns one rented packed side-data or hint buffer.
/// </summary>
internal sealed class PackedBufferLease : IDisposable
{
    private byte[]? buffer;

    /// <summary>
    /// Initializes a new instance of the <see cref="PackedBufferLease"/> class.
    /// </summary>
    /// <param name="buffer">The rented buffer.</param>
    /// <param name="length">The valid byte count.</param>
    internal PackedBufferLease(byte[] buffer, int length)
    {
        this.buffer = buffer;
        Length = length;
    }

    /// <summary>
    /// Gets the valid byte count.
    /// </summary>
    internal int Length { get; }

    /// <summary>
    /// Gets the packed bytes.
    /// </summary>
    internal ReadOnlyMemory<byte> Memory =>
        buffer is not null
            ? buffer.AsMemory(0, Length)
            : throw new ObjectDisposedException(nameof(PackedBufferLease));

    /// <summary>
    /// Gets the writable packed bytes.
    /// </summary>
    internal Span<byte> Span =>
        buffer is not null
            ? buffer.AsSpan(0, Length)
            : throw new ObjectDisposedException(nameof(PackedBufferLease));

    /// <inheritdoc />
    public void Dispose()
    {
        byte[]? owned = buffer;
        buffer = null;
        if (owned is not null)
        {
            ArrayPool<byte>.Shared.Return(owned);
        }
    }
}