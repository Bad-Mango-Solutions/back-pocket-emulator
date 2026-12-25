// <copyright file="CrtDisplaySurface.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

using System.Buffers;

using BadMango.Emulator.Devices;

/// <summary>
/// CRT Display Surface. Doubles each scanline and applies optional gaps, phosphor
/// softening, and the shared picture dials.
/// </summary>
/// <remarks>
/// Default options keep the previous window appearance: each true-resolution line is
/// written twice, gaps stay off, RGB text fetches soften pure black and white, and
/// every picture dial stays at its neutral pass-through. The optional GPU CRT shader
/// pass (#1054) runs after this surface and receives the already-adjusted CRT image.
/// Picture dials apply in the order documented on <see cref="DisplaySurfaceMath"/>.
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
    /// <exception cref="ArgumentOutOfRangeException">Thrown when a picture dial is out of range or not finite.</exception>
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
        if (configured.HasNeutralPictureDials)
        {
            PresentIdentity(source, sourceGeometry, hints, destination, destinationGeometry, soften, width);
            return;
        }

        if (!DisplaySurfaceOptions.IsNeutralDial(configured.Sharpness, 1.0f))
        {
            PresentSharpened(source, sourceGeometry, hints, destination, destinationGeometry, soften, width);
            return;
        }

        PresentAdjusted(source, sourceGeometry, hints, destination, destinationGeometry, soften, width);
    }

    private static DisplaySurfaceOptions Require(DisplaySurfaceOptions selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        if (selection.Kind != DisplaySurfaceKind.Crt)
        {
            throw new ArgumentException("CRT surface options must use DisplaySurfaceKind.Crt.", nameof(selection));
        }

        DisplaySurfaceMath.RequireDials(selection);
        return selection;
    }

    private void PresentIdentity(
        ReadOnlySpan<uint> source,
        VideoFrameGeometry sourceGeometry,
        DisplayFrameHints hints,
        Span<uint> destination,
        VideoFrameGeometry destinationGeometry,
        bool soften,
        int width)
    {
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

                first[x] = pixel;
                second[x] = configured.ScanlineGaps ? DisplaySurfaceMath.GapPixel(pixel) : pixel;
            }
        }
    }

    private void PresentAdjusted(
        ReadOnlySpan<uint> source,
        VideoFrameGeometry sourceGeometry,
        DisplayFrameHints hints,
        Span<uint> destination,
        VideoFrameGeometry destinationGeometry,
        bool soften,
        int width)
    {
        int pixelsPerFetch = soften ? width / hints.FetchesPerLine : 0;
        DisplaySurfaceMath.GetTintRotation(configured.Tint, out double tintCos, out double tintSin);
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

                pixel = DisplaySurfaceMath.ApplyPicture(pixel, configured, tintCos, tintSin);
                first[x] = pixel;
                second[x] = configured.ScanlineGaps ? DisplaySurfaceMath.GapPixel(pixel) : pixel;
            }
        }
    }

    private void PresentSharpened(
        ReadOnlySpan<uint> source,
        VideoFrameGeometry sourceGeometry,
        DisplayFrameHints hints,
        Span<uint> destination,
        VideoFrameGeometry destinationGeometry,
        bool soften,
        int width)
    {
        int length = checked(sourceGeometry.Stride * sourceGeometry.Height);
        uint[] working = ArrayPool<uint>.Shared.Rent(length);
        try
        {
            DisplaySurfaceMath.CopyWorkingFrame(source, sourceGeometry, hints, soften, working);
            DisplaySurfaceMath.GetTintRotation(configured.Tint, out double tintCos, out double tintSin);
            for (int y = 0; y < sourceGeometry.Height; y++)
            {
                Span<uint> first = destination.Slice((y * ScanlineRepeat) * destinationGeometry.Stride, width);
                Span<uint> second = destination.Slice(((y * ScanlineRepeat) + 1) * destinationGeometry.Stride, width);
                for (int x = 0; x < width; x++)
                {
                    uint pixel = DisplaySurfaceMath.ReadSharpened(
                        working,
                        sourceGeometry,
                        x,
                        y,
                        configured.Sharpness);
                    pixel = DisplaySurfaceMath.ApplyPicture(pixel, configured, tintCos, tintSin);
                    first[x] = pixel;
                    second[x] = configured.ScanlineGaps ? DisplaySurfaceMath.GapPixel(pixel) : pixel;
                }
            }
        }
        finally
        {
            ArrayPool<uint>.Shared.Return(working);
        }
    }
}