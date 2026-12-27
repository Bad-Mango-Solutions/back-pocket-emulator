// <copyright file="VideoStreamRoundTripTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering.Tests;

using System.Runtime.InteropServices;

using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;
using BadMango.Emulator.Host.Contracts;

/// <summary>
/// Bit-exact <c>BPEVSTR1</c> round-trips, decode parity, hints, and the true-resolution boundary.
/// </summary>
[TestFixture]
public sealed class VideoStreamRoundTripTests
{
    private static readonly VideoStreamIdentity CompositeIdentity = new("pocket-a", "composite", 0);
    private static readonly VideoStreamIdentity RgbIdentity = new("pocket-a", "rgb", 1);

    /// <summary>
    /// A Pocket2e composite golden stays bit-exact through kind 1, including line flags.
    /// </summary>
    [Test]
    public void CompositeGolden_RoundTripsDotsAndLineFlags()
    {
        string path = FrameGoldenHelper.ListSignalGoldenPaths()[0];
        GoldenCompositeSignal golden = FrameGoldenHelper.LoadSignal(path);
        using VideoStreamPacket packet = VideoStreamSignals.EncodeComposite(golden, CompositeIdentity);
        HostCompositeSignal host = packet.ToCompositeSignal();
        var decoded = new StreamedCompositeSignal(host);

        Assert.Multiple(() =>
        {
            Assert.That(packet.Header.Kind, Is.EqualTo(VideoStreamKind.CompositeSignal));
            Assert.That(decoded.Dots.ToArray(), Is.EqualTo(golden.Dots.ToArray()));
            Assert.That(decoded.LineFlags.ToArray(), Is.EqualTo(golden.LineFlags.ToArray()));
            Assert.That(host.Dots.ToArray(), Is.EqualTo(packet.Payload.Span[..host.Dots.Length].ToArray()));
            Assert.That(golden.LineFlags.ToArray().Any(flag => flag.HasFlag(ScanlineFlags.ColorBurst) || flag.HasFlag(ScanlineFlags.Text) || flag.HasFlag(ScanlineFlags.LoRes) || flag == ScanlineFlags.None), Is.True);
        });
    }

    /// <summary>
    /// Dot 0 is bit 0 of the first payload byte. Word 1 starts at byte 8.
    /// </summary>
    [Test]
    public void CompositeDots_UseLittleEndianWordOrder()
    {
        GoldenCompositeSignal signal = GoldenCompositeSignal.ExerciseFrame();
        using VideoStreamPacket packet = VideoStreamSignals.EncodeComposite(signal, CompositeIdentity);
        HostCompositeSignal host = packet.ToCompositeSignal();
        ulong first = BinaryPrimitivesReadUInt64(packet.Payload.Span);
        ulong second = BinaryPrimitivesReadUInt64(packet.Payload.Span[8..]);
        ulong reconstructed = MemoryMarshal.Cast<byte, ulong>(host.Dots.Span)[0];

        Assert.Multiple(() =>
        {
            Assert.That(first, Is.EqualTo(signal.Dots.Span[0]));
            Assert.That(second, Is.EqualTo(signal.Dots.Span[1]));
            Assert.That(reconstructed, Is.EqualTo(signal.Dots.Span[0]));
            Assert.That((packet.Payload.Span[0] & 1) != 0, Is.EqualTo((signal.Dots.Span[0] & 1) != 0));
        });
    }

    /// <summary>
    /// RGB pixels and all four side-data planes stay bit-exact through kind 2.
    /// </summary>
    [Test]
    public void RgbSignal_RoundTripsPixelsAndSideData()
    {
        RgbSignal source = BuildRgbSignal();
        using VideoStreamPacket packet = VideoStreamSignals.EncodeRgb(source, RgbIdentity);
        HostRgbSignal host = packet.ToRgbSignal();
        RgbSignal decoded = VideoStreamSignals.ToRgbSignal(host);

        Assert.Multiple(() =>
        {
            Assert.That(packet.Header.HasRgbSideData, Is.True);
            Assert.That(decoded.Pixels.ToArray(), Is.EqualTo(source.Pixels.ToArray()));
            Assert.That(decoded.TextFetches(3).ToArray(), Is.EqualTo(source.TextFetches(3).ToArray()));
            Assert.That(decoded.SixColorFetches(3).ToArray(), Is.EqualTo(source.SixColorFetches(3).ToArray()));
            Assert.That(decoded.HiResBits(3).ToArray(), Is.EqualTo(source.HiResBits(3).ToArray()));
            Assert.That(decoded.HiResPalette(3).ToArray(), Is.EqualTo(source.HiResPalette(3).ToArray()));
        });
    }

    /// <summary>
    /// An RGB signal with no side data omits the planes.
    /// </summary>
    [Test]
    public void RgbSignal_WithoutSideData_OmitsPlanes()
    {
        HandBuiltRgbSignal signal = HandBuiltRgbSignal.Solid();
        using VideoStreamPacket packet = VideoStreamSignals.EncodeRgb(signal, RgbIdentity);
        HostRgbSignal host = packet.ToRgbSignal();
        Assert.That(packet.Header.HasRgbSideData, Is.False);
        Assert.That(host.TextFetches.IsEmpty, Is.True);
        Assert.That(host.Bgra.Length, Is.EqualTo(signal.Stride * signal.Height * 4));
    }

    /// <summary>
    /// Decoded BGRA from a streamed raw signal matches in-process provider output.
    /// </summary>
    [Test]
    public void StreamedDecode_MatchesInProcessProviders()
    {
        GoldenCompositeSignal composite = GoldenCompositeSignal.ExerciseFrame();
        using VideoStreamPacket compositePacket = VideoStreamSignals.EncodeComposite(composite, CompositeIdentity);
        var streamedComposite = new StreamedCompositeSignal(compositePacket.ToCompositeSignal());
        AssertCompositeParity(composite, streamedComposite, new NtscFrameProvider());
        AssertCompositeParity(composite, streamedComposite, new NtscFrameProvider(new NtscOptions { Decoder = NtscDecoder.FourDotWindow }));
        AssertCompositeParity(composite, streamedComposite, new NtscFrameProvider(new NtscOptions { Decoder = NtscDecoder.FilteredYiq, CrispLoRes = false, MonochromeTextLines = false }));
        AssertCompositeParity(composite, streamedComposite, new GreyscaleFrameProvider());
        AssertCompositeParity(composite, streamedComposite, new GreyscaleFrameProvider(new MonochromeOptions { Mode = MonochromeMode.Shaded }));
        AssertCompositeParity(composite, streamedComposite, new GreenscaleFrameProvider(new MonochromeOptions { Mode = MonochromeMode.RawDots }));
        AssertCompositeParity(composite, streamedComposite, new AmberscaleFrameProvider(new MonochromeOptions { Mode = MonochromeMode.Shaded, MonochromeTextLines = false }));

        RgbSignal rgb = BuildRgbSignal();
        using VideoStreamPacket rgbPacket = VideoStreamSignals.EncodeRgb(rgb, RgbIdentity);
        RgbSignal streamedRgb = VideoStreamSignals.ToRgbSignal(rgbPacket.ToRgbSignal());
        AssertRgbParity(rgb, streamedRgb, new RgbFrameProvider());
        AssertRgbParity(rgb, streamedRgb, new RgbFrameProvider(new RgbOptions { HiResDecode = Video7HiResDecode.PairFill }));
        AssertRgbParity(rgb, streamedRgb, new RgbFrameProvider(new RgbOptions { HiResDecode = Video7HiResDecode.IsolatedBit }));
    }

    /// <summary>
    /// Host provider options produce the same decode as the matching Devices records.
    /// </summary>
    [Test]
    public void HostProviderOptions_MatchDevicesDecode()
    {
        GoldenCompositeSignal composite = GoldenCompositeSignal.ExerciseFrame();
        HostProviderOptions ntscHost = HostPresentationMapping.FromNtscOptions(new NtscOptions { Decoder = NtscDecoder.FourDotWindow, CrispLoRes = false });
        NtscOptions ntsc = HostPresentationMapping.ToNtscOptions(ntscHost);
        AssertCompositeParity(composite, composite, new NtscFrameProvider(ntsc));

        HostProviderOptions monoHost = HostPresentationMapping.FromMonochromeOptions(
            HostMonitorChoice.Amber,
            new MonochromeOptions { Mode = MonochromeMode.Shaded, MonochromeTextLines = false });
        Assert.That(HostPresentationMapping.ToMonochromeOptions(monoHost).Mode, Is.EqualTo(MonochromeMode.Shaded));

        HostProviderOptions rgbHost = HostPresentationMapping.FromRgbOptions(new RgbOptions { HiResDecode = Video7HiResDecode.PairFill });
        Assert.That(HostPresentationMapping.ToRgbOptions(rgbHost).HiResDecode, Is.EqualTo(Video7HiResDecode.PairFill));
    }

    /// <summary>
    /// RGB decoded frames carry packed text-fetch hints. Composite decoded frames carry empty hints.
    /// </summary>
    [Test]
    public void DisplayFrameHints_RoundTripOnRgbFrames()
    {
        RgbSignal rgb = BuildRgbSignal();
        DisplayFrameHints hints = DisplayFrameHints.FromRgb(rgb);
        var pixels = new uint[rgb.Stride * rgb.Height];
        new RgbFrameProvider().Provide(rgb, pixels);
        HostBgraFrame frame = new(
            1,
            2,
            rgb.Width,
            rgb.Height,
            rgb.Stride * 4,
            MemoryMarshal.AsBytes<uint>(pixels.AsSpan()).ToArray(),
            rgb.BorderColor,
            rgb.PixelAspectX,
            rgb.PixelAspectY,
            hints.FetchesPerLine,
            hints.LineCount,
            PackHints(hints));
        using VideoStreamPacket packet = VideoStreamSignals.EncodeFrame(frame, RgbIdentity);
        DisplayFrameHints decoded = VideoStreamSignals.ToHints(packet.ToBgraFrame());

        Assert.Multiple(() =>
        {
            Assert.That(packet.Header.HasDisplayHints, Is.True);
            Assert.That(decoded.FetchesPerLine, Is.EqualTo(hints.FetchesPerLine));
            Assert.That(decoded.LineCount, Is.EqualTo(hints.LineCount));
            Assert.That(decoded.TextFetches.ToArray(), Is.EqualTo(hints.TextFetches.ToArray()));
            Assert.That(packet.ToBgraFrame().Width, Is.EqualTo(560));
            Assert.That(packet.ToBgraFrame().Height, Is.EqualTo(192));
        });

        GoldenCompositeSignal composite = GoldenCompositeSignal.ExerciseFrame();
        var compositePixels = new uint[560 * 192];
        new NtscFrameProvider().Provide(composite, compositePixels);
        HostBgraFrame compositeFrame = new(1, 2, 560, 192, 560 * 4, MemoryMarshal.AsBytes<uint>(compositePixels.AsSpan()).ToArray());
        using VideoStreamPacket compositePacket = VideoStreamSignals.EncodeFrame(compositeFrame, CompositeIdentity);
        Assert.That(compositePacket.Header.HasDisplayHints, Is.False);
        Assert.That(VideoStreamSignals.ToHints(compositePacket.ToBgraFrame()), Is.SameAs(DisplayFrameHints.None));
        Assert.That(compositePacket.Bytes.Span.IndexOf("ScanlineGaps"u8), Is.EqualTo(-1));
    }

    /// <summary>
    /// Pocket2e border and PAR round-trip, including a non-default test pair.
    /// </summary>
    [Test]
    public void BorderColorAndPar_RoundTrip()
    {
        GoldenCompositeSignal golden = GoldenCompositeSignal.ExerciseFrame();
        using VideoStreamPacket packet = VideoStreamSignals.EncodeComposite(golden, CompositeIdentity);
        HostCompositeSignal host = packet.ToCompositeSignal();
        Assert.That(host.BorderColor, Is.EqualTo(0xFF000000u));
        Assert.That(host.PixelAspectX, Is.EqualTo(1));
        Assert.That(host.PixelAspectY, Is.EqualTo(2));

        HostCompositeSignal custom = host with { BorderColor = 0xFF102030, PixelAspectX = 5, PixelAspectY = 6 };
        using VideoStreamPacket customPacket = VideoStreamCodec.EncodeComposite(custom, CompositeIdentity);
        HostCompositeSignal decoded = customPacket.ToCompositeSignal();
        Assert.That(decoded.BorderColor, Is.EqualTo(0xFF102030u));
        Assert.That(decoded.PixelAspectX, Is.EqualTo(5));
        Assert.That(decoded.PixelAspectY, Is.EqualTo(6));
    }

    private static void AssertCompositeParity(
        ICompositeSignal source,
        ICompositeSignal streamed,
        IFrameProvider<ICompositeSignal> provider)
    {
        VideoFrameGeometry geometry = provider.GetOutputGeometry(source);
        var expected = new uint[geometry.Stride * geometry.Height];
        var actual = new uint[expected.Length];
        provider.Provide(source, expected);
        provider.Provide(streamed, actual);
        Assert.That(actual, Is.EqualTo(expected), provider.Id);
        Assert.That(geometry.Height, Is.EqualTo(192));
        Assert.That(geometry.Width, Is.EqualTo(560));
    }

    private static void AssertRgbParity(IRgbSignal source, IRgbSignal streamed, RgbFrameProvider provider)
    {
        VideoFrameGeometry geometry = provider.GetOutputGeometry(source);
        var expected = new uint[geometry.Stride * geometry.Height];
        var actual = new uint[expected.Length];
        provider.Provide(source, expected);
        provider.Provide(streamed, actual);
        Assert.That(actual, Is.EqualTo(expected), provider.Options.ToString());
    }

    private static RgbSignal BuildRgbSignal()
    {
        var signal = new RgbSignal();
        var pixels = new uint[signal.Stride * signal.Height];
        for (int i = 0; i < pixels.Length; i++)
        {
            pixels[i] = 0xFF000000u | (uint)i;
        }

        RgbSignalFill.CopyPixels(signal, pixels);
        var text = new bool[ScannerAddress.FetchesPerLine];
        var six = new bool[ScannerAddress.FetchesPerLine];
        var bits = new byte[RgbSignal.HiResColumns];
        var palette = new byte[ScannerAddress.FetchesPerLine];
        for (int y = 0; y < signal.Height; y++)
        {
            for (int fetch = 0; fetch < text.Length; fetch++)
            {
                text[fetch] = ((y + fetch) & 1) == 0;
                six[fetch] = ((y + fetch) & 3) == 0;
                palette[fetch] = (byte)((y + fetch) & 1);
            }

            for (int column = 0; column < bits.Length; column++)
            {
                bits[column] = (byte)((y + column) & 1);
            }

            signal.SetTextFetches(y, text);
            signal.SetSixColorLine(y, six, bits, palette);
        }

        return signal;
    }

    private static byte[] PackHints(DisplayFrameHints hints)
    {
        int packed = VideoStreamCodec.PackedBitBytes(hints.LineCount, hints.FetchesPerLine);
        var bytes = new byte[packed];
        HostPresentationMapping.PackBools(hints.TextFetches.Span, bytes);
        return bytes;
    }

    private static ulong BinaryPrimitivesReadUInt64(ReadOnlySpan<byte> bytes) =>
        System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(bytes);
}