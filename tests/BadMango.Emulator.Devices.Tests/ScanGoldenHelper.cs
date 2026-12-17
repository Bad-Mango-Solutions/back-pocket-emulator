// <copyright file="ScanGoldenHelper.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.CompilerServices;

/// <summary>
/// Loads, writes, and builds the scan-golden matrix.
/// </summary>
/// <remarks>
/// The memory pattern matches <c>ReferenceGoldenHelper.CreateReferenceVideoMemory</c>. Devices tests
/// do not reference the rendering tests, so the pattern is reproduced here and must stay in step
/// with that fixture. A scan does not depend on the monitor, so each cell is one mode, page,
/// ALTCHAR value, and flash phase.
/// </remarks>
public static class ScanGoldenHelper
{
    /// <summary>
    /// Environment variable that rewrites the checked-in scan goldens.
    /// </summary>
    public const string UpdateGoldenEnvironmentVariable = "BPE_UPDATE_SCAN_GOLDENS";

    private const int HeaderBytes = 14;
    private static readonly byte[] Magic = "BPESCAN1"u8.ToArray();

    /// <summary>
    /// Gets the checked-in path of one scan golden.
    /// </summary>
    /// <param name="mode">The video mode.</param>
    /// <param name="isPage2">Whether page 2 is selected.</param>
    /// <param name="useAltCharSet">Whether ALTCHAR is on.</param>
    /// <param name="flashOn">Whether flashing characters are shown.</param>
    /// <returns>The absolute path of the gzip file.</returns>
    public static string GetGoldenPath(VideoMode mode, bool isPage2, bool useAltCharSet, bool flashOn)
    {
        string fileName = GetFileName(mode, isPage2, useAltCharSet, flashOn);
        string outputDirectory = Path.Join(AppContext.BaseDirectory, "Goldens", "Scan");
        if (Directory.Exists(outputDirectory))
        {
            return Path.Join(outputDirectory, fileName);
        }

        return Path.Join(GetSourceGoldenDirectory(), fileName);
    }

    /// <summary>
    /// Scans one matrix cell.
    /// </summary>
    /// <param name="mode">The video mode.</param>
    /// <param name="isPage2">Whether page 2 is selected.</param>
    /// <param name="useAltCharSet">Whether ALTCHAR is on.</param>
    /// <param name="flashOn">Whether flashing characters are shown.</param>
    /// <returns>The scan of the shared reference memory.</returns>
    public static ScanFrame ScanCell(VideoMode mode, bool isPage2, bool useAltCharSet, bool flashOn)
    {
        (byte[] mainMemory, byte[] auxMemory) = CreateReferenceVideoMemory(isPage2);
        var slot = new DisplaySwitchLogSlot(1);
        slot.Reset(SwitchesFor(mode, isPage2, useAltCharSet));
        mainMemory.AsSpan(Pocket2CapturedState.BaseAddress, Pocket2CapturedState.MemorySize).CopyTo(slot.CapturedState.MainBuffer);
        auxMemory.AsSpan(Pocket2CapturedState.BaseAddress, Pocket2CapturedState.MemorySize).CopyTo(slot.CapturedState.AuxBuffer);
        DefaultCharacterRom.RomData.CopyTo(slot.CapturedState.GlyphBuffer);
        slot.CapturedState.HasAux = true;
        slot.CapturedState.FlashOn = flashOn;
        var frame = new CapturedFrame<Pocket2CapturedState>(
            1,
            1,
            0,
            slot.CapturedState,
            slot.Events,
            0,
            false);
        var scan = new ScanFrame();
        new Pocket2VideoScanner().Scan(frame, scan);
        return scan;
    }

    /// <summary>
    /// Serializes a scan into the golden payload.
    /// </summary>
    /// <param name="scan">The scan to store.</param>
    /// <returns>The uncompressed golden bytes.</returns>
    public static byte[] Serialize(ScanFrame scan)
    {
        int fetches = ScannerAddress.FetchesPerLine;
        int lines = ScannerAddress.DisplayLines;
        var payload = new byte[HeaderBytes + (lines * (1 + (fetches * 4)))];
        Magic.CopyTo(payload.AsSpan(0, Magic.Length));
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(8, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(10, 2), (ushort)lines);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(12, 2), (ushort)fetches);
        int offset = HeaderBytes;
        ReadOnlySpan<ScanlineFlags> flags = scan.LineFlags;
        for (int y = 0; y < lines; y++)
        {
            payload[offset++] = (byte)flags[y];
            ReadOnlySpan<ScanFetch> line = scan.Line(y);
            for (int column = 0; column < fetches; column++)
            {
                ScanFetch fetch = line[column];
                payload[offset++] = fetch.MainBits;
                payload[offset++] = fetch.AuxBits;
                payload[offset++] = fetch.Bit7 ? (byte)1 : (byte)0;
                payload[offset++] = (byte)fetch.Mode;
            }
        }

        return payload;
    }

    /// <summary>
    /// Loads one checked-in golden.
    /// </summary>
    /// <param name="mode">The video mode.</param>
    /// <param name="isPage2">Whether page 2 is selected.</param>
    /// <param name="useAltCharSet">Whether ALTCHAR is on.</param>
    /// <param name="flashOn">Whether flashing characters are shown.</param>
    /// <returns>The uncompressed golden payload.</returns>
    /// <exception cref="FileNotFoundException">Thrown when the golden file is missing.</exception>
    /// <exception cref="InvalidDataException">Thrown when the payload header does not match this scanner.</exception>
    public static byte[] Load(VideoMode mode, bool isPage2, bool useAltCharSet, bool flashOn)
    {
        string path = GetGoldenPath(mode, isPage2, useAltCharSet, flashOn);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Scan golden not found: {path}", path);
        }

        using var input = File.OpenRead(path);
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var memory = new MemoryStream();
        gzip.CopyTo(memory);
        byte[] payload = memory.ToArray();
        Validate(payload, path);
        return payload;
    }

    /// <summary>
    /// Writes one golden to the checked-in folder and to the build output.
    /// </summary>
    /// <param name="mode">The video mode.</param>
    /// <param name="isPage2">Whether page 2 is selected.</param>
    /// <param name="useAltCharSet">Whether ALTCHAR is on.</param>
    /// <param name="flashOn">Whether flashing characters are shown.</param>
    /// <param name="payload">The uncompressed golden payload.</param>
    public static void Write(VideoMode mode, bool isPage2, bool useAltCharSet, bool flashOn, byte[] payload)
    {
        string fileName = GetFileName(mode, isPage2, useAltCharSet, flashOn);
        string sourcePath = Path.Join(GetSourceGoldenDirectory(), fileName);
        WriteCompressed(sourcePath, payload);
        string outputPath = Path.Join(AppContext.BaseDirectory, "Goldens", "Scan", fileName);
        if (!string.Equals(Path.GetFullPath(sourcePath), Path.GetFullPath(outputPath), StringComparison.OrdinalIgnoreCase))
        {
            WriteCompressed(outputPath, payload);
        }
    }

    /// <summary>
    /// Enumerates the scan-golden cells. Graphics-only modes do not vary ALTCHAR or flash.
    /// </summary>
    /// <returns>The mode, page, ALTCHAR, and flash combinations.</returns>
    public static IEnumerable<(VideoMode Mode, bool IsPage2, bool UseAltCharSet, bool FlashOn)> EnumerateCells()
    {
        VideoMode[] modes =
        [
            VideoMode.Text40,
            VideoMode.Text80,
            VideoMode.LoRes,
            VideoMode.DoubleLoRes,
            VideoMode.HiRes,
            VideoMode.DoubleHiRes,
            VideoMode.LoResMixed,
            VideoMode.DoubleLoResMixed,
            VideoMode.HiResMixed,
            VideoMode.DoubleHiResMixed,
        ];

        foreach (VideoMode mode in modes)
        {
            bool includesText = mode is VideoMode.Text40
                or VideoMode.Text80
                or VideoMode.LoResMixed
                or VideoMode.DoubleLoResMixed
                or VideoMode.HiResMixed
                or VideoMode.DoubleHiResMixed;
            foreach (bool isPage2 in new[] { false, true })
            {
                if (!includesText)
                {
                    yield return (mode, isPage2, false, false);
                    continue;
                }

                foreach (bool useAltCharSet in new[] { false, true })
                {
                    foreach (bool flashOn in new[] { false, true })
                    {
                        yield return (mode, isPage2, useAltCharSet, flashOn);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Creates the deterministic main and auxiliary video RAM shared with the reference goldens.
    /// </summary>
    /// <param name="isPage2">Whether to bias the pattern for page 2.</param>
    /// <returns>The main and auxiliary memories for the current frame.</returns>
    public static (byte[] MainMemory, byte[] AuxMemory) CreateReferenceVideoMemory(bool isPage2)
    {
        var mainMemory = new byte[ushort.MaxValue + 1];
        var auxMemory = new byte[ushort.MaxValue + 1];

        for (int address = 0x0400; address <= 0x5FFF; address++)
        {
            int pageOffset = address - 0x0400;
            int basePattern = ((pageOffset * 17) + (isPage2 ? 0x5A : 0x2A) + (address >> 2)) & 0xFF;

            byte mainValue = (byte)basePattern;
            byte auxValue = (byte)(mainValue ^ 0x55);

            if (address >= 0x0400 && address < 0x0800)
            {
                int row = (address - 0x0400) / 128;
                int col = (address - 0x0400) % 128;
                mainValue = (byte)(((row * 29) + (col * 13) + (isPage2 ? 0x5A : 0x10)) & 0xFF);
                auxValue = (byte)((mainValue + 0x3C) & 0xFF);
            }
            else if (address >= 0x0800 && address < 0x0C00)
            {
                int row = (address - 0x0800) / 128;
                int col = (address - 0x0800) % 128;
                mainValue = (byte)(((row * 19) + (col * 7) + (isPage2 ? 0xA5 : 0x3C)) & 0xFF);
                auxValue = (byte)((mainValue ^ 0xA5) & 0xFF);
            }
            else if (address >= 0x2000 && address <= 0x3FFF)
            {
                int scanline = (address - 0x2000) >> 6;
                int byteCol = (address - 0x2000) & 0x3F;
                byte hiResPattern = (byte)(((byteCol * 9) ^ (scanline * 13) ^ (isPage2 ? 0xAA : 0x55)) & 0x7F);
                hiResPattern |= (byte)(((byteCol ^ scanline) & 1) == 0 ? 0x80 : 0x00);

                if ((byteCol & 3) == 0)
                {
                    hiResPattern |= 0x03;
                }

                mainValue = hiResPattern;
                auxValue = (byte)(~hiResPattern & 0xFF);
            }
            else if (address >= 0x4000 && address <= 0x5FFF)
            {
                int scanline = (address - 0x4000) >> 6;
                int byteCol = (address - 0x4000) & 0x3F;
                byte hiResPattern = (byte)(((byteCol * 11) ^ (scanline * 17) ^ (isPage2 ? 0x55 : 0xAA)) & 0x7F);
                hiResPattern |= (byte)(((byteCol + scanline) & 1) == 0 ? 0x00 : 0x80);

                if ((byteCol & 5) == 1)
                {
                    hiResPattern |= 0x40;
                }

                if ((byteCol & 7) == 2)
                {
                    hiResPattern &= unchecked((byte)~0x20);
                }

                mainValue = hiResPattern;
                auxValue = (byte)(hiResPattern ^ 0x3C);
            }

            mainMemory[address] = mainValue;
            auxMemory[address] = auxValue;
        }

        return (mainMemory, auxMemory);
    }

    private static DisplaySwitchState SwitchesFor(VideoMode mode, bool isPage2, bool useAltCharSet)
    {
        bool text = mode is VideoMode.Text40 or VideoMode.Text80;
        bool mixed = mode is VideoMode.LoResMixed
            or VideoMode.DoubleLoResMixed
            or VideoMode.HiResMixed
            or VideoMode.DoubleHiResMixed;
        bool hires = mode is VideoMode.HiRes
            or VideoMode.HiResMixed
            or VideoMode.DoubleHiRes
            or VideoMode.DoubleHiResMixed;
        bool column80 = mode is VideoMode.Text80
            or VideoMode.DoubleLoRes
            or VideoMode.DoubleLoResMixed
            or VideoMode.DoubleHiRes
            or VideoMode.DoubleHiResMixed;

        // NOFLASH2 is on at power-up. Clear it so the flash phase changes alternate-bank glyphs,
        // matching the reference fixture's no-flash switches both off.
        return DisplaySwitchState.Default
            .With(DisplaySwitch.NoFlash2, false)
            .With(DisplaySwitch.Text, text)
            .With(DisplaySwitch.Mixed, mixed)
            .With(DisplaySwitch.HiRes, hires)
            .With(DisplaySwitch.Col80, column80)
            .With(DisplaySwitch.Page2, isPage2)
            .With(DisplaySwitch.AltCharSet, useAltCharSet);
    }

    private static void Validate(byte[] payload, string path)
    {
        if (payload.Length < HeaderBytes || !payload.AsSpan(0, Magic.Length).SequenceEqual(Magic))
        {
            throw new InvalidDataException($"Scan golden '{path}' does not start with the BPESCAN1 header.");
        }

        ushort lines = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(10, 2));
        ushort fetches = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(12, 2));
        int expected = HeaderBytes + (lines * (1 + (fetches * 4)));
        if (lines != ScannerAddress.DisplayLines || fetches != ScannerAddress.FetchesPerLine || payload.Length != expected)
        {
            throw new InvalidDataException(
                $"Scan golden '{path}' has {lines} lines, {fetches} fetches, and {payload.Length} bytes.");
        }
    }

    private static string GetFileName(VideoMode mode, bool isPage2, bool useAltCharSet, bool flashOn)
    {
        string page = isPage2 ? "p2" : "p1";
        string alt = useAltCharSet ? "altchar1" : "altchar0";
        string flash = flashOn ? "flash1" : "flash0";
        return $"{mode}_{page}_{alt}_{flash}.scan.gz";
    }

    private static string GetSourceGoldenDirectory([CallerFilePath] string helperSourcePath = "")
    {
        string? projectDirectory = Path.GetDirectoryName(helperSourcePath);
        if (!string.IsNullOrEmpty(projectDirectory)
            && File.Exists(Path.Join(projectDirectory, "BadMango.Emulator.Devices.Tests.csproj")))
        {
            return Path.Join(projectDirectory, "Goldens", "Scan");
        }

        return Path.Join(Environment.CurrentDirectory, "tests", "BadMango.Emulator.Devices.Tests", "Goldens", "Scan");
    }

    private static void WriteCompressed(string path, byte[] payload)
    {
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using var output = File.Create(path);
        using var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true);
        gzip.Write(payload, 0, payload.Length);
    }
}