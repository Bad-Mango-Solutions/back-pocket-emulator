// <copyright file="DisplaySurfaces.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

using System.Diagnostics.CodeAnalysis;

using BadMango.Emulator.Devices;

/// <summary>
/// Catalog of the built-in Display Surfaces and a helper that applies one to a decoded frame.
/// </summary>
public static class DisplaySurfaces
{
    /// <summary>
    /// Creates the surface for <paramref name="options"/>.
    /// </summary>
    /// <param name="options">The subscriber-owned surface options.</param>
    /// <returns>A CRT, LCD/LED, or direct surface.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="options"/> uses an unknown kind.</exception>
    public static IDisplaySurface Create(DisplaySurfaceOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.Kind switch
        {
            DisplaySurfaceKind.Crt => new CrtDisplaySurface(options),
            DisplaySurfaceKind.LcdLed => new LcdLedDisplaySurface(options),
            DisplaySurfaceKind.Direct => new DirectDisplaySurface(options),
            _ => throw new ArgumentOutOfRangeException(nameof(options), "Unknown display surface kind."),
        };
    }

    /// <summary>
    /// Finds a built-in surface id.
    /// </summary>
    /// <param name="id">The surface id, compared ordinal-sensitively.</param>
    /// <param name="surface">The default-option surface when this method returns <see langword="true"/>.</param>
    /// <returns><see langword="true"/> when <paramref name="id"/> names a built-in surface.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="id"/> is <see langword="null"/>.</exception>
    public static bool TryGet(string id, [MaybeNullWhen(false)] out IDisplaySurface surface)
    {
        ArgumentNullException.ThrowIfNull(id);
        surface = id switch
        {
            "crt" => new CrtDisplaySurface(),
            "lcd" => new LcdLedDisplaySurface(),
            "direct" => new DirectDisplaySurface(),
            _ => null,
        };
        return surface is not null;
    }

    /// <summary>
    /// Applies <paramref name="surface"/> to a decoded frame and returns a tightly packed presented buffer.
    /// </summary>
    /// <param name="surface">The surface to apply.</param>
    /// <param name="source">The true-resolution pixels.</param>
    /// <param name="sourceGeometry">The decoded geometry.</param>
    /// <param name="hints">Optional text-fetch metadata.</param>
    /// <param name="presentedGeometry">The presented geometry.</param>
    /// <param name="sourcePixelAspectX">
    /// Horizontal term of the source pixel aspect ratio (PAR) hint. Together with
    /// <paramref name="sourcePixelAspectY"/> this is the <c>X:Y</c> shape of one source
    /// pixel, not the whole visible display aspect ratio (DAR). The default is <c>1</c>.
    /// </param>
    /// <param name="sourcePixelAspectY">
    /// Vertical term of the source pixel aspect ratio (PAR) hint. Together with
    /// <paramref name="sourcePixelAspectX"/> this is the <c>X:Y</c> shape of one source
    /// pixel. <c>1:2</c> is Pocket2e; <c>1:1</c> is square. This is not the whole visible
    /// display aspect ratio (DAR) such as 4:3 or 16:9. The default is <c>2</c>.
    /// </param>
    /// <returns>The presented pixels, including any stride padding.</returns>
    public static uint[] Apply(
        IDisplaySurface surface,
        ReadOnlySpan<uint> source,
        VideoFrameGeometry sourceGeometry,
        DisplayFrameHints hints,
        out VideoFrameGeometry presentedGeometry,
        int sourcePixelAspectX = 1,
        int sourcePixelAspectY = 2)
    {
        ArgumentNullException.ThrowIfNull(surface);
        ArgumentNullException.ThrowIfNull(hints);
        presentedGeometry = surface.GetOutputGeometry(sourceGeometry, sourcePixelAspectX, sourcePixelAspectY);
        var presented = new uint[checked(presentedGeometry.Stride * presentedGeometry.Height)];
        surface.Present(source, sourceGeometry, hints, presented, sourcePixelAspectX, sourcePixelAspectY);
        return presented;
    }

    /// <summary>
    /// Rejects a non-positive source pixel aspect ratio term.
    /// </summary>
    /// <param name="sourcePixelAspectX">Horizontal PAR term.</param>
    /// <param name="sourcePixelAspectY">Vertical PAR term.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when either term is less than 1.
    /// </exception>
    public static void RequirePixelAspect(int sourcePixelAspectX, int sourcePixelAspectY)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sourcePixelAspectX);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sourcePixelAspectY);
    }

    /// <summary>
    /// Returns the source PAR pair, or <c>(1, 1)</c> when the two terms are equal.
    /// </summary>
    /// <param name="sourcePixelAspectX">Horizontal PAR term.</param>
    /// <param name="sourcePixelAspectY">Vertical PAR term.</param>
    /// <returns>The presented source pair.</returns>
    public static (int PixelAspectX, int PixelAspectY) PresentedSourcePixelAspect(
        int sourcePixelAspectX,
        int sourcePixelAspectY)
    {
        RequirePixelAspect(sourcePixelAspectX, sourcePixelAspectY);
        return sourcePixelAspectX == sourcePixelAspectY
            ? (1, 1)
            : (sourcePixelAspectX, sourcePixelAspectY);
    }
}