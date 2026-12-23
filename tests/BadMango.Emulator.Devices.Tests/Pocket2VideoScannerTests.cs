// <copyright file="Pocket2VideoScannerTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Diagnostics;
using System.Runtime.CompilerServices;

using BadMango.Emulator.Bus.Interfaces;

using Moq;

/// <summary>
/// Tests switch-log replay, the burst gate, aux fetches, the write-log merge, and scan cost.
/// </summary>
[TestFixture]
public sealed class Pocket2VideoScannerTests
{
    private const int GlyphRows = 8;
    private static volatile byte scanSink;

    /// <summary>
    /// A scan frame exposes 192 lines of 40 fetches and rejects a line outside the picture.
    /// </summary>
    [Test]
    public void ScanFrame_ExposesPictureLines_AndRejectsOtherLines()
    {
        var frame = new ScanFrame();

        Assert.Multiple(() =>
        {
            Assert.That(frame.LineFlags.Length, Is.EqualTo(ScannerAddress.DisplayLines));
            Assert.That(frame.Line(0).Length, Is.EqualTo(ScannerAddress.FetchesPerLine));
            Assert.That(frame.Line(ScannerAddress.DisplayLines - 1).Length, Is.EqualTo(ScannerAddress.FetchesPerLine));
        });
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = frame.Line(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = frame.Line(ScannerAddress.DisplayLines));
    }

    /// <summary>
    /// TEXT cleared at the first fetch of line 100 makes that line the first graphics line.
    /// </summary>
    [Test]
    public void Replay_TextClearedAtLine100_SplitsTheFrameThere()
    {
        DisplaySwitchEvent[] events = [new(FetchCycle(100, 0), DisplaySwitch.Text, false)];
        ScanFrame scan = Scan(CreateFrame(DisplaySwitchState.Default, events));

        Assert.Multiple(() =>
        {
            Assert.That(scan.Line(99)[0].Mode, Is.EqualTo(ScanMode.Text40));
            Assert.That(scan.Line(99)[ScannerAddress.FetchesPerLine - 1].Mode, Is.EqualTo(ScanMode.Text40));
            Assert.That(scan.Line(100)[0].Mode, Is.EqualTo(ScanMode.LoRes));
            Assert.That(scan.Line(191)[0].Mode, Is.EqualTo(ScanMode.LoRes));
        });
    }

    /// <summary>
    /// A HIRES toggle at column 20 of line 50 changes mode on that fetch and not the one before it.
    /// </summary>
    [Test]
    public void Replay_HiResAtColumn20OfLine50_ChangesModeAtThatColumn()
    {
        DisplaySwitchState start = DisplaySwitchState.Default.With(DisplaySwitch.Text, false);
        DisplaySwitchEvent[] events = [new(FetchCycle(50, 20), DisplaySwitch.HiRes, true)];
        ScanFrame scan = Scan(CreateFrame(start, events));

        Assert.Multiple(() =>
        {
            Assert.That(scan.Line(49)[39].Mode, Is.EqualTo(ScanMode.LoRes));
            Assert.That(scan.Line(50)[19].Mode, Is.EqualTo(ScanMode.LoRes));
            Assert.That(scan.Line(50)[20].Mode, Is.EqualTo(ScanMode.HiRes));
            Assert.That(scan.Line(51)[0].Mode, Is.EqualTo(ScanMode.HiRes));
        });
    }

    /// <summary>
    /// PAGE2 mid-frame shows page 1 above the flip and page 2 below it.
    /// 80STORE keeps the display on page 1.
    /// </summary>
    [Test]
    public void Replay_Page2Flip_ShowsPage2Below_Unless80StoreIsSet()
    {
        const byte page1Bits = 0x12;
        const byte page2Bits = 0x34;
        CapturedFrame<Pocket2CapturedState> paged = CreateFrame(
            DisplaySwitchState.Default,
            [new DisplaySwitchEvent(FetchCycle(80, 0), DisplaySwitch.Page2, true)],
            fill: state => FillPages(state, page1Bits, page2Bits));
        CapturedFrame<Pocket2CapturedState> stored = CreateFrame(
            DisplaySwitchState.Default.With(DisplaySwitch.Store80, true),
            [new DisplaySwitchEvent(FetchCycle(80, 0), DisplaySwitch.Page2, true)],
            fill: state => FillPages(state, page1Bits, page2Bits));

        ScanFrame pageScan = Scan(paged);
        ScanFrame storedScan = Scan(stored);
        Assert.Multiple(() =>
        {
            Assert.That(pageScan.Line(72)[0].MainBits, Is.EqualTo(page1Bits));
            Assert.That(pageScan.Line(80)[0].MainBits, Is.EqualTo(page2Bits));
            Assert.That(storedScan.Line(72)[0].MainBits, Is.EqualTo(page1Bits));
            Assert.That(storedScan.Line(80)[0].MainBits, Is.EqualTo(page1Bits));
        });
    }

    /// <summary>
    /// ALTCHAR mid-frame changes the glyph bank for later fetches only.
    /// Inverse, flash, and NOFLASH are applied to the glyph row.
    /// </summary>
    [Test]
    public void Replay_AltCharMidFrame_AndFlashRules_AffectOnlyTheGlyphRow()
    {
        const byte primary = 0x11;
        const byte alternate = 0x22;
        DisplaySwitchEvent[] events = [new(FetchCycle(40, 10), DisplaySwitch.AltCharSet, true)];
        CapturedFrame<Pocket2CapturedState> frame = CreateFrame(
            DisplaySwitchState.Default,
            events,
            fill: state =>
            {
                state.MainBuffer.Fill(0xC1);
                SetGlyph(state.GlyphBuffer, 0xC1, primary, altChar: false);
                SetGlyph(state.GlyphBuffer, 0xC1, alternate, altChar: true);
            });
        ScanFrame scan = Scan(frame);

        Assert.Multiple(() =>
        {
            Assert.That(scan.Line(40)[9].MainBits, Is.EqualTo(primary));
            Assert.That(scan.Line(40)[10].MainBits, Is.EqualTo(alternate));
            Assert.That(scan.Line(39)[39].MainBits, Is.EqualTo(primary));
            Assert.That(scan.Line(41)[0].MainBits, Is.EqualTo(alternate));
        });

        Assert.Multiple(() =>
        {
            Assert.That(GlyphBits(0x41, 0x8F, flashOn: true, noFlash: false), Is.EqualTo(0x70));
            Assert.That(GlyphBits(0x41, 0x8F, flashOn: false, noFlash: false), Is.EqualTo(0x0F));
            Assert.That(GlyphBits(0x41, 0x8F, flashOn: true, noFlash: true), Is.EqualTo(0x0F));
            Assert.That(GlyphBits(0x20, 0x8F, flashOn: true, noFlash: false), Is.EqualTo(0x0F));
            Assert.That(GlyphBits(0xC1, 0x8F, flashOn: true, noFlash: false), Is.EqualTo(0x0F));
        });
    }

    /// <summary>
    /// An overflowed log replays what was stored, then the end state from the first dropped cycle.
    /// Replaying that frame twice produces the same scan.
    /// </summary>
    [Test]
    public void Replay_OverflowAppliesEndStateFromFirstDroppedCycle_AndIsIdempotent()
    {
        DisplaySwitchState start = DisplaySwitchState.Default;
        DisplaySwitchState end = start.With(DisplaySwitch.Text, false).With(DisplaySwitch.HiRes, true);
        uint droppedAt = FetchCycle(50, 20);
        CapturedFrame<Pocket2CapturedState> frame = CreateFrame(
            start,
            [new DisplaySwitchEvent(FetchCycle(30, 0), DisplaySwitch.Text, false)],
            overflowed: true,
            endSwitches: end,
            firstDropped: droppedAt);
        var scanner = new Pocket2VideoScanner();
        var scan = new ScanFrame();
        scanner.Scan(frame, scan);

        Assert.Multiple(() =>
        {
            Assert.That(scan.Line(29)[39].Mode, Is.EqualTo(ScanMode.Text40));
            Assert.That(scan.Line(30)[0].Mode, Is.EqualTo(ScanMode.LoRes));
            Assert.That(scan.Line(50)[19].Mode, Is.EqualTo(ScanMode.LoRes));
            Assert.That(scan.Line(50)[20].Mode, Is.EqualTo(ScanMode.HiRes));
            Assert.That(scan.Line(51)[0].Mode, Is.EqualTo(ScanMode.HiRes));
        });

        ScanFetch[] fetches = scan.Fetches.ToArray();
        ScanlineFlags[] flags = scan.LineFlagBuffer.ToArray();
        scanner.Scan(frame, scan);
        Assert.Multiple(() =>
        {
            Assert.That(scan.Fetches.ToArray(), Is.EqualTo(fetches));
            Assert.That(scan.LineFlagBuffer.ToArray(), Is.EqualTo(flags));
        });
    }

    /// <summary>
    /// Recorded end-state fields are ignored when the log did not overflow.
    /// </summary>
    [Test]
    public void Replay_IgnoresEndStateWhenTheLogDidNotOverflow()
    {
        DisplaySwitchEvent[] events = [new(FetchCycle(10, 0), DisplaySwitch.Text, false)];
        CapturedFrame<Pocket2CapturedState> plain = CreateFrame(DisplaySwitchState.Default, events);
        CapturedFrame<Pocket2CapturedState> poisoned = CreateFrame(
            DisplaySwitchState.Default,
            events,
            overflowed: false,
            endSwitches: DisplaySwitchState.Default.With(DisplaySwitch.HiRes, true),
            firstDropped: FetchCycle(0, 0));

        AssertSame(Scan(plain), Scan(poisoned));
    }

    /// <summary>
    /// Replayed RGB mode-register bits and AN3 appear on 40-column fetches. ScanMode stays
    /// 40-column when AN3 changes, so composite output is unchanged.
    /// </summary>
    [Test]
    public void Replay_RgbModeAndAn3_AreCarriedOnFortyColumnFetches()
    {
        DisplaySwitchState start = DisplaySwitchState.Default;
        DisplaySwitchEvent[] events =
        [
            new(FetchCycle(10, 5), DisplaySwitch.RgbMode0, false),
            new(FetchCycle(10, 8), DisplaySwitch.DoubleHiRes, false),
        ];
        ScanFrame scan = Scan(CreateFrame(start, events));

        Assert.Multiple(() =>
        {
            Assert.That(scan.Line(10)[4].Mode, Is.EqualTo(ScanMode.Text40));
            Assert.That(scan.Line(10)[4].RgbMode, Is.EqualTo(3));
            Assert.That(scan.Line(10)[4].An3On, Is.False);
            Assert.That(scan.Line(10)[5].RgbMode0, Is.False);
            Assert.That(scan.Line(10)[5].RgbMode1, Is.True);
            Assert.That(scan.Line(10)[5].RgbMode, Is.EqualTo(2));
            Assert.That(scan.Line(10)[5].Mode, Is.EqualTo(ScanMode.Text40));
            Assert.That(scan.Line(10)[8].An3On, Is.True);
            Assert.That(scan.Line(10)[8].Mode, Is.EqualTo(ScanMode.Text40));
            Assert.That(scan.Line(10)[8].RgbMode, Is.EqualTo(2));
        });
    }

    /// <summary>
    /// Foreground/background 40-column text and hi-res carry the raw auxiliary color byte.
    /// AN3-on 40-column fetches still store zero auxiliary bits.
    /// </summary>
    [Test]
    public void ForegroundBackgroundFetches_CarryRawAuxColorBytes()
    {
        DisplaySwitchState textFb = DisplaySwitchState.Default;
        ScanFrame textScan = Scan(CreateFrame(
            textFb,
            hasAux: true,
            fill: state =>
            {
                state.MainBuffer[0] = 0xC1;
                state.AuxBuffer[0] = 0xC3;
                SetGlyph(state.GlyphBuffer, 0xC1, 0x55);
            }));

        DisplaySwitchState textAn3 = DisplaySwitchState.Default.With(DisplaySwitch.DoubleHiRes, false);
        ScanFrame textAn3Scan = Scan(CreateFrame(
            textAn3,
            hasAux: true,
            fill: state =>
            {
                state.MainBuffer[0] = 0xC1;
                state.AuxBuffer[0] = 0xC3;
                SetGlyph(state.GlyphBuffer, 0xC1, 0x55);
            }));

        DisplaySwitchState hiResFb = DisplaySwitchState.Default
            .With(DisplaySwitch.Text, false)
            .With(DisplaySwitch.HiRes, true);
        ScanFrame hiResScan = Scan(CreateFrame(
            hiResFb,
            hasAux: true,
            fill: state =>
            {
                state.MainBuffer[0x2000 - Pocket2CapturedState.BaseAddress] = 0x55;
                state.AuxBuffer[0x2000 - Pocket2CapturedState.BaseAddress] = 0x92;
            }));

        Assert.Multiple(() =>
        {
            Assert.That(textScan.Line(0)[0].Mode, Is.EqualTo(ScanMode.Text40));
            Assert.That(textScan.Line(0)[0].An3On, Is.False);
            Assert.That(textScan.Line(0)[0].MainBits, Is.EqualTo(0x55));
            Assert.That(textScan.Line(0)[0].AuxBits, Is.EqualTo(0xC3));
            Assert.That(textAn3Scan.Line(0)[0].An3On, Is.True);
            Assert.That(textAn3Scan.Line(0)[0].AuxBits, Is.Zero);
            Assert.That(hiResScan.Line(0)[0].Mode, Is.EqualTo(ScanMode.HiRes));
            Assert.That(hiResScan.Line(0)[0].An3On, Is.False);
            Assert.That(hiResScan.Line(0)[0].MainBits, Is.EqualTo(0x55));
            Assert.That(hiResScan.Line(0)[0].AuxBits, Is.EqualTo(0x92));
        });
    }

    /// <summary>
    /// TEXT at the burst sample suppresses the burst and marks the line as text. Graphics lines
    /// have burst only. Mixed text rows have burst and the text flag. A picture-time TEXT flip
    /// changes the following lines.
    /// </summary>
    [Test]
    public void BurstGate_FollowsTextAtTheBlankingSample()
    {
        ScanFrame text = Scan(CreateFrame(DisplaySwitchState.Default));
        ScanFrame graphics = Scan(CreateFrame(DisplaySwitchState.Default.With(DisplaySwitch.Text, false)));
        ScanFrame mixed = Scan(CreateFrame(
            DisplaySwitchState.Default
                .With(DisplaySwitch.Text, false)
                .With(DisplaySwitch.HiRes, true)
                .With(DisplaySwitch.Mixed, true)));
        ScanFrame flipped = Scan(CreateFrame(
            DisplaySwitchState.Default,
            [new DisplaySwitchEvent(FetchCycle(100, 0), DisplaySwitch.Text, false)]));
        ScanFrame flippedInBlanking = Scan(CreateFrame(
            DisplaySwitchState.Default,
            [new DisplaySwitchEvent(BurstCycle(100), DisplaySwitch.Text, false)]));

        Assert.Multiple(() =>
        {
            Assert.That(text.LineFlags.ToArray(), Is.All.EqualTo(ScanlineFlags.Text));
            Assert.That(graphics.LineFlags.ToArray(), Is.All.EqualTo(ScanlineFlags.ColorBurst | ScanlineFlags.LoRes));
            Assert.That(mixed.Line(159)[0].Mode, Is.EqualTo(ScanMode.HiRes));
            Assert.That(mixed.Line(160)[0].Mode, Is.EqualTo(ScanMode.Text40));
            Assert.That(mixed.Line(191)[0].Mode, Is.EqualTo(ScanMode.Text40));
            Assert.That(flipped.LineFlags[100], Is.EqualTo(ScanlineFlags.Text));
            Assert.That(flipped.LineFlags[101], Is.EqualTo(ScanlineFlags.ColorBurst | ScanlineFlags.LoRes));
            Assert.That(flippedInBlanking.LineFlags[99], Is.EqualTo(ScanlineFlags.Text));
            Assert.That(flippedInBlanking.LineFlags[100], Is.EqualTo(ScanlineFlags.ColorBurst | ScanlineFlags.LoRes));
            for (int y = 0; y < 160; y++)
            {
                Assert.That(mixed.LineFlags[y], Is.EqualTo(ScanlineFlags.ColorBurst), $"mixed {y}");
            }

            for (int y = 160; y < ScannerAddress.DisplayLines; y++)
            {
                Assert.That(
                    mixed.LineFlags[y],
                    Is.EqualTo(ScanlineFlags.ColorBurst | ScanlineFlags.Text),
                    $"mixed {y}");
            }
        });

        for (int y = 0; y < ScannerAddress.DisplayLines; y++)
        {
            ScanlineFlags expected = y > 100 ? ScanlineFlags.ColorBurst | ScanlineFlags.LoRes : ScanlineFlags.Text;
            Assert.That(flipped.LineFlags[y], Is.EqualTo(expected), $"line {y}");
        }
    }

    /// <summary>
    /// <see cref="ScanlineFlags.LoRes"/> is set for lo-res and double lo-res rows and clear for
    /// text, mixed text, hi-res, and double hi-res rows, including a HIRES change between rows.
    /// </summary>
    [Test]
    public void LoResFlag_FollowsTheBurstSample_AndIgnoresTextAndHiResRows()
    {
        DisplaySwitchState graphics = DisplaySwitchState.Default.With(DisplaySwitch.Text, false);
        ScanFrame loRes = Scan(CreateFrame(graphics));
        ScanFrame doubleLoRes = Scan(CreateFrame(
            graphics.With(DisplaySwitch.Col80, true),
            hasAux: true));
        ScanFrame hiRes = Scan(CreateFrame(graphics.With(DisplaySwitch.HiRes, true)));
        ScanFrame doubleHiRes = Scan(CreateFrame(
            graphics.With(DisplaySwitch.HiRes, true).With(DisplaySwitch.Col80, true),
            hasAux: true));
        ScanFrame text = Scan(CreateFrame(DisplaySwitchState.Default));
        ScanFrame mixedLoRes = Scan(CreateFrame(graphics.With(DisplaySwitch.Mixed, true)));
        ScanFrame mixedHiRes = Scan(CreateFrame(
            graphics.With(DisplaySwitch.HiRes, true).With(DisplaySwitch.Mixed, true)));
        ScanFrame flipped = Scan(CreateFrame(
            graphics,
            [new DisplaySwitchEvent(BurstCycle(50), DisplaySwitch.HiRes, true)]));

        Assert.Multiple(() =>
        {
            Assert.That(loRes.LineFlags.ToArray(), Is.All.EqualTo(ScanlineFlags.ColorBurst | ScanlineFlags.LoRes));
            Assert.That(doubleLoRes.LineFlags.ToArray(), Is.All.EqualTo(ScanlineFlags.ColorBurst | ScanlineFlags.LoRes));
            Assert.That(hiRes.LineFlags.ToArray(), Is.All.EqualTo(ScanlineFlags.ColorBurst));
            Assert.That(doubleHiRes.LineFlags.ToArray(), Is.All.EqualTo(ScanlineFlags.ColorBurst));
            Assert.That(text.LineFlags.ToArray(), Is.All.EqualTo(ScanlineFlags.Text));
            for (int y = 0; y < 160; y++)
            {
                Assert.That(mixedLoRes.LineFlags[y], Is.EqualTo(ScanlineFlags.ColorBurst | ScanlineFlags.LoRes), $"mixed lo-res {y}");
                Assert.That(mixedHiRes.LineFlags[y], Is.EqualTo(ScanlineFlags.ColorBurst), $"mixed hi-res {y}");
            }

            for (int y = 160; y < ScannerAddress.DisplayLines; y++)
            {
                Assert.That(mixedLoRes.LineFlags[y], Is.EqualTo(ScanlineFlags.ColorBurst | ScanlineFlags.Text), $"mixed text {y}");
                Assert.That(mixedHiRes.LineFlags[y], Is.EqualTo(ScanlineFlags.ColorBurst | ScanlineFlags.Text), $"mixed text {y}");
            }

            for (int y = 0; y < ScannerAddress.DisplayLines; y++)
            {
                ScanlineFlags expected = y >= 50
                    ? ScanlineFlags.ColorBurst
                    : ScanlineFlags.ColorBurst | ScanlineFlags.LoRes;
                Assert.That(flipped.LineFlags[y], Is.EqualTo(expected), $"hires flip {y}");
            }
        });
    }

    /// <summary>
    /// Mutating live RAM and switches after capture does not change the scan.
    /// </summary>
    [Test]
    public void Scan_IgnoresLiveRamAndSwitchesMutatedAfterCapture()
    {
        var ram = new byte[0x10000];
        ram[0x0400] = 0xC1;
        VideoDevice video = CreateVideo(ram);
        video.CaptureAndPublishForTest(1);
        DisplaySwitchLogSlot slot = video.GetReadySwitchLogSlot();
        SetGlyph(slot.CapturedState.GlyphBuffer, 0xC1, 0x5A);
        SetGlyph(slot.CapturedState.GlyphBuffer, 0xFF, 0x01);
        var frame = new CapturedFrame<Pocket2CapturedState>(
            slot.Sequence,
            slot.Cycle,
            0,
            slot.CapturedState,
            slot.Events,
            slot.Count,
            slot.LogOverflowed,
            slot.EndSwitches,
            slot.FirstDroppedCycleInFrame);
        var scanner = new Pocket2VideoScanner();
        var scan = new ScanFrame();
        scanner.Scan(frame, scan);
        ScanFetch[] before = scan.Fetches.ToArray();

        ram.AsSpan().Fill(0xFF);
        video.Record(DisplaySwitch.Text, false);
        video.Record(DisplaySwitch.HiRes, true);
        scanner.Scan(frame, scan);

        Assert.Multiple(() =>
        {
            Assert.That(before[0].MainBits, Is.EqualTo(0x5A));
            Assert.That(before[0].Mode, Is.EqualTo(ScanMode.Text40));
            Assert.That(scan.Fetches.ToArray(), Is.EqualTo(before));
        });
    }

    /// <summary>
    /// Text80 and double hi-res take aux bits from captured aux RAM even with 80STORE and PAGE2 set.
    /// Without aux memory, those modes fall back to the 40-column sibling.
    /// </summary>
    [Test]
    public void AuxFetches_ReadCapturedAuxRam_AndFallBackWithoutIt()
    {
        const byte mainGlyph = 0x55;
        const byte auxGlyph = 0x2A;
        DisplaySwitchState text80 = DisplaySwitchState.Default
            .With(DisplaySwitch.Col80, true)
            .With(DisplaySwitch.Store80, true)
            .With(DisplaySwitch.Page2, true);
        CapturedFrame<Pocket2CapturedState> textFrame = CreateFrame(
            text80,
            hasAux: true,
            fill: state =>
            {
                state.MainBuffer.Fill(0xC1);
                state.AuxBuffer.Fill(0xC2);
                SetGlyph(state.GlyphBuffer, 0xC1, mainGlyph);
                SetGlyph(state.GlyphBuffer, 0xC2, auxGlyph);
            });
        ScanFrame textScan = Scan(textFrame);

        DisplaySwitchState dhgr = DisplaySwitchState.Default
            .With(DisplaySwitch.Text, false)
            .With(DisplaySwitch.HiRes, true)
            .With(DisplaySwitch.Col80, true)
            .With(DisplaySwitch.DoubleHiRes, true)
            .With(DisplaySwitch.Store80, true)
            .With(DisplaySwitch.Page2, true);
        CapturedFrame<Pocket2CapturedState> dhgrFrame = CreateFrame(
            dhgr,
            hasAux: true,
            fill: state =>
            {
                state.MainBuffer[0x2000 - Pocket2CapturedState.BaseAddress] = 0x81;
                state.AuxBuffer[0x2000 - Pocket2CapturedState.BaseAddress] = 0x16;
                state.MainBuffer[0x4000 - Pocket2CapturedState.BaseAddress] = 0x7F;
            });
        ScanFrame dhgrScan = Scan(dhgrFrame);

        ScanFrame textFallback = Scan(CreateFrame(
            text80,
            hasAux: false,
            fill: state =>
            {
                state.MainBuffer.Fill(0xC1);
                SetGlyph(state.GlyphBuffer, 0xC1, mainGlyph);
            }));
        ScanFrame hiresFallback = Scan(CreateFrame(
            dhgr.With(DisplaySwitch.Store80, false).With(DisplaySwitch.Page2, false),
            hasAux: false,
            fill: state => state.MainBuffer[0x2000 - Pocket2CapturedState.BaseAddress] = 0x81));
        ScanFrame loResFallback = Scan(CreateFrame(
            DisplaySwitchState.Default
                .With(DisplaySwitch.Text, false)
                .With(DisplaySwitch.Col80, true)
                .With(DisplaySwitch.DoubleHiRes, true),
            hasAux: false,
            fill: state => state.MainBuffer[0] = 0xAB));

        Assert.Multiple(() =>
        {
            Assert.That(textScan.Line(0)[0].Mode, Is.EqualTo(ScanMode.Text80));
            Assert.That(textScan.Line(0)[0].MainBits, Is.EqualTo(mainGlyph));
            Assert.That(textScan.Line(0)[0].AuxBits, Is.EqualTo(auxGlyph));
            Assert.That(dhgrScan.Line(0)[0].Mode, Is.EqualTo(ScanMode.DoubleHiRes));
            Assert.That(dhgrScan.Line(0)[0].MainBits, Is.EqualTo(0x01));
            Assert.That(dhgrScan.Line(0)[0].AuxBits, Is.EqualTo(0x16));
            Assert.That(dhgrScan.Line(0)[0].Bit7, Is.True);
            Assert.That(textFallback.Line(0)[0].Mode, Is.EqualTo(ScanMode.Text40));
            Assert.That(textFallback.Line(0)[0].MainBits, Is.EqualTo(mainGlyph));
            Assert.That(textFallback.Line(0)[0].AuxBits, Is.Zero);
            Assert.That(hiresFallback.Line(0)[0].Mode, Is.EqualTo(ScanMode.HiRes));
            Assert.That(hiresFallback.Line(0)[0].MainBits, Is.EqualTo(0x01));
            Assert.That(hiresFallback.Line(0)[0].Bit7, Is.True);
            Assert.That(loResFallback.Line(0)[0].Mode, Is.EqualTo(ScanMode.LoRes));
            Assert.That(loResFallback.Line(0)[0].MainBits, Is.EqualTo(0xAB));
            Assert.That(loResFallback.Line(0)[0].Bit7, Is.False);
        });
    }

    /// <summary>
    /// A synthetic write applied at a text row shows the old bytes above it and the new bytes below it.
    /// An empty write log matches a frame with no writes attached.
    /// </summary>
    [Test]
    public void WriteLog_AppliesBytesAtTheirCycle_AndAnEmptyLogMatchesNoMerge()
    {
        const byte oldBits = 0x10;
        const byte newBits = 0x20;
        var writes = new VideoWriteEvent[ScannerAddress.FetchesPerLine];
        DisplaySwitchState start = DisplaySwitchState.Default;
        for (int column = 0; column < writes.Length; column++)
        {
            ushort address = ScannerAddress.Compute(20, ScannerAddress.HorizontalBlankCycles + column, start);
            writes[column] = new VideoWriteEvent(FetchCycle(20, 0), address, 0xC2, VideoMemoryBank.Main);
        }

        CapturedFrame<Pocket2CapturedState> rewritten = CreateFrame(
            start,
            writes: writes,
            fill: state =>
            {
                state.MainBuffer.Fill(0xC1);
                SetGlyph(state.GlyphBuffer, 0xC1, oldBits);
                SetGlyph(state.GlyphBuffer, 0xC2, newBits);
            });
        CapturedFrame<Pocket2CapturedState> untouched = CreateFrame(
            start,
            fill: state =>
            {
                state.MainBuffer.Fill(0xC1);
                SetGlyph(state.GlyphBuffer, 0xC1, oldBits);
                SetGlyph(state.GlyphBuffer, 0xC2, newBits);
            });
        untouched.AttachWriteLogForTest([]);

        ScanFrame withWrites = Scan(rewritten);
        ScanFrame noWrites = Scan(CreateFrame(
            start,
            fill: state =>
            {
                state.MainBuffer.Fill(0xC1);
                SetGlyph(state.GlyphBuffer, 0xC1, oldBits);
                SetGlyph(state.GlyphBuffer, 0xC2, newBits);
            }));
        ScanFrame emptyLog = Scan(untouched);

        Assert.Multiple(() =>
        {
            Assert.That(withWrites.Line(16)[0].MainBits, Is.EqualTo(oldBits));
            Assert.That(withWrites.Line(19)[39].MainBits, Is.EqualTo(oldBits));
            Assert.That(withWrites.Line(20)[0].MainBits, Is.EqualTo(newBits));
            Assert.That(withWrites.Line(23)[39].MainBits, Is.EqualTo(newBits));
            Assert.That(withWrites.Line(24)[0].MainBits, Is.EqualTo(oldBits));
            Assert.That(noWrites.Line(20)[0].MainBits, Is.EqualTo(oldBits));
        });
        AssertSame(noWrites, emptyLog);
    }

    /// <summary>
    /// Scanning allocates nothing over 1,000 iterations after warm-up.
    /// </summary>
    [Test]
    public void Scan_AllocatesZeroBytes_For1000IterationsAfterWarmup()
    {
        CapturedFrame<Pocket2CapturedState> frame = CreateFrame(
            DisplaySwitchState.Default.With(DisplaySwitch.Text, false),
            [new DisplaySwitchEvent(FetchCycle(40, 5), DisplaySwitch.HiRes, true)],
            hasAux: true,
            writes: [new VideoWriteEvent(FetchCycle(10, 0), 0x0400, 0x5A, VideoMemoryBank.Main)],
            fill: state =>
            {
                state.MainBuffer.Fill(0x3C);
                state.AuxBuffer.Fill(0xA5);
            });
        var scanner = new Pocket2VideoScanner();
        var destination = new ScanFrame();
        for (int i = 0; i < 32; i++)
        {
            scanner.Scan(frame, destination);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            scanner.Scan(frame, destination);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.That(allocated, Is.Zero);
    }

    /// <summary>
    /// Measures one scan and enforces the 40 µs budget in the perf category.
    /// </summary>
    /// <remarks>
    /// Under default tiered compilation the timed loop stays in tier-0 code. This probe re-runs
    /// itself in a child process with <c>DOTNET_TieredCompilation=0</c>, matching the 4a, 4b, and
    /// 4c probes. The child warms the scanner for a quarter second, then reports the median of
    /// several batches.
    /// </remarks>
    [Test]
    [Category("Perf")]
    [Explicit("Non-CI perf probe for scan cost.")]
    public void Scan_PerScanCost_IsAtMostFortyMicroseconds()
    {
        if (Environment.GetEnvironmentVariable("DOTNET_TieredCompilation") != "0")
        {
            RunOptimizedProbe();
            return;
        }

        CapturedFrame<Pocket2CapturedState> frame = CreatePerfFrame();
        var scanner = new Pocket2VideoScanner();
        var destination = new ScanFrame();
        const int batch = 64;
        const int measuredBatches = 11;

        long warmupStart = Stopwatch.GetTimestamp();
        long warmupTicks = Stopwatch.Frequency / 4;
        while (Stopwatch.GetTimestamp() - warmupStart < warmupTicks)
        {
            _ = TimeScanBatch(scanner, frame, destination, batch);
        }

        var samples = new double[measuredBatches];
        for (int call = 0; call < measuredBatches; call++)
        {
            long ticks = TimeScanBatch(scanner, frame, destination, batch);
            samples[call] = ticks * (1_000_000d / Stopwatch.Frequency) / batch;
        }

        Array.Sort(samples);
        double median = samples[measuredBatches / 2];
        string report =
            $"Scan cost: {median:F2} µs/scan (median of {measuredBatches} optimized batches; min {samples[0]:F2}, max {samples[measuredBatches - 1]:F2}; sink {scanSink:X2})";
        Console.WriteLine(report);
        TestContext.Out.WriteLine(report);
        Assert.That(median, Is.LessThanOrEqualTo(40d));
    }

    /// <summary>
    /// Re-runs this probe in a child process compiled with tiered compilation off.
    /// </summary>
    private static void RunOptimizedProbe()
    {
        string assemblyPath = typeof(Pocket2VideoScannerTests).Assembly.Location;
        const string filter =
            "FullyQualifiedName=BadMango.Emulator.Devices.Tests.Pocket2VideoScannerTests.Scan_PerScanCost_IsAtMostFortyMicroseconds";
        var start = new ProcessStartInfo
        {
            FileName = "dotnet",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add("test");
        start.ArgumentList.Add(assemblyPath);
        start.ArgumentList.Add("--filter");
        start.ArgumentList.Add(filter);
        start.ArgumentList.Add("--nologo");
        start.ArgumentList.Add("--logger");
        start.ArgumentList.Add("console;verbosity=detailed");
        start.Environment["DOTNET_TieredCompilation"] = "0";

        using Process process = Process.Start(start)
            ?? throw new InvalidOperationException("Failed to start the optimized scan probe.");
        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(120_000))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail("Optimized scan probe did not finish within 120 seconds.");
        }

        string stdout = stdoutTask.GetAwaiter().GetResult();
        string stderr = stderrTask.GetAwaiter().GetResult();
        TestContext.Out.WriteLine(stdout);
        if (stderr.Length > 0)
        {
            TestContext.Out.WriteLine(stderr);
        }

        Assert.That(process.ExitCode, Is.Zero, stdout + stderr);
    }

    /// <summary>
    /// Times one batch of scans. The sink read keeps the scan from being removed.
    /// </summary>
    /// <param name="scanner">The scanner under test.</param>
    /// <param name="frame">The captured frame to replay.</param>
    /// <param name="destination">The reused scan buffer.</param>
    /// <param name="count">How many scans to time.</param>
    /// <returns>Elapsed timestamp ticks.</returns>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long TimeScanBatch(
        Pocket2VideoScanner scanner,
        CapturedFrame<Pocket2CapturedState> frame,
        ScanFrame destination,
        int count)
    {
        byte sink = 0;
        long started = Stopwatch.GetTimestamp();
        for (int i = 0; i < count; i++)
        {
            scanner.Scan(frame, destination);
            sink ^= destination.Line(0)[0].MainBits;
        }

        long elapsed = Stopwatch.GetTimestamp() - started;
        scanSink = sink;
        return elapsed;
    }

    private static CapturedFrame<Pocket2CapturedState> CreatePerfFrame()
    {
        DisplaySwitchState start = DisplaySwitchState.Default
            .With(DisplaySwitch.Text, false)
            .With(DisplaySwitch.HiRes, true)
            .With(DisplaySwitch.Mixed, true)
            .With(DisplaySwitch.Col80, true);
        return CreateFrame(
            start,
            [
                new DisplaySwitchEvent(FetchCycle(20, 8), DisplaySwitch.AltCharSet, true),
                new DisplaySwitchEvent(FetchCycle(90, 15), DisplaySwitch.Page2, true),
                new DisplaySwitchEvent(FetchCycle(140, 3), DisplaySwitch.Text, true),
            ],
            hasAux: true,
            fill: state =>
            {
                Span<byte> main = state.MainBuffer;
                Span<byte> aux = state.AuxBuffer;
                for (int i = 0; i < main.Length; i++)
                {
                    main[i] = (byte)((i * 17) + 3);
                    aux[i] = (byte)(main[i] ^ 0x5A);
                }

                DefaultCharacterRom.RomData.CopyTo(state.GlyphBuffer);
            });
    }

    private static byte GlyphBits(byte charCode, byte romBits, bool flashOn, bool noFlash)
    {
        DisplaySwitchState start = DisplaySwitchState.Default.With(DisplaySwitch.NoFlash1, noFlash);
        CapturedFrame<Pocket2CapturedState> frame = CreateFrame(
            start,
            flashOn: flashOn,
            fill: state =>
            {
                state.MainBuffer[0] = charCode;
                SetGlyph(state.GlyphBuffer, charCode, romBits);
            });
        return Scan(frame).Line(0)[0].MainBits;
    }

    private static void FillPages(Pocket2CapturedState state, byte page1Bits, byte page2Bits)
    {
        state.MainBuffer.Slice(0, 0x400).Fill(0xC1);
        state.MainBuffer.Slice(0x400, 0x400).Fill(0xC2);
        SetGlyph(state.GlyphBuffer, 0xC1, page1Bits);
        SetGlyph(state.GlyphBuffer, 0xC2, page2Bits);
    }

    private static void SetGlyph(Span<byte> glyphs, byte charCode, byte bits, bool altChar = false)
    {
        int bank = altChar ? CharacterDevice.CharacterSetSize : 0;
        for (int row = 0; row < GlyphRows; row++)
        {
            glyphs[bank + (charCode * GlyphRows) + row] = bits;
        }
    }

    private static ScanFrame Scan(CapturedFrame<Pocket2CapturedState> frame)
    {
        var destination = new ScanFrame();
        new Pocket2VideoScanner().Scan(frame, destination);
        return destination;
    }

    private static void AssertSame(ScanFrame left, ScanFrame right)
    {
        Assert.Multiple(() =>
        {
            Assert.That(left.Fetches.ToArray(), Is.EqualTo(right.Fetches.ToArray()));
            Assert.That(left.LineFlagBuffer.ToArray(), Is.EqualTo(right.LineFlagBuffer.ToArray()));
        });
    }

    private static CapturedFrame<Pocket2CapturedState> CreateFrame(
        DisplaySwitchState start,
        DisplaySwitchEvent[]? events = null,
        bool hasAux = false,
        bool flashOn = false,
        bool overflowed = false,
        DisplaySwitchState endSwitches = default,
        uint firstDropped = 0,
        VideoWriteEvent[]? writes = null,
        Action<Pocket2CapturedState>? fill = null)
    {
        DisplaySwitchEvent[] log = events ?? [];
        var slot = new DisplaySwitchLogSlot(Math.Max(log.Length, 1));
        slot.Reset(start);
        slot.CapturedState.HasAux = hasAux;
        slot.CapturedState.FlashOn = flashOn;
        fill?.Invoke(slot.CapturedState);
        var frame = new CapturedFrame<Pocket2CapturedState>(
            1,
            1,
            0,
            slot.CapturedState,
            log,
            log.Length,
            overflowed,
            endSwitches,
            firstDropped);
        if (writes is not null)
        {
            frame.AttachWriteLogForTest(writes);
        }

        return frame;
    }

    private static uint FetchCycle(int y, int column) =>
        (uint)((ScannerAddress.VBlankLines + y) * ScannerAddress.CyclesPerLine)
        + (uint)ScannerAddress.HorizontalBlankCycles
        + (uint)column;

    private static uint BurstCycle(int y) =>
        (uint)((ScannerAddress.VBlankLines + y) * ScannerAddress.CyclesPerLine)
        + (uint)ScannerAddress.ColorBurstCycle;

    private static VideoDevice CreateVideo(byte[] ram)
    {
        var scheduler = new Mock<IScheduler>();
        scheduler.SetupGet(s => s.Now).Returns(0ul);
        var context = new Mock<IEventContext>();
        context.SetupGet(c => c.Scheduler).Returns(scheduler.Object);
        context.SetupGet(c => c.Bus).Returns(Mock.Of<IMemoryBus>());
        context.Setup(c => c.GetComponent<IMainMemoryProvider>()).Returns(new FakeMainMemory(ram));

        var video = new VideoDevice();
        video.Initialize(context.Object);
        return video;
    }

    private sealed class FakeMainMemory(byte[] memory) : IMainMemoryProvider
    {
        public ReadOnlyMemory<byte> MainRam => memory;

        public byte ReadMainRam(ushort address) => memory[address];
    }
}