// <copyright file="DisplaySurfaceMath.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

using System.Runtime.CompilerServices;

using BadMango.Emulator.Devices;

/// <summary>
/// Shared destination checks and per-pixel dials for Display Surface implementations.
/// </summary>
internal static class DisplaySurfaceMath
{
    /// <summary>
    /// Pure RGB black used by the Video-7 table before CRT softening.
    /// </summary>
    internal const uint PureBlack = 0xFF000000;

    /// <summary>
    /// Pure RGB white used by the Video-7 table before CRT softening.
    /// </summary>
    internal const uint PureWhite = 0xFFFFFFFF;

    /// <summary>
    /// Validates source and destination geometry and buffer lengths.
    /// </summary>
    /// <param name="source">The decoded pixels.</param>
    /// <param name="sourceGeometry">The decoded geometry.</param>
    /// <param name="destination">The presented pixels.</param>
    /// <param name="destinationGeometry">The presented geometry.</param>
    internal static void RequireBuffers(
        ReadOnlySpan<uint> source,
        VideoFrameGeometry sourceGeometry,
        Span<uint> destination,
        VideoFrameGeometry destinationGeometry)
    {
        FrameOutput.RequireDestination(destination, destinationGeometry);
        long required = (long)sourceGeometry.Stride * sourceGeometry.Height;
        if (source.Length < required)
        {
            throw new ArgumentException(
                $"Source length {source.Length} is shorter than stride {sourceGeometry.Stride} times height {sourceGeometry.Height}.",
                nameof(source));
        }
    }

    /// <summary>
    /// Softens one RGB text pixel from pure black or white to the composite phosphor values.
    /// </summary>
    /// <param name="pixel">The decoded pixel.</param>
    /// <returns>The softened pixel, or <paramref name="pixel"/> when it is not pure black or white.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint SoftenTextPixel(uint pixel) =>
        pixel == PureBlack
            ? DisplayColors.Black
            : pixel == PureWhite
                ? DisplayColors.WhitePhosphor
                : pixel;

    /// <summary>
    /// Rejects brightness or contrast that is negative or not finite.
    /// </summary>
    /// <param name="selection">The surface options to validate.</param>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when a dial is negative, NaN, or infinite.</exception>
    internal static void RequireDials(DisplaySurfaceOptions selection)
    {
        if (!IsDial(selection.Brightness) || !IsDial(selection.Contrast))
        {
            throw new ArgumentOutOfRangeException(nameof(selection), "Brightness and contrast must be finite and non-negative.");
        }
    }

    /// <summary>
    /// Applies brightness and contrast to one BGRA pixel. Alpha stays <c>0xFF</c>.
    /// </summary>
    /// <param name="pixel">The source pixel.</param>
    /// <param name="brightness">The brightness scale. <c>1.0</c> is identity.</param>
    /// <param name="contrast">The contrast scale. <c>1.0</c> is identity.</param>
    /// <returns>The adjusted pixel.</returns>
    internal static uint ApplyDials(uint pixel, float brightness, float contrast)
    {
        if (brightness == 1.0f && contrast == 1.0f)
        {
            return pixel;
        }

        uint blue = pixel & 0xFFu;
        uint green = (pixel >> 8) & 0xFFu;
        uint red = (pixel >> 16) & 0xFFu;
        return 0xFF000000u
            | (ScaleChannel(red, brightness, contrast) << 16)
            | (ScaleChannel(green, brightness, contrast) << 8)
            | ScaleChannel(blue, brightness, contrast);
    }

    /// <summary>
    /// Darkens one pixel for a CRT scanline gap.
    /// </summary>
    /// <param name="pixel">The lit scanline pixel.</param>
    /// <returns>The same pixel at 40 percent intensity.</returns>
    internal static uint GapPixel(uint pixel)
    {
        uint blue = (pixel & 0xFFu) * 2u / 5u;
        uint green = ((pixel >> 8) & 0xFFu) * 2u / 5u;
        uint red = ((pixel >> 16) & 0xFFu) * 2u / 5u;
        return 0xFF000000u | (red << 16) | (green << 8) | blue;
    }

    private static bool IsDial(float value) => float.IsFinite(value) && value >= 0.0f;

    private static uint ScaleChannel(uint channel, float brightness, float contrast)
    {
        float value = channel * brightness;
        if (!float.IsFinite(value))
        {
            value = float.MaxValue;
        }

        value = ((value - 128.0f) * contrast) + 128.0f;
        if (!float.IsFinite(value))
        {
            return float.IsPositiveInfinity(value) ? 255u : 0u;
        }

        int rounded = (int)MathF.Round(value);
        return rounded < 0 ? 0u : rounded > 255 ? 255u : (uint)rounded;
    }
}