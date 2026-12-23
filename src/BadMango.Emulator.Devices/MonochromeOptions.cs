// <copyright file="MonochromeOptions.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Options for a monochrome monitor. The property initializers are the default picture:
/// raw dots, with crisp text stored for shaded mode.
/// </summary>
public sealed record MonochromeOptions : FrameProviderOptions
{
    /// <summary>
    /// Gets the monochrome rendering mode.
    /// </summary>
    /// <value>The default is <see cref="MonochromeMode.RawDots"/>.</value>
    public MonochromeMode Mode { get; init; } = MonochromeMode.RawDots;

    /// <summary>
    /// Gets a value indicating whether burst-on lines flagged <see cref="ScanlineFlags.Text"/>
    /// are drawn as crisp phosphor dots in shaded mode.
    /// </summary>
    /// <value>
    /// <see langword="true"/> by default. The setting has no effect in
    /// <see cref="MonochromeMode.RawDots"/>. <see langword="false"/> leaves mixed-mode text
    /// rows on the shaded decode.
    /// </value>
    public bool MonochromeTextLines { get; init; } = true;
}