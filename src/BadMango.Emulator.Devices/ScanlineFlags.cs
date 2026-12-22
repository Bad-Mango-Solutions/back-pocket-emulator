// <copyright file="ScanlineFlags.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Per-line flags carried beside a composite dot stream.
/// </summary>
/// <remarks>
/// <see cref="ColorBurst"/> is the burst gate sampled from <c>TEXT</c>. <see cref="Text"/> is
/// independent of that gate, so a mixed text row carries <see cref="ColorBurst"/> together with
/// <see cref="Text"/>. <see cref="LoRes"/> marks a graphics row scanned with <c>HIRES</c> off,
/// covering both lo-res and double lo-res.
/// </remarks>
[Flags]
public enum ScanlineFlags : byte
{
    /// <summary>
    /// No line flags are set.
    /// </summary>
    None = 0,

    /// <summary>
    /// The color-burst gate was open for this line.
    /// </summary>
    ColorBurst = 1,

    /// <summary>
    /// The line is scanned as text: full <c>TEXT</c>, or a <c>MIXED</c> text row.
    /// </summary>
    Text = 2,

    /// <summary>
    /// The line is scanned as lo-res or double lo-res: neither full text nor a mixed text row,
    /// and <c>HIRES</c> is off.
    /// </summary>
    LoRes = 4,
}