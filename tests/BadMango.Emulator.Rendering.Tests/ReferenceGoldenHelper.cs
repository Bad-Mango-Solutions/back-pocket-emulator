// <copyright file="ReferenceGoldenHelper.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering.Tests;

using System.Buffers.Binary;
using System.IO.Compression;

using BadMango.Emulator.Devices;

/// <summary>
/// Provides helpers for loading frozen reference frames for the video pipeline golden set.
/// </summary>
public static class ReferenceGoldenHelper
{
    private const int CanonicalWidth = 560;
    private const int CanonicalHeight = 384;
    private const int BytesPerPixel = 4;
    private const int PixelCount = CanonicalWidth * CanonicalHeight;

    /// <summary>
    /// Gets the full path to the frozen reference frame for a matrix cell.
    /// </summary>
    /// <param name="mode">The video mode.</param>
    /// <param name="isPage2">Whether page 2 is active.</param>
    /// <param name="colorKey">The phosphor name used in the golden file name, such as <c>White</c>.</param>
    /// <param name="useAltCharSet">Whether the alternate character set is enabled.</param>
    /// <param name="flashState">Whether flashing text is currently active.</param>
    /// <returns>The path to the golden gzip file.</returns>
    public static string GetGoldenPath(
        VideoMode mode,
        bool isPage2,
        string colorKey,
        bool useAltCharSet,
        bool flashState)
    {
        string fileName = GetGoldenFileName(mode, isPage2, colorKey, useAltCharSet, flashState);
        string directory = GetGoldenDirectory();
        return Path.Join(directory, fileName);
    }

    /// <summary>
    /// Loads a reference frame from the frozen set for the given matrix cell.
    /// Each pixel is a little-endian BGRA word.
    /// </summary>
    /// <param name="mode">The video mode.</param>
    /// <param name="isPage2">Whether page 2 is active.</param>
    /// <param name="colorKey">The phosphor name used in the golden file name, such as <c>White</c>.</param>
    /// <param name="useAltCharSet">Whether the alternate character set is enabled.</param>
    /// <param name="flashState">Whether flashing text is currently active.</param>
    /// <returns>The pixel buffer for the stored reference frame.</returns>
    public static uint[] LoadReferenceFrame(
        VideoMode mode,
        bool isPage2,
        string colorKey,
        bool useAltCharSet,
        bool flashState)
    {
        string filePath = GetGoldenPath(mode, isPage2, colorKey, useAltCharSet, flashState);
        if (!File.Exists(filePath))
        {
            throw new FileNotFoundException($"Reference golden not found: {filePath}", filePath);
        }

        using var input = File.OpenRead(filePath);
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var memoryStream = new MemoryStream();
        gzip.CopyTo(memoryStream);

        byte[] rawPixels = memoryStream.ToArray();
        if (rawPixels.Length != PixelCount * BytesPerPixel)
        {
            throw new InvalidOperationException(
                $"Reference frame '{filePath}' has {rawPixels.Length} bytes but expected {PixelCount * BytesPerPixel} bytes.");
        }

        var pixels = new uint[PixelCount];
        for (int i = 0; i < PixelCount; i++)
        {
            pixels[i] = BinaryPrimitives.ReadUInt32LittleEndian(rawPixels.AsSpan(i * BytesPerPixel, BytesPerPixel));
        }

        return pixels;
    }

    /// <summary>
    /// Creates the deterministic main and auxiliary video RAM shared by the reference goldens.
    /// </summary>
    /// <param name="isPage2">Whether to bias the pattern for page 2.</param>
    /// <returns>The main and auxiliary memories for the current frame.</returns>
    /// <remarks>
    /// The pattern covers every display byte the original renderer read. Step 6's parity test
    /// passes this same fixture to the new scanner so both paths see identical video RAM.
    /// </remarks>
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

    private static string GetGoldenFileName(
        VideoMode mode,
        bool isPage2,
        string colorKey,
        bool useAltCharSet,
        bool flashState)
    {
        string page = isPage2 ? "p2" : "p1";
        string alt = useAltCharSet ? "altchar1" : "altchar0";
        string flash = flashState ? "flash1" : "flash0";
        return $"{mode}_{page}_{colorKey}_{alt}_{flash}.bgra.gz";
    }

    private static string GetGoldenDirectory()
    {
        string baseDirectory = AppContext.BaseDirectory;
        string outputGoldenDirectory = Path.Join(baseDirectory, "Goldens", "Reference");
        if (Directory.Exists(outputGoldenDirectory))
        {
            return outputGoldenDirectory;
        }

        string currentDirectory = Environment.CurrentDirectory;
        string localGoldenDirectory = Path.Join(currentDirectory, "tests", "BadMango.Emulator.Rendering.Tests", "Goldens", "Reference");
        if (Directory.Exists(localGoldenDirectory))
        {
            return localGoldenDirectory;
        }

        string repositoryGoldenDirectory = Path.Join(currentDirectory, "Goldens", "Reference");
        if (Directory.Exists(repositoryGoldenDirectory))
        {
            return repositoryGoldenDirectory;
        }

        return outputGoldenDirectory;
    }
}