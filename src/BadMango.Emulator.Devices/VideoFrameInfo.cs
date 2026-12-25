// <copyright file="VideoFrameInfo.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Identity and geometry of a leased BGRA8888 frame. Pixels are always BGRA8888.
/// </summary>
/// <param name="Sequence">The frame sequence. Published frames start at 1; 0 means none yet.</param>
/// <param name="Cycle">The machine cycle the frame was captured at.</param>
/// <param name="Width">The frame width in pixels.</param>
/// <param name="Height">The frame height in pixels.</param>
/// <param name="Stride">The row stride in pixels.</param>
/// <param name="BorderColor">
/// Opaque BGRA8888 border color for the area outside the active picture.
/// The default is opaque black <c>0xFF000000</c>.
/// </param>
/// <param name="PixelAspectX">
/// Horizontal term of the source pixel aspect ratio (PAR) hint. Together with
/// <paramref name="PixelAspectY"/> this is the <c>PixelAspectX : PixelAspectY</c> shape of
/// one source pixel, not the whole visible display aspect ratio (DAR). The default is
/// <c>1</c>, matching Pocket2e.
/// </param>
/// <param name="PixelAspectY">
/// Vertical term of the source pixel aspect ratio (PAR) hint. Together with
/// <paramref name="PixelAspectX"/> this is the <c>PixelAspectX : PixelAspectY</c> shape of
/// one source pixel. <c>1:2</c> means 1:2 non-square dots that are twice as tall as they
/// are wide. <c>1:1</c> means square pixels. This is not the whole visible display aspect
/// ratio (DAR) such as 4:3 or 16:9. The default is <c>2</c>, matching Pocket2e.
/// </param>
public readonly record struct VideoFrameInfo(
    ulong Sequence,
    ulong Cycle,
    int Width,
    int Height,
    int Stride,
    uint BorderColor = 0xFF000000,
    int PixelAspectX = 1,
    int PixelAspectY = 2);