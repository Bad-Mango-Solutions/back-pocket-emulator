// <copyright file="IDisplaySurface.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

using BadMango.Emulator.Devices;

/// <summary>
/// Transforms a true-resolution decoded frame into the image a subscriber presents.
/// </summary>
/// <remarks>
/// Implementations are subscriber-side. The GPU CRT shader pass (#1054) runs after a
/// CRT surface without changing decoder geometry or <see cref="DisplaySurfaceOptions"/>.
/// Native frame dimensions come from the source geometry; this layer never assumes
/// 560×192. Presented geometry and the presented pixel-aspect multiplier come from
/// both the surface and the source pixel aspect ratio (PAR) hint.
/// </remarks>
public interface IDisplaySurface
{
    /// <summary>
    /// Gets the stable surface id, such as <c>crt</c> or <c>lcd</c>.
    /// </summary>
    string Id { get; }

    /// <summary>
    /// Gets the name shown in a display-options menu.
    /// </summary>
    string DisplayName { get; }

    /// <summary>
    /// Gets the options this instance was constructed with.
    /// </summary>
    DisplaySurfaceOptions Options { get; }

    /// <summary>
    /// Gets the presented pixel aspect ratio multiplier for <paramref name="sourcePixelAspectY"/>.
    /// </summary>
    /// <param name="sourcePixelAspectY">
    /// Source pixel aspect ratio (PAR) hint: the vertical-to-horizontal shape of one source
    /// pixel. <c>2</c> is 1:2 non-square dots; <c>1</c> is square 1:1 pixels. This is not
    /// the whole visible display aspect ratio (DAR) such as 4:3 or 16:9.
    /// </param>
    /// <returns>
    /// The vertical stretch a presenter applies to the presented pixels. CRT doubling
    /// already compensates a source PAR of 2, so CRT returns 1. LCD/LED returns the
    /// source PAR so a 1:2 frame stretches to the same picture area. Direct returns 1.
    /// </returns>
    int GetPresentedPixelAspectY(int sourcePixelAspectY = 2);

    /// <summary>
    /// Gets the pixel geometry <see cref="Present"/> will write for <paramref name="source"/>.
    /// </summary>
    /// <param name="source">The true-resolution decoded geometry.</param>
    /// <param name="sourcePixelAspectY">
    /// Source pixel aspect ratio (PAR) hint: the vertical-to-horizontal shape of one source
    /// pixel. CRT doubles scanlines only when this is <c>2</c>. This is not the whole
    /// visible display aspect ratio (DAR).
    /// </param>
    /// <returns>The presented width, height, and stride.</returns>
    VideoFrameGeometry GetOutputGeometry(VideoFrameGeometry source, int sourcePixelAspectY = 2);

    /// <summary>
    /// Writes the presented frame for <paramref name="source"/>.
    /// </summary>
    /// <param name="source">The true-resolution BGRA pixels.</param>
    /// <param name="sourceGeometry">The decoded geometry.</param>
    /// <param name="hints">Optional text-fetch metadata for CRT phosphor softening.</param>
    /// <param name="destination">The presented destination pixels.</param>
    /// <param name="sourcePixelAspectY">
    /// Source pixel aspect ratio (PAR) hint: the vertical-to-horizontal shape of one source
    /// pixel. CRT doubles scanlines only when this is <c>2</c>. This is not the whole
    /// visible display aspect ratio (DAR).
    /// </param>
    void Present(
        ReadOnlySpan<uint> source,
        VideoFrameGeometry sourceGeometry,
        DisplayFrameHints hints,
        Span<uint> destination,
        int sourcePixelAspectY = 2);
}