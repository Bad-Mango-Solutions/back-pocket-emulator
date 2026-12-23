// <copyright file="Video7RgbColors.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Fixed 16-color table the Video-7 RGB card maps onto finished BGRA.
/// </summary>
/// <remarks>
/// Pixel values are <c>0xAARRGGBB</c> from the IIgs master color values in the video-pipeline
/// specification. Black is <c>0xFF000000</c> and white is <c>0xFFFFFFFF</c>. Composite
/// <c>DisplayColors</c> are a different table and are not used here.
/// </remarks>
internal static class Video7RgbColors
{
    /// <summary>
    /// Text-switch color for the first model. Both switches off select white.
    /// </summary>
    internal const int TextSwitchColor = 15;

    /// <summary>
    /// Black, color 0.
    /// </summary>
    internal const uint Black = 0xFF000000;

    /// <summary>
    /// White, color 15.
    /// </summary>
    internal const uint White = 0xFFFFFFFF;

    private static readonly uint[] Table =
    [
        0xFF000000, // 0 black
        0xFFDD0033, // 1 magenta
        0xFF000099, // 2 dark blue
        0xFFDD22DD, // 3 purple
        0xFF007722, // 4 dark green
        0xFF555555, // 5 gray 1
        0xFF2222FF, // 6 medium blue
        0xFF66AAFF, // 7 light blue
        0xFF885500, // 8 brown
        0xFFFF6600, // 9 orange
        0xFFAAAAAA, // 10 gray 2
        0xFFFF9988, // 11 pink
        0xFF11DD00, // 12 green
        0xFFFFFF00, // 13 yellow
        0xFF44FF99, // 14 aquamarine
        0xFFFFFFFF, // 15 white
    ];

    /// <summary>
    /// Maps a 4-bit color number onto a finished BGRA pixel.
    /// </summary>
    /// <param name="color">The color number. Only the low four bits are used.</param>
    /// <returns>The table entry, alpha <c>0xFF</c>.</returns>
    internal static uint ToBgra(int color) => Table[color & 0x0F];
}