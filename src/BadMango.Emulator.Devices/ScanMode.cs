// <copyright file="ScanMode.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// The video mode in effect for one scanner fetch, after the switch log has been replayed.
/// </summary>
/// <remarks>
/// Mixed mode is not a fetch mode. A mixed frame is graphics fetches for the picture rows and
/// text fetches for the bottom four rows. The output reads this mode per fetch.
/// </remarks>
public enum ScanMode : byte
{
    /// <summary>
    /// 40-column text. Seven glyph dots, each doubled by the composite output.
    /// </summary>
    Text40,

    /// <summary>
    /// 80-column text. Seven dots from auxiliary memory, then seven from main.
    /// </summary>
    Text80,

    /// <summary>
    /// Lo-res graphics. One byte holds two stacked 4-bit color blocks.
    /// </summary>
    LoRes,

    /// <summary>
    /// Double lo-res. Seven dots each from auxiliary and main memory.
    /// </summary>
    DoubleLoRes,

    /// <summary>
    /// Hi-res graphics. Bits 0–6 are pixels and bit 7 delays the byte by one dot.
    /// </summary>
    HiRes,

    /// <summary>
    /// Double hi-res. Seven dots each from auxiliary and main memory. Bit 7 is ignored.
    /// </summary>
    DoubleHiRes,
}