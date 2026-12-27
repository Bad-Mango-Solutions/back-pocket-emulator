// <copyright file="HostBgraFrame.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Contracts;

/// <summary>
/// A finished true-resolution BGRA8888 frame. This is not a lease on <c>VideoFrame</c> and it does not reference the video device.
/// </summary>
/// <param name="Sequence">The frame sequence.</param>
/// <param name="Cycle">The machine cycle the frame was captured at.</param>
/// <param name="Width">The width in pixels.</param>
/// <param name="Height">The height in pixels.</param>
/// <param name="StrideBytes">The row stride in bytes. At least <paramref name="Width"/> times 4.</param>
/// <param name="Bgra">BGRA8888 pixels. The publisher must not mutate the buffer after publish.</param>
/// <param name="BorderColor">Opaque BGRA8888 border color. Default opaque black <c>0xFF000000</c>.</param>
/// <param name="PixelAspectX">Horizontal term of the source pixel aspect ratio. Default <c>1</c>.</param>
/// <param name="PixelAspectY">Vertical term of the source pixel aspect ratio. Default <c>2</c>.</param>
/// <param name="HintFetchesPerLine">Text-fetch flags on each hint line. <c>0</c> when hints are empty.</param>
/// <param name="HintLineCount">Lines covered by <paramref name="TextFetches"/>. <c>0</c> when hints are empty.</param>
/// <param name="TextFetches">Packed text-fetch bits, LSB-first. Empty when the frame carries no hints.</param>
/// <remarks>
/// RGB outputs publish this for a thin client and may also publish <see cref="HostRgbSignal"/>.
/// Composite outputs may publish this as the host's default decode, in addition to
/// <see cref="HostCompositeSignal"/>. The frame is never scanline-doubled, phosphor-softened,
/// or picture-dialed. The loopback does not copy.
/// </remarks>
public sealed record HostBgraFrame(
    ulong Sequence,
    ulong Cycle,
    int Width,
    int Height,
    int StrideBytes,
    ReadOnlyMemory<byte> Bgra,
    uint BorderColor = 0xFF000000,
    int PixelAspectX = 1,
    int PixelAspectY = 2,
    int HintFetchesPerLine = 0,
    int HintLineCount = 0,
    ReadOnlyMemory<byte> TextFetches = default);