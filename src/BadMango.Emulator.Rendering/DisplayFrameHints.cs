// <copyright file="DisplayFrameHints.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

using BadMango.Emulator.Devices;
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
        bool[] buffer = [];
        return FromRgb(signal, ref buffer);
    }

    /// <summary>
    /// Copies RGB text-fetch flags from <paramref name="signal"/> into <paramref name="buffer"/>.
    /// </summary>
    /// <param name="signal">The RGB signal that produced the decoded frame.</param>
    /// <param name="buffer">Reusable storage. Grown when the signal needs a larger hint buffer.</param>
    /// <returns>Hints for CRT text softening, or <see cref="None"/> when the signal marks no text.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="signal"/> is <see langword="null"/>.</exception>
    public static DisplayFrameHints FromRgb(IRgbSignal signal, ref bool[] buffer)
    {
        ArgumentNullException.ThrowIfNull(signal);
        ArgumentNullException.ThrowIfNull(buffer);
        if (signal.Height <= 0)
        {
            return None;
        }

        int width = signal.Width;
        int fetches = 0;
        for (int y = 0; y < signal.Height; y++)
        {
            int rowFetches = signal.TextFetches(y).Length;
            if (rowFetches <= 0 || width <= 0 || width % rowFetches != 0)
            {
                continue;
            }

            fetches = fetches == 0 ? rowFetches : LeastCommonMultiple(fetches, rowFetches);
        }

        if (fetches <= 0 || width % fetches != 0)
        {
            return None;
        }

        int length = checked(signal.Height * fetches);
        if (buffer.Length < length)
        {
            buffer = new bool[length];
        }

        buffer.AsSpan(0, length).Clear();
        for (int y = 0; y < signal.Height; y++)
        {
            ReadOnlySpan<bool> line = signal.TextFetches(y);
            if (line.IsEmpty || width % line.Length != 0 || fetches % line.Length != 0)
            {
                continue;
            }

            int repeat = fetches / line.Length;
            for (int fetch = 0; fetch < line.Length; fetch++)
            {
                buffer.AsSpan((y * fetches) + (fetch * repeat), repeat).Fill(line[fetch]);
            }
        }

        return new DisplayFrameHints(fetches, signal.Height, buffer.AsMemory(0, length));
    }

    /// <summary>
    /// Captures RGB text hints only when <paramref name="needed"/> and the signal matches <paramref name="frameSequence"/>.
    /// </summary>
    /// <param name="output">The RGB output that produced the frame.</param>
    /// <param name="frameSequence">The decoded frame sequence.</param>
    /// <param name="needed"><see langword="true"/> when the surface will use text-fetch hints.</param>
    /// <param name="buffer">Reusable hint storage.</param>
    /// <returns>Matched hints, or <see cref="None"/> when hints are unused or the publications differ.</returns>
    public static DisplayFrameHints CaptureMatched(
        IVideoSignalSource<IRgbSignal> output,
        ulong frameSequence,
        bool needed,
        ref bool[] buffer)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (!needed || !output.TryAcquireLatestSignal(out SignalLease<IRgbSignal> signal))
        {
            return None;
        }

        using (signal)
        {
            return signal.Signal.Sequence == frameSequence
                ? FromRgb(signal.Signal, ref buffer)
                : None;
        }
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

    private static int LeastCommonMultiple(int left, int right) =>
        checked(left / GreatestCommonDivisor(left, right) * right);

    private static int GreatestCommonDivisor(int left, int right)
    {
        while (right != 0)
        {
            int next = left % right;
            left = right;
            right = next;
        }

        return left;
    }
}