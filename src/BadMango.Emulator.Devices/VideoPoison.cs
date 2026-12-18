// <copyright file="VideoPoison.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Debug fill for a buffer that has returned to its pool. Release builds never write it.
/// </summary>
/// <remarks>
/// Pixels are <see cref="uint"/>, so the pattern is <see cref="Pixel"/>. Dots are
/// <see cref="ulong"/>, so each 32-bit lane repeats that pattern. Line flags are a byte,
/// so they take the low byte of the same pattern.
/// </remarks>
internal static class VideoPoison
{
    /// <summary>
    /// Poison value for a <see cref="uint"/> pixel.
    /// </summary>
    internal const uint Pixel = 0xDEADBEEF;

    /// <summary>
    /// Poison value for a <see cref="ulong"/> dot word. Both 32-bit halves are <see cref="Pixel"/>.
    /// </summary>
    internal const ulong Dot = 0xDEADBEEFDEADBEEFUL;

    /// <summary>
    /// Poison value for a <see cref="ScanlineFlags"/> byte. The low byte of <see cref="Pixel"/>.
    /// </summary>
    internal const ScanlineFlags Flag = (ScanlineFlags)0xEF;
}