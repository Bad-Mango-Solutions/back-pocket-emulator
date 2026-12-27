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

    /// <summary>
    /// Hi-res columns stored for one 6-color line.
    /// </summary>
    public const int HiResColumns = ScannerAddress.FetchesPerLine * 7;

    private readonly uint[] pixels = new uint[ScannerAddress.DisplayLines * ActiveWidth];
    private readonly byte[] hiResBits = new byte[ScannerAddress.DisplayLines * HiResColumns];
    private readonly byte[] hiResPalette = new byte[ScannerAddress.DisplayLines * ScannerAddress.FetchesPerLine];
    private readonly bool[] sixColorFetches = new bool[ScannerAddress.DisplayLines * ScannerAddress.FetchesPerLine];
    private readonly bool[] textFetches = new bool[ScannerAddress.DisplayLines * ScannerAddress.FetchesPerLine];
    private ulong sequenceValue;
    private ulong cycleValue;
    private uint borderColor = 0xFF000000;
    private int pixelAspectX = 1;
    private int pixelAspectY = 2;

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
    /// Gets the opaque border color for the area outside the active picture.
    /// </summary>
    /// <value>Opaque black <c>0xFF000000</c>. Pocket2e has no border.</value>
    public uint BorderColor => borderColor;

    /// <summary>
    /// Gets the horizontal term of the source pixel aspect ratio (PAR) hint for one RGB pixel.
    /// </summary>
    /// <value>
    /// <c>1</c>: Pocket2e RGB pixels are 1:2. This is the shape of a single pixel,
    /// not the whole visible display aspect ratio.
    /// </value>
    public int PixelAspectX => pixelAspectX;

    /// <summary>
    /// Gets the vertical term of the source pixel aspect ratio (PAR) hint for one RGB pixel.
    /// </summary>
    /// <value>
    /// <c>2</c>: Pocket2e RGB pixels are 1:2, twice as tall as they are wide.
    /// This is the shape of a single pixel, not the whole visible display aspect ratio.
    /// </value>
    public int PixelAspectY => pixelAspectY;

    /// <summary>
    /// Gets the writable pixel buffer. Generation overwrites every pixel.
    /// </summary>
    internal Span<uint> PixelBuffer => pixels;

    /// <summary>
    /// Gets the 6-color hi-res fetch flags for line <paramref name="y"/>.
    /// </summary>
    /// <param name="y">Display-relative line.</param>
    /// <returns>One flag per fetch. Only set fetches are 6-color hi-res.</returns>
    public ReadOnlySpan<bool> SixColorFetches(int y) =>
        sixColorFetches.AsSpan(y * ScannerAddress.FetchesPerLine, ScannerAddress.FetchesPerLine);

    /// <inheritdoc />
    public ReadOnlySpan<bool> TextFetches(int y) =>
        textFetches.AsSpan(y * ScannerAddress.FetchesPerLine, ScannerAddress.FetchesPerLine);

    /// <summary>
    /// Gets the 280 hi-res bits stored for line <paramref name="y"/>.
    /// </summary>
    /// <param name="y">Display-relative line.</param>
    /// <returns>The stored bits.</returns>
    public ReadOnlySpan<byte> HiResBits(int y) =>
        hiResBits.AsSpan(y * HiResColumns, HiResColumns);

    /// <summary>
    /// Gets the 40 palette bits stored for line <paramref name="y"/>.
    /// </summary>
    /// <param name="y">Display-relative line.</param>
    /// <returns>The stored palette bits.</returns>
    public ReadOnlySpan<byte> HiResPalette(int y) =>
        hiResPalette.AsSpan(y * ScannerAddress.FetchesPerLine, ScannerAddress.FetchesPerLine);

    /// <summary>
    /// Records the 6-color source for one line. Generation calls this for every line.
    /// </summary>
    /// <param name="y">Display-relative line.</param>
    /// <param name="fetches">One flag per fetch. Only set fetches are 6-color hi-res.</param>
    /// <param name="bits">The 280 hi-res bits.</param>
    /// <param name="palette">The 40 palette bits.</param>
    public void SetSixColorLine(int y, ReadOnlySpan<bool> fetches, ReadOnlySpan<byte> bits, ReadOnlySpan<byte> palette)
    {
        fetches.CopyTo(sixColorFetches.AsSpan(y * ScannerAddress.FetchesPerLine, ScannerAddress.FetchesPerLine));
        bits.CopyTo(hiResBits.AsSpan(y * HiResColumns, HiResColumns));
        palette.CopyTo(hiResPalette.AsSpan(y * ScannerAddress.FetchesPerLine, ScannerAddress.FetchesPerLine));
    }

    /// <summary>
    /// Records which fetches on one line are text. Generation calls this for every line.
    /// </summary>
    /// <param name="y">Display-relative line.</param>
    /// <param name="fetches">One flag per fetch. Only set fetches are text.</param>
    public void SetTextFetches(int y, ReadOnlySpan<bool> fetches) =>
        fetches.CopyTo(textFetches.AsSpan(y * ScannerAddress.FetchesPerLine, ScannerAddress.FetchesPerLine));

    /// <inheritdoc />
    void ISignalPublication.SetPublication(ulong sequence, ulong cycle)
    {
        sequenceValue = sequence;
        cycleValue = cycle;
    }

    /// <inheritdoc />
    void IDebugPoisonable.Poison()
    {
        Array.Fill(pixels, VideoPoison.Pixel);
        Array.Clear(hiResBits);
        Array.Clear(hiResPalette);
        Array.Clear(sixColorFetches);
        Array.Clear(textFetches);
    }

    /// <summary>
    /// Records streamed border and pixel-aspect metadata on a reconstructed signal.
    /// </summary>
    /// <param name="border">Opaque BGRA8888 border color.</param>
    /// <param name="aspectX">Horizontal PAR term.</param>
    /// <param name="aspectY">Vertical PAR term.</param>
    internal void SetDisplayMetadata(uint border, int aspectX, int aspectY)
    {
        borderColor = border;
        pixelAspectX = aspectX;
        pixelAspectY = aspectY;
    }
}