// <copyright file="DisplayFrameHints.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Optional presentation metadata that travels with a true-resolution frame.
/// </summary>
/// <remarks>
/// RGB text softening needs per-fetch text flags. Composite frames leave this empty
/// because phosphor colors are already in the decoded pixels. Streaming (#738) can
/// carry the same hints beside the true-resolution pixels.
/// </remarks>
public sealed class DisplayFrameHints
{
    /// <summary>
    /// Initializes a new instance of the <see cref="DisplayFrameHints"/> class.
    /// </summary>
    /// <param name="fetchesPerLine">The number of text-fetch flags on each line, or 0 when none.</param>
    /// <param name="lineCount">The number of lines covered by <paramref name="textFetches"/>.</param>
    /// <param name="textFetches">Packed per-line fetch flags, <paramref name="lineCount"/> times <paramref name="fetchesPerLine"/>.</param>
    public DisplayFrameHints(int fetchesPerLine, int lineCount, ReadOnlyMemory<bool> textFetches)
    {
        FetchesPerLine = fetchesPerLine;
        LineCount = lineCount;
        TextFetches = textFetches;
    }

    /// <summary>
    /// Gets empty hints for a frame that marks no text fetches.
    /// </summary>
    public static DisplayFrameHints None { get; } = new(0, 0, ReadOnlyMemory<bool>.Empty);

    /// <summary>
    /// Gets the number of text-fetch flags on each line.
    /// </summary>
    public int FetchesPerLine { get; }

    /// <summary>
    /// Gets the number of lines covered by <see cref="TextFetches"/>.
    /// </summary>
    public int LineCount { get; }

    /// <summary>
    /// Gets the packed per-line text-fetch flags.
    /// </summary>
    public ReadOnlyMemory<bool> TextFetches { get; }

    /// <summary>
    /// Copies RGB text-fetch flags from <paramref name="signal"/>.
    /// </summary>
    /// <param name="signal">The RGB signal that produced the decoded frame.</param>
    /// <returns>Hints for CRT text softening, or <see cref="None"/> when the signal marks no text.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="signal"/> is <see langword="null"/>.</exception>
    public static DisplayFrameHints FromRgb(IRgbSignal signal)
    {
        ArgumentNullException.ThrowIfNull(signal);
        if (signal.Height <= 0)
        {
            return None;
        }

        ReadOnlySpan<bool> first = signal.TextFetches(0);
        if (first.IsEmpty)
        {
            return None;
        }

        int fetches = first.Length;
        var packed = new bool[checked(signal.Height * fetches)];
        first.CopyTo(packed);
        for (int y = 1; y < signal.Height; y++)
        {
            ReadOnlySpan<bool> line = signal.TextFetches(y);
            if (line.Length != fetches)
            {
                return None;
            }

            line.CopyTo(packed.AsSpan(y * fetches, fetches));
        }

        return new DisplayFrameHints(fetches, signal.Height, packed);
    }

    /// <summary>
    /// Gets the text-fetch flags for line <paramref name="y"/>.
    /// </summary>
    /// <param name="y">The source line.</param>
    /// <returns>The flags for that line, or an empty span when this instance has none.</returns>
    public ReadOnlySpan<bool> Line(int y) =>
        FetchesPerLine <= 0 || (uint)y >= (uint)LineCount
            ? ReadOnlySpan<bool>.Empty
            : TextFetches.Span.Slice(y * FetchesPerLine, FetchesPerLine);
}