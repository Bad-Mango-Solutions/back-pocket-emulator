// <copyright file="VideoStreamSignals.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

using System.Runtime.InteropServices;

using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;
using BadMango.Emulator.Host.Contracts;

/// <summary>
/// Encodes leased signals and frames to <c>BPEVSTR1</c>, and reconstructs signals a client can decode.
/// </summary>
public static class VideoStreamSignals
{
    /// <summary>
    /// Encodes a composite signal as kind 1.
    /// </summary>
    /// <param name="signal">The composite signal.</param>
    /// <param name="identity">The packet identity.</param>
    /// <returns>The owned packet.</returns>
    public static VideoStreamPacket EncodeComposite(ICompositeSignal signal, VideoStreamIdentity identity) =>
        VideoStreamCodec.EncodeComposite(HostPresentationMapping.WrapComposite(signal), identity);

    /// <summary>
    /// Encodes an RGB signal as kind 2.
    /// </summary>
    /// <param name="signal">The RGB signal.</param>
    /// <param name="identity">The packet identity.</param>
    /// <returns>The owned packet.</returns>
    public static VideoStreamPacket EncodeRgb(IRgbSignal signal, VideoStreamIdentity identity)
    {
        byte[] sideData = [];
        return VideoStreamCodec.EncodeRgb(HostPresentationMapping.WrapRgb(signal, ref sideData), identity);
    }

    /// <summary>
    /// Encodes a decoded frame as kind 3.
    /// </summary>
    /// <param name="frame">The leased frame.</param>
    /// <param name="hints">Display hints, or <see cref="DisplayFrameHints.None"/>.</param>
    /// <param name="identity">The packet identity.</param>
    /// <returns>The owned packet.</returns>
    public static VideoStreamPacket EncodeFrame(VideoFrame frame, DisplayFrameHints hints, VideoStreamIdentity identity)
    {
        byte[] hintBytes = [];
        return VideoStreamCodec.EncodeFrame(HostPresentationMapping.WrapFrame(frame, hints, ref hintBytes), identity);
    }

    /// <summary>
    /// Encodes a host BGRA frame as kind 3.
    /// </summary>
    /// <param name="frame">The host frame.</param>
    /// <param name="identity">The packet identity.</param>
    /// <returns>The owned packet.</returns>
    public static VideoStreamPacket EncodeFrame(HostBgraFrame frame, VideoStreamIdentity identity) =>
        VideoStreamCodec.EncodeFrame(frame, identity);

    /// <summary>
    /// Reconstructs an <see cref="RgbSignal"/> from a host RGB record, including side data.
    /// </summary>
    /// <param name="signal">The host RGB signal.</param>
    /// <returns>An owned RGB signal. Geometry must match Pocket2e <see cref="RgbSignal"/>.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="signal"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when the geometry is not the Pocket2e RGB layout.</exception>
    /// <exception cref="NotSupportedException">Thrown when the host is not little-endian.</exception>
    public static RgbSignal ToRgbSignal(HostRgbSignal signal)
    {
        ArgumentNullException.ThrowIfNull(signal);
        if (!BitConverter.IsLittleEndian)
        {
            throw new NotSupportedException("A streamed RGB signal requires a little-endian host.");
        }

        if (signal.Width != RgbSignal.ActiveWidth
            || signal.Height != ScannerAddress.DisplayLines
            || signal.Stride != RgbSignal.ActiveWidth)
        {
            throw new ArgumentException("Streamed RGB reconstruction currently requires the Pocket2e 560×192 layout.", nameof(signal));
        }

        var rgb = new RgbSignal();
        MemoryMarshal.Cast<byte, uint>(signal.Bgra.Span[..(signal.Stride * signal.Height * 4)]).CopyTo(rgb.PixelBuffer);
        ((ISignalPublication)rgb).SetPublication(signal.Sequence, signal.Cycle);
        if (signal.FetchesPerLine <= 0 || signal.TextFetches.IsEmpty)
        {
            return rgb;
        }

        int fetches = signal.FetchesPerLine;
        int columns = signal.HiResColumns;
        var text = new bool[fetches];
        var six = new bool[fetches];
        for (int y = 0; y < signal.Height; y++)
        {
            UnpackLine(signal.TextFetches.Span, y, fetches, text);
            UnpackLine(signal.SixColorFetches.Span, y, fetches, six);
            rgb.SetTextFetches(y, text);
            rgb.SetSixColorLine(
                y,
                six,
                signal.HiResBits.Span.Slice(y * columns, columns),
                signal.HiResPalette.Span.Slice(y * fetches, fetches));
        }

        return rgb;
    }

    /// <summary>
    /// Reconstructs display hints from a decoded host frame.
    /// </summary>
    /// <param name="frame">The host frame.</param>
    /// <returns>The hints, or <see cref="DisplayFrameHints.None"/> when the frame carries none.</returns>
    public static DisplayFrameHints ToHints(HostBgraFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (frame.HintFetchesPerLine <= 0 || frame.HintLineCount <= 0 || frame.TextFetches.IsEmpty)
        {
            return DisplayFrameHints.None;
        }

        int length = checked(frame.HintLineCount * frame.HintFetchesPerLine);
        var flags = new bool[length];
        HostPresentationMapping.UnpackBools(frame.TextFetches.Span, flags);
        return new DisplayFrameHints(frame.HintFetchesPerLine, frame.HintLineCount, flags);
    }

    private static void UnpackLine(ReadOnlySpan<byte> packed, int y, int fetches, Span<bool> destination)
    {
        int start = y * fetches;
        for (int fetch = 0; fetch < fetches; fetch++)
        {
            int bit = start + fetch;
            destination[fetch] = (packed[bit >> 3] & (1 << (bit & 7))) != 0;
        }
    }
}