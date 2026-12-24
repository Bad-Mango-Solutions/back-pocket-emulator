// <copyright file="RgbGoldenHelper.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

using BadMango.Emulator.Devices.Interfaces;
using BadMango.Emulator.Rendering;

/// <summary>
/// Builds the RGB mode goldens and the frames those goldens pin.
/// </summary>
public static class RgbGoldenHelper
{
    /// <summary>
    /// Environment variable that rewrites the checked-in RGB goldens.
    /// </summary>
    public const string UpdateGoldenEnvironmentVariable = "BPE_UPDATE_RGB_GOLDENS";

    /// <summary>
    /// Mode names that each have one RGB golden.
    /// </summary>
    public static readonly string[] Modes =
    [
        "hires",
        "hires_pair",
        "hires_isolated",
        "fb_hires",
        "lores",
        "double_lores",
        "text",
        "fb_text",
        "dhgr_140",
        "dhgr_160",
        "dhgr_560",
        "dhgr_mixed",
    ];

    /// <summary>
    /// Gets a value indicating whether the goldens should be rewritten.
    /// </summary>
    public static bool UpdateRequested =>
        string.Equals(Environment.GetEnvironmentVariable(UpdateGoldenEnvironmentVariable), "1", StringComparison.Ordinal);

    /// <summary>
    /// Renders one mode through <see cref="RgbOut"/> and <see cref="RgbFrameProvider"/>.
    /// </summary>
    /// <param name="mode">A name from <see cref="Modes"/>.</param>
    /// <returns>The 560×384 finished BGRA pixels.</returns>
    public static uint[] Render(string mode)
    {
        RgbSignal signal = Generate(mode);
        var provider = new RgbFrameProvider(new RgbOptions { HiResDecode = DecodeFor(mode) });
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

    /// <summary>
    /// Generates one mode through <see cref="RgbOut"/> without the RGB monitor.
    /// </summary>
    /// <param name="mode">A name from <see cref="Modes"/>.</param>
    /// <returns>The signal pixels, still on the Video-7 table.</returns>
    public static uint[] RenderSignal(string mode) => Generate(mode).Pixels.ToArray();

    /// <summary>
    /// Writes the raw pixels and a PNG for one mode.
    /// </summary>
    /// <param name="mode">A name from <see cref="Modes"/>.</param>
    /// <param name="pixels">The finished BGRA pixels.</param>
    public static void Write(string mode, uint[] pixels)
    {
        WriteCompressed(Path.Join(GetSourceGoldenDirectory(), mode + ".bgra.gz"), MemoryMarshal.AsBytes(pixels.AsSpan()));
        int height = ScannerAddress.DisplayLines * 2;
        File.WriteAllBytes(Path.Join(GetSourceGoldenDirectory(), mode + ".png"), PngWriter.Encode(pixels, RgbSignal.ActiveWidth, height));
        string outputDirectory = Path.Join(AppContext.BaseDirectory, "Goldens", "Rgb");
        Directory.CreateDirectory(outputDirectory);
        WriteCompressed(Path.Join(outputDirectory, mode + ".bgra.gz"), MemoryMarshal.AsBytes(pixels.AsSpan()));
        File.WriteAllBytes(Path.Join(outputDirectory, mode + ".png"), PngWriter.Encode(pixels, RgbSignal.ActiveWidth, height));
    }

    /// <summary>
    /// Loads the checked-in raw pixels for one mode.
    /// </summary>
    /// <param name="mode">A name from <see cref="Modes"/>.</param>
    /// <returns>The golden pixels.</returns>
    public static uint[] Load(string mode)
    {
        string path = GetGoldenPath(mode + ".bgra.gz");
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"RGB golden not found: {path}", path);
        }

        using var input = File.OpenRead(path);
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var memory = new MemoryStream();
        gzip.CopyTo(memory);
        byte[] bytes = memory.ToArray();
        var pixels = new uint[bytes.Length / sizeof(uint)];
        MemoryMarshal.Cast<byte, uint>(bytes).CopyTo(pixels);
        return pixels;
    }

    /// <summary>
    /// Creates the captured frame for one golden mode.
    /// </summary>
    /// <param name="mode">A name from <see cref="Modes"/>.</param>
    /// <returns>The captured frame.</returns>
    public static CapturedFrame<Pocket2CapturedState> CreateFrame(string mode) =>
        mode switch
        {
            "hires" or "hires_pair" or "hires_isolated" => CreateHiResFrame(),
            "fb_hires" => CreateForegroundBackgroundHiResFrame(),
            "lores" => CreateLoResFrame(),
            "double_lores" => CreateDoubleLoResFrame(),
            "text" => CreateTextFrame(an3On: true, foregroundBackground: false),
            "fb_text" => CreateTextFrame(an3On: false, foregroundBackground: true),
            "dhgr_140" => CreateDoubleHiResFrame(mode: 0, mixedText: false),
            "dhgr_160" => CreateDoubleHiResFrame(mode: 1, mixedText: false),
            "dhgr_560" => CreateDoubleHiResFrame(mode: 3, mixedText: false),
            "dhgr_mixed" => CreateDoubleHiResFrame(mode: 2, mixedText: true),
            _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown RGB golden mode."),
        };

    private static RgbSignal Generate(string mode)
    {
        ScanFrame scan = Scan(CreateFrame(mode));
        var signal = new RgbSignal();
        new RgbOut().GenerateSignal(scan, signal);
        return signal;
    }

    private static Video7HiResDecode DecodeFor(string mode) =>
        mode switch
        {
            "hires_pair" => Video7HiResDecode.PairFill,
            "hires_isolated" => Video7HiResDecode.IsolatedBit,
            _ => Video7HiResDecode.SelectiveFill,
        };

    private static ScanFrame Scan(CapturedFrame<Pocket2CapturedState> frame)
    {
        var scan = new ScanFrame();
        new Pocket2VideoScanner().Scan(frame, scan);
        return scan;
    }

    private static CapturedFrame<Pocket2CapturedState> CreateHiResFrame()
    {
        DisplaySwitchState start = DisplaySwitchState.Default
            .With(DisplaySwitch.Text, false)
            .With(DisplaySwitch.HiRes, true)
            .With(DisplaySwitch.DoubleHiRes, false);
        return CreateCaptured(
            start,
            hasAux: true,
            fill: state =>
            {
                for (int y = 0; y < ScannerAddress.DisplayLines; y++)
                {
                    for (int column = 0; column < ScannerAddress.FetchesPerLine; column++)
                    {
                        ushort address = ScannerAddress.Compute(y, ScannerAddress.HorizontalBlankCycles + column, start);
                        int index = address - Pocket2CapturedState.BaseAddress;
                        byte bits = (column % 4) switch
                        {
                            0 => 0x11,
                            1 => 0x03,
                            2 => 0x0A,
                            _ => 0x1B,
                        };
                        if (((column + y) & 2) != 0)
                        {
                            bits |= 0x80;
                        }

                        state.MainBuffer[index] = bits;
                    }
                }
            });
    }

    private static CapturedFrame<Pocket2CapturedState> CreateForegroundBackgroundHiResFrame()
    {
        DisplaySwitchState start = DisplaySwitchState.Default
            .With(DisplaySwitch.Text, false)
            .With(DisplaySwitch.HiRes, true);
        return CreateCaptured(
            start,
            hasAux: true,
            fill: state =>
            {
                for (int y = 0; y < ScannerAddress.DisplayLines; y++)
                {
                    for (int column = 0; column < ScannerAddress.FetchesPerLine; column++)
                    {
                        ushort address = ScannerAddress.Compute(y, ScannerAddress.HorizontalBlankCycles + column, start);
                        int index = address - Pocket2CapturedState.BaseAddress;
                        state.MainBuffer[index] = 0x55;
                        state.AuxBuffer[index] = (byte)(0x12 + ((column + (y / 16)) & 0x0F));
                    }
                }
            });
    }

    private static CapturedFrame<Pocket2CapturedState> CreateLoResFrame()
    {
        DisplaySwitchState start = DisplaySwitchState.Default
            .With(DisplaySwitch.Text, false)
            .With(DisplaySwitch.HiRes, false)
            .With(DisplaySwitch.DoubleHiRes, false);
        return CreateCaptured(
            start,
            hasAux: true,
            fill: state =>
            {
                for (int y = 0; y < ScannerAddress.DisplayLines; y++)
                {
                    for (int column = 0; column < ScannerAddress.FetchesPerLine; column++)
                    {
                        ushort address = ScannerAddress.Compute(y, ScannerAddress.HorizontalBlankCycles + column, start);
                        int index = address - Pocket2CapturedState.BaseAddress;
                        int low = column & 0x0F;
                        int high = (column + 8) & 0x0F;
                        state.MainBuffer[index] = (byte)((high << 4) | low);
                    }
                }
            });
    }

    private static CapturedFrame<Pocket2CapturedState> CreateDoubleLoResFrame()
    {
        DisplaySwitchState start = DisplaySwitchState.Default
            .With(DisplaySwitch.Text, false)
            .With(DisplaySwitch.HiRes, false)
            .With(DisplaySwitch.Col80, true)
            .With(DisplaySwitch.DoubleHiRes, true);
        return CreateCaptured(
            start,
            hasAux: true,
            fill: state =>
            {
                for (int y = 0; y < ScannerAddress.DisplayLines; y++)
                {
                    for (int column = 0; column < ScannerAddress.FetchesPerLine; column++)
                    {
                        ushort address = ScannerAddress.Compute(y, ScannerAddress.HorizontalBlankCycles + column, start);
                        int index = address - Pocket2CapturedState.BaseAddress;
                        int auxLow = column & 0x0F;
                        int auxHigh = (column + 3) & 0x0F;
                        int mainLow = (column + 5) & 0x0F;
                        int mainHigh = (column + 10) & 0x0F;
                        state.AuxBuffer[index] = (byte)((auxHigh << 4) | auxLow);
                        state.MainBuffer[index] = (byte)((mainHigh << 4) | mainLow);
                    }
                }
            });
    }

    private static CapturedFrame<Pocket2CapturedState> CreateDoubleHiResFrame(int mode, bool mixedText)
    {
        DisplaySwitchState start = DisplaySwitchState.Default
            .With(DisplaySwitch.Text, false)
            .With(DisplaySwitch.HiRes, true)
            .With(DisplaySwitch.Col80, true)
            .With(DisplaySwitch.DoubleHiRes, true)
            .With(DisplaySwitch.Mixed, mixedText)
            .With(DisplaySwitch.RgbMode0, (mode & 1) != 0)
            .With(DisplaySwitch.RgbMode1, (mode & 2) != 0);
        return CreateCaptured(
            start,
            hasAux: true,
            fill: state =>
            {
                for (int y = 0; y < ScannerAddress.DisplayLines; y++)
                {
                    bool textRow = mixedText && ScannerAddress.IsMixedTextLine(y);
                    for (int column = 0; column < ScannerAddress.FetchesPerLine; column++)
                    {
                        ushort address = ScannerAddress.Compute(y, ScannerAddress.HorizontalBlankCycles + column, start);
                        int index = address - Pocket2CapturedState.BaseAddress;
                        if (textRow)
                        {
                            continue;
                        }

                        FillDoubleHiResCell(state, index, mode, y, column);
                    }
                }

                if (!mixedText)
                {
                    return;
                }

                for (int row = 20; row < 24; row++)
                {
                    WriteText80(state.AuxBuffer, state.MainBuffer, row, string.Empty);
                }

                WriteText80(state.AuxBuffer, state.MainBuffer, 20, "POCKET2E RGB DHGR");
                WriteText80(state.AuxBuffer, state.MainBuffer, 21, "MIXED WITH 80 COL");
                WriteInverse80(state.AuxBuffer, state.MainBuffer, 22, "INVERSE TEXT ROW");
            });
    }

    private static void FillDoubleHiResCell(Pocket2CapturedState state, int index, int mode, int y, int column)
    {
        if (mode == 1)
        {
            int auxLow = (column + y) & 0x0F;
            int auxHigh = (column + y + 5) & 0x0F;
            int mainLow = (column + y + 9) & 0x0F;
            int mainHigh = (column + y + 12) & 0x0F;
            state.AuxBuffer[index] = (byte)((auxHigh << 4) | auxLow);
            state.MainBuffer[index] = (byte)((mainHigh << 4) | mainLow);
            return;
        }

        byte aux = (byte)(((column * 3) + y) & 0x7F);
        byte main = (byte)(((column * 5) + (y * 2) + 1) & 0x7F);
        if (mode == 2)
        {
            bool colorByte = ((column + (y / 8)) & 1) == 0;
            if (colorByte)
            {
                aux |= 0x80;
                main |= 0x80;
            }
        }
        else if (((column + y) & 3) == 0)
        {
            aux |= 0x80;
            main |= 0x80;
        }

        state.AuxBuffer[index] = aux;
        state.MainBuffer[index] = main;
    }

    private static void WriteText80(Span<byte> aux, Span<byte> main, int row, string text)
    {
        for (int i = 0; i < 80; i++)
        {
            int column = i / 2;
            ushort address = ScannerAddress.Compute(row * 8, ScannerAddress.HorizontalBlankCycles + column, DisplaySwitchState.Default);
            int index = address - Pocket2CapturedState.BaseAddress;
            byte code = 0xA0;
            if (i >= 4 && i < 4 + text.Length)
            {
                char ch = text[i - 4];
                code = ch == ' ' ? (byte)0xA0 : (byte)(0x80 + ch);
            }

            if ((i & 1) == 0)
            {
                aux[index] = code;
            }
            else
            {
                main[index] = code;
            }
        }
    }

    private static void WriteInverse80(Span<byte> aux, Span<byte> main, int row, string text)
    {
        for (int i = 0; i < 80; i++)
        {
            int column = i / 2;
            ushort address = ScannerAddress.Compute(row * 8, ScannerAddress.HorizontalBlankCycles + column, DisplaySwitchState.Default);
            int index = address - Pocket2CapturedState.BaseAddress;
            byte code = 0xA0;
            if (i >= 4 && i < 4 + text.Length)
            {
                code = (byte)(text[i - 4] & 0x3F);
            }

            if ((i & 1) == 0)
            {
                aux[index] = code;
            }
            else
            {
                main[index] = code;
            }
        }
    }

    private static CapturedFrame<Pocket2CapturedState> CreateTextFrame(bool an3On, bool foregroundBackground)
    {
        DisplaySwitchState start = DisplaySwitchState.Default
            .With(DisplaySwitch.Text, true)
            .With(DisplaySwitch.DoubleHiRes, !an3On)
            .With(DisplaySwitch.NoFlash2, false);
        return CreateCaptured(
            start,
            hasAux: true,
            fill: state =>
            {
                DefaultCharacterRom.RomData.CopyTo(state.GlyphBuffer);
                state.MainBuffer.Fill(0xA0);
                state.AuxBuffer.Fill(foregroundBackground ? (byte)0xF0 : (byte)0x00);
                WriteText(state.MainBuffer, 0, "POCKET2E RGB");
                WriteText(state.MainBuffer, 2, an3On ? "40 COLUMN TEXT" : "F/B 40 COL TEXT");
                WriteInverse(state.MainBuffer, 4, "INVERSE TEXT");
                for (int row = 8; row < 24; row++)
                {
                    for (int column = 0; column < 40; column++)
                    {
                        int index = TextIndex(row, column);
                        state.MainBuffer[index] = (byte)(0xC1 + ((row + column) % 26));
                        if (foregroundBackground)
                        {
                            int foreground = (column % 15) + 1;
                            int background = (row + column) & 0x0F;
                            state.AuxBuffer[index] = (byte)((foreground << 4) | background);
                        }
                    }
                }
            });
    }

    private static void WriteText(Span<byte> main, int row, string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            byte code = ch == ' ' ? (byte)0xA0 : (byte)(0x80 + ch);
            main[TextIndex(row, i + 2)] = code;
        }
    }

    private static void WriteInverse(Span<byte> main, int row, string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            // Inverse uppercase letters are $00-$1F. The ASCII letter codes $40-$5F are flashing.
            byte code = (byte)(text[i] & 0x3F);
            main[TextIndex(row, i + 2)] = code;
        }
    }

    private static int TextIndex(int row, int column)
    {
        ushort address = ScannerAddress.Compute(row * 8, ScannerAddress.HorizontalBlankCycles + column, DisplaySwitchState.Default);
        return address - Pocket2CapturedState.BaseAddress;
    }

    private static CapturedFrame<Pocket2CapturedState> CreateCaptured(
        DisplaySwitchState start,
        bool hasAux,
        Action<Pocket2CapturedState> fill)
    {
        var slot = new DisplaySwitchLogSlot(1);
        slot.Reset(start);
        slot.CapturedState.HasAux = hasAux;
        slot.CapturedState.FlashOn = false;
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

    private static string GetGoldenPath(string fileName)
    {
        string outputDirectory = Path.Join(AppContext.BaseDirectory, "Goldens", "Rgb");
        string outputPath = Path.Join(outputDirectory, fileName);
        return File.Exists(outputPath) ? outputPath : Path.Join(GetSourceGoldenDirectory(), fileName);
    }

    private static string GetSourceGoldenDirectory([CallerFilePath] string helperSourcePath = "")
    {
        string? projectDirectory = Path.GetDirectoryName(helperSourcePath);
        if (!string.IsNullOrEmpty(projectDirectory)
            && File.Exists(Path.Join(projectDirectory, "BadMango.Emulator.Devices.Tests.csproj")))
        {
            return Path.Join(projectDirectory, "Goldens", "Rgb");
        }

        return Path.Join(Environment.CurrentDirectory, "tests", "BadMango.Emulator.Devices.Tests", "Goldens", "Rgb");
    }

    private static void WriteCompressed(string path, ReadOnlySpan<byte> payload)
    {
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using var output = File.Create(path);
        using var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true);
        gzip.Write(payload);
    }
}