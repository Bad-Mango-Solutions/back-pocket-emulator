// <copyright file="ScanFrame.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Preallocated scan buffer for one machine. The scanner fills it; outputs read it under the hub lock.
/// </summary>
/// <remarks>
/// A sealed class because it owns the fetch and flag arrays. It is reused for every scan and is
/// never handed to consumers. Constructing it allocates; <see cref="Pocket2VideoScanner.Scan"/> does not.
/// </remarks>
public sealed class ScanFrame
{
    private readonly ScanFetch[] fetches = new ScanFetch[ScannerAddress.DisplayLines * ScannerAddress.FetchesPerLine];
    private readonly ScanlineFlags[] lineFlags = new ScanlineFlags[ScannerAddress.DisplayLines];

    /// <summary>
    /// Gets the burst-gate flag for every displayed line.
    /// </summary>
    /// <value>One flag per displayed line, in scan order. A new span on every read.</value>
    public ReadOnlySpan<ScanlineFlags> LineFlags => lineFlags;

    /// <summary>
    /// Gets the writable fetch buffer. The scanner fills it in line-major order.
    /// </summary>
    internal Span<ScanFetch> Fetches => fetches;

    /// <summary>
    /// Gets the writable per-line flags. The scanner writes the burst gate here.
    /// </summary>
    internal Span<ScanlineFlags> LineFlagBuffer => lineFlags;

    /// <summary>
    /// Gets the fetches for one displayed line.
    /// </summary>
    /// <param name="y">Display-relative line, from 0 through <see cref="ScannerAddress.DisplayLines"/> minus one.</param>
    /// <returns>The forty fetches for that line.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="y"/> is outside the picture.</exception>
    public ReadOnlySpan<ScanFetch> Line(int y)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(y);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(y, ScannerAddress.DisplayLines);
        return fetches.AsSpan(y * ScannerAddress.FetchesPerLine, ScannerAddress.FetchesPerLine);
    }
}