// <copyright file="HostCompositeSignal.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Contracts;

/// <summary>
/// A raw composite signal a client can decode. This is the in-process value, not a second wire layout.
/// </summary>
/// <param name="Sequence">The frame sequence. Sequences start at 1 in the video pipeline. The loopback stores the value it is given.</param>
/// <param name="Cycle">The machine cycle the signal was captured at.</param>
/// <param name="Width">The dot width. The pipeline's composite output is 560.</param>
/// <param name="Height">The line count. The pipeline's composite output is 192.</param>
/// <param name="Dots">Packed little-endian dot bytes. Length must equal <paramref name="Height"/> times <paramref name="StrideWords"/> times 8. The publisher must not mutate the buffer after publish.</param>
/// <param name="LineFlags">One flag byte per line. Length must be at least <paramref name="Height"/>. The publisher must not mutate the buffer after publish.</param>
/// <param name="StrideWords">Words stored for each line. Default <c>9</c>.</param>
/// <param name="BorderColor">Opaque BGRA8888 border color. Default opaque black <c>0xFF000000</c>.</param>
/// <param name="PixelAspectX">Horizontal term of the source pixel aspect ratio. Default <c>1</c>.</param>
/// <param name="PixelAspectY">Vertical term of the source pixel aspect ratio. Default <c>2</c>.</param>
/// <remarks>
/// The shared-memory and network encoding is <c>BPEVSTR1</c> kind 1. A host publishes this value
/// and the loopback hands the same instance back. <paramref name="Dots"/> may wrap the
/// little-endian byte view of leased <c>ulong</c> words.
/// </remarks>
public sealed record HostCompositeSignal(
    ulong Sequence,
    ulong Cycle,
    int Width,
    int Height,
    ReadOnlyMemory<byte> Dots,
    ReadOnlyMemory<byte> LineFlags,
    int StrideWords = 9,
    uint BorderColor = 0xFF000000,
    int PixelAspectX = 1,
    int PixelAspectY = 2);