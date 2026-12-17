// <copyright file="MonochromeExpansion.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

using System.Runtime.CompilerServices;

using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Expands composite dots to phosphor pixels. Eight dots become eight pixels through a
/// 256-entry table. Burst is not read. The NTSC color killer reuses <see cref="ExpandLine"/>
/// for lines without <see cref="ScanlineFlags.ColorBurst"/>.
/// </summary>
internal static class MonochromeExpansion
{
    /// <summary>
    /// Dots stored in one table entry. A table entry is one byte of the dot stream.
    /// </summary>
    internal const int DotsPerEntry = 8;

    /// <summary>
    /// Entries in the expansion table, one per possible eight-dot group.
    /// </summary>
    internal const int EntryCount = 1 << DotsPerEntry;

    /// <summary>
    /// Builds the expansion table for one phosphor and the off-dot background.
    /// </summary>
    /// <param name="phosphor">The color of an on dot.</param>
    /// <param name="background">The color of an off dot.</param>
    /// <returns>
    /// <see cref="EntryCount"/> entries of <see cref="DotsPerEntry"/> pixels. Bit 0 of an
    /// entry is the leftmost pixel.
    /// </returns>
    internal static uint[] CreateTable(uint phosphor, uint background)
    {
        var table = new uint[EntryCount * DotsPerEntry];
        for (int entry = 0; entry < EntryCount; entry++)
        {
            int offset = entry * DotsPerEntry;
            uint bits = (uint)entry;
            for (int dot = 0; dot < DotsPerEntry; dot++)
            {
                table[offset + dot] = (bits & 1u) != 0 ? phosphor : background;
                bits >>= 1;
            }
        }

        return table;
    }

    /// <summary>
    /// Writes the doubled monochrome frame for <paramref name="signal"/>.
    /// </summary>
    /// <param name="signal">The composite signal. Its burst flags are ignored.</param>
    /// <param name="bgraOutput">The destination pixels.</param>
    /// <param name="table">The phosphor expansion table from <see cref="CreateTable"/>.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="signal"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="bgraOutput"/> is shorter than stride times height.
    /// </exception>
    internal static void Provide(ICompositeSignal signal, Span<uint> bgraOutput, ReadOnlySpan<uint> table)
    {
        ArgumentNullException.ThrowIfNull(signal);
        VideoFrameGeometry geometry = FrameOutput.CompositeGeometry(signal);
        FrameOutput.RequireDestination(bgraOutput, geometry);
        ReadOnlySpan<ulong> dots = signal.Dots.Span;
        int strideWords = signal.StrideWords;
        int lines = signal.Lines;
        for (int line = 0; line < lines; line++)
        {
            int firstRow = line * FrameOutput.CompositeScanlineRepeat;
            Span<uint> top = FrameOutput.Row(bgraOutput, geometry, firstRow);
            ExpandLine(dots.Slice(line * strideWords, strideWords), top, table);
            for (int repeat = 1; repeat < FrameOutput.CompositeScanlineRepeat; repeat++)
            {
                top.CopyTo(FrameOutput.Row(bgraOutput, geometry, firstRow + repeat));
            }
        }
    }

    /// <summary>
    /// Expands one composite line into <paramref name="row"/>. Burst is not read.
    /// </summary>
    /// <param name="words">The packed dots of one line, least significant bit first.</param>
    /// <param name="row">The destination row. Only its length is written.</param>
    /// <param name="table">The phosphor expansion table from <see cref="CreateTable"/>.</param>
    internal static void ExpandLine(ReadOnlySpan<ulong> words, Span<uint> row, ReadOnlySpan<uint> table)
    {
        int width = row.Length;
        int x = 0;
        for (int wordIndex = 0; wordIndex < words.Length && x < width; wordIndex++)
        {
            ulong word = words[wordIndex];
            int bitsRemaining = width - x;
            bitsRemaining = bitsRemaining > Composite560Signal.BitsPerWord
                ? Composite560Signal.BitsPerWord
                : bitsRemaining;
            int groups = bitsRemaining / DotsPerEntry;
            int remainder = bitsRemaining % DotsPerEntry;
            for (int group = 0; group < groups; group++)
            {
                WriteEntry(table, (int)(word & byte.MaxValue), row, x);
                word >>= DotsPerEntry;
                x += DotsPerEntry;
            }

            if (remainder != 0)
            {
                int offset = (int)(word & byte.MaxValue) * DotsPerEntry;
                for (int dot = 0; dot < remainder; dot++)
                {
                    row[x + dot] = table[offset + dot];
                }

                x += remainder;
            }
        }
    }

    /// <summary>
    /// Writes one eight-pixel table entry. The eight stores match <see cref="DotsPerEntry"/>.
    /// </summary>
    /// <param name="table">The expansion table.</param>
    /// <param name="entry">The eight-dot group, least significant bit first.</param>
    /// <param name="row">The destination row.</param>
    /// <param name="x">The first pixel index in <paramref name="row"/>.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteEntry(ReadOnlySpan<uint> table, int entry, Span<uint> row, int x)
    {
        int offset = entry * DotsPerEntry;
        row[x] = table[offset];
        row[x + 1] = table[offset + 1];
        row[x + 2] = table[offset + 2];
        row[x + 3] = table[offset + 3];
        row[x + 4] = table[offset + 4];
        row[x + 5] = table[offset + 5];
        row[x + 6] = table[offset + 6];
        row[x + 7] = table[offset + 7];
    }
}