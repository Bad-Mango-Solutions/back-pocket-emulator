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
/// 560×192. Presented geometry and the presented pixel aspect ratio come from both
/// the surface and the source <c>PixelAspectX : PixelAspectY</c> PAR pair.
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
    /// Gets the presented pixel aspect ratio pair for the source PAR hint.
    /// </summary>
    /// <param name="sourcePixelAspectX">
    /// Horizontal term of the source pixel aspect ratio (PAR) hint. Together with
    /// <paramref name="sourcePixelAspectY"/> this is the <c>X:Y</c> shape of one source
    /// pixel, not the whole visible display aspect ratio (DAR) such as 4:3 or 16:9.
    /// </param>
    /// <param name="sourcePixelAspectY">
    /// Vertical term of the source pixel aspect ratio (PAR) hint. Together with
    /// <paramref name="sourcePixelAspectX"/> this is the <c>X:Y</c> shape of one source
    /// pixel, not the whole visible display aspect ratio (DAR).
    /// </param>
    /// <returns>
    /// The presented <c>PixelAspectX : PixelAspectY</c> pair a presenter applies to the
    /// presented pixels. CRT doubling of a 1:2 source yields <c>(1, 1)</c>. LCD/LED
    /// returns the source pair so a 1:2 frame stretches to the same picture area.
    /// Direct returns <c>(1, 1)</c>.
    /// </returns>
    (int PixelAspectX, int PixelAspectY) GetPresentedPixelAspect(
        int sourcePixelAspectX = 1,
        int sourcePixelAspectY = 2);

    /// <summary>
    /// Gets the pixel geometry <see cref="Present"/> will write for <paramref name="source"/>.
    /// </summary>
    /// <param name="source">The true-resolution decoded geometry.</param>
    /// <param name="sourcePixelAspectX">
    /// Horizontal term of the source pixel aspect ratio (PAR) hint. CRT doubles scanlines
    /// only when <paramref name="sourcePixelAspectY"/> equals twice this value.
    /// </param>
    /// <param name="sourcePixelAspectY">
    /// Vertical term of the source pixel aspect ratio (PAR) hint. This is not the whole
    /// visible display aspect ratio (DAR).
    /// </param>
    /// <returns>The presented width, height, and stride.</returns>
    VideoFrameGeometry GetOutputGeometry(
        VideoFrameGeometry source,
        int sourcePixelAspectX = 1,
        int sourcePixelAspectY = 2);

    /// <summary>
    /// Writes the presented frame for <paramref name="source"/>.
    /// </summary>
    /// <param name="source">The true-resolution BGRA pixels.</param>
    /// <param name="sourceGeometry">The decoded geometry.</param>
    /// <param name="hints">Optional text-fetch metadata for CRT phosphor softening.</param>
    /// <param name="destination">The presented destination pixels.</param>
    /// <param name="sourcePixelAspectX">
    /// Horizontal term of the source pixel aspect ratio (PAR) hint. CRT doubles scanlines
    /// only when <paramref name="sourcePixelAspectY"/> equals twice this value.
    /// </param>
    /// <param name="sourcePixelAspectY">
    /// Vertical term of the source pixel aspect ratio (PAR) hint. This is not the whole
    /// visible display aspect ratio (DAR).
    /// </param>
    void Present(
        ReadOnlySpan<uint> source,
        VideoFrameGeometry sourceGeometry,
        DisplayFrameHints hints,
        Span<uint> destination,
        int sourcePixelAspectX = 1,
        int sourcePixelAspectY = 2);
}