// <copyright file="ExactFrameProviderOptions.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

using BadMango.Emulator.Devices;

/// <summary>
/// Rejects provider options v1 does not implement. The type system accepts the values;
/// construction is where they fail.
/// </summary>
internal static class ExactFrameProviderOptions
{
    /// <summary>
    /// Returns <paramref name="selection"/> when it uses only implemented monochrome options.
    /// </summary>
    /// <param name="selection">The options a monochrome provider was given.</param>
    /// <returns>The same instance when it is supported.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="selection"/> is <see langword="null"/>.</exception>
    /// <exception cref="NotSupportedException">
    /// Thrown when the mode is not <see cref="MonochromeMode.RawDots"/> or <see cref="MonochromeMode.Shaded"/>.
    /// </exception>
    internal static MonochromeOptions Require(MonochromeOptions selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        if (selection.Mode is not (MonochromeMode.RawDots or MonochromeMode.Shaded))
        {
            throw new NotSupportedException("Monochrome modes other than raw dots and shaded are not supported.");
        }

        return selection;
    }

    /// <summary>
    /// Returns <paramref name="selection"/> when it is a supported RGB options record.
    /// </summary>
    /// <param name="selection">The options an RGB provider was given.</param>
    /// <returns>The same instance when it is supported.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="selection"/> is <see langword="null"/>.</exception>
    /// <exception cref="NotSupportedException">
    /// Thrown when <see cref="RgbOptions.HiResDecode"/> is not a known Video-7 decode.
    /// </exception>
    internal static RgbOptions Require(RgbOptions selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        if (selection.HiResDecode is not (
            Video7HiResDecode.SelectiveFill
            or Video7HiResDecode.PairFill
            or Video7HiResDecode.IsolatedBit))
        {
            throw new NotSupportedException("Unknown Video-7 hi-res decode.");
        }

        return selection;
    }

    /// <summary>
    /// Returns <paramref name="selection"/> when it uses only implemented NTSC options.
    /// </summary>
    /// <param name="selection">The options an NTSC provider was given.</param>
    /// <returns>The same instance when it is exact.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="selection"/> is <see langword="null"/>.</exception>
    /// <exception cref="NotSupportedException">
    /// Thrown when color-killer lag is not zero, or the decoder is not
    /// <see cref="NtscDecoder.FourDotWindow"/> or <see cref="NtscDecoder.FilteredYiq"/>.
    /// </exception>
    internal static NtscOptions Require(NtscOptions selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        if (selection.ColorKillerLagLines != 0)
        {
            throw new NotSupportedException("Color killer lag is not supported in v1.");
        }

        if (selection.Decoder is not (NtscDecoder.FourDotWindow or NtscDecoder.FilteredYiq))
        {
            throw new NotSupportedException(
                "NTSC decoders other than the four-dot window and filtered YIQ are not supported in v1.");
        }

        return selection;
    }
}