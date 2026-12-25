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
/// 560×192.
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
    /// Gets the vertical pixel aspect the presenter should apply after this surface.
    /// </summary>
    /// <value>
    /// CRT doubling already bakes a 2:1 aspect into the output frame, so this is 1.
    /// LCD/LED and direct surfaces keep true-resolution pixels, so this is 2 for the
    /// Pocket2 progressive picture and remains a surface choice for later signals.
    /// </value>
    int PixelAspectY { get; }

    /// <summary>
    /// Gets the pixel geometry <see cref="Present"/> will write for <paramref name="source"/>.
    /// </summary>
    /// <param name="source">The true-resolution decoded geometry.</param>
    /// <returns>The presented width, height, and stride.</returns>
    VideoFrameGeometry GetOutputGeometry(VideoFrameGeometry source);

    /// <summary>
    /// Writes the presented frame for <paramref name="source"/>.
    /// </summary>
    /// <param name="source">The true-resolution BGRA pixels.</param>
    /// <param name="sourceGeometry">The decoded geometry.</param>
    /// <param name="hints">Optional text-fetch metadata for CRT phosphor softening.</param>
    /// <param name="destination">The presented destination pixels.</param>
    void Present(
        ReadOnlySpan<uint> source,
        VideoFrameGeometry sourceGeometry,
        DisplayFrameHints hints,
        Span<uint> destination);
}