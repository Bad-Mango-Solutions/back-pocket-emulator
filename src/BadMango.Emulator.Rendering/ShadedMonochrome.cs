// <copyright file="ShadedMonochrome.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

using System.Runtime.CompilerServices;

using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Shaded monochrome rendering for the greyscale-family providers.
/// </summary>
/// <remarks>
/// Color-burst rows follow the default NTSC picture: crisp lo-res on lo-res rows,
/// hi-res correction on hi-res rows, and filtered YIQ otherwise. Each NTSC pixel
/// is then mapped by Rec. 601 luminance between background and phosphor.
/// Burst-off rows, and mixed-mode text rows when crisp text is on, expand as raw dots.
/// Scratch lives on the stack so provide allocates nothing.
/// </remarks>
internal static class ShadedMonochrome
{
    /// <summary>
    /// Rec. 601 red weight, scaled by 1000.
    /// </summary>
    private const int RedWeight = 299;

    /// <summary>
    /// Rec. 601 green weight, scaled by 1000.
    /// </summary>
    private const int GreenWeight = 587;

    /// <summary>
    /// Rec. 601 blue weight, scaled by 1000.
    /// </summary>
    private const int BlueWeight = 114;

    /// <summary>
    /// Builds the four filtered-window tables already mapped onto one phosphor ramp.
    /// </summary>
    /// <param name="phosphor">The phosphor color at full luminance.</param>
    /// <param name="background">The background color at zero luminance.</param>
    /// <returns>Four 512-entry tables, one per subcarrier phase.</returns>
    internal static uint[][] CreateShadeTables(uint phosphor, uint background)
    {
        var tables = new uint[4][];
        for (int phase = 0; phase < 4; phase++)
        {
            var table = new uint[512];
            for (int window = 0; window < table.Length; window++)
            {
                table[window] = ShadePixel(NtscYiqDecode.LookupFiltered(phase, window), phosphor, background);
            }

            tables[phase] = table;
        }

        return tables;
    }

    /// <summary>
    /// Writes the doubled shaded monochrome frame for <paramref name="signal"/>.
    /// </summary>
    /// <param name="signal">The composite signal. Burst and the text flag select the path per line.</param>
    /// <param name="bgraOutput">The destination pixels.</param>
    /// <param name="table">The phosphor expansion table from <see cref="MonochromeExpansion.CreateTable"/>.</param>
    /// <param name="shadeTables">The phase tables from <see cref="CreateShadeTables"/>.</param>
    /// <param name="shadedQuartets">The shaded 4-dot quartet table.</param>
    /// <param name="shadedWindowPhase">The shaded 4-dot window-phase table.</param>
    /// <param name="phosphor">The phosphor color at full luminance.</param>
    /// <param name="background">The background color at zero luminance.</param>
    /// <param name="crispText">
    /// When <see langword="true"/>, a burst-on line flagged <see cref="ScanlineFlags.Text"/> is raw dots.
    /// </param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="signal"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="bgraOutput"/> is shorter than stride times height.
    /// </exception>
    internal static void Provide(
        ICompositeSignal signal,
        Span<uint> bgraOutput,
        ReadOnlySpan<uint> table,
        uint[][] shadeTables,
        ReadOnlySpan<uint> shadedQuartets,
        ReadOnlySpan<uint> shadedWindowPhase,
        uint phosphor,
        uint background,
        bool crispText)
    {
        ArgumentNullException.ThrowIfNull(signal);
        ArgumentNullException.ThrowIfNull(shadeTables);
        VideoFrameGeometry geometry = FrameOutput.CompositeGeometry(signal);
        FrameOutput.RequireDestination(bgraOutput, geometry);
        ReadOnlySpan<ulong> dots = signal.Dots.Span;
        ReadOnlySpan<ScanlineFlags> flags = signal.LineFlags.Span;
        ReadOnlySpan<uint> shade0 = shadeTables[0];
        ReadOnlySpan<uint> shade1 = shadeTables[1];
        ReadOnlySpan<uint> shade2 = shadeTables[2];
        ReadOnlySpan<uint> shade3 = shadeTables[3];
        int strideWords = signal.StrideWords;
        int lines = signal.Lines;
        int width = geometry.Width;
        Span<uint> lumaTable = stackalloc uint[256];
        FillLumaTable(lumaTable, phosphor, background);
        Span<uint> filteredScratch = width == 0 ? Span<uint>.Empty : stackalloc uint[width];
        Span<uint> fourScratch = width == 0 ? Span<uint>.Empty : stackalloc uint[width];
        int bitWords = NtscHiResDecode.BitWordCount(width);
        Span<ulong> wideCache = lines == 0 || bitWords == 0 ? Span<ulong>.Empty : stackalloc ulong[lines * bitWords];
        Span<int> wideCacheState = lines == 0 ? Span<int>.Empty : stackalloc int[lines];
        wideCacheState.Clear();
        for (int line = 0; line < lines; line++)
        {
            int firstRow = line * FrameOutput.CompositeScanlineRepeat;
            Span<uint> top = FrameOutput.Row(bgraOutput, geometry, firstRow);
            ReadOnlySpan<ulong> lineWords = dots.Slice(line * strideWords, strideWords);
            ScanlineFlags lineFlags = flags[line];
            bool burst = (lineFlags & ScanlineFlags.ColorBurst) != 0;
            bool text = (lineFlags & ScanlineFlags.Text) != 0;
            bool rawDots = !burst || (crispText && text);
            if (rawDots)
            {
                MonochromeExpansion.ExpandLine(lineWords, top, table);
            }
            else if (text)
            {
                NtscYiqDecode.DecodeFilteredLine(lineWords, top, shade0, shade1, shade2, shade3);
            }
            else if ((lineFlags & ScanlineFlags.LoRes) != 0)
            {
                NtscWindowDecode.DecodeFourDotLine(lineWords, top, shadedQuartets, shadedWindowPhase);
                NtscWindowDecode.ApplyCrispLoRes(top);
            }
            else
            {
                NtscHiResDecode.DecodeLine(
                    dots,
                    flags,
                    strideWords,
                    line,
                    lines,
                    lineWords,
                    top,
                    filteredScratch,
                    fourScratch,
                    wideCache,
                    wideCacheState);
                ShadeLine(top, lumaTable);
            }

            for (int repeat = 1; repeat < FrameOutput.CompositeScanlineRepeat; repeat++)
            {
                top.CopyTo(FrameOutput.Row(bgraOutput, geometry, firstRow + repeat));
            }
        }
    }

    /// <summary>
    /// Maps one NTSC color row onto the phosphor ramp in place.
    /// </summary>
    /// <param name="row">The NTSC pixels, replaced with shaded phosphor pixels.</param>
    /// <param name="lumaTable">The 256-entry phosphor ramp from <see cref="FillLumaTable"/>.</param>
    internal static void ShadeLine(Span<uint> row, ReadOnlySpan<uint> lumaTable)
    {
        for (int x = 0; x < row.Length; x++)
        {
            row[x] = lumaTable[Luma(row[x])];
        }
    }

    /// <summary>
    /// Fills a 256-entry table that maps Rec. 601 luminance onto the phosphor ramp.
    /// </summary>
    /// <param name="table">The destination table. Length must be 256.</param>
    /// <param name="phosphor">The phosphor color at full luminance.</param>
    /// <param name="background">The background color at zero luminance.</param>
    internal static void FillLumaTable(Span<uint> table, uint phosphor, uint background)
    {
        for (int luma = 0; luma < table.Length; luma++)
        {
            table[luma] = Lerp(background, phosphor, luma);
        }
    }

    /// <summary>
    /// Maps one NTSC BGRA pixel onto the phosphor ramp.
    /// </summary>
    /// <param name="color">The NTSC BGRA8888 pixel.</param>
    /// <param name="phosphor">The phosphor color at full luminance.</param>
    /// <param name="background">The background color at zero luminance.</param>
    /// <returns>The shaded BGRA8888 pixel.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint ShadePixel(uint color, uint phosphor, uint background)
    {
        return Lerp(background, phosphor, Luma(color));
    }

    /// <summary>
    /// Computes Rec. 601 luminance of one BGRA pixel, clamped to 0 through 255.
    /// </summary>
    /// <param name="color">The BGRA8888 pixel.</param>
    /// <returns>The luminance.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Luma(uint color)
    {
        int red = (int)((color >> 16) & 0xFF);
        int green = (int)((color >> 8) & 0xFF);
        int blue = (int)(color & 0xFF);
        int luma = ((RedWeight * red) + (GreenWeight * green) + (BlueWeight * blue) + 500) / 1000;
        return luma > 255 ? 255 : luma;
    }

    /// <summary>
    /// Interpolates each BGRA channel from <paramref name="background"/> to
    /// <paramref name="phosphor"/> by <paramref name="luma"/> / 255.
    /// </summary>
    /// <param name="background">The zero-luminance color.</param>
    /// <param name="phosphor">The full-luminance color.</param>
    /// <param name="luma">The Rec. 601 luminance, 0 through 255.</param>
    /// <returns>The interpolated BGRA8888 pixel.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Lerp(uint background, uint phosphor, int luma)
    {
        int inverse = 255 - luma;
        uint blue = Mix(background, phosphor, 0, luma, inverse);
        uint green = Mix(background, phosphor, 8, luma, inverse);
        uint red = Mix(background, phosphor, 16, luma, inverse);
        uint alpha = Mix(background, phosphor, 24, luma, inverse);
        return blue | (green << 8) | (red << 16) | (alpha << 24);
    }

    /// <summary>
    /// Mixes one 8-bit channel.
    /// </summary>
    /// <param name="background">The zero-luminance color.</param>
    /// <param name="phosphor">The full-luminance color.</param>
    /// <param name="shift">The channel shift.</param>
    /// <param name="luma">The Rec. 601 luminance, 0 through 255.</param>
    /// <param name="inverse">255 minus <paramref name="luma"/>.</param>
    /// <returns>The mixed channel.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Mix(uint background, uint phosphor, int shift, int luma, int inverse)
    {
        int from = (int)((background >> shift) & 0xFF);
        int to = (int)((phosphor >> shift) & 0xFF);
        return (uint)(((from * inverse) + (to * luma) + 127) / 255);
    }
}