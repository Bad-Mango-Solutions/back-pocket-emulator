// <copyright file="RgbSignalFill.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

using BadMango.Emulator.Devices;

/// <summary>
/// Fills an <see cref="RgbSignal"/> pixel buffer. Used by tests that cannot see Devices internals.
/// </summary>
internal static class RgbSignalFill
{
    /// <summary>
    /// Copies <paramref name="pixels"/> into <paramref name="signal"/>.
    /// </summary>
    /// <param name="signal">The destination signal.</param>
    /// <param name="pixels">The BGRA pixels. Length must cover stride times height.</param>
    internal static void CopyPixels(RgbSignal signal, ReadOnlySpan<uint> pixels)
    {
        pixels.CopyTo(signal.PixelBuffer);
    }
}