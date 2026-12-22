// <copyright file="PixelBufferPresenter.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

using System.Buffers;
using System.Runtime.InteropServices;

using BadMango.Emulator.Devices;

/// <summary>
/// A pooled BGRA8888 canvas that implements <see cref="IFramePresenter"/>.
/// </summary>
/// <remarks>
/// This is the drawing surface for glyph views, test fakes, and non-Avalonia front-ends.
/// It keeps no <c>WriteableBitmap</c>.
/// </remarks>
public sealed class PixelBufferPresenter : IFramePresenter
{
    private const int BytesPerPixel = sizeof(uint);

    private IMemoryOwner<byte>? bufferOwner;
    private Memory<byte> buffer;
    private bool disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="PixelBufferPresenter"/> class.
    /// </summary>
    /// <param name="width">The width in pixels.</param>
    /// <param name="height">The height in pixels.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when <paramref name="width"/> or <paramref name="height"/> is less than or equal to zero.
    /// </exception>
    public PixelBufferPresenter(int width, int height)
    {
        Resize(width, height);
    }

    /// <inheritdoc />
    public int Width { get; private set; }

    /// <inheritdoc />
    public int Height { get; private set; }

    /// <summary>
    /// Gets the row stride in pixels.
    /// </summary>
    public int Stride => Width;

    /// <summary>
    /// Gets the pixel data as a span of BGRA8888 values.
    /// </summary>
    /// <returns>A span of pixels that can be written to directly.</returns>
    /// <exception cref="ObjectDisposedException">Thrown when the presenter has been disposed.</exception>
    public Span<uint> GetPixels()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        return MemoryMarshal.Cast<byte, uint>(buffer.Span);
    }

    /// <summary>
    /// Fills the entire buffer with the specified color.
    /// </summary>
    /// <param name="color">The BGRA color value to fill with.</param>
    /// <exception cref="ObjectDisposedException">Thrown when the presenter has been disposed.</exception>
    public void Fill(uint color) => Clear(color);

    /// <summary>
    /// Sets a single pixel at the specified coordinates.
    /// </summary>
    /// <param name="x">The x-coordinate of the pixel.</param>
    /// <param name="y">The y-coordinate of the pixel.</param>
    /// <param name="color">The BGRA color value.</param>
    /// <exception cref="ObjectDisposedException">Thrown when the presenter has been disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when coordinates are outside the buffer bounds.
    /// </exception>
    public void SetPixel(int x, int y, uint color)
    {
        ObjectDisposedException.ThrowIf(disposed, this);

        if (x < 0 || x >= Width)
        {
            throw new ArgumentOutOfRangeException(nameof(x), x, $"X coordinate must be between 0 and {Width - 1}.");
        }

        if (y < 0 || y >= Height)
        {
            throw new ArgumentOutOfRangeException(nameof(y), y, $"Y coordinate must be between 0 and {Height - 1}.");
        }

        GetPixels()[(y * Width) + x] = color;
    }

    /// <inheritdoc />
    public void Present(VideoFrame frame)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        VideoFrameInfo info = frame.Info;
        EnsureGeometry(info.Width, info.Height);
        Present(frame.Pixels.Span, info.Stride);
    }

    /// <inheritdoc />
    public void Present(ReadOnlySpan<uint> pixels, int stride)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentOutOfRangeException.ThrowIfLessThan(stride, Width);
        int required = ((Height - 1) * stride) + Width;
        if (pixels.Length < required)
        {
            throw new ArgumentException(
                $"Source span length {pixels.Length} is shorter than the {Width}x{Height} frame with stride {stride}.",
                nameof(pixels));
        }

        Span<uint> destination = GetPixels();
        if (stride == Width)
        {
            pixels[..(Width * Height)].CopyTo(destination);
            return;
        }

        for (int y = 0; y < Height; y++)
        {
            pixels.Slice(y * stride, Width).CopyTo(destination.Slice(y * Width, Width));
        }
    }

    /// <inheritdoc />
    public void Clear(uint color)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        GetPixels().Fill(color);
    }

    /// <inheritdoc />
    public void Resize(int width, int height)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);

        if (bufferOwner is not null && Width == width && Height == height)
        {
            return;
        }

        bufferOwner?.Dispose();
        Width = width;
        Height = height;
        int byteSize = width * height * BytesPerPixel;
        bufferOwner = MemoryPool<byte>.Shared.Rent(byteSize);
        buffer = bufferOwner.Memory[..byteSize];
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        bufferOwner?.Dispose();
        bufferOwner = null;
        buffer = default;
        disposed = true;
    }

    private void EnsureGeometry(int width, int height)
    {
        if (width != Width || height != Height)
        {
            throw new ArgumentException(
                $"Frame geometry {width}x{height} does not match presenter {Width}x{Height}.");
        }
    }
}