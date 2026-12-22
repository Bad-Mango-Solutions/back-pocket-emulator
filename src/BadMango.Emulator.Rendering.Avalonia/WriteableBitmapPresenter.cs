// <copyright file="WriteableBitmapPresenter.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering.Avalonia;

using System.Runtime.InteropServices;

using BadMango.Emulator.Devices;
using BadMango.Emulator.Rendering;

using global::Avalonia;
using global::Avalonia.Media.Imaging;
using global::Avalonia.Platform;

/// <summary>
/// Presents BGRA8888 frames by copying once into a locked <see cref="WriteableBitmap"/> framebuffer.
/// </summary>
/// <remarks>
/// The presenter owns the bitmap and disposes it. It keeps no CPU-side canvas.
/// Row copies respect both the source stride and the locked framebuffer's <c>RowBytes</c>.
/// </remarks>
public sealed class WriteableBitmapPresenter : IWriteableBitmapPresenter
{
    private const int BytesPerPixel = sizeof(uint);
    private const double BitmapDpi = 96;

    private WriteableBitmap? bitmap;
    private bool disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="WriteableBitmapPresenter"/> class.
    /// </summary>
    /// <param name="width">The width in pixels.</param>
    /// <param name="height">The height in pixels.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when <paramref name="width"/> or <paramref name="height"/> is less than or equal to zero.
    /// </exception>
    public WriteableBitmapPresenter(int width, int height)
    {
        Resize(width, height);
    }

    /// <inheritdoc />
    public int Width { get; private set; }

    /// <inheritdoc />
    public int Height { get; private set; }

    /// <inheritdoc />
    public WriteableBitmap Bitmap
    {
        get
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            return bitmap!;
        }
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

        using ILockedFramebuffer framebuffer = bitmap!.Lock();
        CopyRowsToFramebuffer(pixels, stride, framebuffer.Address, framebuffer.RowBytes, Width, Height);
    }

    /// <inheritdoc />
    public void Clear(uint color)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        using ILockedFramebuffer framebuffer = bitmap!.Lock();
        FillFramebuffer(framebuffer.Address, framebuffer.RowBytes, Width, Height, color);
    }

    /// <inheritdoc />
    public void Resize(int width, int height)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);

        if (bitmap is not null && Width == width && Height == height)
        {
            return;
        }

        bitmap?.Dispose();
        Width = width;
        Height = height;
        bitmap = new WriteableBitmap(
            new PixelSize(width, height),
            new Vector(BitmapDpi, BitmapDpi),
            PixelFormat.Bgra8888,
            AlphaFormat.Premul);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        bitmap?.Dispose();
        bitmap = null;
        disposed = true;
    }

    /// <summary>
    /// Copies source rows into a destination framebuffer, honoring both strides.
    /// </summary>
    /// <param name="source">The BGRA8888 source pixels.</param>
    /// <param name="sourceStride">The source row stride in pixels.</param>
    /// <param name="destination">The locked framebuffer address.</param>
    /// <param name="destinationRowBytes">The destination row stride in bytes.</param>
    /// <param name="width">The number of pixels to copy from each row.</param>
    /// <param name="height">The number of rows to copy.</param>
    internal static void CopyRowsToFramebuffer(
        ReadOnlySpan<uint> source,
        int sourceStride,
        nint destination,
        int destinationRowBytes,
        int width,
        int height)
    {
        int rowBytes = width * BytesPerPixel;
        if (destinationRowBytes < rowBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(destinationRowBytes),
                destinationRowBytes,
                $"Destination RowBytes must be at least {rowBytes}.");
        }

        unsafe
        {
            byte* destBase = (byte*)destination;
            for (int y = 0; y < height; y++)
            {
                ReadOnlySpan<byte> sourceRow = MemoryMarshal.AsBytes(source.Slice(y * sourceStride, width));
                var destRow = new Span<byte>(destBase + (y * destinationRowBytes), rowBytes);
                sourceRow.CopyTo(destRow);
            }
        }
    }

    private static void FillFramebuffer(nint destination, int destinationRowBytes, int width, int height, uint color)
    {
        int rowBytes = width * BytesPerPixel;
        if (destinationRowBytes < rowBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(destinationRowBytes),
                destinationRowBytes,
                $"Destination RowBytes must be at least {rowBytes}.");
        }

        unsafe
        {
            byte* destBase = (byte*)destination;
            for (int y = 0; y < height; y++)
            {
                var destRow = new Span<uint>(destBase + (y * destinationRowBytes), width);
                destRow.Fill(color);
            }
        }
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