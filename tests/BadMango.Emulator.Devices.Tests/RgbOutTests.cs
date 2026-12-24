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
    /// The RGB decoder keeps the 560×192 signal at true resolution.
    /// </summary>
    [Test]
    public void FrameProvider_KeepsSignalAt560By192()
    {
        var signal = new RgbSignal();
        VideoFrameGeometry geometry = new RgbFrameProvider().GetOutputGeometry(signal);
        Assert.Multiple(() =>
        {
            Assert.That(signal.Width, Is.EqualTo(560));
            Assert.That(signal.Height, Is.EqualTo(192));
            Assert.That(geometry.Width, Is.EqualTo(560));
            Assert.That(geometry.Height, Is.EqualTo(192));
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
    /// Power-on double hi-res is 560×192 monochrome. Bit 7 of either byte is ignored.
    /// </summary>
    [Test]
    public void DoubleHiRes_Mode3_Is560Monochrome_AndIgnoresBit7()
    {
        RgbSignal signal = Generate(DoubleHiResFrame(
            mode: 3,
            fill: state =>
            {
                state.AuxBuffer[0x2000 - Pocket2CapturedState.BaseAddress] = 0x81;
                state.MainBuffer[0x2000 - Pocket2CapturedState.BaseAddress] = 0x82;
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
    /// 140-mode groups four serial bits, earliest bit least-significant, then rotates the
    /// color right by one. Each color pixel is four output pixels wide and can cross a fetch.
    /// </summary>
    [Test]
    public void DoubleHiRes_Mode0_Rotates140ColorRight_AndCrossesFetches()
    {
        RgbSignal signal = Generate(DoubleHiResFrame(
            mode: 0,
            fill: state =>
            {
                // Bits 0–3 = 0001, color 1 rotated right = 8 (brown).
                state.AuxBuffer[0x2000 - Pocket2CapturedState.BaseAddress] = 0x01;

                // Fetch 0 occupies bits 0–13. Color pixel 3 uses bits 12–15, crossing into fetch 1.
                // Main bits of fetch 0 are bits 7–13. Set bits 12 and 13 so the group is 0011 = 12,
                // rotated right = 6 (medium blue), and the remaining two bits come from fetch 1.
                state.MainBuffer[0x2000 - Pocket2CapturedState.BaseAddress] = 0x60;
                ushort fetch1 = ScannerAddress.Compute(0, ScannerAddress.HorizontalBlankCycles + 1, DoubleHiResSwitches(0));
                int fetch1Index = fetch1 - Pocket2CapturedState.BaseAddress;

                // Fetch 1 aux bits are line bits 14–20. Bits 14–15 complete the group as 11, so
                // bits 12–15 = 1111, rotated right = 15 (white). The rest of the group is unused
                // once those two bits are set; keep later bits clear.
                state.AuxBuffer[fetch1Index] = 0x03;
            }));
        Assert.Multiple(() =>
        {
            Assert.That(Pixel(signal, 0, 0), Is.EqualTo(0xFF885500u));
            Assert.That(Pixel(signal, 3, 0), Is.EqualTo(0xFF885500u));
            Assert.That(Pixel(signal, 4, 0), Is.EqualTo(0xFF000000u));
            Assert.That(Pixel(signal, 12, 0), Is.EqualTo(0xFFFFFFFFu));
            Assert.That(Pixel(signal, 13, 0), Is.EqualTo(0xFFFFFFFFu));
            Assert.That(Pixel(signal, 14, 0), Is.EqualTo(0xFFFFFFFFu));
            Assert.That(Pixel(signal, 15, 0), Is.EqualTo(0xFFFFFFFFu));
        });
    }

    /// <summary>
    /// 160-mode paints aux then main, low nibble four pixels and high nibble three, with no rotate.
    /// Aux <c>$21</c> and main <c>$43</c> draw magenta, dark blue, purple, dark green.
    /// </summary>
    [Test]
    public void DoubleHiRes_Mode1_UsesNibblesWithoutRotate()
    {
        RgbSignal signal = Generate(DoubleHiResFrame(
            mode: 1,
            fill: state =>
            {
                state.AuxBuffer[0x2000 - Pocket2CapturedState.BaseAddress] = 0xA1;
                state.MainBuffer[0x2000 - Pocket2CapturedState.BaseAddress] = 0xC3;
            }));
        Assert.Multiple(() =>
        {
            Assert.That(Pixel(signal, 0, 0), Is.EqualTo(0xFFDD0033u));
            Assert.That(Pixel(signal, 3, 0), Is.EqualTo(0xFFDD0033u));
            Assert.That(Pixel(signal, 4, 0), Is.EqualTo(0xFFAAAAAAu));
            Assert.That(Pixel(signal, 6, 0), Is.EqualTo(0xFFAAAAAAu));
            Assert.That(Pixel(signal, 7, 0), Is.EqualTo(0xFFDD22DDu));
            Assert.That(Pixel(signal, 10, 0), Is.EqualTo(0xFFDD22DDu));
            Assert.That(Pixel(signal, 11, 0), Is.EqualTo(0xFF11DD00u));
            Assert.That(Pixel(signal, 13, 0), Is.EqualTo(0xFF11DD00u));
        });
    }

    /// <summary>
    /// Mixed mode uses aux bit 7. A color pixel that runs into a monochrome byte stops at
    /// that boundary, and a monochrome run that enters a color byte repeats the last mono dot.
    /// </summary>
    [Test]
    public void DoubleHiRes_Mode2_HonorsAuxBit7_AndByteBoundaryRules()
    {
        RgbSignal allColor = Generate(DoubleHiResFrame(
            mode: 2,
            fill: state => FillDoubleHiResBytes(state, DoubleHiResSwitches(2), aux: 0x81, main: 0x80)));
        RgbSignal mode0 = Generate(DoubleHiResFrame(
            mode: 0,
            fill: state => FillDoubleHiResBytes(state, DoubleHiResSwitches(0), aux: 0x81, main: 0x80)));
        Assert.That(allColor.Pixels.ToArray(), Is.EqualTo(mode0.Pixels.ToArray()));

        RgbSignal mixed = Generate(DoubleHiResFrame(
            mode: 2,
            fill: state =>
            {
                // Byte 0 color: bits 0001 plus bit 7. Color pixel 0 is brown across dots 0–3.
                // Color pixel 1 starts at bit 4 and would use bits 4–7; bit 7 sits in the next
                // monochrome byte, so the color stops after dots 4–6.
                state.AuxBuffer[0x2000 - Pocket2CapturedState.BaseAddress] = 0x81;

                // Byte 1 monochrome, bit 0 set so dots 7–13 are white, black, black, ...
                state.MainBuffer[0x2000 - Pocket2CapturedState.BaseAddress] = 0x01;
                ushort fetch1 = ScannerAddress.Compute(0, ScannerAddress.HorizontalBlankCycles + 1, DoubleHiResSwitches(2));
                int fetch1Index = fetch1 - Pocket2CapturedState.BaseAddress;

                // Byte 2 (fetch 1 aux) is color. The monochrome run ended on a black dot, so
                // dot 14 repeats black until the next aligned color pixel at dot 16.
                state.AuxBuffer[fetch1Index] = 0x8F;
            }));
        Assert.Multiple(() =>
        {
            Assert.That(Pixel(mixed, 0, 0), Is.EqualTo(0xFF885500u));
            Assert.That(Pixel(mixed, 3, 0), Is.EqualTo(0xFF885500u));
            Assert.That(Pixel(mixed, 4, 0), Is.Not.EqualTo(0xFF000000u));
            Assert.That(Pixel(mixed, 6, 0), Is.EqualTo(Pixel(mixed, 4, 0)));
            Assert.That(Pixel(mixed, 7, 0), Is.EqualTo(0xFFFFFFFFu));
            Assert.That(Pixel(mixed, 8, 0), Is.EqualTo(0xFF000000u));
            Assert.That(Pixel(mixed, 13, 0), Is.EqualTo(0xFF000000u));
            Assert.That(Pixel(mixed, 14, 0), Is.EqualTo(0xFF000000u));
            Assert.That(Pixel(mixed, 15, 0), Is.EqualTo(0xFF000000u));
        });
    }

    /// <summary>
    /// A mode-register change mid-frame applies at that fetch. A second replay matches.
    /// When the change splits a 4-dot color pixel, each dot uses the mode of its own fetch.
    /// </summary>
    [Test]
    public void DoubleHiRes_MidFrameModeChange_AppliesAtTheFetch_AndRepeats()
    {
        DisplaySwitchState start = DoubleHiResSwitches(0);
        DisplaySwitchEvent[] events =
        [
            new(FetchCycle(40, 1), DisplaySwitch.RgbMode0, true),
            new(FetchCycle(40, 1), DisplaySwitch.RgbMode1, true),
        ];
        CapturedFrame<Pocket2CapturedState> frame = CreateFrame(
            start,
            hasAux: true,
            fill: state => FillDoubleHiResBytes(state, start, aux: 0x01, main: 0x00),
            events: events);
        ScanFrame firstScan = Scan(frame);
        ScanFrame secondScan = Scan(frame);
        RgbSignal first = new();
        RgbSignal second = new();
        var output = new RgbOut();
        output.GenerateSignal(firstScan, first);
        output.GenerateSignal(secondScan, second);
        Assert.Multiple(() =>
        {
            Assert.That(firstScan.Line(40)[0].RgbMode, Is.EqualTo(0));
            Assert.That(firstScan.Line(40)[1].RgbMode, Is.EqualTo(3));
            Assert.That(first.Pixels.ToArray(), Is.EqualTo(second.Pixels.ToArray()));
            Assert.That(Pixel(first, 0, 39), Is.EqualTo(0xFF885500u));
            Assert.That(Pixel(first, 0, 40), Is.EqualTo(0xFF885500u));

            // Color pixel at bits 12–15 straddles fetch 0 (mode 0) and fetch 1 (mode 3).
            // Bits 12–15 are 0,0,1,0 because fetch 1 aux bit 0 is set, so the 140-mode
            // color is dark blue. Fetch 0 still paints that color; fetch 1 paints 560-mode dots.
            Assert.That(Pixel(first, 12, 40), Is.EqualTo(0xFF000099u));
            Assert.That(Pixel(first, 13, 40), Is.EqualTo(0xFF000099u));
            Assert.That(Pixel(first, 14, 40), Is.EqualTo(0xFFFFFFFFu));
            Assert.That(Pixel(first, 15, 40), Is.EqualTo(0xFF000000u));
            Assert.That(Pixel(first, 0, 41), Is.EqualTo(0xFFFFFFFFu));
        });
    }

    /// <summary>
    /// Double hi-res ignores <see cref="RgbOptions.HiResDecode"/> and is not marked 6-color.
    /// </summary>
    /// <param name="decode">The 6-color decode that must not affect double hi-res.</param>
    [TestCase(Video7HiResDecode.SelectiveFill)]
    [TestCase(Video7HiResDecode.PairFill)]
    [TestCase(Video7HiResDecode.IsolatedBit)]
    public void DoubleHiRes_IgnoresHiResDecode(Video7HiResDecode decode)
    {
        RgbSignal signal = Generate(RgbGoldenHelper.CreateFrame("dhgr_140"));
        uint[] provided = Provide(signal, decode);
        Assert.Multiple(() =>
        {
            Assert.That(signal.SixColorFetches(0)[0], Is.False);
            Assert.That(provided[0], Is.EqualTo(signal.Pixels.Span[0]));
            Assert.That(provided[signal.Stride], Is.EqualTo(signal.Pixels.Span[0]));
        });
    }

    /// <summary>
    /// Signal generation allocates nothing over 1,000 iterations after warm-up.
    /// </summary>
    [Test]
    public void GenerateSignal_AllocatesZeroBytes_For1000IterationsAfterWarmup()
    {
        ScanFrame[] scans =
        [
            Scan(RgbGoldenHelper.CreateFrame("hires")),
            Scan(RgbGoldenHelper.CreateFrame("dhgr_140")),
            Scan(RgbGoldenHelper.CreateFrame("dhgr_160")),
            Scan(RgbGoldenHelper.CreateFrame("dhgr_560")),
            Scan(RgbGoldenHelper.CreateFrame("dhgr_mixed")),
        ];
        var output = new RgbOut();
        var destination = new RgbSignal();
        for (int i = 0; i < 32; i++)
        {
            output.GenerateSignal(scans[i % scans.Length], destination);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            output.GenerateSignal(scans[i % scans.Length], destination);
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
        return DisplaySurfaces.Apply(
            new CrtDisplaySurface(),
            pixels,
            geometry,
            DisplayFrameHints.FromRgb(signal),
            out _);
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

    private static CapturedFrame<Pocket2CapturedState> DoubleHiResFrame(int mode, Action<Pocket2CapturedState> fill) =>
        CreateFrame(DoubleHiResSwitches(mode), hasAux: true, fill);

    private static DisplaySwitchState DoubleHiResSwitches(int mode) =>
        DisplaySwitchState.Default
            .With(DisplaySwitch.Text, false)
            .With(DisplaySwitch.HiRes, true)
            .With(DisplaySwitch.Col80, true)
            .With(DisplaySwitch.DoubleHiRes, true)
            .With(DisplaySwitch.RgbMode0, (mode & 1) != 0)
            .With(DisplaySwitch.RgbMode1, (mode & 2) != 0);

    private static void FillDoubleHiResBytes(
        Pocket2CapturedState state,
        DisplaySwitchState switches,
        byte aux,
        byte main)
    {
        for (int y = 0; y < ScannerAddress.DisplayLines; y++)
        {
            for (int column = 0; column < ScannerAddress.FetchesPerLine; column++)
            {
                ushort address = ScannerAddress.Compute(y, ScannerAddress.HorizontalBlankCycles + column, switches);
                int index = address - Pocket2CapturedState.BaseAddress;
                state.AuxBuffer[index] = aux;
                state.MainBuffer[index] = main;
            }
        }
    }

    private static uint FetchCycle(int y, int column) =>
        (uint)((ScannerAddress.VBlankLines + y) * ScannerAddress.CyclesPerLine)
        + (uint)ScannerAddress.HorizontalBlankCycles
        + (uint)column;

    private static CapturedFrame<Pocket2CapturedState> CreateFrame(
        DisplaySwitchState start,
        bool hasAux,
        Action<Pocket2CapturedState> fill,
        DisplaySwitchEvent[]? events = null)
    {
        DisplaySwitchEvent[] log = events ?? [];
        var slot = new DisplaySwitchLogSlot(Math.Max(log.Length, 1));
        slot.Reset(start);
        slot.CapturedState.HasAux = hasAux;
        fill(slot.CapturedState);
        return new CapturedFrame<Pocket2CapturedState>(
            1,
            1,
            0,
            slot.CapturedState,
            log,
            log.Length,
            false);
    }

    private sealed class SignalTypeVisitor : IVideoOutputVisitor<Type>
    {
        public Type Visit<TSignal>(IVideoSignalSource<TSignal> output)
            where TSignal : class, IVideoSignal =>
            typeof(TSignal);
    }
}