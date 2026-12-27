// <copyright file="VideoStreamCodecTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Contracts.Tests;

using System.Buffers.Binary;

/// <summary>
/// Header layout, validation, identity, and host-record defaults for <c>BPEVSTR1</c>.
/// </summary>
[TestFixture]
public sealed class VideoStreamCodecTests
{
    private static readonly VideoStreamIdentity Identity = new("machine-a", "composite", 0);

    /// <summary>
    /// Kind 1 writes the 96-byte prefix, identity, planar dots, and line flags.
    /// </summary>
    [Test]
    public void EncodeComposite_WritesFixedHeaderAndPlanarPayload()
    {
        byte[] dots = new byte[72];
        dots[0] = 0x01;
        HostCompositeSignal signal = new(1, 99, 8, 1, dots, new byte[] { 0x07 }, BorderColor: 0xFF112233, PixelAspectX: 1, PixelAspectY: 1);
        using VideoStreamPacket packet = VideoStreamCodec.EncodeComposite(signal, Identity);
        byte[] bytes = packet.Bytes.ToArray();
        byte[] payload = packet.Payload.ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(bytes.AsSpan(0, 8).SequenceEqual("BPEVSTR1"u8), Is.True);
            Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(8, 2)), Is.EqualTo(1));
            Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(10, 2)), Is.EqualTo(1));
            Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(12, 4)), Is.EqualTo(packet.Header.HeaderSize));
            Assert.That(packet.Header.HeaderSize % 8, Is.EqualTo(0u));
            Assert.That(packet.Header.HeaderSize, Is.GreaterThanOrEqualTo(96u));
            Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(16, 4)), Is.EqualTo(1u));
            Assert.That(BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(24, 8)), Is.EqualTo(1ul));
            Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(56, 4)), Is.EqualTo(0xFF112233));
            Assert.That(BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(60, 4)), Is.EqualTo(1));
            Assert.That(BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(64, 4)), Is.EqualTo(1));
            Assert.That(payload.Length, Is.EqualTo(73));
            Assert.That(payload[0], Is.EqualTo(0x01));
            Assert.That(payload[72], Is.EqualTo(0x07));
        });
    }

    /// <summary>
    /// Decode maps kind 1 onto host records without changing border or PAR.
    /// </summary>
    [Test]
    public void DecodeComposite_MapsHeaderOntoHostRecord()
    {
        HostCompositeSignal signal = new(4, 20, 8, 1, new byte[72], new byte[] { 0x03 }, PixelAspectX: 5, PixelAspectY: 6);
        using VideoStreamPacket encoded = VideoStreamCodec.EncodeComposite(signal, Identity);
        using VideoStreamPacket decoded = VideoStreamCodec.Decode(encoded.Bytes.Span);
        HostCompositeSignal host = decoded.ToCompositeSignal();

        Assert.Multiple(() =>
        {
            Assert.That(host.Dots.ToArray(), Is.EqualTo(signal.Dots.ToArray()));
            Assert.That(host.LineFlags.ToArray(), Is.EqualTo(signal.LineFlags.ToArray()));
            Assert.That(host.BorderColor, Is.EqualTo(0xFF000000u));
            Assert.That(host.PixelAspectX, Is.EqualTo(5));
            Assert.That(host.PixelAspectY, Is.EqualTo(6));
            Assert.That(decoded.Header.MachineId, Is.EqualTo("machine-a"));
            Assert.That(decoded.Header.OutputName, Is.EqualTo("composite"));
        });
    }

    /// <summary>
    /// A host record constructed without the new fields uses the documented defaults.
    /// </summary>
    [Test]
    public void HostRecords_WithoutNewFields_UseLegacyDefaults()
    {
        HostCompositeSignal composite = new(1, 1, 8, 1, new byte[72], new byte[] { 0 });
        HostBgraFrame frame = new(1, 1, 1, 1, 4, new byte[] { 0, 0, 0, 0xFF });
        HostPresentationSample sample = new(HostVideoKind.Composite, 1, 1, frame, composite);

        Assert.Multiple(() =>
        {
            Assert.That(composite.BorderColor, Is.EqualTo(0xFF000000u));
            Assert.That(composite.PixelAspectX, Is.EqualTo(1));
            Assert.That(composite.PixelAspectY, Is.EqualTo(2));
            Assert.That(composite.StrideWords, Is.EqualTo(9));
            Assert.That(frame.BorderColor, Is.EqualTo(0xFF000000u));
            Assert.That(frame.PixelAspectX, Is.EqualTo(1));
            Assert.That(frame.PixelAspectY, Is.EqualTo(2));
            Assert.That(frame.HintFetchesPerLine, Is.Zero);
            Assert.That(sample.OutputName, Is.EqualTo("composite"));
            Assert.That(sample.RgbSignal, Is.Null);
            Assert.That(HostApi.Version, Is.EqualTo(1));
        });
    }

    /// <summary>
    /// Reserved kinds are skipped. Bad magic, version, and truncated packets are rejected.
    /// </summary>
    [Test]
    public void TryDecode_SkipsReservedKinds_AndRejectsInvalidPackets()
    {
        HostCompositeSignal signal = new(1, 1, 8, 1, new byte[72], new byte[] { 0 });
        using VideoStreamPacket encoded = VideoStreamCodec.EncodeComposite(signal, Identity);
        byte[] reserved = encoded.Bytes.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(reserved.AsSpan(10, 2), 4);
        Assert.That(VideoStreamCodec.TryDecode(reserved, out VideoStreamPacket? skipped), Is.False);
        Assert.That(skipped, Is.Null);

        byte[] badMagic = encoded.Bytes.ToArray();
        badMagic[0] = (byte)'X';
        Assert.Throws<InvalidDataException>(() => VideoStreamCodec.TryDecode(badMagic, out _));

        byte[] badVersion = encoded.Bytes.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(badVersion.AsSpan(8, 2), 2);
        Assert.Throws<InvalidDataException>(() => VideoStreamCodec.TryDecode(badVersion, out _));

        Assert.Throws<InvalidDataException>(() => VideoStreamCodec.TryDecode(encoded.Bytes.Span[..20], out _));
    }

    /// <summary>
    /// Encode rejects metadata and geometry that Decode would refuse.
    /// </summary>
    [Test]
    public void Encode_RejectsUnreadableMetadataAndGeometry()
    {
        HostCompositeSignal shortStride = new(1, 1, 65, 1, new byte[8], new byte[] { 0 }, StrideWords: 1);
        Assert.Throws<ArgumentException>(() => VideoStreamCodec.EncodeComposite(shortStride, Identity));

        HostBgraFrame badPar = new(1, 1, 1, 1, 4, new byte[] { 0, 0, 0, 0xFF }, PixelAspectX: 0);
        Assert.Throws<ArgumentException>(() => VideoStreamCodec.EncodeFrame(badPar, Identity));

        HostBgraFrame hugeHints = new(1, 1, 1, 1, 4, new byte[] { 0, 0, 0, 0xFF }, HintFetchesPerLine: 65536, HintLineCount: 1, TextFetches: new byte[8192]);
        Assert.Throws<ArgumentException>(() => VideoStreamCodec.EncodeFrame(hugeHints, Identity));

        HostRgbSignal partial = new(1, 1, 1, 1, 1, new byte[] { 1, 2, 3, 4 }, 1, 0, new byte[] { 1 }, default, default, default);
        Assert.Throws<ArgumentException>(() => VideoStreamCodec.EncodeRgb(partial, new VideoStreamIdentity("m", "rgb", 0)));
    }

    /// <summary>
    /// Two machines and two outputs write distinct identity headers. A mismatched subscription is rejected.
    /// </summary>
    [Test]
    public void Identity_DistinguishesMachinesAndOutputs()
    {
        HostCompositeSignal composite = new(1, 1, 8, 1, new byte[72], new byte[] { 0 });
        HostRgbSignal rgb = new(1, 1, 1, 1, 1, new byte[] { 1, 2, 3, 4 }, 0, 0, default, default, default, default);
        using VideoStreamPacket first = VideoStreamCodec.EncodeComposite(composite, new VideoStreamIdentity("m1", "composite", 0));
        using VideoStreamPacket second = VideoStreamCodec.EncodeComposite(composite, new VideoStreamIdentity("m2", "composite", 0));
        using VideoStreamPacket rgbPacket = VideoStreamCodec.EncodeRgb(rgb, new VideoStreamIdentity("m1", "rgb", 1));

        Assert.Multiple(() =>
        {
            Assert.That(first.Header.MachineId, Is.EqualTo("m1"));
            Assert.That(second.Header.MachineId, Is.EqualTo("m2"));
            Assert.That(rgbPacket.Header.OutputName, Is.EqualTo("rgb"));
            Assert.That(rgbPacket.Header.OutputIndex, Is.EqualTo(1));
        });

        first.EnsureIdentity("m1", "composite");
        Assert.Throws<InvalidOperationException>(() => first.EnsureIdentity("m2", "composite"));
        Assert.Throws<InvalidOperationException>(() => first.EnsureIdentity("m1", "rgb"));
    }

    /// <summary>
    /// Kind 2 without side data and kind 3 without hints round-trip pixels, border, and PAR.
    /// </summary>
    [Test]
    public void EncodeRgbAndFrame_RoundTripPixelsAndMetadata()
    {
        byte[] pixels = [0x10, 0x20, 0x30, 0xFF];
        HostRgbSignal rgb = new(2, 8, 1, 1, 1, pixels, 0, 0, default, default, default, default, 0xFF010203, 2, 1);
        HostBgraFrame frame = new(2, 8, 1, 1, 4, pixels, 0xFF010203, 2, 1);
        using VideoStreamPacket rgbPacket = VideoStreamCodec.EncodeRgb(rgb, new VideoStreamIdentity("m", "rgb", 0));
        using VideoStreamPacket framePacket = VideoStreamCodec.EncodeFrame(frame, new VideoStreamIdentity("m", "rgb", 0));
        HostRgbSignal decodedRgb = rgbPacket.ToRgbSignal();
        HostBgraFrame decodedFrame = framePacket.ToBgraFrame();

        Assert.Multiple(() =>
        {
            Assert.That(decodedRgb.Bgra.ToArray(), Is.EqualTo(pixels));
            Assert.That(decodedRgb.TextFetches.IsEmpty, Is.True);
            Assert.That(decodedRgb.BorderColor, Is.EqualTo(0xFF010203u));
            Assert.That(decodedRgb.PixelAspectX, Is.EqualTo(2));
            Assert.That(decodedFrame.Bgra.ToArray(), Is.EqualTo(pixels));
            Assert.That(decodedFrame.TextFetches.IsEmpty, Is.True);
            Assert.That(decodedFrame.PixelAspectY, Is.EqualTo(1));
            Assert.That(framePacket.Header.Width, Is.EqualTo(1u));
            Assert.That(framePacket.Header.Height, Is.EqualTo(1u));
        });
    }
}