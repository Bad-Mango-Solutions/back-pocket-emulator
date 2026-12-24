// <copyright file="LcdLedDisplaySurface.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

using BadMango.Emulator.Devices;

/// <summary>
/// LCD/LED Display Surface. Presents true-resolution pixels without CRT scanline doubling.
/// </summary>
/// <remarks>
/// The output geometry matches the decoded frame. <see cref="PixelAspectY"/> is 2 so a
/// Pocket2 window can stretch the crisp frame to the same picture area the CRT surface
/// occupies. Brightness and contrast still apply. Scanline gaps and phosphor softening
/// are ignored.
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
    /// <exception cref="ArgumentOutOfRangeException">Thrown when brightness or contrast is negative.</exception>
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

    /// <inheritdoc />
    public int PixelAspectY => 2;

    /// <summary>
    /// Returns a new surface that uses <paramref name="selection"/>.
    /// </summary>
    /// <param name="selection">The LCD/LED options.</param>
    /// <returns>A new <see cref="LcdLedDisplaySurface"/>.</returns>
    public LcdLedDisplaySurface With(DisplaySurfaceOptions selection) => new(selection);

    /// <inheritdoc />
    public VideoFrameGeometry GetOutputGeometry(VideoFrameGeometry source) => source;

    /// <inheritdoc />
    public void Present(
        ReadOnlySpan<uint> source,
        VideoFrameGeometry sourceGeometry,
        DisplayFrameHints hints,
        Span<uint> destination)
    {
        ArgumentNullException.ThrowIfNull(hints);
        _ = hints;
        VideoFrameGeometry destinationGeometry = GetOutputGeometry(sourceGeometry);
        DisplaySurfaceMath.RequireBuffers(source, sourceGeometry, destination, destinationGeometry);
        CopyWithDials(source, sourceGeometry, destination, configured.Brightness, configured.Contrast);
    }

    /// <summary>
    /// Copies <paramref name="source"/> into <paramref name="destination"/> and applies the dials.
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
        for (int y = 0; y < geometry.Height; y++)
        {
            ReadOnlySpan<uint> sourceRow = source.Slice(y * geometry.Stride, geometry.Width);
            Span<uint> destinationRow = destination.Slice(y * geometry.Stride, geometry.Width);
            if (brightness == 1.0f && contrast == 1.0f)
            {
                sourceRow.CopyTo(destinationRow);
                continue;
            }

            for (int x = 0; x < geometry.Width; x++)
            {
                destinationRow[x] = DisplaySurfaceMath.ApplyDials(sourceRow[x], brightness, contrast);
            }
        }
    }

    private static DisplaySurfaceOptions Require(DisplaySurfaceOptions selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        if (selection.Kind != DisplaySurfaceKind.LcdLed)
        {
            throw new ArgumentException("LCD/LED surface options must use DisplaySurfaceKind.LcdLed.", nameof(selection));
        }

        if (selection.Brightness < 0.0f || selection.Contrast < 0.0f)
        {
            throw new ArgumentOutOfRangeException(nameof(selection), "Brightness and contrast must be non-negative.");
        }

        return selection;
    }
}