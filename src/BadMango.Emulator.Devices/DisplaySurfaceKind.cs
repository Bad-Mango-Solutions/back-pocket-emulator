// <copyright file="DisplaySurfaceKind.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Physical display technology a subscriber uses to present a true-resolution frame.
/// </summary>
public enum DisplaySurfaceKind : byte
{
    /// <summary>
    /// CRT presentation: scanline doubling, optional gaps, and phosphor softening.
    /// </summary>
    Crt = 0,

    /// <summary>
    /// LCD or LED presentation: crisp true-resolution pixels without CRT doubling.
    /// </summary>
    LcdLed = 1,

    /// <summary>
    /// Direct pass-through of the true-resolution frame for headless subscribers.
    /// </summary>
    Direct = 2,
}