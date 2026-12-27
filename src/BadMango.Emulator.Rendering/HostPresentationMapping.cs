// <copyright file="HostPresentationMapping.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

using System.Runtime.InteropServices;

using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;
using BadMango.Emulator.Host.Contracts;

/// <summary>
/// Zero-copy maps from leased signals and frames onto host presentation records.
/// </summary>
/// <remarks>
/// In-process publication skips the <c>BPEVSTR1</c> byte packet. Composite dots wrap the
/// little-endian byte view of the leased <c>ulong</c> words. RGB side data is packed because
/// the in-memory signal stores <c>bool</c> fetches. The publisher must not mutate a published buffer.
/// </remarks>
public static class HostPresentationMapping
{
    /// <summary>
    /// Wraps a leased composite signal. Dots and flags view the lease; they are not copied.
    /// </summary>
    /// <param name="signal">The leased composite signal.</param>
    /// <returns>The host composite signal.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="signal"/> is <see langword="null"/>.</exception>
    /// <exception cref="NotSupportedException">Thrown when the host is not little-endian.</exception>
    public static HostCompositeSignal WrapComposite(ICompositeSignal signal)
    {
        ArgumentNullException.ThrowIfNull(signal);
        EnsureLittleEndian();
        return new HostCompositeSignal(
            signal.Sequence,
            signal.Cycle,
            signal.DotsPerLine,
            signal.Lines,
            UnmanagedByteMemory.AsBytes(signal.Dots),
            UnmanagedByteMemory.AsBytes(signal.LineFlags),
            signal.StrideWords,
            signal.BorderColor,
            signal.PixelAspectX,
            signal.PixelAspectY);
    }

    /// <summary>
    /// Wraps a leased RGB signal. Pixels view the lease. Side data is packed into <paramref name="sideData"/>.
    /// </summary>
    /// <param name="signal">The leased RGB signal.</param>
    /// <param name="sideData">Reusable packed side-data storage. Grown when the signal needs a larger buffer.</param>
    /// <returns>The host RGB signal.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="signal"/> or <paramref name="sideData"/> is <see langword="null"/>.</exception>
    /// <exception cref="NotSupportedException">Thrown when the host is not little-endian.</exception>
    public static HostRgbSignal WrapRgb(IRgbSignal signal, ref byte[] sideData)
    {
        ArgumentNullException.ThrowIfNull(signal);
        ArgumentNullException.ThrowIfNull(sideData);
        EnsureLittleEndian();
        ReadOnlyMemory<byte> bgra = UnmanagedByteMemory.AsBytes(signal.Pixels);
        if (signal is not RgbSignal rgb)
        {
            return new HostRgbSignal(
                signal.Sequence,
                signal.Cycle,
                signal.Width,
                signal.Height,
                signal.Stride,
                bgra,
                0,
                0,
                ReadOnlyMemory<byte>.Empty,
                ReadOnlyMemory<byte>.Empty,
                ReadOnlyMemory<byte>.Empty,
                ReadOnlyMemory<byte>.Empty,
                signal.BorderColor,
                signal.PixelAspectX,
                signal.PixelAspectY);
        }

        int fetches = rgb.TextFetches(0).Length;
        int columns = RgbSignal.HiResColumns;
        int packed = VideoStreamCodec.PackedBitBytes(rgb.Height, fetches);
        int hiResBytes = rgb.Height * columns;
        int paletteBytes = rgb.Height * fetches;
        int needed = packed + packed + hiResBytes + paletteBytes;
        if (sideData.Length < needed)
        {
            sideData = new byte[needed];
        }

        PackRgbSideData(rgb, fetches, columns, sideData.AsSpan(0, needed));
        return new HostRgbSignal(
            rgb.Sequence,
            rgb.Cycle,
            rgb.Width,
            rgb.Height,
            rgb.Stride,
            bgra,
            fetches,
            columns,
            sideData.AsMemory(0, packed),
            sideData.AsMemory(packed, packed),
            sideData.AsMemory(packed + packed, hiResBytes),
            sideData.AsMemory(packed + packed + hiResBytes, paletteBytes),
            rgb.BorderColor,
            rgb.PixelAspectX,
            rgb.PixelAspectY);
    }

    /// <summary>
    /// Wraps a leased true-resolution frame. Pixels view the lease. Hints are packed into <paramref name="hintBytes"/>.
    /// </summary>
    /// <param name="frame">The leased frame.</param>
    /// <param name="hints">Display hints, or <see cref="DisplayFrameHints.None"/>.</param>
    /// <param name="hintBytes">Reusable packed hint storage.</param>
    /// <returns>The host frame.</returns>
    /// <exception cref="NotSupportedException">Thrown when the host is not little-endian.</exception>
    public static HostBgraFrame WrapFrame(VideoFrame frame, DisplayFrameHints hints, ref byte[] hintBytes)
    {
        ArgumentNullException.ThrowIfNull(hints);
        ArgumentNullException.ThrowIfNull(hintBytes);
        EnsureLittleEndian();
        VideoFrameInfo info = frame.Info;
        ReadOnlyMemory<byte> bgra = UnmanagedByteMemory.AsBytes(frame.Pixels);
        bool hasHints = hints.FetchesPerLine > 0 && hints.LineCount > 0;
        if (!hasHints)
        {
            return new HostBgraFrame(
                info.Sequence,
                info.Cycle,
                info.Width,
                info.Height,
                info.Stride * 4,
                bgra,
                info.BorderColor,
                info.PixelAspectX,
                info.PixelAspectY);
        }

        int packed = VideoStreamCodec.PackedBitBytes(hints.LineCount, hints.FetchesPerLine);
        if (hintBytes.Length < packed)
        {
            hintBytes = new byte[packed];
        }

        PackBools(hints.TextFetches.Span, hintBytes.AsSpan(0, packed));
        return new HostBgraFrame(
            info.Sequence,
            info.Cycle,
            info.Width,
            info.Height,
            info.Stride * 4,
            bgra,
            info.BorderColor,
            info.PixelAspectX,
            info.PixelAspectY,
            hints.FetchesPerLine,
            hints.LineCount,
            hintBytes.AsMemory(0, packed));
    }

    /// <summary>
    /// Packs <paramref name="flags"/> LSB-first into <paramref name="destination"/>.
    /// </summary>
    /// <param name="flags">The flags to pack.</param>
    /// <param name="destination">The packed bytes. Unused high bits are cleared.</param>
    public static void PackBools(ReadOnlySpan<bool> flags, Span<byte> destination)
    {
        destination.Clear();
        for (int i = 0; i < flags.Length; i++)
        {
            if (flags[i])
            {
                destination[i >> 3] |= (byte)(1 << (i & 7));
            }
        }
    }

    /// <summary>
    /// Unpacks LSB-first bits into <paramref name="destination"/>.
    /// </summary>
    /// <param name="packed">The packed bytes.</param>
    /// <param name="destination">The unpacked flags.</param>
    public static void UnpackBools(ReadOnlySpan<byte> packed, Span<bool> destination)
    {
        for (int i = 0; i < destination.Length; i++)
        {
            destination[i] = (packed[i >> 3] & (1 << (i & 7))) != 0;
        }
    }

    /// <summary>
    /// Maps host provider options onto <see cref="NtscOptions"/>.
    /// </summary>
    /// <param name="options">The host options.</param>
    /// <returns>The NTSC options record.</returns>
    public static NtscOptions ToNtscOptions(HostProviderOptions options) =>
        new()
        {
            Decoder = (NtscDecoder)options.Decoder,
            ColorKillerLagLines = options.ColorKillerLagLines,
            MonochromeTextLines = options.MonochromeTextLines,
            CrispLoRes = options.CrispLoRes,
        };

    /// <summary>
    /// Maps host provider options onto <see cref="MonochromeOptions"/>.
    /// </summary>
    /// <param name="options">The host options.</param>
    /// <returns>The monochrome options record.</returns>
    public static MonochromeOptions ToMonochromeOptions(HostProviderOptions options) =>
        new()
        {
            Mode = (MonochromeMode)options.MonochromeMode,
            MonochromeTextLines = options.MonochromeTextLines,
        };

    /// <summary>
    /// Maps host provider options onto <see cref="RgbOptions"/>.
    /// </summary>
    /// <param name="options">The host options.</param>
    /// <returns>The RGB options record.</returns>
    public static RgbOptions ToRgbOptions(HostProviderOptions options) =>
        new()
        {
            HiResDecode = (Video7HiResDecode)options.HiResDecode,
        };

    /// <summary>
    /// Builds host options from an NTSC record.
    /// </summary>
    /// <param name="options">The NTSC options.</param>
    /// <returns>The host options.</returns>
    public static HostProviderOptions FromNtscOptions(NtscOptions options) =>
        new(
            HostMonitorChoice.Ntsc,
            (byte)options.Decoder,
            options.ColorKillerLagLines,
            options.MonochromeTextLines,
            options.CrispLoRes);

    /// <summary>
    /// Builds host options from a monochrome record.
    /// </summary>
    /// <param name="monitor">The phosphor monitor.</param>
    /// <param name="options">The monochrome options.</param>
    /// <returns>The host options.</returns>
    public static HostProviderOptions FromMonochromeOptions(HostMonitorChoice monitor, MonochromeOptions options) =>
        new(
            monitor,
            MonochromeTextLines: options.MonochromeTextLines,
            MonochromeMode: (byte)options.Mode);

    /// <summary>
    /// Builds host options from an RGB record.
    /// </summary>
    /// <param name="options">The RGB options.</param>
    /// <returns>The host options.</returns>
    public static HostProviderOptions FromRgbOptions(RgbOptions options) =>
        new(HostMonitorChoice.Rgb, HiResDecode: (byte)options.HiResDecode);

    private static void PackRgbSideData(RgbSignal rgb, int fetches, int columns, Span<byte> destination)
    {
        int packed = VideoStreamCodec.PackedBitBytes(rgb.Height, fetches);
        Span<byte> text = destination[..packed];
        Span<byte> six = destination.Slice(packed, packed);
        Span<byte> bits = destination.Slice(packed + packed, rgb.Height * columns);
        Span<byte> palette = destination[(packed + packed + (rgb.Height * columns))..];
        text.Clear();
        six.Clear();
        int bit = 0;
        for (int y = 0; y < rgb.Height; y++)
        {
            ReadOnlySpan<bool> textLine = rgb.TextFetches(y);
            ReadOnlySpan<bool> sixLine = rgb.SixColorFetches(y);
            for (int fetch = 0; fetch < fetches; fetch++)
            {
                if (textLine[fetch])
                {
                    text[bit >> 3] |= (byte)(1 << (bit & 7));
                }

                if (sixLine[fetch])
                {
                    six[bit >> 3] |= (byte)(1 << (bit & 7));
                }

                bit++;
            }

            rgb.HiResBits(y).CopyTo(bits.Slice(y * columns, columns));
            rgb.HiResPalette(y).CopyTo(palette.Slice(y * fetches, fetches));
        }
    }

    private static void EnsureLittleEndian()
    {
        if (!BitConverter.IsLittleEndian)
        {
            throw new NotSupportedException("Host presentation mapping requires a little-endian host.");
        }
    }
}