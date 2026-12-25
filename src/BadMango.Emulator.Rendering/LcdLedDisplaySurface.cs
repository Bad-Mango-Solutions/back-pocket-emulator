// <copyright file="LcdLedDisplaySurface.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

using System.Buffers;

using BadMango.Emulator.Devices;

/// <summary>
/// LCD/LED Display Surface. Presents true-resolution pixels without CRT scanline doubling.
/// </summary>
/// <remarks>
/// The output geometry matches the decoded frame. The presented pixel aspect ratio
/// follows the source pixel aspect ratio (PAR) hint so a Pocket2e 1:2 frame stretches
/// to the same picture area the CRT surface occupies, while a square-pixel source
/// stays 1:1. PAR is the shape of one pixel, not the whole visible display aspect
/// ratio. The shared picture dials still apply. Scanline gaps and phosphor softening
/// are ignored. Picture dials apply in the order documented on <see cref="DisplaySurfaceMath"/>.
/// </remarks>
public sealed class LcdLedDisplaySurface : IDisplaySurface
{
    private readonly DisplaySurfaceOptions configured;

    /// <summary>
    /// Initializes a new instance of the <see cref="LcdLedDisplaySurface"/> class
    /// with the default LCD/LED options.
    /// </summary>
    public LcdLedDisplaySurface()
        : this(DisplaySurfaceOptions.DefaultLcdLed)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="LcdLedDisplaySurface"/> class.
    /// </summary>
    /// <param name="selection">The surface options. Kind must be LCD/LED.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="selection"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when a picture dial is out of range or not finite.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="selection"/> is not an LCD/LED record.</exception>
    public LcdLedDisplaySurface(DisplaySurfaceOptions selection)
    {
        configured = Require(selection);
    }

    /// <inheritdoc />
    public string Id => "lcd";

    /// <inheritdoc />
    public string DisplayName => "LCD/LED";

    /// <inheritdoc />
    public DisplaySurfaceOptions Options => configured;

    /// <summary>
    /// Returns a new surface that uses <paramref name="selection"/>.
    /// </summary>
    /// <param name="selection">The LCD/LED options.</param>
    /// <returns>A new <see cref="LcdLedDisplaySurface"/>.</returns>
    public LcdLedDisplaySurface With(DisplaySurfaceOptions selection) => new(selection);

    /// <inheritdoc />
    public (int PixelAspectX, int PixelAspectY) GetPresentedPixelAspect(
        int sourcePixelAspectX = 1,
        int sourcePixelAspectY = 2) =>
        DisplaySurfaces.PresentedSourcePixelAspect(sourcePixelAspectX, sourcePixelAspectY);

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
        VideoFrameGeometry destinationGeometry = GetOutputGeometry(sourceGeometry, sourcePixelAspectX, sourcePixelAspectY);
        DisplaySurfaceMath.RequireBuffers(source, sourceGeometry, destination, destinationGeometry);
        CopyWithOptions(source, sourceGeometry, destination, configured);
    }

    /// <summary>
    /// Copies <paramref name="source"/> into <paramref name="destination"/> and applies the picture dials.
    /// </summary>
    /// <param name="source">The true-resolution pixels.</param>
    /// <param name="geometry">The shared source and destination geometry.</param>
    /// <param name="destination">The presented pixels.</param>
    /// <param name="options">The surface options that own the dials.</param>
    internal static void CopyWithOptions(
        ReadOnlySpan<uint> source,
        VideoFrameGeometry geometry,
        Span<uint> destination,
        DisplaySurfaceOptions options)
    {
        if (options.HasNeutralPictureDials)
        {
            CopyIdentity(source, geometry, destination);
            return;
        }

        if (!DisplaySurfaceOptions.IsNeutralDial(options.Sharpness, 1.0f) && source.Overlaps(destination))
        {
            int length = checked(geometry.Stride * geometry.Height);
            uint[] rented = ArrayPool<uint>.Shared.Rent(length);
            try
            {
                source.Slice(0, length).CopyTo(rented);
                CopyAdjusted(rented, geometry, destination, options);
            }
            finally
            {
                ArrayPool<uint>.Shared.Return(rented);
            }

            return;
        }

        CopyAdjusted(source, geometry, destination, options);
    }

    /// <summary>
    /// Copies <paramref name="source"/> into <paramref name="destination"/> and applies brightness and contrast.
    /// </summary>
    /// <param name="source">The true-resolution pixels.</param>
    /// <param name="geometry">The shared source and destination geometry.</param>
    /// <param name="destination">The presented pixels.</param>
    /// <param name="brightness">The brightness scale.</param>
    /// <param name="contrast">The contrast scale.</param>
    internal static void CopyWithDials(
        ReadOnlySpan<uint> source,
        VideoFrameGeometry geometry,
        Span<uint> destination,
        float brightness,
        float contrast)
    {
        CopyWithOptions(
            source,
            geometry,
            destination,
            DisplaySurfaceOptions.DefaultLcdLed with { Brightness = brightness, Contrast = contrast });
    }

    private static void CopyAdjusted(
        ReadOnlySpan<uint> source,
        VideoFrameGeometry geometry,
        Span<uint> destination,
        DisplaySurfaceOptions options)
    {
        DisplaySurfaceMath.GetTintRotation(options.Tint, out double tintCos, out double tintSin);
        for (int y = 0; y < geometry.Height; y++)
        {
            Span<uint> destinationRow = destination.Slice(y * geometry.Stride, geometry.Width);
            for (int x = 0; x < geometry.Width; x++)
            {
                uint pixel = DisplaySurfaceMath.ReadSharpened(source, geometry, x, y, options.Sharpness);
                destinationRow[x] = DisplaySurfaceMath.ApplyPicture(pixel, options, tintCos, tintSin);
            }
        }
    }

    private static void CopyIdentity(
        ReadOnlySpan<uint> source,
        VideoFrameGeometry geometry,
        Span<uint> destination)
    {
        for (int y = 0; y < geometry.Height; y++)
        {
            ReadOnlySpan<uint> sourceRow = source.Slice(y * geometry.Stride, geometry.Width);
            Span<uint> destinationRow = destination.Slice(y * geometry.Stride, geometry.Width);
            sourceRow.CopyTo(destinationRow);
        }
    }

    private static DisplaySurfaceOptions Require(DisplaySurfaceOptions selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        if (selection.Kind != DisplaySurfaceKind.LcdLed)
        {
            throw new ArgumentException("LCD/LED surface options must use DisplaySurfaceKind.LcdLed.", nameof(selection));
        }

        DisplaySurfaceMath.RequireDials(selection);
        return selection;
    }
}