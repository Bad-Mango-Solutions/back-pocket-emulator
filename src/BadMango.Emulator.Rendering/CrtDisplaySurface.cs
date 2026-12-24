// <copyright file="CrtDisplaySurface.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

using BadMango.Emulator.Devices;

/// <summary>
/// CRT Display Surface. Doubles each scanline and applies optional gaps, phosphor
/// softening, brightness, and contrast.
/// </summary>
/// <remarks>
/// Default options keep the previous window appearance: each true-resolution line is
/// written twice, gaps stay off, and RGB text fetches soften pure black and white.
/// A later GPU CRT shader surface can replace this class behind <see cref="IDisplaySurface"/>.
/// </remarks>
public sealed class CrtDisplaySurface : IDisplaySurface
{
    /// <summary>
    /// How many output rows each source scanline becomes.
    /// </summary>
    public const int ScanlineRepeat = 2;

    private readonly DisplaySurfaceOptions configured;

    /// <summary>
    /// Initializes a new instance of the <see cref="CrtDisplaySurface"/> class
    /// with the default CRT options.
    /// </summary>
    public CrtDisplaySurface()
        : this(DisplaySurfaceOptions.DefaultCrt)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="CrtDisplaySurface"/> class.
    /// </summary>
    /// <param name="selection">The surface options. Kind must be CRT.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="selection"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when brightness or contrast is negative.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="selection"/> is not a CRT record.</exception>
    public CrtDisplaySurface(DisplaySurfaceOptions selection)
    {
        configured = Require(selection);
    }

    /// <inheritdoc />
    public string Id => "crt";

    /// <inheritdoc />
    public string DisplayName => "CRT";

    /// <inheritdoc />
    public DisplaySurfaceOptions Options => configured;

    /// <inheritdoc />
    public int PixelAspectY => 1;

    /// <summary>
    /// Returns a new surface that uses <paramref name="selection"/>.
    /// </summary>
    /// <param name="selection">The CRT options.</param>
    /// <returns>A new <see cref="CrtDisplaySurface"/>.</returns>
    public CrtDisplaySurface With(DisplaySurfaceOptions selection) => new(selection);

    /// <inheritdoc />
    public VideoFrameGeometry GetOutputGeometry(VideoFrameGeometry source) =>
        new(source.Width, checked(source.Height * ScanlineRepeat), source.Stride);

    /// <inheritdoc />
    public void Present(
        ReadOnlySpan<uint> source,
        VideoFrameGeometry sourceGeometry,
        DisplayFrameHints hints,
        Span<uint> destination)
    {
        ArgumentNullException.ThrowIfNull(hints);
        VideoFrameGeometry destinationGeometry = GetOutputGeometry(sourceGeometry);
        DisplaySurfaceMath.RequireBuffers(source, sourceGeometry, destination, destinationGeometry);
        int width = sourceGeometry.Width;
        bool soften = configured.PhosphorSoftening
            && hints.FetchesPerLine > 0
            && width % hints.FetchesPerLine == 0;
        int pixelsPerFetch = soften ? width / hints.FetchesPerLine : 0;
        for (int y = 0; y < sourceGeometry.Height; y++)
        {
            ReadOnlySpan<uint> sourceRow = source.Slice(y * sourceGeometry.Stride, width);
            Span<uint> first = destination.Slice((y * ScanlineRepeat) * destinationGeometry.Stride, width);
            Span<uint> second = destination.Slice(((y * ScanlineRepeat) + 1) * destinationGeometry.Stride, width);
            ReadOnlySpan<bool> fetches = soften ? hints.Line(y) : ReadOnlySpan<bool>.Empty;
            for (int x = 0; x < width; x++)
            {
                uint pixel = sourceRow[x];
                if (soften && !fetches.IsEmpty && fetches[x / pixelsPerFetch])
                {
                    pixel = DisplaySurfaceMath.SoftenTextPixel(pixel);
                }

                pixel = DisplaySurfaceMath.ApplyDials(pixel, configured.Brightness, configured.Contrast);
                first[x] = pixel;
                second[x] = configured.ScanlineGaps ? DisplaySurfaceMath.GapPixel(pixel) : pixel;
            }
        }
    }

    private static DisplaySurfaceOptions Require(DisplaySurfaceOptions selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        if (selection.Kind != DisplaySurfaceKind.Crt)
        {
            throw new ArgumentException("CRT surface options must use DisplaySurfaceKind.Crt.", nameof(selection));
        }

        if (selection.Brightness < 0.0f || selection.Contrast < 0.0f)
        {
            throw new ArgumentOutOfRangeException(nameof(selection), "Brightness and contrast must be non-negative.");
        }

        return selection;
    }
}