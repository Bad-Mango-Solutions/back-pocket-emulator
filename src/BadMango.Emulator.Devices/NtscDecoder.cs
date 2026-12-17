// <copyright file="NtscDecoder.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// NTSC decode algorithm selected by <see cref="NtscOptions"/>.
/// </summary>
/// <remarks>
/// <see cref="FourDotWindow"/> is the exact v1 default: a 4-dot sliding window.
/// <see cref="FilteredYiq"/> is the 9-dot adaptive YIQ decoder. Callers select it with
/// <see cref="NtscOptions.Decoder"/>. A default <see cref="NtscOptions"/> still uses
/// <see cref="FourDotWindow"/>.
/// </remarks>
public enum NtscDecoder : byte
{
    /// <summary>
    /// The exact v1 decoder: a 4-dot sliding window.
    /// </summary>
    FourDotWindow = 0,

    /// <summary>
    /// A 9-dot adaptive YIQ decoder. Solid colors stay ripple-free and narrow strokes stay sharp.
    /// </summary>
    FilteredYiq = 1,
}