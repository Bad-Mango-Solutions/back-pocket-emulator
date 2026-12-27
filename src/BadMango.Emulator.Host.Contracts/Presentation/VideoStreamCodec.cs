// <copyright file="VideoStreamCodec.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Contracts;

using System.Buffers;
using System.Buffers.Binary;
using System.Text;

/// <summary>
/// Transport-agnostic <c>BPEVSTR1</c> encoder and decoder. All multi-byte integers are little-endian.
/// </summary>
/// <remarks>
/// Writers and readers require a little-endian host. Version 1 readers skip unknown kinds.
/// A truncated or otherwise invalid packet is rejected. <c>BPEVSIG1</c> is a distinct dump format
/// and is not read or written here.
/// </remarks>
public static class VideoStreamCodec
{
    /// <summary>
    /// Fixed header prefix size in bytes, before identity.
    /// </summary>
    public const int FixedHeaderBytes = 96;

    /// <summary>
    /// Format version written at offset 8.
    /// </summary>
    public const ushort FormatVersion = 1;

    /// <summary>
    /// Maximum UTF-8 machine-id length.
    /// </summary>
    public const int MaxMachineIdBytes = 256;

    /// <summary>
    /// Maximum UTF-8 output-name length.
    /// </summary>
    public const int MaxOutputNameBytes = 64;

    private const int MagicBytes = 8;
    private const int VersionOffset = 8;
    private const int KindOffset = 10;
    private const int HeaderSizeOffset = 12;
    private const int FlagsOffset = 16;
    private const int Reserved0Offset = 20;
    private const int SequenceOffset = 24;
    private const int CycleOffset = 32;
    private const int WidthOffset = 40;
    private const int HeightOffset = 44;
    private const int StrideOffset = 48;
    private const int PayloadSizeOffset = 52;
    private const int BorderColorOffset = 56;
    private const int PixelAspectXOffset = 60;
    private const int PixelAspectYOffset = 64;
    private const int FetchesPerLineOffset = 68;
    private const int HiResColumnsOffset = 70;
    private const int MachineIdByteCountOffset = 72;
    private const int OutputNameByteCountOffset = 74;
    private const int OutputIndexOffset = 76;
    private const int HintFetchesPerLineOffset = 78;
    private const int HintLineCountOffset = 80;
    private const int Reserved1Offset = 82;
    private const int Reserved2Offset = 84;
    private const int Reserved3Offset = 88;
    private const int BytesPerDotWord = 8;
    private const int BytesPerPixel = 4;

    /// <summary>
    /// Packed-bit plane size for <paramref name="height"/> times <paramref name="fetchesPerLine"/> bits.
    /// </summary>
    /// <param name="height">Line count.</param>
    /// <param name="fetchesPerLine">Fetches on each line.</param>
    /// <returns>The byte count, rounded up.</returns>
    public static int PackedBitBytes(int height, int fetchesPerLine)
    {
        int bits = checked(height * fetchesPerLine);
        return (bits + 7) / 8;
    }

    /// <summary>
    /// Header size for the given identity, including padding to a multiple of 8.
    /// </summary>
    /// <param name="identity">The machine and output identity.</param>
    /// <returns>The header size in bytes.</returns>
    public static int HeaderSize(VideoStreamIdentity identity)
    {
        int machineBytes = Encoding.UTF8.GetByteCount(identity.MachineId);
        int outputBytes = Encoding.UTF8.GetByteCount(identity.OutputName);
        int unpadded = FixedHeaderBytes + machineBytes + outputBytes;
        return (unpadded + 7) & ~7;
    }

    /// <summary>
    /// Encodes a composite signal as kind 1.
    /// </summary>
    /// <param name="signal">The host composite signal.</param>
    /// <param name="identity">The packet identity.</param>
    /// <returns>The owned packet.</returns>
    public static VideoStreamPacket EncodeComposite(HostCompositeSignal signal, VideoStreamIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(signal);
        EnsureLittleEndian();
        ValidateIdentity(identity);
        ValidateComposite(signal);
        ValidateMetadata(signal.BorderColor, signal.PixelAspectX, signal.PixelAspectY);
        int height = signal.Height;
        int stride = signal.StrideWords;
        int payloadSize = checked(height * ((stride * BytesPerDotWord) + 1));
        int headerSize = HeaderSize(identity);
        int packetSize = checked(headerSize + payloadSize);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(packetSize);
        buffer.AsSpan(0, packetSize).Clear();
        WriteHeader(
            buffer,
            VideoStreamKind.CompositeSignal,
            VideoStreamHeader.IdentityPresentFlag,
            signal.Sequence,
            signal.Cycle,
            signal.Width,
            height,
            stride,
            payloadSize,
            signal.BorderColor,
            signal.PixelAspectX,
            signal.PixelAspectY,
            fetchesPerLine: 0,
            hiResColumns: 0,
            identity,
            hintFetchesPerLine: 0,
            hintLineCount: 0,
            headerSize);
        int dotsBytes = checked(height * stride * BytesPerDotWord);
        signal.Dots.Span[..dotsBytes].CopyTo(buffer.AsSpan(headerSize, dotsBytes));
        signal.LineFlags.Span[..height].CopyTo(buffer.AsSpan(headerSize + dotsBytes, height));
        VideoStreamHeader header = ReadHeader(buffer.AsSpan(0, packetSize));
        return new VideoStreamPacket(buffer, packetSize, header, rented: true);
    }

    /// <summary>
    /// Encodes an RGB signal as kind 2.
    /// </summary>
    /// <param name="signal">The host RGB signal.</param>
    /// <param name="identity">The packet identity.</param>
    /// <returns>The owned packet.</returns>
    public static VideoStreamPacket EncodeRgb(HostRgbSignal signal, VideoStreamIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(signal);
        EnsureLittleEndian();
        ValidateIdentity(identity);
        ValidateRgb(signal);
        ValidateMetadata(signal.BorderColor, signal.PixelAspectX, signal.PixelAspectY);
        bool sideData = HasRgbSideData(signal);
        int height = signal.Height;
        int stride = signal.Stride;
        int pixelBytes = checked(height * stride * BytesPerPixel);
        int packed = sideData ? PackedBitBytes(height, signal.FetchesPerLine) : 0;
        int hiResBytes = sideData ? checked(height * signal.HiResColumns) : 0;
        int paletteBytes = sideData ? checked(height * signal.FetchesPerLine) : 0;
        int payloadSize = checked(pixelBytes + packed + packed + hiResBytes + paletteBytes);
        int headerSize = HeaderSize(identity);
        int packetSize = checked(headerSize + payloadSize);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(packetSize);
        buffer.AsSpan(0, packetSize).Clear();
        uint flags = VideoStreamHeader.IdentityPresentFlag | (sideData ? VideoStreamHeader.RgbSideDataFlag : 0);
        WriteHeader(
            buffer,
            VideoStreamKind.RgbSignal,
            flags,
            signal.Sequence,
            signal.Cycle,
            signal.Width,
            height,
            stride,
            payloadSize,
            signal.BorderColor,
            signal.PixelAspectX,
            signal.PixelAspectY,
            sideData ? (ushort)signal.FetchesPerLine : (ushort)0,
            sideData ? (ushort)signal.HiResColumns : (ushort)0,
            identity,
            hintFetchesPerLine: 0,
            hintLineCount: 0,
            headerSize);
        int offset = headerSize;
        signal.Bgra.Span[..pixelBytes].CopyTo(buffer.AsSpan(offset, pixelBytes));
        offset += pixelBytes;
        if (sideData)
        {
            signal.TextFetches.Span[..packed].CopyTo(buffer.AsSpan(offset, packed));
            offset += packed;
            signal.SixColorFetches.Span[..packed].CopyTo(buffer.AsSpan(offset, packed));
            offset += packed;
            signal.HiResBits.Span[..hiResBytes].CopyTo(buffer.AsSpan(offset, hiResBytes));
            offset += hiResBytes;
            signal.HiResPalette.Span[..paletteBytes].CopyTo(buffer.AsSpan(offset, paletteBytes));
        }

        VideoStreamHeader header = ReadHeader(buffer.AsSpan(0, packetSize));
        return new VideoStreamPacket(buffer, packetSize, header, rented: true);
    }

    /// <summary>
    /// Encodes a true-resolution decoded frame as kind 3.
    /// </summary>
    /// <param name="frame">The host BGRA frame.</param>
    /// <param name="identity">The packet identity.</param>
    /// <returns>The owned packet.</returns>
    public static VideoStreamPacket EncodeFrame(HostBgraFrame frame, VideoStreamIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(frame);
        EnsureLittleEndian();
        ValidateIdentity(identity);
        ValidateFrame(frame);
        ValidateMetadata(frame.BorderColor, frame.PixelAspectX, frame.PixelAspectY);
        bool hints = HasCompleteHints(frame);
        int stridePixels = frame.StrideBytes / BytesPerPixel;
        int pixelBytes = checked(frame.Height * frame.StrideBytes);
        int hintBytes = hints ? PackedBitBytes(frame.HintLineCount, frame.HintFetchesPerLine) : 0;
        int payloadSize = checked(pixelBytes + hintBytes);
        int headerSize = HeaderSize(identity);
        int packetSize = checked(headerSize + payloadSize);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(packetSize);
        buffer.AsSpan(0, packetSize).Clear();
        uint flags = VideoStreamHeader.IdentityPresentFlag | (hints ? VideoStreamHeader.DisplayHintsFlag : 0);
        WriteHeader(
            buffer,
            VideoStreamKind.DecodedFrame,
            flags,
            frame.Sequence,
            frame.Cycle,
            frame.Width,
            frame.Height,
            stridePixels,
            payloadSize,
            frame.BorderColor,
            frame.PixelAspectX,
            frame.PixelAspectY,
            fetchesPerLine: 0,
            hiResColumns: 0,
            identity,
            hints ? (ushort)frame.HintFetchesPerLine : (ushort)0,
            hints ? (ushort)frame.HintLineCount : (ushort)0,
            headerSize);
        frame.Bgra.Span[..pixelBytes].CopyTo(buffer.AsSpan(headerSize, pixelBytes));
        if (hints)
        {
            frame.TextFetches.Span[..hintBytes].CopyTo(buffer.AsSpan(headerSize + pixelBytes, hintBytes));
        }

        VideoStreamHeader header = ReadHeader(buffer.AsSpan(0, packetSize));
        return new VideoStreamPacket(buffer, packetSize, header, rented: true);
    }

    /// <summary>
    /// Decodes one packet. Unknown kinds in the reserved range are skipped.
    /// </summary>
    /// <param name="packet">The packet bytes.</param>
    /// <param name="decoded">The owned packet when this method returns <see langword="true"/>.</param>
    /// <returns>
    /// <see langword="true"/> when the packet is kind 1, 2, or 3.
    /// <see langword="false"/> when the kind is reserved (4 through 15) and the reader skips it.
    /// </returns>
    /// <exception cref="InvalidDataException">Thrown when the packet is truncated or fails validation.</exception>
    /// <exception cref="NotSupportedException">Thrown when the host is not little-endian.</exception>
    public static bool TryDecode(ReadOnlySpan<byte> packet, out VideoStreamPacket? decoded)
    {
        EnsureLittleEndian();
        decoded = null;
        if (packet.Length < FixedHeaderBytes)
        {
            throw new InvalidDataException("The BPEVSTR1 packet is shorter than the 96-byte header.");
        }

        if (!packet[..MagicBytes].SequenceEqual("BPEVSTR1"u8))
        {
            throw new InvalidDataException("The packet magic is not BPEVSTR1.");
        }

        ushort version = BinaryPrimitives.ReadUInt16LittleEndian(packet[VersionOffset..]);
        if (version != FormatVersion)
        {
            throw new InvalidDataException($"BPEVSTR1 version {version} is not supported.");
        }

        ushort kindValue = BinaryPrimitives.ReadUInt16LittleEndian(packet[KindOffset..]);
        if (kindValue is >= 4 and <= 15)
        {
            return false;
        }

        if (kindValue is not (1 or 2 or 3))
        {
            throw new InvalidDataException($"BPEVSTR1 kind {kindValue} is not valid.");
        }

        VideoStreamHeader header = ReadHeader(packet);
        ValidateDecodedHeader(header, packet.Length);
        int packetSize = checked((int)header.HeaderSize + (int)header.PayloadSize);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(packetSize);
        packet[..packetSize].CopyTo(buffer);
        decoded = new VideoStreamPacket(buffer, packetSize, header, rented: true);
        return true;
    }

    /// <summary>
    /// Decodes one packet and rejects unknown kinds.
    /// </summary>
    /// <param name="packet">The packet bytes.</param>
    /// <returns>The owned packet.</returns>
    /// <exception cref="InvalidDataException">Thrown when the packet is invalid or the kind is unknown.</exception>
    public static VideoStreamPacket Decode(ReadOnlySpan<byte> packet)
    {
        if (!TryDecode(packet, out VideoStreamPacket? decoded) || decoded is null)
        {
            throw new InvalidDataException("The BPEVSTR1 kind is reserved or unknown.");
        }

        return decoded;
    }

    /// <summary>
    /// Parses and validates a header without taking ownership of the payload.
    /// </summary>
    /// <param name="packet">The packet bytes.</param>
    /// <returns>The header.</returns>
    public static VideoStreamHeader ReadHeader(ReadOnlySpan<byte> packet)
    {
        EnsureLittleEndian();
        if (packet.Length < FixedHeaderBytes)
        {
            throw new InvalidDataException("The BPEVSTR1 packet is shorter than the 96-byte header.");
        }

        if (!packet[..MagicBytes].SequenceEqual("BPEVSTR1"u8))
        {
            throw new InvalidDataException("The packet magic is not BPEVSTR1.");
        }

        ushort version = BinaryPrimitives.ReadUInt16LittleEndian(packet[VersionOffset..]);
        if (version != FormatVersion)
        {
            throw new InvalidDataException($"BPEVSTR1 version {version} is not supported.");
        }

        ushort kindValue = BinaryPrimitives.ReadUInt16LittleEndian(packet[KindOffset..]);
        uint headerSize = BinaryPrimitives.ReadUInt32LittleEndian(packet[HeaderSizeOffset..]);
        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(packet[FlagsOffset..]);
        ulong sequence = BinaryPrimitives.ReadUInt64LittleEndian(packet[SequenceOffset..]);
        ulong cycle = BinaryPrimitives.ReadUInt64LittleEndian(packet[CycleOffset..]);
        uint width = BinaryPrimitives.ReadUInt32LittleEndian(packet[WidthOffset..]);
        uint height = BinaryPrimitives.ReadUInt32LittleEndian(packet[HeightOffset..]);
        uint stride = BinaryPrimitives.ReadUInt32LittleEndian(packet[StrideOffset..]);
        uint payloadSize = BinaryPrimitives.ReadUInt32LittleEndian(packet[PayloadSizeOffset..]);
        uint borderColor = BinaryPrimitives.ReadUInt32LittleEndian(packet[BorderColorOffset..]);
        int pixelAspectX = BinaryPrimitives.ReadInt32LittleEndian(packet[PixelAspectXOffset..]);
        int pixelAspectY = BinaryPrimitives.ReadInt32LittleEndian(packet[PixelAspectYOffset..]);
        ushort fetchesPerLine = BinaryPrimitives.ReadUInt16LittleEndian(packet[FetchesPerLineOffset..]);
        ushort hiResColumns = BinaryPrimitives.ReadUInt16LittleEndian(packet[HiResColumnsOffset..]);
        ushort machineIdBytes = BinaryPrimitives.ReadUInt16LittleEndian(packet[MachineIdByteCountOffset..]);
        ushort outputNameBytes = BinaryPrimitives.ReadUInt16LittleEndian(packet[OutputNameByteCountOffset..]);
        ushort outputIndex = BinaryPrimitives.ReadUInt16LittleEndian(packet[OutputIndexOffset..]);
        ushort hintFetches = BinaryPrimitives.ReadUInt16LittleEndian(packet[HintFetchesPerLineOffset..]);
        ushort hintLines = BinaryPrimitives.ReadUInt16LittleEndian(packet[HintLineCountOffset..]);

        if (headerSize < FixedHeaderBytes || (headerSize % 8) != 0 || headerSize > packet.Length)
        {
            throw new InvalidDataException("The BPEVSTR1 header size is invalid.");
        }

        if ((flags & VideoStreamHeader.IdentityPresentFlag) == 0)
        {
            throw new InvalidDataException("BPEVSTR1 version 1 requires identity.");
        }

        if (machineIdBytes is 0 or > MaxMachineIdBytes || outputNameBytes is 0 or > MaxOutputNameBytes)
        {
            throw new InvalidDataException("The BPEVSTR1 identity length is invalid.");
        }

        int identityBytes = machineIdBytes + outputNameBytes;
        if (FixedHeaderBytes + identityBytes > headerSize)
        {
            throw new InvalidDataException("The BPEVSTR1 identity does not fit in the header.");
        }

        string machineId = Encoding.UTF8.GetString(packet.Slice(FixedHeaderBytes, machineIdBytes));
        string outputName = Encoding.UTF8.GetString(packet.Slice(FixedHeaderBytes + machineIdBytes, outputNameBytes));
        VideoStreamKind kind = kindValue is 1 or 2 or 3
            ? (VideoStreamKind)kindValue
            : (VideoStreamKind)kindValue;
        return new VideoStreamHeader(
            version,
            kind,
            headerSize,
            flags,
            sequence,
            cycle,
            width,
            height,
            stride,
            payloadSize,
            borderColor,
            pixelAspectX,
            pixelAspectY,
            fetchesPerLine,
            hiResColumns,
            outputIndex,
            hintFetches,
            hintLines,
            machineId,
            outputName);
    }

    private static void WriteHeader(
        byte[] buffer,
        VideoStreamKind kind,
        uint flags,
        ulong sequence,
        ulong cycle,
        int width,
        int height,
        int stride,
        int payloadSize,
        uint borderColor,
        int pixelAspectX,
        int pixelAspectY,
        ushort fetchesPerLine,
        ushort hiResColumns,
        VideoStreamIdentity identity,
        ushort hintFetchesPerLine,
        ushort hintLineCount,
        int headerSize)
    {
        Span<byte> span = buffer.AsSpan(0, headerSize);
        "BPEVSTR1"u8.CopyTo(span);
        BinaryPrimitives.WriteUInt16LittleEndian(span[VersionOffset..], FormatVersion);
        BinaryPrimitives.WriteUInt16LittleEndian(span[KindOffset..], (ushort)kind);
        BinaryPrimitives.WriteUInt32LittleEndian(span[HeaderSizeOffset..], (uint)headerSize);
        BinaryPrimitives.WriteUInt32LittleEndian(span[FlagsOffset..], flags);
        BinaryPrimitives.WriteUInt32LittleEndian(span[Reserved0Offset..], 0);
        BinaryPrimitives.WriteUInt64LittleEndian(span[SequenceOffset..], sequence);
        BinaryPrimitives.WriteUInt64LittleEndian(span[CycleOffset..], cycle);
        BinaryPrimitives.WriteUInt32LittleEndian(span[WidthOffset..], (uint)width);
        BinaryPrimitives.WriteUInt32LittleEndian(span[HeightOffset..], (uint)height);
        BinaryPrimitives.WriteUInt32LittleEndian(span[StrideOffset..], (uint)stride);
        BinaryPrimitives.WriteUInt32LittleEndian(span[PayloadSizeOffset..], (uint)payloadSize);
        BinaryPrimitives.WriteUInt32LittleEndian(span[BorderColorOffset..], borderColor);
        BinaryPrimitives.WriteInt32LittleEndian(span[PixelAspectXOffset..], pixelAspectX);
        BinaryPrimitives.WriteInt32LittleEndian(span[PixelAspectYOffset..], pixelAspectY);
        BinaryPrimitives.WriteUInt16LittleEndian(span[FetchesPerLineOffset..], fetchesPerLine);
        BinaryPrimitives.WriteUInt16LittleEndian(span[HiResColumnsOffset..], hiResColumns);
        int machineBytes = Encoding.UTF8.GetByteCount(identity.MachineId);
        int outputBytes = Encoding.UTF8.GetByteCount(identity.OutputName);
        BinaryPrimitives.WriteUInt16LittleEndian(span[MachineIdByteCountOffset..], (ushort)machineBytes);
        BinaryPrimitives.WriteUInt16LittleEndian(span[OutputNameByteCountOffset..], (ushort)outputBytes);
        BinaryPrimitives.WriteUInt16LittleEndian(span[OutputIndexOffset..], identity.OutputIndex);
        BinaryPrimitives.WriteUInt16LittleEndian(span[HintFetchesPerLineOffset..], hintFetchesPerLine);
        BinaryPrimitives.WriteUInt16LittleEndian(span[HintLineCountOffset..], hintLineCount);
        BinaryPrimitives.WriteUInt16LittleEndian(span[Reserved1Offset..], 0);
        BinaryPrimitives.WriteUInt32LittleEndian(span[Reserved2Offset..], 0);
        BinaryPrimitives.WriteUInt64LittleEndian(span[Reserved3Offset..], 0);
        Encoding.UTF8.GetBytes(identity.MachineId, span.Slice(FixedHeaderBytes, machineBytes));
        Encoding.UTF8.GetBytes(identity.OutputName, span.Slice(FixedHeaderBytes + machineBytes, outputBytes));
    }

    private static void ValidateDecodedHeader(VideoStreamHeader header, int packetLength)
    {
        if (header.Version != FormatVersion)
        {
            throw new InvalidDataException($"BPEVSTR1 version {header.Version} is not supported.");
        }

        if (header.Width == 0 || header.Height == 0 || header.Stride == 0)
        {
            throw new InvalidDataException("BPEVSTR1 geometry must be positive.");
        }

        if (header.Width > int.MaxValue || header.Height > int.MaxValue || header.Stride > int.MaxValue)
        {
            throw new InvalidDataException("BPEVSTR1 geometry exceeds the supported integer range.");
        }

        if (header.PixelAspectX <= 0 || header.PixelAspectY <= 0)
        {
            throw new InvalidDataException("BPEVSTR1 pixel aspect terms must be positive.");
        }

        if ((header.BorderColor & 0xFF000000) != 0xFF000000)
        {
            throw new InvalidDataException("BPEVSTR1 border color must be opaque.");
        }

        int expectedPayload = ExpectedPayloadSize(header);
        if (header.PayloadSize != (uint)expectedPayload)
        {
            throw new InvalidDataException("BPEVSTR1 payload size does not match the header geometry.");
        }

        int packetSize = checked((int)header.HeaderSize + (int)header.PayloadSize);
        if (packetLength < packetSize)
        {
            throw new InvalidDataException("The BPEVSTR1 packet is shorter than header plus payload.");
        }
    }

    private static int ExpectedPayloadSize(VideoStreamHeader header)
    {
        int height = (int)header.Height;
        int stride = (int)header.Stride;
        int width = (int)header.Width;
        switch (header.Kind)
        {
            case VideoStreamKind.CompositeSignal:
                int minWords = (int)(((long)width + 63) / 64);
                if (stride < minWords)
                {
                    throw new InvalidDataException("Composite stride is shorter than the packed dot width.");
                }

                if (header.FetchesPerLine != 0
                    || header.HiResColumns != 0
                    || header.HintFetchesPerLine != 0
                    || header.HintLineCount != 0
                    || header.HasRgbSideData
                    || header.HasDisplayHints)
                {
                    throw new InvalidDataException("Composite packets do not carry RGB side data or hints.");
                }

                return checked(height * ((stride * BytesPerDotWord) + 1));

            case VideoStreamKind.RgbSignal:
                if (stride < width)
                {
                    throw new InvalidDataException("RGB stride is shorter than the width.");
                }

                int pixels = checked(height * stride * BytesPerPixel);
                if (!header.HasRgbSideData)
                {
                    return pixels;
                }

                if (header.FetchesPerLine == 0 || header.HiResColumns == 0)
                {
                    throw new InvalidDataException("RGB side data requires fetches per line and hi-res columns.");
                }

                int packed = PackedBitBytes(height, header.FetchesPerLine);
                return checked(pixels + packed + packed + (height * header.HiResColumns) + (height * header.FetchesPerLine));

            case VideoStreamKind.DecodedFrame:
                if (stride < width)
                {
                    throw new InvalidDataException("Decoded-frame stride is shorter than the width.");
                }

                int framePixels = checked(height * stride * BytesPerPixel);
                if (!header.HasDisplayHints)
                {
                    if (header.HintFetchesPerLine != 0 || header.HintLineCount != 0)
                    {
                        throw new InvalidDataException("Empty hints must write hint counts of 0.");
                    }

                    return framePixels;
                }

                if (header.HintFetchesPerLine == 0 || header.HintLineCount == 0)
                {
                    throw new InvalidDataException("Display hints require fetch and line counts.");
                }

                return checked(framePixels + PackedBitBytes(header.HintLineCount, header.HintFetchesPerLine));

            default:
                throw new InvalidDataException($"BPEVSTR1 kind {(ushort)header.Kind} is not valid.");
        }
    }

    private static void ValidateIdentity(VideoStreamIdentity identity)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(identity.MachineId);
        ArgumentException.ThrowIfNullOrWhiteSpace(identity.OutputName);
        int machineBytes = Encoding.UTF8.GetByteCount(identity.MachineId);
        int outputBytes = Encoding.UTF8.GetByteCount(identity.OutputName);
        if (machineBytes is < 1 or > MaxMachineIdBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(identity), "Machine id UTF-8 length must be 1 through 256.");
        }

        if (outputBytes is < 1 or > MaxOutputNameBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(identity), "Output name UTF-8 length must be 1 through 64.");
        }
    }

    private static void ValidateComposite(HostCompositeSignal signal)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(signal.Width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(signal.Height);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(signal.StrideWords);
        int minWords = (int)(((long)signal.Width + 63) / 64);
        if (signal.StrideWords < minWords)
        {
            throw new ArgumentException("Composite stride is shorter than the packed dot width.", nameof(signal));
        }

        int dotsBytes = checked(signal.Height * signal.StrideWords * BytesPerDotWord);
        if (signal.Dots.Length != dotsBytes)
        {
            throw new ArgumentException("Composite dots length must equal height times stride words times 8.", nameof(signal));
        }

        if (signal.LineFlags.Length < signal.Height)
        {
            throw new ArgumentException("Line flags are shorter than the height.", nameof(signal));
        }
    }

    private static void ValidateRgb(HostRgbSignal signal)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(signal.Width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(signal.Height);
        if (signal.Stride < signal.Width)
        {
            throw new ArgumentException("RGB stride is shorter than the width.", nameof(signal));
        }

        int pixelBytes = checked(signal.Height * signal.Stride * BytesPerPixel);
        if (signal.Bgra.Length < pixelBytes)
        {
            throw new ArgumentException("RGB pixels are shorter than stride times height.", nameof(signal));
        }

        if (!HasAnyRgbSideData(signal))
        {
            return;
        }

        if (!HasRgbSideData(signal)
            || signal.FetchesPerLine > ushort.MaxValue
            || signal.HiResColumns > ushort.MaxValue)
        {
            throw new ArgumentException("RGB side data must be a complete set whose counts fit the wire header.", nameof(signal));
        }

        int packed = PackedBitBytes(signal.Height, signal.FetchesPerLine);
        if (signal.TextFetches.Length < packed || signal.SixColorFetches.Length < packed)
        {
            throw new ArgumentException("Packed RGB fetch planes are shorter than the geometry.", nameof(signal));
        }

        if (signal.HiResBits.Length < checked(signal.Height * signal.HiResColumns)
            || signal.HiResPalette.Length < checked(signal.Height * signal.FetchesPerLine))
        {
            throw new ArgumentException("RGB hi-res side data is shorter than the geometry.", nameof(signal));
        }
    }

    private static void ValidateFrame(HostBgraFrame frame)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frame.Width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frame.Height);
        if (frame.StrideBytes < (frame.Width * BytesPerPixel) || (frame.StrideBytes % BytesPerPixel) != 0)
        {
            throw new ArgumentException("The frame stride is shorter than the width or is not a multiple of 4.", nameof(frame));
        }

        if (frame.Bgra.Length < checked(frame.StrideBytes * frame.Height))
        {
            throw new ArgumentException("The frame buffer is shorter than stride times height.", nameof(frame));
        }
    }

    private static bool HasRgbSideData(HostRgbSignal signal) =>
        signal.FetchesPerLine > 0
        && signal.HiResColumns > 0
        && !signal.TextFetches.IsEmpty
        && !signal.SixColorFetches.IsEmpty
        && !signal.HiResBits.IsEmpty
        && !signal.HiResPalette.IsEmpty;

    private static bool HasAnyRgbSideData(HostRgbSignal signal) =>
        signal.FetchesPerLine > 0
        || signal.HiResColumns > 0
        || !signal.TextFetches.IsEmpty
        || !signal.SixColorFetches.IsEmpty
        || !signal.HiResBits.IsEmpty
        || !signal.HiResPalette.IsEmpty;

    private static bool HasCompleteHints(HostBgraFrame frame)
    {
        bool any = frame.HintFetchesPerLine > 0 || frame.HintLineCount > 0 || !frame.TextFetches.IsEmpty;
        if (!any)
        {
            return false;
        }

        if (frame.HintFetchesPerLine <= 0
            || frame.HintLineCount <= 0
            || frame.HintFetchesPerLine > ushort.MaxValue
            || frame.HintLineCount > ushort.MaxValue
            || frame.TextFetches.Length < PackedBitBytes(frame.HintLineCount, frame.HintFetchesPerLine))
        {
            throw new ArgumentException("Display hints must be a complete packed plane whose counts fit the wire header.", nameof(frame));
        }

        return true;
    }

    private static void ValidateMetadata(uint borderColor, int pixelAspectX, int pixelAspectY)
    {
        if ((borderColor & 0xFF000000) != 0xFF000000)
        {
            throw new ArgumentException("Border color must be opaque.");
        }

        if (pixelAspectX <= 0 || pixelAspectY <= 0)
        {
            throw new ArgumentException("Pixel aspect terms must be positive.");
        }
    }

    private static void EnsureLittleEndian()
    {
        if (!BitConverter.IsLittleEndian)
        {
            throw new NotSupportedException("BPEVSTR1 packets require a little-endian host.");
        }
    }
}