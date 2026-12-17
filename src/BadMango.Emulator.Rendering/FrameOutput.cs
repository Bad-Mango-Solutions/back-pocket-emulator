// <copyright file="FrameOutput.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

using System.Runtime.CompilerServices;

using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Shared <see cref="IFrameProvider{TSignal}.Provide"/> rules for every monitor.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="RequireDestination"/> rejects a buffer shorter than stride times height.
/// <see cref="Row"/> returns the <see cref="VideoFrameGeometry.Width"/> pixels of one row,
/// so a write through it leaves padding past the width untouched. Callers take a signal's
/// <c>.Span</c> once per <c>Provide</c> and never per pixel.
/// </para>
/// <para>
/// <see cref="CompositeGeometry"/> doubles each composite scanline. The NTSC provider
/// uses these same methods.
/// </para>
/// </remarks>
internal static class FrameOutput
{
    /// <summary>
    /// How many output rows each composite scanline becomes.
    /// </summary>
    internal const int CompositeScanlineRepeat = 2;

    /// <summary>
    /// Gets the doubled-scanline geometry for a composite signal. Stride equals the width.
    /// </summary>
    /// <param name="signal">The composite signal being measured.</param>
    /// <returns>Width, doubled height, and a stride equal to the width.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="signal"/> is <see langword="null"/>.</exception>
    internal static VideoFrameGeometry CompositeGeometry(ICompositeSignal signal)
    {
        ArgumentNullException.ThrowIfNull(signal);
        int width = signal.DotsPerLine;
        int height = checked(signal.Lines * CompositeScanlineRepeat);
        return new VideoFrameGeometry(width, height, width);
    }

    /// <summary>
    /// Throws when <paramref name="bgraOutput"/> cannot hold one frame of <paramref name="geometry"/>.
    /// </summary>
    /// <param name="bgraOutput">The destination pixels.</param>
    /// <param name="geometry">The geometry <c>Provide</c> is about to write.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when the width or height is negative, or the stride is shorter than the width.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="bgraOutput"/> is shorter than stride times height.
    /// </exception>
    internal static void RequireDestination(Span<uint> bgraOutput, VideoFrameGeometry geometry)
    {
        if (geometry.Width < 0 || geometry.Height < 0 || geometry.Stride < geometry.Width)
        {
            throw new ArgumentOutOfRangeException(
                nameof(geometry),
                "Width and height must be non-negative, and stride must be at least the width.");
        }

        long required = (long)geometry.Stride * geometry.Height;
        if (bgraOutput.Length < required)
        {
            throw new ArgumentException(
                $"Destination length {bgraOutput.Length} is shorter than stride {geometry.Stride} times height {geometry.Height}.",
                nameof(bgraOutput));
        }
    }

    /// <summary>
    /// Gets the writable pixels of row <paramref name="y"/>. Padding past the width is not included.
    /// </summary>
    /// <param name="bgraOutput">The destination that <see cref="RequireDestination"/> accepted.</param>
    /// <param name="geometry">The geometry being written.</param>
    /// <param name="y">The row index, from zero.</param>
    /// <returns>A span of <see cref="VideoFrameGeometry.Width"/> pixels.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Span<uint> Row(Span<uint> bgraOutput, VideoFrameGeometry geometry, int y) =>
        bgraOutput.Slice(y * geometry.Stride, geometry.Width);
}