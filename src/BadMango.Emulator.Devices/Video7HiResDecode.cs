// <copyright file="Video7HiResDecode.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Video-7 RGB decoding choices for 6-color hi-res.
/// </summary>
public enum Video7HiResDecode : byte
{
    /// <summary>
    /// Fill a clear bit only for the five-bit pattern <c>0 1 0 1 0</c>. This is the default.
    /// </summary>
    SelectiveFill = 0,

    /// <summary>
    /// Color a pixel that forms <c>1 0 1</c> or <c>0 1 0</c> with its two neighbors.
    /// </summary>
    PairFill = 1,

    /// <summary>
    /// Color an isolated set bit and leave every clear bit black.
    /// </summary>
    IsolatedBit = 2,
}