// <copyright file="NtscDecoder.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// NTSC decode algorithm selected by <see cref="NtscOptions"/>.
/// </summary>
/// <remarks>
/// <see cref="FourDotWindow"/> is the 4-dot sliding window.
/// <see cref="FilteredYiq"/> is the default: a 9-dot adaptive YIQ decoder whose hi-res
/// colors are then corrected, and whose lo-res rows match <see cref="FourDotWindow"/>.
/// Callers select either decoder with <see cref="NtscOptions.Decoder"/>.
/// </remarks>
public enum NtscDecoder : byte
{
    /// <summary>
    /// A 4-dot sliding window. Hi-res yields its six colors, with white where adjacent dots are on.
    /// </summary>
    FourDotWindow = 0,

    /// <summary>
    /// The default decoder. Text rows keep the 9-dot adaptive YIQ picture. Hi-res and double
    /// hi-res keep that filter's white and take 4-dot color away from white. Lo-res rows match
    /// <see cref="FourDotWindow"/>.
    /// </summary>
    FilteredYiq = 1,
}