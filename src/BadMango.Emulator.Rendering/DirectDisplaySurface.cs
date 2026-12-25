// <copyright file="DirectDisplaySurface.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

using BadMango.Emulator.Devices;

/// <summary>
/// Direct Display Surface. Copies a true-resolution frame with no CRT or LCD cosmetics.
/// </summary>
/// <remarks>
/// Headless subscribers, thumbnails, and lossless capture use this surface, or they
/// skip the surface and consume the decoded frame directly.
/// </remarks>
public sealed class DirectDisplaySurface : IDisplaySurface
{
    private readonly DisplaySurfaceOptions configured;

    /// <summary>
    /// Initializes a new instance of the <see cref="DirectDisplaySurface"/> class.
    /// </summary>
    public DirectDisplaySurface()
        : this(DisplaySurfaceOptions.DefaultDirect)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="DirectDisplaySurface"/> class.
    /// </summary>
    /// <param name="selection">The surface options. Kind must be Direct.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="selection"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="selection"/> is not a Direct record.</exception>
    public DirectDisplaySurface(DisplaySurfaceOptions selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        configured = selection.Kind == DisplaySurfaceKind.Direct
            ? selection
            : throw new ArgumentException("Direct surface options must use DisplaySurfaceKind.Direct.", nameof(selection));
    }

    /// <inheritdoc />
    public string Id => "direct";

    /// <inheritdoc />
    public string DisplayName => "Direct";

    /// <inheritdoc />
    public DisplaySurfaceOptions Options => configured;

    /// <inheritdoc />
    public (int PixelAspectX, int PixelAspectY) GetPresentedPixelAspect(
        int sourcePixelAspectX = 1,
        int sourcePixelAspectY = 2)
    {
        DisplaySurfaces.RequirePixelAspect(sourcePixelAspectX, sourcePixelAspectY);
        return (1, 1);
    }

    /// <inheritdoc />
    public VideoFrameGeometry GetOutputGeometry(
        VideoFrameGeometry source,
        int sourcePixelAspectX = 1,
        int sourcePixelAspectY = 2)
    {
        DisplaySurfaces.RequirePixelAspect(sourcePixelAspectX, sourcePixelAspectY);
        return source;
    }

    /// <inheritdoc />
    public void Present(
        ReadOnlySpan<uint> source,
        VideoFrameGeometry sourceGeometry,
        DisplayFrameHints hints,
        Span<uint> destination,
        int sourcePixelAspectX = 1,
        int sourcePixelAspectY = 2)
    {
        ArgumentNullException.ThrowIfNull(hints);
        _ = hints;
        DisplaySurfaces.RequirePixelAspect(sourcePixelAspectX, sourcePixelAspectY);
        DisplaySurfaceMath.RequireBuffers(source, sourceGeometry, destination, sourceGeometry);
        LcdLedDisplaySurface.CopyWithOptions(source, sourceGeometry, destination, DisplaySurfaceOptions.DefaultDirect);
    }
}