// <copyright file="HostPresentationMapper.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

using System.Buffers;

using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;
using BadMango.Emulator.Host.Contracts;

/// <summary>
/// Reuses zero-copy byte views and host records while mapping leased signals.
/// </summary>
/// <remarks>
/// Composite dots and RGB pixels wrap the leased arrays. RGB side data and frame hints are
/// packed into a dedicated buffer owned by the returned <see cref="HostMappedSample"/>.
/// After warm-up, wrapping the same leased signal allocates nothing.
/// </remarks>
public sealed class HostPresentationMapper
{
    private UnmanagedByteMemory.ArrayViewManager<ulong>? compositeDots;
    private UnmanagedByteMemory.ArrayViewManager<ScanlineFlags>? compositeFlags;
    private UnmanagedByteMemory.ArrayViewManager<uint>? rgbPixels;
    private UnmanagedByteMemory.ArrayViewManager<uint>? framePixels;
    private ICompositeSignal? compositeSource;
    private HostCompositeSignal? compositeHost;

    /// <summary>
    /// Wraps a leased composite signal. Repeated wraps of the same publication reuse the cached record.
    /// </summary>
    /// <param name="signal">The leased composite signal.</param>
    /// <returns>The host composite signal.</returns>
    public HostCompositeSignal WrapComposite(ICompositeSignal signal)
    {
        ArgumentNullException.ThrowIfNull(signal);
        if (ReferenceEquals(compositeSource, signal)
            && compositeHost is not null
            && compositeHost.Sequence == signal.Sequence
            && compositeHost.Cycle == signal.Cycle)
        {
            return compositeHost;
        }

        ReadOnlyMemory<byte> dots = UnmanagedByteMemory.AsBytes(signal.Dots, ref compositeDots);
        ReadOnlyMemory<byte> flags = UnmanagedByteMemory.AsBytes(signal.LineFlags, ref compositeFlags);
        compositeSource = signal;
        compositeHost = new HostCompositeSignal(
            signal.Sequence,
            signal.Cycle,
            signal.DotsPerLine,
            signal.Lines,
            dots,
            flags,
            signal.StrideWords,
            signal.BorderColor,
            signal.PixelAspectX,
            signal.PixelAspectY);
        return compositeHost;
    }

    /// <summary>
    /// Wraps a leased RGB signal. Side data is packed into storage owned by the returned sample.
    /// </summary>
    /// <param name="signal">The leased RGB signal.</param>
    /// <returns>The mapped sample and its owned side-data buffer.</returns>
    public HostMappedSample WrapRgb(IRgbSignal signal)
    {
        ArgumentNullException.ThrowIfNull(signal);
        ReadOnlyMemory<byte> bgra = UnmanagedByteMemory.AsBytes(signal.Pixels, ref rgbPixels);
        HostRgbSignal host;
        PackedBufferLease? owned = null;
        if (signal is RgbSignal rgb)
        {
            int fetches = rgb.TextFetches(0).Length;
            int columns = RgbSignal.HiResColumns;
            int packed = VideoStreamCodec.PackedBitBytes(rgb.Height, fetches);
            int needed = packed + packed + (rgb.Height * columns) + (rgb.Height * fetches);
            owned = Rent(needed);
            HostPresentationMapping.PackRgbSideData(rgb, fetches, columns, owned.Span);
            host = new HostRgbSignal(
                rgb.Sequence,
                rgb.Cycle,
                rgb.Width,
                rgb.Height,
                rgb.Stride,
                bgra,
                fetches,
                columns,
                owned.Memory[..packed],
                owned.Memory.Slice(packed, packed),
                owned.Memory.Slice(packed + packed, rgb.Height * columns),
                owned.Memory.Slice(packed + packed + (rgb.Height * columns), rgb.Height * fetches),
                rgb.BorderColor,
                rgb.PixelAspectX,
                rgb.PixelAspectY);
        }
        else
        {
            host = new HostRgbSignal(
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

        HostBgraFrame frame = new(
            signal.Sequence,
            signal.Cycle,
            signal.Width,
            signal.Height,
            signal.Stride * 4,
            bgra,
            signal.BorderColor,
            signal.PixelAspectX,
            signal.PixelAspectY,
            host.FetchesPerLine,
            host.FetchesPerLine > 0 ? signal.Height : 0,
            host.TextFetches);
        return new HostMappedSample(
            new HostPresentationSample(HostVideoKind.Rgb, signal.Sequence, signal.Cycle, frame, null, HostPresentationDefaults.RgbOutputName, host),
            owned);
    }

    /// <summary>
    /// Wraps a leased frame. Hints are packed into storage owned by the returned sample.
    /// </summary>
    /// <param name="frame">The leased frame.</param>
    /// <param name="hints">Display hints, or <see cref="DisplayFrameHints.None"/>.</param>
    /// <param name="kind">The output kind that produced the frame.</param>
    /// <param name="outputName">The output name that produced the frame.</param>
    /// <returns>The mapped sample and its owned hint buffer.</returns>
    public HostMappedSample WrapFrame(
        VideoFrame frame,
        DisplayFrameHints hints,
        HostVideoKind kind,
        string outputName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputName);
        ArgumentNullException.ThrowIfNull(hints);
        VideoFrameInfo info = frame.Info;
        ReadOnlyMemory<byte> bgra = UnmanagedByteMemory.AsBytes(frame.Pixels, ref framePixels);
        PackedBufferLease? owned = null;
        HostBgraFrame host;
        bool hasHints = hints.FetchesPerLine > 0 && hints.LineCount > 0;
        if (!hasHints)
        {
            host = new HostBgraFrame(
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
        else
        {
            int packed = VideoStreamCodec.PackedBitBytes(hints.LineCount, hints.FetchesPerLine);
            owned = Rent(packed);
            HostPresentationMapping.PackBools(hints.TextFetches.Span, owned.Span);
            host = new HostBgraFrame(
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
                owned.Memory);
        }

        return new HostMappedSample(
            new HostPresentationSample(kind, info.Sequence, info.Cycle, host, null, outputName),
            owned);
    }

    private static PackedBufferLease Rent(int length)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(length);
        return new PackedBufferLease(buffer, length);
    }
}