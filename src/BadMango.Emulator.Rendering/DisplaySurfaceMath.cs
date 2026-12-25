// <copyright file="DisplaySurfaceMath.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

using System.Runtime.CompilerServices;

using BadMango.Emulator.Devices;

/// <summary>
/// Shared destination checks and per-pixel dials for Display Surface implementations.
/// </summary>
/// <remarks>
/// Picture dials apply in this order when any dial is off its neutral default:
/// <list type="number">
/// <item><description>Sharpness on the true-resolution working pixels (3×3 neighborhood).</description></item>
/// <item><description>Gamma on each channel in <c>[0, 1]</c>.</description></item>
/// <item><description>Color temperature as opposing red and blue gains.</description></item>
/// <item><description>Saturation around Rec. 601 luma.</description></item>
/// <item><description>Tint as a YIQ hue rotation of <c>Tint × 180</c> degrees.</description></item>
/// <item><description>Brightness as a channel multiply.</description></item>
/// <item><description>Contrast around mid-gray.</description></item>
/// </list>
/// Neutral defaults skip the pipeline and copy source pixels bit-for-bit.
/// </remarks>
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

    private const double LumaRed = 0.299;
    private const double LumaGreen = 0.587;
    private const double LumaBlue = 0.114;
    private const double TemperatureGain = 0.30;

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
    /// Rejects picture dials that are out of range or not finite.
    /// </summary>
    /// <param name="selection">The surface options to validate.</param>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when a dial is invalid.</exception>
    internal static void RequireDials(DisplaySurfaceOptions selection)
    {
        if (!IsNonNegativeDial(selection.Brightness)
            || !IsNonNegativeDial(selection.Contrast)
            || !IsNonNegativeDial(selection.Sharpness)
            || !IsNonNegativeDial(selection.Saturation)
            || !IsGamma(selection.Gamma)
            || !IsSignedUnit(selection.Tint)
            || !IsSignedUnit(selection.ColorTemperature))
        {
            throw new ArgumentOutOfRangeException(
                nameof(selection),
                "Picture dials must be finite. Brightness, contrast, sharpness, and saturation must be non-negative. Gamma must be greater than zero. Tint and color temperature must be in [-1, 1].");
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
        if (DisplaySurfaceOptions.IsNeutralDial(brightness, 1.0f) && DisplaySurfaceOptions.IsNeutralDial(contrast, 1.0f))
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
    /// Applies the per-pixel picture dials after sharpness. Alpha stays <c>0xFF</c>.
    /// </summary>
    /// <param name="pixel">The source pixel, already sharpened when sharpness is not identity.</param>
    /// <param name="options">The surface options.</param>
    /// <returns>The adjusted pixel.</returns>
    internal static uint ApplyPicture(uint pixel, DisplaySurfaceOptions options)
    {
        GetTintRotation(options.Tint, out double tintCos, out double tintSin);
        return ApplyPicture(pixel, options, tintCos, tintSin);
    }

    /// <summary>
    /// Applies the per-pixel picture dials after sharpness, using precomputed tint rotation.
    /// </summary>
    /// <param name="pixel">The source pixel, already sharpened when sharpness is not identity.</param>
    /// <param name="options">The surface options.</param>
    /// <param name="tintCos">The cosine of the tint rotation.</param>
    /// <param name="tintSin">The sine of the tint rotation.</param>
    /// <returns>The adjusted pixel.</returns>
    internal static uint ApplyPicture(uint pixel, DisplaySurfaceOptions options, double tintCos, double tintSin)
    {
        if (DisplaySurfaceOptions.IsNeutralDial(options.Gamma, 1.0f)
            && DisplaySurfaceOptions.IsNeutralDial(options.ColorTemperature, 0.0f)
            && DisplaySurfaceOptions.IsNeutralDial(options.Saturation, 1.0f)
            && DisplaySurfaceOptions.IsNeutralDial(options.Tint, 0.0f)
            && DisplaySurfaceOptions.IsNeutralDial(options.Brightness, 1.0f)
            && DisplaySurfaceOptions.IsNeutralDial(options.Contrast, 1.0f))
        {
            return pixel;
        }

        double red = (pixel >> 16) & 0xFFu;
        double green = (pixel >> 8) & 0xFFu;
        double blue = pixel & 0xFFu;
        if (!DisplaySurfaceOptions.IsNeutralDial(options.Gamma, 1.0f))
        {
            red = ApplyGamma(red, options.Gamma);
            green = ApplyGamma(green, options.Gamma);
            blue = ApplyGamma(blue, options.Gamma);
        }

        if (!DisplaySurfaceOptions.IsNeutralDial(options.ColorTemperature, 0.0f))
        {
            double warm = options.ColorTemperature;
            red *= 1.0 + (TemperatureGain * warm);
            blue *= 1.0 - (TemperatureGain * warm);
        }

        if (!DisplaySurfaceOptions.IsNeutralDial(options.Saturation, 1.0f))
        {
            double luma = (LumaRed * red) + (LumaGreen * green) + (LumaBlue * blue);
            red = luma + ((red - luma) * options.Saturation);
            green = luma + ((green - luma) * options.Saturation);
            blue = luma + ((blue - luma) * options.Saturation);
        }

        if (!DisplaySurfaceOptions.IsNeutralDial(options.Tint, 0.0f))
        {
            ApplyTint(ref red, ref green, ref blue, tintCos, tintSin);
        }

        if (!DisplaySurfaceOptions.IsNeutralDial(options.Brightness, 1.0f) || !DisplaySurfaceOptions.IsNeutralDial(options.Contrast, 1.0f))
        {
            red = ScaleChannelValue(red, options.Brightness, options.Contrast);
            green = ScaleChannelValue(green, options.Brightness, options.Contrast);
            blue = ScaleChannelValue(blue, options.Brightness, options.Contrast);
            return Pack(red, green, blue);
        }

        return Pack(ClampChannel(red), ClampChannel(green), ClampChannel(blue));
    }

    /// <summary>
    /// Computes the YIQ tint rotation for one frame.
    /// </summary>
    /// <param name="tint">The tint unit. <c>0.0</c> is identity.</param>
    /// <param name="cos">The cosine of <c>tint × 180</c> degrees.</param>
    /// <param name="sin">The sine of <c>tint × 180</c> degrees.</param>
    internal static void GetTintRotation(float tint, out double cos, out double sin)
    {
        double angle = tint * Math.PI;
        cos = Math.Cos(angle);
        sin = Math.Sin(angle);
    }

    /// <summary>
    /// Reads one working pixel, applying sharpness against its 3×3 neighborhood when needed.
    /// </summary>
    /// <param name="source">The working true-resolution pixels.</param>
    /// <param name="geometry">The working geometry.</param>
    /// <param name="x">The column.</param>
    /// <param name="y">The row.</param>
    /// <param name="sharpness">The sharpness scale. <c>1.0</c> is identity.</param>
    /// <returns>The sharpened pixel, or the source pixel when sharpness is identity.</returns>
    internal static uint ReadSharpened(
        ReadOnlySpan<uint> source,
        VideoFrameGeometry geometry,
        int x,
        int y,
        float sharpness)
    {
        uint pixel = source[(y * geometry.Stride) + x];
        if (DisplaySurfaceOptions.IsNeutralDial(sharpness, 1.0f))
        {
            return pixel;
        }

        double amount = sharpness - 1.0;
        SharpenChannel(source, geometry, x, y, 16, pixel, amount, out uint red);
        SharpenChannel(source, geometry, x, y, 8, pixel, amount, out uint green);
        SharpenChannel(source, geometry, x, y, 0, pixel, amount, out uint blue);
        return 0xFF000000u | (red << 16) | (green << 8) | blue;
    }

    /// <summary>
    /// Copies a source frame into a working buffer, optionally softening RGB text fetches.
    /// </summary>
    /// <param name="source">The decoded pixels.</param>
    /// <param name="geometry">The decoded geometry.</param>
    /// <param name="hints">Text-fetch metadata.</param>
    /// <param name="soften">Whether CRT phosphor softening applies.</param>
    /// <param name="working">The working buffer, at least stride times height.</param>
    internal static void CopyWorkingFrame(
        ReadOnlySpan<uint> source,
        VideoFrameGeometry geometry,
        DisplayFrameHints hints,
        bool soften,
        Span<uint> working)
    {
        int width = geometry.Width;
        bool applySoften = soften
            && hints.FetchesPerLine > 0
            && width % hints.FetchesPerLine == 0;
        int pixelsPerFetch = applySoften ? width / hints.FetchesPerLine : 0;
        for (int y = 0; y < geometry.Height; y++)
        {
            ReadOnlySpan<uint> sourceRow = source.Slice(y * geometry.Stride, width);
            Span<uint> workingRow = working.Slice(y * geometry.Stride, width);
            ReadOnlySpan<bool> fetches = applySoften ? hints.Line(y) : ReadOnlySpan<bool>.Empty;
            for (int x = 0; x < width; x++)
            {
                uint pixel = sourceRow[x];
                workingRow[x] = applySoften && !fetches.IsEmpty && fetches[x / pixelsPerFetch]
                    ? SoftenTextPixel(pixel)
                    : pixel;
            }

            if (geometry.Stride > width)
            {
                source.Slice((y * geometry.Stride) + width, geometry.Stride - width)
                    .CopyTo(working.Slice((y * geometry.Stride) + width, geometry.Stride - width));
            }
        }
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

    private static bool IsNonNegativeDial(float value) => float.IsFinite(value) && value >= 0.0f;

    private static bool IsGamma(float value) => float.IsFinite(value) && value > 0.0f;

    private static bool IsSignedUnit(float value) => float.IsFinite(value) && value >= -1.0f && value <= 1.0f;

    private static uint ScaleChannel(uint channel, float brightness, float contrast) =>
        ClampToByte(ScaleChannelValue(channel, brightness, contrast));

    private static double ScaleChannelValue(double channel, float brightness, float contrast)
    {
        double value = channel * (double)brightness;
        value = ((value - 128.0) * contrast) + 128.0;
        if (!double.IsFinite(value))
        {
            return value > 0.0 ? 255.0 : 0.0;
        }

        return value;
    }

    private static double ApplyGamma(double channel, float gamma)
    {
        double normalized = ClampChannel(channel) / 255.0;
        return Math.Pow(normalized, gamma) * 255.0;
    }

    private static void ApplyTint(ref double red, ref double green, ref double blue, double cos, double sin)
    {
        double y = (0.299 * red) + (0.587 * green) + (0.114 * blue);
        double i = (0.596 * red) - (0.274 * green) - (0.322 * blue);
        double q = (0.211 * red) - (0.523 * green) + (0.312 * blue);
        double rotatedI = (i * cos) - (q * sin);
        double rotatedQ = (i * sin) + (q * cos);
        red = y + (0.956 * rotatedI) + (0.621 * rotatedQ);
        green = y - (0.272 * rotatedI) - (0.647 * rotatedQ);
        blue = y - (1.106 * rotatedI) + (1.703 * rotatedQ);
    }

    private static void SharpenChannel(
        ReadOnlySpan<uint> source,
        VideoFrameGeometry geometry,
        int x,
        int y,
        int shift,
        uint pixel,
        double amount,
        out uint result)
    {
        double center = (pixel >> shift) & 0xFFu;
        double blur = NeighborhoodAverage(source, geometry, x, y, shift);
        result = ClampToByte(center + (amount * (center - blur)));
    }

    private static double NeighborhoodAverage(
        ReadOnlySpan<uint> source,
        VideoFrameGeometry geometry,
        int x,
        int y,
        int shift)
    {
        double sum = 0.0;
        for (int dy = -1; dy <= 1; dy++)
        {
            int sampleY = ClampIndex(y + dy, geometry.Height);
            int row = sampleY * geometry.Stride;
            for (int dx = -1; dx <= 1; dx++)
            {
                int sampleX = ClampIndex(x + dx, geometry.Width);
                sum += (source[row + sampleX] >> shift) & 0xFFu;
            }
        }

        return sum / 9.0;
    }

    private static int ClampIndex(int value, int length) =>
        value < 0 ? 0 : value >= length ? length - 1 : value;

    private static uint Pack(double red, double green, double blue) =>
        0xFF000000u
        | (ClampToByte(red) << 16)
        | (ClampToByte(green) << 8)
        | ClampToByte(blue);

    private static double ClampChannel(double value) =>
        !double.IsFinite(value) ? (value > 0.0 ? 255.0 : 0.0) : value < 0.0 ? 0.0 : value > 255.0 ? 255.0 : value;

    private static uint ClampToByte(double value)
    {
        if (!double.IsFinite(value))
        {
            return value > 0.0 ? 255u : 0u;
        }

        int rounded = (int)Math.Round(value);
        return rounded < 0 ? 0u : rounded > 255 ? 255u : (uint)rounded;
    }
}