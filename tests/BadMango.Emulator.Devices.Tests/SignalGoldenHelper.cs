// <copyright file="SignalGoldenHelper.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.CompilerServices;

/// <summary>
/// Loads, writes, and builds the signal-golden matrix.
/// </summary>
/// <remarks>
/// The cells are the scan-golden matrix: the step-1 reference memory, every mode, both pages,
/// and ALTCHAR and flash where those switches change text. A signal does not depend on the
/// monitor, so the payload is the composite dots and the copied line flags.
/// </remarks>
public static class SignalGoldenHelper
{
    /// <summary>
    /// Environment variable that rewrites the checked-in signal goldens.
    /// </summary>
    public const string UpdateGoldenEnvironmentVariable = "BPE_UPDATE_SIGNAL_GOLDENS";

    private const int HeaderBytes = 16;
    private static readonly byte[] Magic = "BPESIG01"u8.ToArray();

    /// <summary>
    /// Gets the checked-in path of one signal golden.
    /// </summary>
    /// <param name="mode">The video mode.</param>
    /// <param name="isPage2">Whether page 2 is selected.</param>
    /// <param name="useAltCharSet">Whether ALTCHAR is on.</param>
    /// <param name="flashOn">Whether flashing characters are shown.</param>
    /// <returns>The absolute path of the gzip file.</returns>
    public static string GetGoldenPath(VideoMode mode, bool isPage2, bool useAltCharSet, bool flashOn)
    {
        string fileName = GetFileName(mode, isPage2, useAltCharSet, flashOn);
        string outputDirectory = Path.Join(AppContext.BaseDirectory, "Goldens", "Signal");
        if (Directory.Exists(outputDirectory))
        {
            return Path.Join(outputDirectory, fileName);
        }

        return Path.Join(GetSourceGoldenDirectory(), fileName);
    }

    /// <summary>
    /// Generates one matrix cell.
    /// </summary>
    /// <param name="mode">The video mode.</param>
    /// <param name="isPage2">Whether page 2 is selected.</param>
    /// <param name="useAltCharSet">Whether ALTCHAR is on.</param>
    /// <param name="flashOn">Whether flashing characters are shown.</param>
    /// <returns>The composite signal of the shared reference memory.</returns>
    public static Composite560Signal GenerateCell(VideoMode mode, bool isPage2, bool useAltCharSet, bool flashOn)
    {
        ScanFrame scan = ScanGoldenHelper.ScanCell(mode, isPage2, useAltCharSet, flashOn);
        var signal = new Composite560Signal();
        new Composite560Out().GenerateSignal(scan, signal);
        return signal;
    }

    /// <summary>
    /// Serializes a signal into the golden payload.
    /// </summary>
    /// <param name="signal">The signal to store.</param>
    /// <returns>The uncompressed golden bytes. Dot words are little-endian.</returns>
    public static byte[] Serialize(Composite560Signal signal)
    {
        int lines = signal.Lines;
        int stride = signal.StrideWords;
        var payload = new byte[HeaderBytes + (lines * ((stride * sizeof(ulong)) + 1))];
        Magic.CopyTo(payload.AsSpan(0, Magic.Length));
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(8, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(10, 2), (ushort)lines);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(12, 2), (ushort)signal.DotsPerLine);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(14, 2), (ushort)stride);
        ReadOnlySpan<ulong> dots = signal.Dots.Span;
        ReadOnlySpan<ScanlineFlags> flags = signal.LineFlags.Span;
        int offset = HeaderBytes;
        for (int y = 0; y < lines; y++)
        {
            int word = y * stride;
            for (int index = 0; index < stride; index++)
            {
                BinaryPrimitives.WriteUInt64LittleEndian(payload.AsSpan(offset, sizeof(ulong)), dots[word + index]);
                offset += sizeof(ulong);
            }

            payload[offset++] = (byte)flags[y];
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
    /// <exception cref="InvalidDataException">Thrown when the payload header does not match this signal.</exception>
    public static byte[] Load(VideoMode mode, bool isPage2, bool useAltCharSet, bool flashOn)
    {
        string path = GetGoldenPath(mode, isPage2, useAltCharSet, flashOn);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Signal golden not found: {path}", path);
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
        string outputPath = Path.Join(AppContext.BaseDirectory, "Goldens", "Signal", fileName);
        if (!string.Equals(Path.GetFullPath(sourcePath), Path.GetFullPath(outputPath), StringComparison.OrdinalIgnoreCase))
        {
            WriteCompressed(outputPath, payload);
        }
    }

    private static void Validate(byte[] payload, string path)
    {
        if (payload.Length < HeaderBytes || !payload.AsSpan(0, Magic.Length).SequenceEqual(Magic))
        {
            throw new InvalidDataException($"Signal golden '{path}' does not start with the BPESIG01 header.");
        }

        ushort version = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(8, 2));
        ushort lines = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(10, 2));
        ushort dotsPerLine = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(12, 2));
        ushort stride = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(14, 2));
        int expected = HeaderBytes + (lines * ((stride * sizeof(ulong)) + 1));
        if (version != 1
            || lines != ScannerAddress.DisplayLines
            || dotsPerLine != Composite560Signal.ActiveDotsPerLine
            || stride != Composite560Signal.WordsPerLine
            || payload.Length != expected)
        {
            throw new InvalidDataException(
                $"Signal golden '{path}' has version {version}, {lines} lines, {dotsPerLine} dots, stride {stride}, and {payload.Length} bytes.");
        }
    }

    private static string GetFileName(VideoMode mode, bool isPage2, bool useAltCharSet, bool flashOn)
    {
        string page = isPage2 ? "p2" : "p1";
        string alt = useAltCharSet ? "altchar1" : "altchar0";
        string flash = flashOn ? "flash1" : "flash0";
        return $"{mode}_{page}_{alt}_{flash}.signal.gz";
    }

    private static string GetSourceGoldenDirectory([CallerFilePath] string helperSourcePath = "")
    {
        string? projectDirectory = Path.GetDirectoryName(helperSourcePath);
        if (!string.IsNullOrEmpty(projectDirectory)
            && File.Exists(Path.Join(projectDirectory, "BadMango.Emulator.Devices.Tests.csproj")))
        {
            return Path.Join(projectDirectory, "Goldens", "Signal");
        }

        return Path.Join(Environment.CurrentDirectory, "tests", "BadMango.Emulator.Devices.Tests", "Goldens", "Signal");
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