// <copyright file="RgbTextSofteningTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using BadMango.Emulator.Devices.Interfaces;
using BadMango.Emulator.Rendering;

/// <summary>
/// RGB monitor softening of text black and white.
/// </summary>
[TestFixture]
public sealed class RgbTextSofteningTests
{
    /// <summary>
    /// 40-column text through the RGB monitor uses softened black and white, including inverse.
    /// The signal itself stays on the Video-7 table.
    /// </summary>
    [Test]
    public void Text40_SoftensBlackAndWhite_AndLeavesSignalPure()
    {
        RgbSignal signal = Generate(TextFrame(an3On: true, col80: false, glyph: 0x40, aux: 0x00));
        uint[] provided = Provide(signal);
        Assert.Multiple(() =>
        {
            Assert.That(Pixel(signal, 0, 0), Is.EqualTo(0xFFFFFFFFu));
            Assert.That(Pixel(signal, 2, 0), Is.EqualTo(0xFF000000u));
            Assert.That(provided[0], Is.EqualTo(DisplayColors.WhitePhosphor));
            Assert.That(provided[2], Is.EqualTo(DisplayColors.Black));
            Assert.That(provided[signal.Stride], Is.EqualTo(DisplayColors.WhitePhosphor));
            Assert.That(provided[signal.Stride + 2], Is.EqualTo(DisplayColors.Black));
            Assert.That(signal.TextFetches(0)[0], Is.True);
        });

        RgbSignal inverse = Generate(TextFrame(an3On: true, col80: false, glyph: 0x3F, aux: 0x00));
        uint[] inverseProvided = Provide(inverse);
        Assert.Multiple(() =>
        {
            Assert.That(Pixel(inverse, 0, 0), Is.EqualTo(0xFF000000u));
            Assert.That(Pixel(inverse, 2, 0), Is.EqualTo(0xFFFFFFFFu));
            Assert.That(inverseProvided[0], Is.EqualTo(DisplayColors.Black));
            Assert.That(inverseProvided[2], Is.EqualTo(DisplayColors.WhitePhosphor));
            Assert.That(inverseProvided[inverse.Stride], Is.EqualTo(DisplayColors.Black));
            Assert.That(inverseProvided[inverse.Stride + 2], Is.EqualTo(DisplayColors.WhitePhosphor));
        });
    }

    /// <summary>
    /// 80-column text through the RGB monitor uses softened black and white.
    /// </summary>
    [Test]
    public void Text80_SoftensBlackAndWhite()
    {
        RgbSignal signal = Generate(TextFrame(an3On: true, col80: true, glyph: 0x40, aux: 0x40));
        uint[] provided = Provide(signal);
        Assert.Multiple(() =>
        {
            Assert.That(Pixel(signal, 0, 0), Is.EqualTo(0xFFFFFFFFu));
            Assert.That(Pixel(signal, 1, 0), Is.EqualTo(0xFF000000u));
            Assert.That(Pixel(signal, 7, 0), Is.EqualTo(0xFFFFFFFFu));
            Assert.That(provided[0], Is.EqualTo(DisplayColors.WhitePhosphor));
            Assert.That(provided[1], Is.EqualTo(DisplayColors.Black));
            Assert.That(provided[7], Is.EqualTo(DisplayColors.WhitePhosphor));
            Assert.That(provided[signal.Stride], Is.EqualTo(DisplayColors.WhitePhosphor));
            Assert.That(provided[signal.Stride + 1], Is.EqualTo(DisplayColors.Black));
            Assert.That(provided[signal.Stride + 7], Is.EqualTo(DisplayColors.WhitePhosphor));
            Assert.That(signal.TextFetches(0)[0], Is.True);
        });
    }

    /// <summary>
    /// Foreground/background text softens only black and white. Other colors stay on the table.
    /// </summary>
    [Test]
    public void ForegroundBackgroundText_SoftensOnlyBlackAndWhite()
    {
        RgbSignal blackWhite = Generate(TextFrame(an3On: false, col80: false, glyph: 0x40, aux: 0xF0));
        uint[] blackWhiteProvided = Provide(blackWhite);
        RgbSignal colors = Generate(TextFrame(an3On: false, col80: false, glyph: 0x40, aux: 0xC1));
        uint[] colorsProvided = Provide(colors);
        Assert.Multiple(() =>
        {
            Assert.That(Pixel(blackWhite, 0, 0), Is.EqualTo(0xFFFFFFFFu));
            Assert.That(Pixel(blackWhite, 2, 0), Is.EqualTo(0xFF000000u));
            Assert.That(blackWhiteProvided[0], Is.EqualTo(DisplayColors.WhitePhosphor));
            Assert.That(blackWhiteProvided[2], Is.EqualTo(DisplayColors.Black));
            Assert.That(blackWhiteProvided[blackWhite.Stride], Is.EqualTo(DisplayColors.WhitePhosphor));
            Assert.That(blackWhiteProvided[blackWhite.Stride + 2], Is.EqualTo(DisplayColors.Black));
            Assert.That(Pixel(colors, 0, 0), Is.EqualTo(0xFF11DD00u));
            Assert.That(Pixel(colors, 2, 0), Is.EqualTo(0xFFDD0033u));
            Assert.That(colorsProvided[0], Is.EqualTo(0xFF11DD00u));
            Assert.That(colorsProvided[2], Is.EqualTo(0xFFDD0033u));
            Assert.That(colorsProvided[colors.Stride], Is.EqualTo(0xFF11DD00u));
            Assert.That(colorsProvided[colors.Stride + 2], Is.EqualTo(0xFFDD0033u));
        });
    }

    /// <summary>
    /// Mixed-mode text rows soften. The graphics rows keep pure black and white.
    /// </summary>
    [Test]
    public void MixedMode_SoftensTextRowsOnly()
    {
        DisplaySwitchState start = DisplaySwitchState.Default
            .With(DisplaySwitch.Text, false)
            .With(DisplaySwitch.HiRes, false)
            .With(DisplaySwitch.Mixed, true)
            .With(DisplaySwitch.DoubleHiRes, false);
        RgbSignal signal = Generate(CreateFrame(
            start,
            hasAux: true,
            fill: state =>
            {
                state.MainBuffer[0] = 0x0F;
                int textIndex = TextIndex(20, 0);
                state.MainBuffer[textIndex] = 0xC1;
                for (int row = 0; row < 8; row++)
                {
                    state.GlyphBuffer[(0xC1 * 8) + row] = 0x40;
                }
            }));
        uint[] provided = Provide(signal);
        int textY = 160;
        Assert.Multiple(() =>
        {
            Assert.That(ScannerAddress.IsMixedTextLine(0), Is.False);
            Assert.That(ScannerAddress.IsMixedTextLine(textY), Is.True);
            Assert.That(signal.TextFetches(0)[0], Is.False);
            Assert.That(signal.TextFetches(textY)[0], Is.True);
            Assert.That(Pixel(signal, 0, 0), Is.EqualTo(0xFFFFFFFFu));
            Assert.That(provided[0], Is.EqualTo(0xFFFFFFFFu));
            Assert.That(Pixel(signal, 0, textY), Is.EqualTo(0xFFFFFFFFu));
            Assert.That(provided[0], Is.EqualTo(0xFFFFFFFFu));
            Assert.That(provided[signal.Stride], Is.EqualTo(0xFFFFFFFFu));
            int firstTextRow = textY * 2;
            Assert.That(provided[(firstTextRow * signal.Stride) + 0], Is.EqualTo(DisplayColors.WhitePhosphor));
            Assert.That(provided[(firstTextRow * signal.Stride) + 2], Is.EqualTo(DisplayColors.Black));
            Assert.That(provided[((firstTextRow + 1) * signal.Stride) + 0], Is.EqualTo(DisplayColors.WhitePhosphor));
            Assert.That(provided[((firstTextRow + 1) * signal.Stride) + 2], Is.EqualTo(DisplayColors.Black));
        });
    }

    /// <summary>
    /// A mid-line switch from text to graphics softens only the text fetches.
    /// </summary>
    [Test]
    public void MidLineTextGraphicsSwitch_SoftensOnlyTextFetches()
    {
        var scan = new ScanFrame();
        for (int column = 0; column < 20; column++)
        {
            scan.Fetches[column] = new ScanFetch(0x7F, 0, false, ScanMode.Text40, An3On: true);
        }

        for (int column = 20; column < ScannerAddress.FetchesPerLine; column++)
        {
            scan.Fetches[column] = new ScanFetch(0x7F, 0x7F, false, ScanMode.DoubleHiRes, An3On: false);
        }

        var signal = new RgbSignal();
        new RgbOut().GenerateSignal(scan, signal);
        uint[] provided = Provide(signal);
        Assert.Multiple(() =>
        {
            Assert.That(signal.TextFetches(0)[0], Is.True);
            Assert.That(signal.TextFetches(0)[20], Is.False);
            for (int x = 0; x < 20 * RgbSignal.PixelsPerFetch; x++)
            {
                Assert.That(signal.Pixels.Span[x], Is.EqualTo(0xFFFFFFFFu), $"signal text pixel {x}");
                Assert.That(provided[x], Is.EqualTo(DisplayColors.WhitePhosphor), $"text pixel {x}");
                Assert.That(provided[signal.Stride + x], Is.EqualTo(DisplayColors.WhitePhosphor), $"second text pixel {x}");
            }

            for (int x = 20 * RgbSignal.PixelsPerFetch; x < signal.Width; x++)
            {
                Assert.That(signal.Pixels.Span[x], Is.EqualTo(0xFFFFFFFFu), $"signal graphics pixel {x}");
                Assert.That(provided[x], Is.EqualTo(0xFFFFFFFFu), $"graphics pixel {x}");
                Assert.That(provided[signal.Stride + x], Is.EqualTo(0xFFFFFFFFu), $"second graphics pixel {x}");
            }
        });
    }

    /// <summary>
    /// Lo-res, double lo-res, 6-color hi-res, foreground/background hi-res, and
    /// double hi-res keep pure Video-7 black and white.
    /// </summary>
    /// <param name="mode">The graphics golden mode.</param>
    [TestCase("lores")]
    [TestCase("double_lores")]
    [TestCase("hires")]
    [TestCase("fb_hires")]
    [TestCase("dhgr_140")]
    [TestCase("dhgr_160")]
    [TestCase("dhgr_560")]
    public void GraphicsModes_KeepPureBlackAndWhite(string mode)
    {
        uint[] signal = RgbGoldenHelper.RenderSignal(mode);
        uint[] provided = RgbGoldenHelper.Render(mode);
        Assert.That(provided, Has.Length.EqualTo(signal.Length * 2));
        for (int y = 0; y < ScannerAddress.DisplayLines; y++)
        {
            for (int x = 0; x < RgbSignal.ActiveWidth; x++)
            {
                uint expected = signal[(y * RgbSignal.ActiveWidth) + x];
                Assert.That(provided[(y * 2 * RgbSignal.ActiveWidth) + x], Is.EqualTo(expected), $"{mode} first {x},{y}");
                Assert.That(provided[(((y * 2) + 1) * RgbSignal.ActiveWidth) + x], Is.EqualTo(expected), $"{mode} second {x},{y}");
            }
        }
    }

    /// <summary>
    /// Double hi-res keeps pure black and white through the RGB monitor.
    /// Mixed double hi-res text rows soften on both copies of each doubled line.
    /// </summary>
    [Test]
    public void DoubleHiRes_KeepsPureBlackAndWhite_AndMixedTextRowsSoften()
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
        uint[] provided = Provide(signal);
        RgbSignal mixed = Generate(RgbGoldenHelper.CreateFrame("dhgr_mixed"));
        uint[] mixedProvided = Provide(mixed);
        int textY = 160;
        Assert.Multiple(() =>
        {
            Assert.That(signal.TextFetches(0)[0], Is.False);
            Assert.That(Pixel(signal, 0, 0), Is.EqualTo(0xFFFFFFFFu));
            Assert.That(Pixel(signal, 1, 0), Is.EqualTo(0xFF000000u));
            Assert.That(provided[0], Is.EqualTo(0xFFFFFFFFu));
            Assert.That(provided[1], Is.EqualTo(0xFF000000u));
            Assert.That(provided[signal.Stride], Is.EqualTo(0xFFFFFFFFu));
            Assert.That(provided[signal.Stride + 1], Is.EqualTo(0xFF000000u));
            Assert.That(mixed.TextFetches(0)[0], Is.False);
            Assert.That(mixed.TextFetches(textY)[0], Is.True);
            Assert.That(Pixel(mixed, 0, 0), Is.EqualTo(mixedProvided[0]));
            int firstTextRow = textY * 2;
            uint textPixel = Pixel(mixed, 0, textY);
            uint softened = textPixel == 0xFFFFFFFFu ? DisplayColors.WhitePhosphor : DisplayColors.Black;
            Assert.That(textPixel, Is.EqualTo(0xFF000000u).Or.EqualTo(0xFFFFFFFFu));
            Assert.That(mixedProvided[(firstTextRow * mixed.Stride) + 0], Is.EqualTo(softened));
            Assert.That(mixedProvided[((firstTextRow + 1) * mixed.Stride) + 0], Is.EqualTo(softened));
        });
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

    private static uint[] Provide(RgbSignal signal)
    {
        var provider = new RgbFrameProvider();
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

    private static CapturedFrame<Pocket2CapturedState> TextFrame(bool an3On, bool col80, byte glyph, byte aux)
    {
        DisplaySwitchState start = DisplaySwitchState.Default
            .With(DisplaySwitch.Col80, col80)
            .With(DisplaySwitch.DoubleHiRes, !an3On);
        return CreateFrame(
            start,
            hasAux: true,
            fill: state =>
            {
                state.MainBuffer[0] = 0xC1;
                state.AuxBuffer[0] = col80 ? glyph : aux;
                for (int row = 0; row < 8; row++)
                {
                    state.GlyphBuffer[(0xC1 * 8) + row] = glyph;
                    if (col80)
                    {
                        state.GlyphBuffer[(aux * 8) + row] = glyph;
                    }
                }
            });
    }

    private static int TextIndex(int row, int column)
    {
        ushort address = ScannerAddress.Compute(row * 8, ScannerAddress.HorizontalBlankCycles + column, DisplaySwitchState.Default);
        return address - Pocket2CapturedState.BaseAddress;
    }

    private static CapturedFrame<Pocket2CapturedState> CreateFrame(
        DisplaySwitchState start,
        bool hasAux,
        Action<Pocket2CapturedState> fill)
    {
        var slot = new DisplaySwitchLogSlot(1);
        slot.Reset(start);
        slot.CapturedState.HasAux = hasAux;
        DefaultCharacterRom.RomData.CopyTo(slot.CapturedState.GlyphBuffer);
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
}