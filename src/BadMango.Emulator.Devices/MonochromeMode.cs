// <copyright file="MonochromeMode.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Monochrome rendering selected by <see cref="MonochromeOptions"/>.
/// </summary>
/// <remarks>
/// <see cref="RawDots"/> is the default: each on dot is phosphor and each off dot is background.
/// <see cref="Shaded"/> maps color-burst rows through the default NTSC picture's Rec. 601 luminance.
/// </remarks>
public enum MonochromeMode : byte
{
    /// <summary>
    /// Direct 1-bit dot expansion. This is the default.
    /// </summary>
    RawDots = 0,

    /// <summary>
    /// Color-burst rows take Rec. 601 luminance from the default NTSC picture, then interpolate
    /// between background and phosphor. Burst-off rows stay raw dots.
    /// </summary>
    Shaded = 1,
}