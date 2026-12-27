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
            Assert.That(decoded.LineFlags.ToArray(), Is.EqualTo(golden.LineFlags.ToArray()));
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
        using var session = new BadMango.Emulator.Host.Contracts.Testing.LoopbackHostTransport().Connect(HostApi.Version);
        session.Control.UpsertProfile(new HostProfileDocument("pocket", "Pocket", "{}"));
        MachineId id = session.Control.CreateInstance(new HostInstanceSpec("Workshop", "pocket"));
        ((BadMango.Emulator.Host.Contracts.Testing.ILoopbackMachineEdge)session).SetOutputs(
            id,
            [
                new HostVideoOutputInfo("composite", 0, HostVideoKind.Composite),
                new HostVideoOutputInfo("rgb", 1, HostVideoKind.Rgb),
            ]);

        GoldenCompositeSignal composite = GoldenCompositeSignal.ExerciseFrame();
        using VideoStreamPacket compositePacket = VideoStreamSignals.EncodeComposite(composite, CompositeIdentity);
        var streamedComposite = new StreamedCompositeSignal(compositePacket.ToCompositeSignal());

        AssertOptionsParity(session, id, "composite", HostMonitorChoice.Ntsc, HostPresentationMapping.FromNtscOptions(new NtscOptions { Decoder = NtscDecoder.FourDotWindow, CrispLoRes = false }), composite, streamedComposite);
        AssertOptionsParity(session, id, "composite", HostMonitorChoice.Ntsc, HostPresentationMapping.FromNtscOptions(new NtscOptions { Decoder = NtscDecoder.FilteredYiq, MonochromeTextLines = false }), composite, streamedComposite);
        AssertOptionsParity(session, id, "composite", HostMonitorChoice.Mono, HostPresentationMapping.FromMonochromeOptions(HostMonitorChoice.Mono, new MonochromeOptions { Mode = MonochromeMode.RawDots }), composite, streamedComposite);
        AssertOptionsParity(session, id, "composite", HostMonitorChoice.Green, HostPresentationMapping.FromMonochromeOptions(HostMonitorChoice.Green, new MonochromeOptions { Mode = MonochromeMode.Shaded, MonochromeTextLines = false }), composite, streamedComposite);
        AssertOptionsParity(session, id, "composite", HostMonitorChoice.Amber, HostPresentationMapping.FromMonochromeOptions(HostMonitorChoice.Amber, new MonochromeOptions { Mode = MonochromeMode.Shaded }), composite, streamedComposite);

        RgbSignal rgb = BuildRgbSignal();
        using VideoStreamPacket rgbPacket = VideoStreamSignals.EncodeRgb(rgb, RgbIdentity);
        RgbSignal streamedRgb = VideoStreamSignals.ToRgbSignal(rgbPacket.ToRgbSignal());
        AssertRgbOptionsParity(session, id, HostPresentationMapping.FromRgbOptions(new RgbOptions { HiResDecode = Video7HiResDecode.SelectiveFill }), rgb, streamedRgb);
        AssertRgbOptionsParity(session, id, HostPresentationMapping.FromRgbOptions(new RgbOptions { HiResDecode = Video7HiResDecode.PairFill }), rgb, streamedRgb);
        AssertRgbOptionsParity(session, id, HostPresentationMapping.FromRgbOptions(new RgbOptions { HiResDecode = Video7HiResDecode.IsolatedBit }), rgb, streamedRgb);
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
            Assert.That(packet.Header.Width, Is.EqualTo(560u));
            Assert.That(packet.Header.Height, Is.EqualTo(192u));
        });

        GoldenCompositeSignal composite = GoldenCompositeSignal.ExerciseFrame();
        var compositePixels = new uint[560 * 192];
        new NtscFrameProvider().Provide(composite, compositePixels);
        HostBgraFrame compositeFrame = new(1, 2, 560, 192, 560 * 4, MemoryMarshal.AsBytes<uint>(compositePixels.AsSpan()).ToArray());
        using VideoStreamPacket compositePacket = VideoStreamSignals.EncodeFrame(compositeFrame, CompositeIdentity);
        Assert.That(compositePacket.Header.HasDisplayHints, Is.False);
        Assert.That(VideoStreamSignals.ToHints(compositePacket.ToBgraFrame()), Is.SameAs(DisplayFrameHints.None));
        Assert.That(compositePacket.Header.Width, Is.EqualTo(560u));
        Assert.That(compositePacket.Header.Height, Is.EqualTo(192u));
        Assert.That(compositePacket.Bytes.Span.IndexOf("ScanlineGaps"u8), Is.EqualTo(-1));
        Assert.That(compositePacket.Bytes.Span.IndexOf("PhosphorSoftening"u8), Is.EqualTo(-1));
        Assert.That(compositePacket.Bytes.Span.IndexOf("CrtShader"u8), Is.EqualTo(-1));
        Assert.That(compositePacket.Bytes.Span.IndexOf("DisplaySurface"u8), Is.EqualTo(-1));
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

        AssertPar(host, 1, 1);
        AssertPar(host, 1, 2);
        AssertPar(host, 5, 6);
        AssertPar(host, 2, 1);

        RgbSignal rgb = BuildRgbSignal();
        using VideoStreamPacket rgbPacket = VideoStreamSignals.EncodeRgb(rgb, RgbIdentity);
        HostRgbSignal rgbHost = rgbPacket.ToRgbSignal();
        Assert.That(rgbHost.BorderColor, Is.EqualTo(rgb.BorderColor));
        Assert.That(rgbHost.PixelAspectX, Is.EqualTo(rgb.PixelAspectX));
        Assert.That(rgbHost.PixelAspectY, Is.EqualTo(rgb.PixelAspectY));

        HostRgbSignal customRgb = rgbHost with { BorderColor = 0xFF102030, PixelAspectX = 2, PixelAspectY = 1 };
        using VideoStreamPacket customRgbPacket = VideoStreamCodec.EncodeRgb(customRgb, RgbIdentity);
        HostRgbSignal decodedRgb = customRgbPacket.ToRgbSignal();
        Assert.That(decodedRgb.BorderColor, Is.EqualTo(0xFF102030u));
        Assert.That(decodedRgb.PixelAspectX, Is.EqualTo(2));
        Assert.That(decodedRgb.PixelAspectY, Is.EqualTo(1));
        RgbSignal reconstructed = VideoStreamSignals.ToRgbSignal(decodedRgb);
        Assert.That(reconstructed.BorderColor, Is.EqualTo(0xFF102030u));
        Assert.That(reconstructed.PixelAspectX, Is.EqualTo(2));
        Assert.That(reconstructed.PixelAspectY, Is.EqualTo(1));

        var pixels = new uint[rgb.Stride * rgb.Height];
        new RgbFrameProvider().Provide(rgb, pixels);
        HostBgraFrame frame = new(
            rgb.Sequence,
            rgb.Cycle,
            rgb.Width,
            rgb.Height,
            rgb.Stride * 4,
            MemoryMarshal.AsBytes<uint>(pixels.AsSpan()).ToArray(),
            rgb.BorderColor,
            rgb.PixelAspectX,
            rgb.PixelAspectY);
        using VideoStreamPacket framePacket = VideoStreamSignals.EncodeFrame(frame, RgbIdentity);
        HostBgraFrame decodedFrame = framePacket.ToBgraFrame();
        Assert.That(decodedFrame.BorderColor, Is.EqualTo(0xFF000000u));
        Assert.That(decodedFrame.PixelAspectX, Is.EqualTo(1));
        Assert.That(decodedFrame.PixelAspectY, Is.EqualTo(2));
    }

    private static void AssertPar(HostCompositeSignal host, int x, int y)
    {
        HostCompositeSignal custom = host with { BorderColor = 0xFF102030, PixelAspectX = x, PixelAspectY = y };
        using VideoStreamPacket packet = VideoStreamCodec.EncodeComposite(custom, CompositeIdentity);
        HostCompositeSignal decoded = packet.ToCompositeSignal();
        Assert.That(decoded.BorderColor, Is.EqualTo(0xFF102030u));
        Assert.That(decoded.PixelAspectX, Is.EqualTo(x));
        Assert.That(decoded.PixelAspectY, Is.EqualTo(y));
    }

    private static void AssertOptionsParity(
        IHostSession session,
        MachineId id,
        string outputName,
        HostMonitorChoice monitor,
        HostProviderOptions options,
        ICompositeSignal source,
        ICompositeSignal streamed)
    {
        using IPresentationSubscription window = session.Presentation.Subscribe(id, outputName + monitor + options.Decoder + options.MonochromeMode + options.MonochromeTextLines, outputName, monitor, options);
        window.SetMonitor(monitor, options);
        Assert.That(window.ProviderOptions, Is.EqualTo(options));
        IFrameProvider<ICompositeSignal> provider = monitor switch
        {
            HostMonitorChoice.Ntsc => new NtscFrameProvider(HostPresentationMapping.ToNtscOptions(window.ProviderOptions)),
            HostMonitorChoice.Green => new GreenscaleFrameProvider(HostPresentationMapping.ToMonochromeOptions(window.ProviderOptions)),
            HostMonitorChoice.Amber => new AmberscaleFrameProvider(HostPresentationMapping.ToMonochromeOptions(window.ProviderOptions)),
            _ => new GreyscaleFrameProvider(HostPresentationMapping.ToMonochromeOptions(window.ProviderOptions)),
        };
        AssertCompositeParity(source, streamed, provider);
    }

    private static void AssertRgbOptionsParity(
        IHostSession session,
        MachineId id,
        HostProviderOptions options,
        IRgbSignal source,
        IRgbSignal streamed)
    {
        using IPresentationSubscription window = session.Presentation.Subscribe(id, "rgb" + options.HiResDecode, "rgb", HostMonitorChoice.Rgb, options);
        window.SetMonitor(HostMonitorChoice.Rgb, options);
        Assert.That(window.ProviderOptions, Is.EqualTo(options));
        AssertRgbParity(source, streamed, new RgbFrameProvider(HostPresentationMapping.ToRgbOptions(window.ProviderOptions)));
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