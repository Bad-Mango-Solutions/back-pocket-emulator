// <copyright file="IVideoSignal.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Marker for a published video signal. Concrete markers carry the compatibility rules
/// that pair an output with a frame provider.
/// </summary>
/// <remarks>
/// Signals are pooled reference types, never ref structs, so a lease can cross an await
/// or a dispatcher callback. Published sequences start at 1; 0 means none yet.
/// </remarks>
public interface IVideoSignal
{
    /// <summary>
    /// Gets the frame sequence this signal was generated from.
    /// </summary>
    /// <value>The sequence number. Published frames start at 1; 0 means none yet.</value>
    ulong Sequence { get; }

    /// <summary>
    /// Gets the machine cycle this signal was captured at.
    /// </summary>
    /// <value>The VBlank-start cycle, or the cycle of an explicit frame request.</value>
    ulong Cycle { get; }

    /// <summary>
    /// Gets the opaque border color for the area outside the active picture.
    /// </summary>
    /// <value>BGRA8888 with alpha <c>0xFF</c>. Pocket2e reports opaque black <c>0xFF000000</c>.</value>
    uint BorderColor { get; }

    /// <summary>
    /// Gets the source pixel aspect ratio (PAR) hint: the vertical-to-horizontal shape of one source pixel.
    /// </summary>
    /// <value>
    /// <c>2</c> means each source pixel is twice as tall as it is wide (1:2 non-square dots).
    /// <c>1</c> means square 1:1 pixels. This is the shape of a single pixel, not the whole
    /// visible display aspect ratio (DAR) such as 4:3 or 16:9. Pocket2e reports <c>2</c>.
    /// </value>
    int PixelAspectY { get; }
}