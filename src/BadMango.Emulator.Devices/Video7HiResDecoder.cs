// <copyright file="Video7HiResDecoder.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Colors one 280-pixel 6-color hi-res line under a Video-7 decode choice.
/// </summary>
internal static class Video7HiResDecoder
{
    private const int DotsPerFetch = 7;

    /// <summary>
    /// Writes one decoded line as doubled 560-pixel BGRA.
    /// </summary>
    /// <param name="decode">The 6-color hi-res decode choice.</param>
    /// <param name="bits">The 280 hi-res bits, bit 0 of each byte leftmost.</param>
    /// <param name="palette">One palette bit per fetch. Non-zero selects the bit-7-set colors.</param>
    /// <param name="destination">The 560-pixel destination row.</param>
    /// <param name="sixColorFetches">One flag per fetch. Only 6-color hi-res fetches are rewritten.</param>
    internal static void ColorLine(
        Video7HiResDecode decode,
        ReadOnlySpan<byte> bits,
        ReadOnlySpan<byte> palette,
        Span<uint> destination,
        ReadOnlySpan<bool> sixColorFetches)
    {
        for (int column = 0; column < sixColorFetches.Length; column++)
        {
            if (!sixColorFetches[column])
            {
                continue;
            }

            int origin = column * DotsPerFetch;
            for (int bit = 0; bit < DotsPerFetch; bit++)
            {
                int x = origin + bit;
                uint color = Pixel(decode, x, bits, palette[column] != 0);
                int pixel = x * 2;
                destination[pixel] = color;
                destination[pixel + 1] = color;
            }
        }
    }

    /// <summary>
    /// Colors one 280-pixel column.
    /// </summary>
    /// <param name="decode">The 6-color hi-res decode choice.</param>
    /// <param name="x">The 280-pixel column.</param>
    /// <param name="bits">The 280 hi-res bits.</param>
    /// <param name="paletteBit"><see langword="true"/> when the byte's bit 7 is set.</param>
    /// <returns>The finished BGRA pixel.</returns>
    internal static uint Pixel(
        Video7HiResDecode decode,
        int x,
        ReadOnlySpan<byte> bits,
        bool paletteBit)
    {
        bool on = Bit(bits, x);
        bool left = Bit(bits, x - 1);
        bool right = Bit(bits, x + 1);
        return decode switch
        {
            Video7HiResDecode.PairFill => PairFill(on, left, right, x, paletteBit),
            Video7HiResDecode.IsolatedBit => Isolated(on, left, right, x, paletteBit),
            _ => Selective(bits, x, on, left, right, paletteBit),
        };
    }

    private static uint Selective(
        ReadOnlySpan<byte> bits,
        int x,
        bool on,
        bool left,
        bool right,
        bool paletteBit)
    {
        if (on)
        {
            return left || right ? Video7RgbColors.White : Color(x, paletteBit);
        }

        bool fill = !Bit(bits, x - 2)
            && left
            && right
            && !Bit(bits, x + 2);
        return fill ? Color(x - 1, paletteBit) : Video7RgbColors.Black;
    }

    private static uint PairFill(bool on, bool left, bool right, int x, bool paletteBit)
    {
        bool colored = on ? !left && !right : left && right;
        return colored
            ? Color(on ? x : x - 1, paletteBit)
            : (on ? Video7RgbColors.White : Video7RgbColors.Black);
    }

    private static uint Isolated(bool on, bool left, bool right, int x, bool paletteBit) =>
        !on
            ? Video7RgbColors.Black
            : (left || right ? Video7RgbColors.White : Color(x, paletteBit));

    private static uint Color(int x, bool paletteBit)
    {
        int color = (x & 1) == 0
            ? (paletteBit ? 6 : 3)
            : (paletteBit ? 9 : 12);
        return Video7RgbColors.ToBgra(color);
    }

    private static bool Bit(ReadOnlySpan<byte> bits, int x) =>
        (uint)x < (uint)bits.Length && bits[x] != 0;
}