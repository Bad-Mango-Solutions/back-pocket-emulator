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
    /// <param name="manager">Reusable manager for the same array view. Replaced when the source array changes.</param>
    /// <returns>A byte view of the same storage.</returns>
    /// <exception cref="NotSupportedException">Thrown when the host is not little-endian.</exception>
    internal static ReadOnlyMemory<byte> AsBytes<T>(ReadOnlyMemory<T> memory, ref ArrayViewManager<T>? manager)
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
            if (manager is null || !manager.Matches(segment.Array, segment.Offset, segment.Count))
            {
                manager = new ArrayViewManager<T>(segment.Array, segment.Offset, segment.Count);
            }

            return manager.Memory;
        }

        return MemoryMarshal.AsBytes(memory.Span).ToArray();
    }

    /// <summary>
    /// Wraps <paramref name="memory"/> as bytes. Prefer the overload that reuses a manager on hot paths.
    /// </summary>
    /// <typeparam name="T">The unmanaged element type.</typeparam>
    /// <param name="memory">The source memory.</param>
    /// <returns>A byte view of the same storage.</returns>
    internal static ReadOnlyMemory<byte> AsBytes<T>(ReadOnlyMemory<T> memory)
        where T : unmanaged
    {
        ArrayViewManager<T>? manager = null;
        return AsBytes(memory, ref manager);
    }

    /// <summary>
    /// Reusable byte view of one unmanaged array segment.
    /// </summary>
    /// <typeparam name="T">The unmanaged element type.</typeparam>
    internal sealed class ArrayViewManager<T> : MemoryManager<byte>
        where T : unmanaged
    {
        private readonly T[] array;
        private readonly int start;
        private readonly int length;

        /// <summary>
        /// Initializes a new instance of the <see cref="ArrayViewManager{T}"/> class.
        /// </summary>
        /// <param name="array">The source array.</param>
        /// <param name="start">The starting element index.</param>
        /// <param name="length">The element count.</param>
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

        /// <summary>
        /// Reports whether this view still covers the same array segment.
        /// </summary>
        /// <param name="candidate">The candidate array.</param>
        /// <param name="offset">The candidate offset.</param>
        /// <param name="count">The candidate length.</param>
        /// <returns><see langword="true"/> when the view matches.</returns>
        internal bool Matches(T[] candidate, int offset, int count) =>
            ReferenceEquals(array, candidate) && start == offset && length == count;

        /// <inheritdoc />
        protected override void Dispose(bool disposing)
        {
        }
    }
}