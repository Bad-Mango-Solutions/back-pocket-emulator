// <copyright file="RgbOutTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using BadMango.Emulator.Devices.Interfaces;
using BadMango.Emulator.Rendering;

/// <summary>
/// RGB coloring rules, geometry, identity, and generation cost.
/// </summary>
[TestFixture]
public sealed class RgbOutTests
{
    private static volatile uint pixelSink;

    /// <summary>
    /// The RGB signal is 560×192 finished BGRA.
    /// </summary>
    [Test]
    public void Signal_Is560By192()
    {
        var signal = new RgbSignal();
        Assert.Multiple(() =>
        {
            Assert.That(signal.Width, Is.EqualTo(560));
            Assert.That(signal.Height, Is.EqualTo(192));
            Assert.That(signal.Stride, Is.EqualTo(560));
            Assert.That(signal.Pixels.Length, Is.EqualTo(560 * 192));
            Assert.That(signal.Sequence, Is.Zero);
            Assert.That(signal.Cycle, Is.Zero);
        });
    }

    /// <summary>
    /// The RGB monitor doubles the 560×192 signal to 560×384.
    /// </summary>
    [Test]
    public void FrameProvider_DoublesSignalTo560By384()
    {
        var signal = new RgbSignal();
        VideoFrameGeometry geometry = new RgbFrameProvider().GetOutputGeometry(signal);
        Assert.Multiple(() =>
        {
            Assert.That(signal.Width, Is.EqualTo(560));
            Assert.That(signal.Height, Is.EqualTo(192));
            Assert.That(geometry.Width, Is.EqualTo(560));
            Assert.That(geometry.Height, Is.EqualTo(384));
            Assert.That(geometry.Stride, Is.EqualTo(560));
        });
    }

    /// <summary>
    /// The output reports its connector identity and visitor dispatch.
    /// </summary>
    [Test]
    public void RgbOut_ReportsIdentityAndAccept()
    {
        var output = new RgbOut();
        var visitor = new SignalTypeVisitor();
        Assert.Multiple(() =>
        {
            Assert.That(output.Name, Is.EqualTo("rgb"));
            Assert.That(output.SignalType, Is.EqualTo(typeof(IRgbSignal)));
            Assert.That(output.Accept(visitor), Is.EqualTo(typeof(IRgbSignal)));
            Assert.That(output.LatestSequence, Is.Zero);
        });
    }

    /// <summary>
    /// AN3-on 40-column text uses white for a set glyph bit, bit 6 leftmost, and inverse is black on white.
    /// </summary>
    [Test]
    public void Text40_An3On_UsesWhiteAndKeepsGlyphBitOrder()
    {
        RgbSignal signal = Generate(TextFrame(an3On: true, glyph: 0x40, aux: 0x00));
        Assert.Multiple(() =>
        {
            Assert.That(Pixel(signal, 0, 0), Is.EqualTo(0xFFFFFFFFu));
            Assert.That(Pixel(signal, 1, 0), Is.EqualTo(0xFFFFFFFFu));
            Assert.That(Pixel(signal, 2, 0), Is.EqualTo(0xFF000000u));
        });

        RgbSignal inverse = Generate(TextFrame(an3On: true, glyph: 0x3F, aux: 0x00));
        Assert.Multiple(() =>
        {
            Assert.That(Pixel(inverse, 0, 0), Is.EqualTo(0xFF000000u));
            Assert.That(Pixel(inverse, 2, 0), Is.EqualTo(0xFFFFFFFFu));
        });
    }

    /// <summary>
    /// Foreground/background 40-column text colors a set glyph bit with the aux high nibble.
    /// </summary>
    [Test]
    public void Text40_ForegroundBackground_UsesAuxNibbles()
    {
        RgbSignal signal = Generate(TextFrame(an3On: false, glyph: 0x40, aux: 0xC1));
        Assert.Multiple(() =>
        {
            Assert.That(Pixel(signal, 0, 0), Is.EqualTo(0xFF11DD00u));
            Assert.That(Pixel(signal, 2, 0), Is.EqualTo(0xFFDD0033u));
        });
    }

    /// <summary>
    /// Lo-res uses the low nibble on lines where <c>(y &amp; 4) == 0</c> and the high nibble otherwise.
    /// </summary>
    [Test]
    public void LoRes_UsesStackedNibbles()
    {
        DisplaySwitchState start = DisplaySwitchState.Default
            .With(DisplaySwitch.Text, false)
            .With(DisplaySwitch.HiRes, false)
            .With(DisplaySwitch.DoubleHiRes, false);
        RgbSignal signal = Generate(CreateFrame(
            start,
            hasAux: true,
            fill: state => state.MainBuffer[0] = 0xA3));
        Assert.Multiple(() =>
        {
            Assert.That(Pixel(signal, 0, 0), Is.EqualTo(0xFFDD22DDu));
            Assert.That(Pixel(signal, 0, 4), Is.EqualTo(0xFFAAAAAAu));
        });
    }

    /// <summary>
    /// Double lo-res rotates the auxiliary nibble and places aux then main.
    /// </summary>
    [Test]
    public void DoubleLoRes_RotatesAuxNibble_AndPlacesAuxThenMain()
    {
        DisplaySwitchState start = DisplaySwitchState.Default
            .With(DisplaySwitch.Text, false)
            .With(DisplaySwitch.HiRes, false)
            .With(DisplaySwitch.Col80, true)
            .With(DisplaySwitch.DoubleHiRes, true);
        RgbSignal signal = Generate(CreateFrame(
            start,
            hasAux: true,
            fill: state =>
            {
                state.AuxBuffer[0] = 0x01;
                state.MainBuffer[0] = 0x02;
            }));
        Assert.Multiple(() =>
        {
            Assert.That(Pixel(signal, 0, 0), Is.EqualTo(0xFF000099u));
            Assert.That(Pixel(signal, 7, 0), Is.EqualTo(0xFF000099u));
        });
    }

    /// <summary>
    /// Default selective fill colors an isolated bit, paints a set neighbor pair white,
    /// and fills the clear gap only for <c>0 1 0 1 0</c>.
    /// </summary>
    [Test]
    public void HiRes_SixColor_IsolatedBitIsColored_AdjacentBitsAreWhite()
    {
        DisplaySwitchState start = DisplaySwitchState.Default
            .With(DisplaySwitch.Text, false)
            .With(DisplaySwitch.HiRes, true)
            .With(DisplaySwitch.DoubleHiRes, false);
        RgbSignal isolated = Generate(CreateFrame(
            start,
            hasAux: true,
            fill: state => state.MainBuffer[0x2000 - Pocket2CapturedState.BaseAddress] = 0x01));
        RgbSignal adjacent = Generate(CreateFrame(
            start,
            hasAux: true,
            fill: state => state.MainBuffer[0x2000 - Pocket2CapturedState.BaseAddress] = 0x03));
        RgbSignal palette = Generate(CreateFrame(
            start,
            hasAux: true,
            fill: state => state.MainBuffer[0x2000 - Pocket2CapturedState.BaseAddress] = 0x81));
        Assert.Multiple(() =>
        {
            Assert.That(Pixel(isolated, 0, 0), Is.EqualTo(0xFFDD22DDu));
            Assert.That(Pixel(isolated, 1, 0), Is.EqualTo(0xFFDD22DDu));
            Assert.That(Pixel(adjacent, 0, 0), Is.EqualTo(0xFFFFFFFFu));
            Assert.That(Pixel(adjacent, 2, 0), Is.EqualTo(0xFFFFFFFFu));
            Assert.That(Pixel(palette, 0, 0), Is.EqualTo(0xFF2222FFu));
        });

        RgbSignal selectiveGap = Generate(CreateFrame(
            start,
            hasAux: true,
            fill: state => state.MainBuffer[0x2000 - Pocket2CapturedState.BaseAddress] = 0x0A));
        RgbSignal whiteGap = Generate(CreateFrame(
            start,
            hasAux: true,
            fill: state => state.MainBuffer[0x2000 - Pocket2CapturedState.BaseAddress] = 0x1B));
        Assert.Multiple(() =>
        {
            Assert.That(Pixel(selectiveGap, 4, 0), Is.EqualTo(0xFF11DD00u));
            Assert.That(Pixel(whiteGap, 4, 0), Is.EqualTo(0xFF000000u));
        });
    }

    /// <summary>
    /// Pair fill colors <c>1 0 1</c> and <c>0 1 0</c>. Isolated-bit decode leaves every clear bit black.
    /// </summary>
    [Test]
    public void HiRes_PairFillAndIsolatedBit_DifferOnClearGaps()
    {
        DisplaySwitchState start = DisplaySwitchState.Default
            .With(DisplaySwitch.Text, false)
            .With(DisplaySwitch.HiRes, true)
            .With(DisplaySwitch.DoubleHiRes, false);
        ScanFrame scan = Scan(CreateFrame(
            start,
            hasAux: true,
            fill: state => state.MainBuffer[0x2000 - Pocket2CapturedState.BaseAddress] = 0x0A));
        var signal = new RgbSignal();
        new RgbOut().GenerateSignal(scan, signal);
        uint[] pair = Provide(signal, Video7HiResDecode.PairFill);
        uint[] isolated = Provide(signal, Video7HiResDecode.IsolatedBit);
        Assert.Multiple(() =>
        {
            Assert.That(pair[4], Is.EqualTo(0xFF11DD00u));
            Assert.That(isolated[4], Is.EqualTo(0xFF000000u));
            Assert.That(isolated[2], Is.EqualTo(0xFF11DD00u));
        });
    }

    /// <summary>
    /// Selective fill treats an off-screen neighbor as clear, so a leading <c>1 0 1 0</c> fills column 1.
    /// </summary>
    [Test]
    public void HiRes_SelectiveFill_FillsLeadingGapWhenOffscreenNeighborIsClear()
    {
        DisplaySwitchState start = DisplaySwitchState.Default
            .With(DisplaySwitch.Text, false)
            .With(DisplaySwitch.HiRes, true)
            .With(DisplaySwitch.DoubleHiRes, false);
        RgbSignal signal = Generate(CreateFrame(
            start,
            hasAux: true,
            fill: state => state.MainBuffer[0x2000 - Pocket2CapturedState.BaseAddress] = 0x05));
        Assert.That(Pixel(signal, 2, 0), Is.EqualTo(0xFFDD22DDu));
    }

    /// <summary>
    /// A mid-line switch out of 6-color hi-res redecodes only the hi-res fetches.
    /// </summary>
    /// <param name="decode">The 6-color decode under test.</param>
    [TestCase(Video7HiResDecode.SelectiveFill)]
    [TestCase(Video7HiResDecode.PairFill)]
    [TestCase(Video7HiResDecode.IsolatedBit)]
    public void HiRes_MidLineModeSwitch_LeavesOtherModesUnchanged(Video7HiResDecode decode)
    {
        var scan = new ScanFrame();
        for (int column = 0; column < 20; column++)
        {
            scan.Fetches[column] = new ScanFetch(0x7F, 0, false, ScanMode.Text40, An3On: true);
        }

        for (int column = 20; column < ScannerAddress.FetchesPerLine; column++)
        {
            scan.Fetches[column] = new ScanFetch(0x0A, 0, false, ScanMode.HiRes, An3On: true);
        }

        var signal = new RgbSignal();
        new RgbOut().GenerateSignal(scan, signal);
        uint[] provided = Provide(signal, decode);
        Assert.Multiple(() =>
        {
            for (int x = 0; x < 20 * RgbSignal.PixelsPerFetch; x++)
            {
                Assert.That(signal.Pixels.Span[x], Is.EqualTo(0xFFFFFFFFu), $"signal text pixel {x}");
                Assert.That(provided[x], Is.EqualTo(DisplayColors.WhitePhosphor), $"text pixel {x}");
            }

            Assert.That(signal.SixColorFetches(0)[0], Is.False);
            Assert.That(signal.SixColorFetches(0)[20], Is.True);
        });
    }

    /// <summary>
    /// A 6-color hi-res bit beside a different mode treats that neighbor as clear.
    /// </summary>
    [Test]
    public void HiRes_NeighborAcrossModeBoundary_IsTreatedAsClear()
    {
        var scan = new ScanFrame();
        scan.Fetches[0] = new ScanFetch(0x40, 0, false, ScanMode.HiRes, An3On: true);
        scan.Fetches[1] = new ScanFetch(0x7F, 0, false, ScanMode.Text40, An3On: true);
        var signal = new RgbSignal();
        new RgbOut().GenerateSignal(scan, signal);
        uint[] isolated = Provide(signal, Video7HiResDecode.IsolatedBit);
        Assert.Multiple(() =>
        {
            Assert.That(isolated[12], Is.EqualTo(0xFFDD22DDu));
            Assert.That(isolated[13], Is.EqualTo(0xFFDD22DDu));
            Assert.That(isolated[14], Is.EqualTo(DisplayColors.WhitePhosphor));
        });
    }

    /// <summary>
    /// Foreground/background hi-res uses main bits as the picture and aux nibbles as colors.
    /// </summary>
    [Test]
    public void HiRes_ForegroundBackground_UsesAuxNibbles()
    {
        DisplaySwitchState start = DisplaySwitchState.Default
            .With(DisplaySwitch.Text, false)
            .With(DisplaySwitch.HiRes, true);
        RgbSignal signal = Generate(CreateFrame(
            start,
            hasAux: true,
            fill: state =>
            {
                state.MainBuffer[0x2000 - Pocket2CapturedState.BaseAddress] = 0x55;
                state.AuxBuffer[0x2000 - Pocket2CapturedState.BaseAddress] = 0x12;
            }));
        Assert.Multiple(() =>
        {
            Assert.That(Pixel(signal, 0, 0), Is.EqualTo(0xFFDD0033u));
            Assert.That(Pixel(signal, 2, 0), Is.EqualTo(0xFF000099u));
            Assert.That(Pixel(signal, 4, 0), Is.EqualTo(0xFFDD0033u));
        });
    }

    /// <summary>
    /// Until 9d lands, double hi-res is the power-on 560×192 monochrome placeholder.
    /// </summary>
    [Test]
    public void DoubleHiRes_Placeholder_Is560Monochrome()
    {
        DisplaySwitchState start = DisplaySwitchState.Default
            .With(DisplaySwitch.Text, false)
            .With(DisplaySwitch.HiRes, true)
            .With(DisplaySwitch.Col80, true)
            .With(DisplaySwitch.DoubleHiRes, true);
        RgbSignal signal = Generate(CreateFrame(
            start,
            hasAux: true,
            fill: state =>
            {
                state.AuxBuffer[0x2000 - Pocket2CapturedState.BaseAddress] = 0x01;
                state.MainBuffer[0x2000 - Pocket2CapturedState.BaseAddress] = 0x02;
            }));
        Assert.Multiple(() =>
        {
            Assert.That(Pixel(signal, 0, 0), Is.EqualTo(0xFFFFFFFFu));
            Assert.That(Pixel(signal, 1, 0), Is.EqualTo(0xFF000000u));
            Assert.That(Pixel(signal, 7, 0), Is.EqualTo(0xFF000000u));
            Assert.That(Pixel(signal, 8, 0), Is.EqualTo(0xFFFFFFFFu));
        });
    }

    /// <summary>
    /// Signal generation allocates nothing over 1,000 iterations after warm-up.
    /// </summary>
    [Test]
    public void GenerateSignal_AllocatesZeroBytes_For1000IterationsAfterWarmup()
    {
        ScanFrame scan = Scan(RgbGoldenHelper.CreateFrame("hires"));
        var output = new RgbOut();
        var destination = new RgbSignal();
        for (int i = 0; i < 32; i++)
        {
            output.GenerateSignal(scan, destination);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            output.GenerateSignal(scan, destination);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        pixelSink = destination.PixelBuffer[0];
        Assert.That(allocated, Is.Zero);
    }

    private static RgbSignal Generate(CapturedFrame<Pocket2CapturedState> frame)
    {
        var signal = new RgbSignal();
        new RgbOut().GenerateSignal(Scan(frame), signal);
        return signal;
    }

    private static ScanFrame Scan(CapturedFrame<Pocket2CapturedState> frame)
    {
        var scan = new ScanFrame();
        new Pocket2VideoScanner().Scan(frame, scan);
        return scan;
    }

    private static uint Pixel(RgbSignal signal, int x, int y) => signal.Pixels.Span[(y * signal.Stride) + x];

    private static uint[] Provide(RgbSignal signal, Video7HiResDecode decode)
    {
        var provider = new RgbFrameProvider(new RgbOptions { HiResDecode = decode });
        VideoFrameGeometry geometry = provider.GetOutputGeometry(signal);
        var pixels = new uint[geometry.Stride * geometry.Height];
        provider.Provide(signal, pixels);
        return pixels;
    }

    private static CapturedFrame<Pocket2CapturedState> TextFrame(bool an3On, byte glyph, byte aux)
    {
        DisplaySwitchState start = DisplaySwitchState.Default.With(DisplaySwitch.DoubleHiRes, !an3On);
        return CreateFrame(
            start,
            hasAux: true,
            fill: state =>
            {
                state.MainBuffer[0] = 0xC1;
                state.AuxBuffer[0] = aux;
                for (int row = 0; row < 8; row++)
                {
                    state.GlyphBuffer[(0xC1 * 8) + row] = glyph;
                }
            });
    }

    private static CapturedFrame<Pocket2CapturedState> CreateFrame(
        DisplaySwitchState start,
        bool hasAux,
        Action<Pocket2CapturedState> fill)
    {
        var slot = new DisplaySwitchLogSlot(1);
        slot.Reset(start);
        slot.CapturedState.HasAux = hasAux;
        fill(slot.CapturedState);
        return new CapturedFrame<Pocket2CapturedState>(
            1,
            1,
            0,
            slot.CapturedState,
            slot.Events,
            0,
            false);
    }

    private sealed class SignalTypeVisitor : IVideoOutputVisitor<Type>
    {
        public Type Visit<TSignal>(IVideoSignalSource<TSignal> output)
            where TSignal : class, IVideoSignal =>
            typeof(TSignal);
    }
}