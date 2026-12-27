// <copyright file="VideoStreamPacket.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Contracts;

using System.Buffers;

/// <summary>
/// One owned <c>BPEVSTR1</c> packet. Payload views stay valid until <see cref="Dispose"/>.
/// </summary>
/// <remarks>
/// A sealed class because it owns the rented buffer. Decode slices that buffer; it does not
/// copy payload planes. The publisher of an in-process sample may skip this packet and fill
/// host records from existing leases.
/// </remarks>
public sealed class VideoStreamPacket : IDisposable
{
    private readonly int length;
    private readonly bool rented;
    private byte[]? buffer;
    private HostCompositeSignal? composite;
    private HostRgbSignal? rgb;
    private HostBgraFrame? frame;

    /// <summary>
    /// Initializes a new instance of the <see cref="VideoStreamPacket"/> class.
    /// </summary>
    /// <param name="buffer">The packet bytes. This instance owns the array when <paramref name="rented"/> is <see langword="true"/>.</param>
    /// <param name="length">The valid byte count.</param>
    /// <param name="header">The parsed header.</param>
    /// <param name="rented"><see langword="true"/> when <paramref name="buffer"/> came from <see cref="ArrayPool{T}.Shared"/>.</param>
    internal VideoStreamPacket(byte[] buffer, int length, VideoStreamHeader header, bool rented)
    {
        this.buffer = buffer;
        this.length = length;
        this.rented = rented;
        Header = header;
    }

    /// <summary>
    /// Gets the parsed header.
    /// </summary>
    public VideoStreamHeader Header { get; }

    /// <summary>
    /// Gets the packet bytes, including header and payload.
    /// </summary>
    /// <exception cref="ObjectDisposedException">Thrown when this packet has been disposed.</exception>
    public ReadOnlyMemory<byte> Bytes =>
        buffer is not null
            ? buffer.AsMemory(0, length)
            : throw new ObjectDisposedException(nameof(VideoStreamPacket));

    /// <summary>
    /// Gets the payload bytes that start at <see cref="VideoStreamHeader.HeaderSize"/>.
    /// </summary>
    /// <exception cref="ObjectDisposedException">Thrown when this packet has been disposed.</exception>
    public ReadOnlyMemory<byte> Payload
    {
        get
        {
            ReadOnlyMemory<byte> bytes = Bytes;
            int headerSize = (int)Header.HeaderSize;
            return bytes[headerSize..];
        }
    }

    /// <summary>
    /// Rejects a packet whose identity does not match the subscription.
    /// </summary>
    /// <param name="machineId">The subscribed machine id.</param>
    /// <param name="outputName">The subscribed output name.</param>
    /// <exception cref="InvalidOperationException">Thrown when the identity does not match.</exception>
    /// <exception cref="ObjectDisposedException">Thrown when this packet has been disposed.</exception>
    public void EnsureIdentity(string machineId, string outputName)
    {
        _ = Bytes;
        if (!string.Equals(Header.MachineId, machineId, StringComparison.Ordinal)
            || !string.Equals(Header.OutputName, outputName, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Packet identity ({Header.MachineId}, {Header.OutputName}) does not match subscription ({machineId}, {outputName}).");
        }
    }

    /// <summary>
    /// Maps a kind 1 payload onto <see cref="HostCompositeSignal"/> without copying the planes.
    /// </summary>
    /// <returns>The host composite signal whose memories view this packet.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the packet is not kind 1.</exception>
    /// <exception cref="ObjectDisposedException">Thrown when this packet has been disposed.</exception>
    public HostCompositeSignal ToCompositeSignal()
    {
        if (Header.Kind != VideoStreamKind.CompositeSignal)
        {
            throw new InvalidOperationException("The packet is not a composite signal.");
        }

        if (composite is not null)
        {
            _ = Bytes;
            return composite;
        }

        ReadOnlyMemory<byte> payload = Payload;
        int height = (int)Header.Height;
        int strideWords = (int)Header.Stride;
        int dotsBytes = checked(height * strideWords * 8);
        composite = new HostCompositeSignal(
            Header.Sequence,
            Header.Cycle,
            (int)Header.Width,
            height,
            payload[..dotsBytes],
            payload.Slice(dotsBytes, height),
            strideWords,
            Header.BorderColor,
            Header.PixelAspectX,
            Header.PixelAspectY);
        return composite;
    }

    /// <summary>
    /// Maps a kind 2 payload onto <see cref="HostRgbSignal"/> without copying the planes.
    /// </summary>
    /// <returns>The host RGB signal whose memories view this packet.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the packet is not kind 2.</exception>
    /// <exception cref="ObjectDisposedException">Thrown when this packet has been disposed.</exception>
    public HostRgbSignal ToRgbSignal()
    {
        if (Header.Kind != VideoStreamKind.RgbSignal)
        {
            throw new InvalidOperationException("The packet is not an RGB signal.");
        }

        if (rgb is not null)
        {
            _ = Bytes;
            return rgb;
        }

        ReadOnlyMemory<byte> payload = Payload;
        int height = (int)Header.Height;
        int stride = (int)Header.Stride;
        int pixelBytes = checked(height * stride * 4);
        ReadOnlyMemory<byte> bgra = payload[..pixelBytes];
        if (!Header.HasRgbSideData)
        {
            rgb = new HostRgbSignal(
                Header.Sequence,
                Header.Cycle,
                (int)Header.Width,
                height,
                stride,
                bgra,
                0,
                0,
                ReadOnlyMemory<byte>.Empty,
                ReadOnlyMemory<byte>.Empty,
                ReadOnlyMemory<byte>.Empty,
                ReadOnlyMemory<byte>.Empty,
                Header.BorderColor,
                Header.PixelAspectX,
                Header.PixelAspectY);
            return rgb;
        }

        int fetches = Header.FetchesPerLine;
        int columns = Header.HiResColumns;
        int packed = VideoStreamCodec.PackedBitBytes(height, fetches);
        int hiResBytes = checked(height * columns);
        int paletteBytes = checked(height * fetches);
        int offset = pixelBytes;
        ReadOnlyMemory<byte> text = payload.Slice(offset, packed);
        offset += packed;
        ReadOnlyMemory<byte> six = payload.Slice(offset, packed);
        offset += packed;
        ReadOnlyMemory<byte> bits = payload.Slice(offset, hiResBytes);
        offset += hiResBytes;
        ReadOnlyMemory<byte> palette = payload.Slice(offset, paletteBytes);
        rgb = new HostRgbSignal(
            Header.Sequence,
            Header.Cycle,
            (int)Header.Width,
            height,
            stride,
            bgra,
            fetches,
            columns,
            text,
            six,
            bits,
            palette,
            Header.BorderColor,
            Header.PixelAspectX,
            Header.PixelAspectY);
        return rgb;
    }

    /// <summary>
    /// Maps a kind 3 payload onto <see cref="HostBgraFrame"/> without copying the planes.
    /// </summary>
    /// <returns>The host frame whose memories view this packet.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the packet is not kind 3.</exception>
    /// <exception cref="ObjectDisposedException">Thrown when this packet has been disposed.</exception>
    public HostBgraFrame ToBgraFrame()
    {
        if (Header.Kind != VideoStreamKind.DecodedFrame)
        {
            throw new InvalidOperationException("The packet is not a decoded frame.");
        }

        if (frame is not null)
        {
            _ = Bytes;
            return frame;
        }

        ReadOnlyMemory<byte> payload = Payload;
        int height = (int)Header.Height;
        int stride = (int)Header.Stride;
        int pixelBytes = checked(height * stride * 4);
        ReadOnlyMemory<byte> hints = Header.HasDisplayHints
            ? payload[pixelBytes..]
            : ReadOnlyMemory<byte>.Empty;
        frame = new HostBgraFrame(
            Header.Sequence,
            Header.Cycle,
            (int)Header.Width,
            height,
            stride * 4,
            payload[..pixelBytes],
            Header.BorderColor,
            Header.PixelAspectX,
            Header.PixelAspectY,
            Header.HintFetchesPerLine,
            Header.HintLineCount,
            hints);
        return frame;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        byte[]? owned = buffer;
        buffer = null;
        if (rented && owned is not null)
        {
            ArrayPool<byte>.Shared.Return(owned);
        }
    }
}