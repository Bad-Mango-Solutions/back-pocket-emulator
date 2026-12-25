// <copyright file="HandBuiltRgbSignal.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering.Tests;

using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Test-only RGB signal. No <c>RgbSignal</c> exists yet, so frame tests build their own.
/// </summary>
public sealed class HandBuiltRgbSignal : IRgbSignal
{
    /// <summary>
    /// Initializes a new instance of the <see cref="HandBuiltRgbSignal"/> class.
    /// </summary>
    /// <param name="width">The number of active pixels in one row.</param>
    /// <param name="height">The number of rows.</param>
    /// <param name="stride">The number of stored pixels from one row to the next.</param>
    /// <param name="pixels">The finished BGRA8888 pixels. The signal owns this array.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="pixels"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when the array is shorter than stride times height.</exception>
    public HandBuiltRgbSignal(int width, int height, int stride, uint[] pixels)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        if (stride < width || pixels.Length < checked(stride * height))
        {
            throw new ArgumentException("The pixel array must cover stride times height.", nameof(pixels));
        }

        Width = width;
        Height = height;
        Stride = stride;
        Pixels = pixels;
    }

    /// <summary>
    /// Gets the frame width in pixels.
    /// </summary>
    /// <value>The number of active pixels in one row.</value>
    public int Width { get; }

    /// <summary>
    /// Gets the frame height in pixels.
    /// </summary>
    /// <value>The number of rows.</value>
    public int Height { get; }

    /// <summary>
    /// Gets the row stride in pixels.
    /// </summary>
    /// <value>The number of stored pixels from one row to the next.</value>
    public int Stride { get; }

    /// <summary>
    /// Gets the finished BGRA8888 pixels.
    /// </summary>
    /// <value>The pixel buffer owned by this signal.</value>
    public ReadOnlyMemory<uint> Pixels { get; }

    /// <summary>
    /// Gets the frame sequence. A hand-built signal is not a published hub frame.
    /// </summary>
    /// <value>Zero.</value>
    public ulong Sequence => 0;

    /// <summary>
    /// Gets the machine cycle. A hand-built signal has no capture cycle.
    /// </summary>
    /// <value>Zero.</value>
    public ulong Cycle => 0;

    /// <summary>
    /// Gets the opaque border color. A hand-built signal reports opaque black.
    /// </summary>
    /// <value>Opaque black <c>0xFF000000</c>.</value>
    public uint BorderColor => 0xFF000000;

    /// <summary>
    /// Gets the horizontal term of the source pixel aspect ratio (PAR) hint. A hand-built signal reports 1:2 dots.
    /// </summary>
    /// <value>
    /// <c>1</c>: paired with <see cref="PixelAspectY"/> of <c>2</c>. This is not the whole
    /// visible display aspect ratio.
    /// </value>
    public int PixelAspectX => 1;

    /// <summary>
    /// Gets the vertical term of the source pixel aspect ratio (PAR) hint. A hand-built signal reports 1:2 dots.
    /// </summary>
    /// <value>
    /// <c>2</c>: each pixel is twice as tall as it is wide. This is not the whole visible
    /// display aspect ratio.
    /// </value>
    public int PixelAspectY => 2;

    /// <summary>
    /// Gets the named signals stored as RGB frame goldens.
    /// </summary>
    /// <returns>A solid frame, a patterned frame, and a frame whose stride exceeds its width.</returns>
    public static IReadOnlyList<(string Name, HandBuiltRgbSignal Signal)> Samples() =>
    [
        ("solid", Solid()),
        ("pattern", Pattern()),
        ("padded", Padded()),
    ];

    /// <summary>
    /// Gets an opaque frame whose color is not a phosphor or lo-res palette entry.
    /// </summary>
    /// <returns>An 8×4 frame of <c>0xFF112233</c>.</returns>
    public static HandBuiltRgbSignal Solid()
    {
        const int width = 8;
        const int height = 4;
        var pixels = new uint[width * height];
        Array.Fill(pixels, 0xFF112233u);
        return new HandBuiltRgbSignal(width, height, width, pixels);
    }

    /// <summary>
    /// Gets a frame with a distinct color in every pixel, including alpha below <c>0xFF</c>.
    /// </summary>
    /// <returns>A 17×5 frame.</returns>
    public static HandBuiltRgbSignal Pattern()
    {
        const int width = 17;
        const int height = 5;
        var pixels = new uint[width * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                byte red = (byte)(x * 13);
                byte green = (byte)(y * 40);
                byte blue = (byte)((x * 3) ^ (y * 9));
                byte alpha = (byte)(128 + x + y);
                pixels[(y * width) + x] = (uint)((alpha << 24) | (red << 16) | (green << 8) | blue);
            }
        }

        return new HandBuiltRgbSignal(width, height, width, pixels);
    }

    /// <summary>
    /// Gets a frame whose stored rows are wider than the active picture.
    /// </summary>
    /// <returns>A 5×3 picture stored at stride 8. Padding pixels are <c>0xDEADBEEF</c>.</returns>
    public static HandBuiltRgbSignal Padded()
    {
        const int width = 5;
        const int height = 3;
        const int stride = 8;
        var pixels = new uint[stride * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < stride; x++)
            {
                pixels[(y * stride) + x] = x < width
                    ? 0xFF000000u | (uint)((y + 1) << 16) | (uint)((x + 1) << 8) | 0x10u
                    : 0xDEADBEEFu;
            }
        }

        return new HandBuiltRgbSignal(width, height, stride, pixels);
    }

    /// <inheritdoc />
    public ReadOnlySpan<bool> TextFetches(int y) => [];
}