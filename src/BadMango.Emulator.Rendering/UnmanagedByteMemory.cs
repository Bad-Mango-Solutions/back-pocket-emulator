// <copyright file="UnmanagedByteMemory.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

using System.Buffers;
using System.Runtime.InteropServices;

/// <summary>
/// Zero-copy byte view of an unmanaged <see cref="ReadOnlyMemory{T}"/>.
/// </summary>
internal static class UnmanagedByteMemory
{
    /// <summary>
    /// Wraps <paramref name="memory"/> as bytes without copying when the source is array-backed.
    /// </summary>
    /// <typeparam name="T">The unmanaged element type.</typeparam>
    /// <param name="memory">The source memory.</param>
    /// <returns>A byte view of the same storage.</returns>
    /// <exception cref="NotSupportedException">Thrown when the host is not little-endian.</exception>
    internal static ReadOnlyMemory<byte> AsBytes<T>(ReadOnlyMemory<T> memory)
        where T : unmanaged
    {
        if (!BitConverter.IsLittleEndian)
        {
            throw new NotSupportedException("A byte view of unmanaged memory requires a little-endian host.");
        }

        if (memory.IsEmpty)
        {
            return ReadOnlyMemory<byte>.Empty;
        }

        if (MemoryMarshal.TryGetArray(memory, out ArraySegment<T> segment) && segment.Array is not null)
        {
            return new ArrayViewManager<T>(segment.Array, segment.Offset, segment.Count).Memory;
        }

        return MemoryMarshal.AsBytes(memory.Span).ToArray();
    }

    private sealed class ArrayViewManager<T> : MemoryManager<byte>
        where T : unmanaged
    {
        private readonly T[] array;
        private readonly int start;
        private readonly int length;

        internal ArrayViewManager(T[] array, int start, int length)
        {
            this.array = array;
            this.start = start;
            this.length = length;
        }

        /// <inheritdoc />
        public override Span<byte> GetSpan() => MemoryMarshal.AsBytes(array.AsSpan(start, length));

        /// <inheritdoc />
        public override MemoryHandle Pin(int elementIndex = 0) =>
            throw new NotSupportedException("Pinning a byte view is not supported.");

        /// <inheritdoc />
        public override void Unpin()
        {
        }

        /// <inheritdoc />
        protected override void Dispose(bool disposing)
        {
        }
    }
}