// <copyright file="RgbSignal.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// One finished RGB picture: 560×192 BGRA8888 pixels with alpha <c>0xFF</c>.
/// </summary>
/// <remarks>
/// A sealed class because it owns the pixel array. The output has already mapped hardware
/// colors. Constructing the signal allocates; filling it does not.
/// <see cref="Sequence"/> and <see cref="Cycle"/> stay 0 until a frame is published.
/// </remarks>
public sealed class RgbSignal : IRgbSignal, ISignalPublication, IDebugPoisonable
{
    /// <summary>
    /// Pixels produced for one scanner fetch.
    /// </summary>
    public const int PixelsPerFetch = 14;

    /// <summary>
    /// Pixels in one active RGB line.
    /// </summary>
    public const int ActiveWidth = ScannerAddress.FetchesPerLine * PixelsPerFetch;

    private readonly uint[] pixels = new uint[ScannerAddress.DisplayLines * ActiveWidth];
    private ulong sequenceValue;
    private ulong cycleValue;

    /// <summary>
    /// Gets the frame width in pixels.
    /// </summary>
    /// <value><see cref="ActiveWidth"/>.</value>
    public int Width => ActiveWidth;

    /// <summary>
    /// Gets the frame height in pixels.
    /// </summary>
    /// <value><see cref="ScannerAddress.DisplayLines"/>.</value>
    public int Height => ScannerAddress.DisplayLines;

    /// <summary>
    /// Gets the row stride in pixels.
    /// </summary>
    /// <value><see cref="ActiveWidth"/>.</value>
    public int Stride => ActiveWidth;

    /// <summary>
    /// Gets the finished BGRA8888 pixels. The output has already applied its palette.
    /// </summary>
    /// <value>The pixel buffer. Valid only while the producing lease is held.</value>
    public ReadOnlyMemory<uint> Pixels => pixels;

    /// <summary>
    /// Gets the frame sequence this signal was generated from.
    /// </summary>
    /// <value>Zero until the hub publishes the signal. Published sequences start at 1.</value>
    public ulong Sequence { get => sequenceValue; }

    /// <summary>
    /// Gets the machine cycle this signal was captured at.
    /// </summary>
    /// <value>Zero until the hub publishes the signal.</value>
    public ulong Cycle { get => cycleValue; }

    /// <summary>
    /// Gets the writable pixel buffer. Generation overwrites every pixel.
    /// </summary>
    internal Span<uint> PixelBuffer => pixels;

    /// <inheritdoc />
    void ISignalPublication.SetPublication(ulong sequence, ulong cycle)
    {
        sequenceValue = sequence;
        cycleValue = cycle;
    }

    /// <inheritdoc />
    void IDebugPoisonable.Poison() => Array.Fill(pixels, VideoPoison.Pixel);
}