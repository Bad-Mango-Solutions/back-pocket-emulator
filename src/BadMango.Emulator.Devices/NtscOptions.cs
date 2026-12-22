// <copyright file="NtscOptions.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Options for an NTSC monitor. The property initializers are the default picture:
/// filtered YIQ, crisp text lines, and crisp lo-res.
/// </summary>
public sealed record NtscOptions : FrameProviderOptions
{
    /// <summary>
    /// Gets the NTSC decoder.
    /// </summary>
    /// <value>The default is <see cref="NtscDecoder.FilteredYiq"/>.</value>
    public NtscDecoder Decoder { get; init; } = NtscDecoder.FilteredYiq;

    /// <summary>
    /// Gets how many lines the color killer lags behind a burst change.
    /// </summary>
    /// <value>Zero is the default.</value>
    public int ColorKillerLagLines { get; init; }

    /// <summary>
    /// Gets a value indicating whether burst-on lines flagged <see cref="ScanlineFlags.Text"/>
    /// are drawn as crisp white monochrome.
    /// </summary>
    /// <value>
    /// <see langword="true"/> by default. <see langword="false"/> leaves those lines on the
    /// selected color decoder.
    /// </value>
    public bool MonochromeTextLines { get; init; } = true;

    /// <summary>
    /// Gets a value indicating whether burst-on lines flagged <see cref="ScanlineFlags.LoRes"/>
    /// fill each 7-dot cell with one 4-dot color.
    /// </summary>
    /// <value>
    /// <see langword="true"/> by default. <see langword="false"/> leaves those lines on the
    /// plain 4-dot output. The rule covers lo-res and double lo-res with either decoder.
    /// </value>
    public bool CrispLoRes { get; init; } = true;
}