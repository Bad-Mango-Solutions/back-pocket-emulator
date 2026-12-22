// <copyright file="NtscHiResDecode.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

using System.Numerics;
using System.Runtime.CompilerServices;

using BadMango.Emulator.Devices;

/// <summary>
/// Hi-res and double hi-res color correction for <see cref="NtscDecoder.FilteredYiq"/>.
/// </summary>
/// <remarks>
/// <para>
/// The row starts from the current filtered output. A dot whose every channel is at least
/// <see cref="WhiteChannel"/> never changes. Any other dot is recolored only when it is more
/// than <see cref="WhiteRadius"/> dots from such a white dot, or when it sits in a run of
/// <see cref="SolidRunDots"/> or more dots of one 4-dot color whose channels span more than
/// <see cref="SolidChannelSpan"/>. The replacement color depends only on dots
/// <c>x−6</c> through <c>x+6</c> and the phase, and is stored in a static immutable table.
/// </para>
/// <para>
/// A lone piece of 1 to 3 on-dots keeps the filtered output when a run of 4 or more dots is
/// within 8 dots on its own row, or within 2 dots on the row above or below. Only hi-res rows
/// count as neighbors. Neighboring rows are read only for those pieces.
/// </para>
/// </remarks>
internal static partial class NtscHiResDecode
{
    /// <summary>
    /// Dots on each side of the center that the recolor table inspects.
    /// </summary>
    private const int AreaRadius = 6;

    /// <summary>
    /// Dots in the recolor window, <c>x−6</c> through <c>x+6</c>.
    /// </summary>
    private const int AreaDots = (AreaRadius * 2) + 1;

    /// <summary>
    /// Entries in one phase of the recolor table.
    /// </summary>
    private const int AreaPatterns = 1 << AreaDots;

    /// <summary>
    /// Color phases. The recolor depends on <c>x &amp; 3</c>.
    /// </summary>
    private const int PhaseCount = 4;

    /// <summary>
    /// A filtered channel at least this bright counts as white.
    /// </summary>
    private const int WhiteChannel = 200;

    /// <summary>
    /// Recolor is skipped this many dots from a white dot, unless the dot is in a solid run.
    /// </summary>
    private const int WhiteRadius = 4;

    /// <summary>
    /// Shortest 4-dot run that counts as a solid color.
    /// </summary>
    private const int SolidRunDots = 8;

    /// <summary>
    /// A 4-dot color is chromatic when its channels span more than this.
    /// </summary>
    private const int SolidChannelSpan = 40;

    /// <summary>
    /// A lone piece closer than this to another on-run is not isolated.
    /// </summary>
    private const int LoneGapDots = 3;

    /// <summary>
    /// Shortest run that can claim a nearby lone piece.
    /// </summary>
    private const int WideRunDots = 4;

    /// <summary>
    /// How far a wide run on the same row can claim a lone piece.
    /// </summary>
    private const int SameRowClaimDots = 8;

    /// <summary>
    /// How far a wide run on a neighboring hi-res row can claim a lone piece.
    /// </summary>
    private const int NeighborClaimDots = 2;

    /// <summary>
    /// How far the restored filtered output extends past a claimed lone piece.
    /// </summary>
    private const int TipPadDots = 4;

    /// <summary>
    /// Gap used when a lone piece has no neighbor on that side.
    /// </summary>
    private const int OpenGap = 1_000_000;

    /// <summary>
    /// Lettering grey uses this many sixteenths of the neighbor-weighted sample.
    /// </summary>
    private const int LetteringWeight = 14;

    /// <summary>
    /// Lettering sample divisor.
    /// </summary>
    private const int LetteringDivisor = 16;

    /// <summary>
    /// Lettering grey offset before the floor.
    /// </summary>
    private const double LetteringBias = 16.5;

    /// <summary>
    /// Lettering grey scale.
    /// </summary>
    private const int LetteringScale = 224;

    /// <summary>
    /// An isolated off-dot is lettering when this many of its 9-dot neighbors are on.
    /// </summary>
    private const int IsolatedSurroundDots = 8;

    /// <summary>
    /// Dots in the filtered window.
    /// </summary>
    private const int FilteredWindowDots = 9;

    /// <summary>
    /// Radius of the filtered window.
    /// </summary>
    private const int FilteredRadius = 4;

    /// <summary>
    /// A grey at least this bright falls back to the filtered color.
    /// </summary>
    private const int BrightGrey = 160;

    /// <summary>
    /// A grey at most this dark is remapped toward black.
    /// </summary>
    private const int DarkGrey = 64;

    /// <summary>
    /// Dark-grey remap subtracts this pedestal.
    /// </summary>
    private const int DarkPedestal = 16;

    /// <summary>
    /// Dark-grey remap numerator.
    /// </summary>
    private const int DarkScale = 255;

    /// <summary>
    /// Recolor for each 13-dot window and phase. Index is <c>(phase * AreaPatterns) + window</c>.
    /// Bit 0 of the window is dot <c>x−6</c>.
    /// </summary>
    private static readonly uint[] AreaColour = CreateAreaColour();

    private static uint[] CreateAreaColour()
    {
        var table = new uint[PhaseCount * AreaPatterns];
        Span<int> dots = stackalloc int[AreaDots];
        for (int pattern = 0; pattern < AreaPatterns; pattern++)
        {
            for (int tap = 0; tap < AreaDots; tap++)
            {
                dots[tap] = (pattern >> tap) & 1;
            }

            for (int phase = 0; phase < PhaseCount; phase++)
            {
                table[(phase * AreaPatterns) + pattern] = AreaColorFromDots(phase, dots);
            }
        }

        return table;
    }

    /// <summary>
    /// Recolor used away from white. Matches the issue reference for one 13-dot window.
    /// </summary>
    /// <param name="phase">The subcarrier phase, <c>x &amp; 3</c>.</param>
    /// <param name="dots">Thirteen dots, index 0 oldest (<c>x−6</c>). The center is index 6.</param>
    /// <returns>The packed pixel.</returns>
    private static uint AreaColorFromDots(int phase, ReadOnlySpan<int> dots)
    {
        int value = dots[AreaRadius];
        int left = Run(dots, AreaRadius - 1, -1, value, AreaRadius - AreaRadius);
        int right = Run(dots, AreaRadius + 1, 1, value, AreaRadius + AreaRadius);
        int length = left + right + 1;
        int near = Math.Min(left, WhiteRadius) + Math.Min(right, WhiteRadius) + 1;
        int others = 0;
        for (int offset = -WhiteRadius; offset <= WhiteRadius; offset++)
        {
            others += dots[AreaRadius + offset];
        }

        others -= value;
        bool lettering = near >= WideRunDots || (near == 1 && others == (value == 0 ? IsolatedSurroundDots : 0));
        Side(dots, value, left, -1, out bool longLeft, out bool beyondLeft);
        Side(dots, value, right, 1, out bool longRight, out bool beyondRight);
        if (!lettering && length is >= 2 and <= 3)
        {
            if (longLeft && longRight)
            {
                lettering = value == 0;
            }
            else if (longLeft != longRight)
            {
                lettering = length == 2 && (longLeft ? beyondRight : beyondLeft);
            }
        }

        uint color = lettering
            ? GreyPixel(LetteringGrey(dots, value))
            : FourDotFromWindow(dots, phase);
        int red = (int)((color >> 16) & 0xFF);
        int green = (int)((color >> 8) & 0xFF);
        int blue = (int)(color & 0xFF);
        if (red == green && green == blue)
        {
            if (red >= BrightGrey)
            {
                return FilteredFromWindow(dots, phase);
            }

            if (red <= DarkGrey)
            {
                int mapped = (int)Math.Round((red - DarkPedestal) * (double)DarkScale / LetteringScale, MidpointRounding.ToEven);
                return GreyPixel(Math.Max(0, mapped));
            }
        }

        return color;
    }

    private static void Side(
        ReadOnlySpan<int> dots,
        int value,
        int extent,
        int step,
        out bool farLong,
        out bool beyondLong)
    {
        int first = AreaRadius + (step * (extent + 1));
        int limit = AreaRadius + (step * AreaRadius);
        if ((first - limit) * step > 0)
        {
            farLong = true;
            beyondLong = true;
            return;
        }

        int gap = Run(dots, first, step, 1 - value, limit);
        int beyond = first + (step * gap);
        if ((beyond - limit) * step > 0)
        {
            farLong = gap >= LoneGapDots;
            beyondLong = true;
            return;
        }

        int far = Run(dots, beyond, step, value, limit);
        farLong = gap >= LoneGapDots;
        beyondLong = far >= LoneGapDots || beyond + (step * (far - 1)) == limit;
    }

    private static int Run(ReadOnlySpan<int> dots, int x, int step, int value, int limit)
    {
        int count = 0;
        while ((x - limit) * step <= 0 && AreaDot(dots, x) == value)
        {
            count++;
            x += step;
        }

        return count;
    }

    private static int AreaDot(ReadOnlySpan<int> dots, int x) =>
        (uint)x < (uint)dots.Length ? dots[x] : 0;

    private static int LetteringGrey(ReadOnlySpan<int> dots, int value)
    {
        int left = AreaDot(dots, AreaRadius - 1);
        int right = AreaDot(dots, AreaRadius + 1);
        int weighted = left + (LetteringWeight * value) + right;
        return (int)Math.Floor(LetteringBias + (LetteringScale * (double)weighted / LetteringDivisor));
    }

    private static uint FourDotFromWindow(ReadOnlySpan<int> dots, int phase)
    {
        int window = dots[AreaRadius - 3]
            | (dots[AreaRadius - 2] << 1)
            | (dots[AreaRadius - 1] << 2)
            | (dots[AreaRadius] << 3);
        int fourPhase = (phase + 1) & (PhaseCount - 1);
        int rotated = RotateLeft(window, fourPhase);
        return DisplayColors.GetLoResColor(rotated);
    }

    private static uint FilteredFromWindow(ReadOnlySpan<int> dots, int phase)
    {
        int window = 0;
        for (int tap = 0; tap < FilteredWindowDots; tap++)
        {
            window |= dots[AreaRadius - FilteredRadius + tap] << tap;
        }

        return NtscYiqDecode.LookupFiltered(phase, window);
    }

    private static int RotateLeft(int window, int phase)
    {
        int shift = phase & (PhaseCount - 1);
        return shift == 0
            ? window
            : ((window << shift) | (window >> (PhaseCount - shift))) & ((1 << PhaseCount) - 1);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsWhite(uint pixel) =>
        ((pixel >> 16) & 0xFF) >= WhiteChannel
        && ((pixel >> 8) & 0xFF) >= WhiteChannel
        && (pixel & 0xFF) >= WhiteChannel;

    private static int ChannelSpan(uint pixel)
    {
        int red = (int)((pixel >> 16) & 0xFF);
        int green = (int)((pixel >> 8) & 0xFF);
        int blue = (int)(pixel & 0xFF);
        return Math.Max(red, Math.Max(green, blue)) - Math.Min(red, Math.Min(green, blue));
    }

    private static uint GreyPixel(int grey)
    {
        uint channel = (uint)grey;
        return 0xFF000000u | (channel << 16) | (channel << 8) | channel;
    }

    private static bool IsHiRes(ScanlineFlags flags) =>
        (flags & ScanlineFlags.ColorBurst) != 0
        && (flags & ScanlineFlags.Text) == 0
        && (flags & ScanlineFlags.LoRes) == 0;
}