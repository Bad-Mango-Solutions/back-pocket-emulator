// <copyright file="HostRgbSignal.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Contracts;

/// <summary>
/// A raw RGB signal a decoding client can use. Pixels are finished BGRA8888.
/// </summary>
/// <param name="Sequence">The frame sequence. Published sequences start at 1.</param>
/// <param name="Cycle">The machine cycle the signal was captured at.</param>
/// <param name="Width">The pixel width.</param>
/// <param name="Height">The pixel height.</param>
/// <param name="Stride">The row stride in pixels.</param>
/// <param name="Bgra">Little-endian BGRA8888 bytes. Length is at least <paramref name="Stride"/> times <paramref name="Height"/> times 4.</param>
/// <param name="FetchesPerLine">Fetches stored on each line of the side-data planes. <c>0</c> when side data is absent.</param>
/// <param name="HiResColumns">Hi-res columns stored on each line. <c>0</c> when side data is absent.</param>
/// <param name="TextFetches">Packed text-fetch bits, LSB-first. Empty when the output published no side data.</param>
/// <param name="SixColorFetches">Packed 6-color fetch bits, LSB-first. Empty when the output published no side data.</param>
/// <param name="HiResBits">One byte per hi-res column, <c>0</c> or <c>1</c>. Empty when the output published no side data.</param>
/// <param name="HiResPalette">One byte per fetch, <c>0</c> or <c>1</c>. Empty when the output published no side data.</param>
/// <param name="BorderColor">Opaque BGRA8888 border color. Default opaque black <c>0xFF000000</c>.</param>
/// <param name="PixelAspectX">Horizontal term of the source pixel aspect ratio. Default <c>1</c>.</param>
/// <param name="PixelAspectY">Vertical term of the source pixel aspect ratio. Default <c>2</c>.</param>
/// <remarks>
/// Empty side-data memories mean the output published no side data. Packed lengths follow the
/// <c>BPEVSTR1</c> kind 2 layout. The publisher must not mutate the buffers after publish.
/// </remarks>
public sealed record HostRgbSignal(
    ulong Sequence,
    ulong Cycle,
    int Width,
    int Height,
    int Stride,
    ReadOnlyMemory<byte> Bgra,
    int FetchesPerLine,
    int HiResColumns,
    ReadOnlyMemory<byte> TextFetches,
    ReadOnlyMemory<byte> SixColorFetches,
    ReadOnlyMemory<byte> HiResBits,
    ReadOnlyMemory<byte> HiResPalette,
    uint BorderColor = 0xFF000000,
    int PixelAspectX = 1,
    int PixelAspectY = 2);