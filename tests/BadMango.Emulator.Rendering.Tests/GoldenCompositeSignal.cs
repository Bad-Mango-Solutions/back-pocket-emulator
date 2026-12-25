// <copyright file="GoldenCompositeSignal.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering.Tests;

using System.Buffers.Binary;

using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Test-only composite signal. It owns the dot and flag arrays loaded from a signal golden
/// or built by a test.
/// </summary>
public sealed class GoldenCompositeSignal : ICompositeSignal
{
    private const int HeaderBytes = 16;

    private static readonly byte[] Magic = "BPESIG01"u8.ToArray();

    private readonly ulong[] dotWords;
    private readonly ScanlineFlags[] flags;

    /// <summary>
    /// Initializes a new instance of the <see cref="GoldenCompositeSignal"/> class.
    /// </summary>
    /// <param name="dotsPerLine">The number of dots in one active line.</param>
    /// <param name="lines">The number of visible lines.</param>
    /// <param name="strideWords">The number of 64-bit words stored for each line.</param>
    /// <param name="dots">The packed dots, least significant bit first. The signal owns this array.</param>
    /// <param name="lineFlags">One flag value per line. The signal owns this array.</param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="dots"/> or <paramref name="lineFlags"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when a size is negative.</exception>
    /// <exception cref="ArgumentException">Thrown when an array length does not match the geometry.</exception>
    public GoldenCompositeSignal(int dotsPerLine, int lines, int strideWords, ulong[] dots, ScanlineFlags[] lineFlags)
    {
        ArgumentNullException.ThrowIfNull(dots);
        ArgumentNullException.ThrowIfNull(lineFlags);
        if (dotsPerLine < 0 || lines < 0 || strideWords < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(dotsPerLine), "Signal sizes must be non-negative.");
        }

        if (lineFlags.Length != lines)
        {
            throw new ArgumentException("Line flags must contain one value per line.", nameof(lineFlags));
        }

        if (dots.Length != checked(lines * strideWords))
        {
            throw new ArgumentException("Dot words must contain strideWords entries per line.", nameof(dots));
        }

        DotsPerLine = dotsPerLine;
        Lines = lines;
        StrideWords = strideWords;
        dotWords = dots;
        flags = lineFlags;
    }

    /// <summary>
    /// Gets the number of dots in one active line.
    /// </summary>
    /// <value>The width of the dot picture.</value>
    public int DotsPerLine { get; }

    /// <summary>
    /// Gets the number of visible lines.
    /// </summary>
    /// <value>The number of composite scanlines.</value>
    public int Lines { get; }

    /// <summary>
    /// Gets the number of 64-bit words stored for each line.
    /// </summary>
    /// <value>The word stride.</value>
    public int StrideWords { get; }

    /// <summary>
    /// Gets the packed dots, least significant bit first within each word.
    /// </summary>
    /// <value>The dot buffer owned by this signal.</value>
    public ReadOnlyMemory<ulong> Dots => dotWords;

    /// <summary>
    /// Gets one <see cref="ScanlineFlags"/> value per line.
    /// </summary>
    /// <value>The per-line flags owned by this signal.</value>
    public ReadOnlyMemory<ScanlineFlags> LineFlags => flags;

    /// <summary>
    /// Gets the frame sequence. A golden is not a published hub frame.
    /// </summary>
    /// <value>Zero.</value>
    public ulong Sequence => 0;

    /// <summary>
    /// Gets the machine cycle. A golden has no capture cycle.
    /// </summary>
    /// <value>Zero.</value>
    public ulong Cycle => 0;

    /// <summary>
    /// Gets the opaque border color. A golden reports opaque black.
    /// </summary>
    /// <value>Opaque black <c>0xFF000000</c>.</value>
    public uint BorderColor => 0xFF000000;

    /// <summary>
    /// Gets the horizontal term of the source pixel aspect ratio (PAR) hint. A golden reports 1:2 dots.
    /// </summary>
    /// <value>
    /// <c>1</c>: paired with <see cref="PixelAspectY"/> of <c>2</c>. This is not the whole
    /// visible display aspect ratio.
    /// </value>
    public int PixelAspectX => 1;

    /// <summary>
    /// Gets the vertical term of the source pixel aspect ratio (PAR) hint. A golden reports 1:2 dots.
    /// </summary>
    /// <value>
    /// <c>2</c>: each pixel is twice as tall as it is wide. This is not the whole visible
    /// display aspect ratio.
    /// </value>
    public int PixelAspectY => 2;

    /// <summary>
    /// Builds a full-frame signal whose dots vary and whose burst flags alternate.
    /// </summary>
    /// <returns>A 560-dot signal of <see cref="ScannerAddress.DisplayLines"/> lines.</returns>
    public static GoldenCompositeSignal ExerciseFrame()
    {
        int lines = ScannerAddress.DisplayLines;
        int strideWords = Composite560Signal.WordsPerLine;
        var dots = new ulong[lines * strideWords];
        for (int i = 0; i < dots.Length; i++)
        {
            dots[i] = 0x0123456789ABCDEFUL ^ ((ulong)i * 0x9E3779B97F4A7C15UL);
        }

        var lineFlags = new ScanlineFlags[lines];
        for (int y = 0; y < lineFlags.Length; y++)
        {
            lineFlags[y] = (y & 1) == 0 ? ScanlineFlags.ColorBurst : ScanlineFlags.None;
        }

        return new GoldenCompositeSignal(Composite560Signal.ActiveDotsPerLine, lines, strideWords, dots, lineFlags);
    }

    /// <summary>
    /// Loads a <c>BPESIG01</c> payload into a signal.
    /// </summary>
    /// <param name="payload">The uncompressed golden bytes.</param>
    /// <param name="path">The path used in error messages.</param>
    /// <returns>The loaded signal.</returns>
    /// <exception cref="InvalidDataException">Thrown when the header or length does not match a v1 composite golden.</exception>
    public static GoldenCompositeSignal FromPayload(byte[] payload, string path)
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

        var dots = new ulong[lines * stride];
        var lineFlags = new ScanlineFlags[lines];
        int offset = HeaderBytes;
        for (int y = 0; y < lines; y++)
        {
            for (int index = 0; index < stride; index++)
            {
                dots[(y * stride) + index] = BinaryPrimitives.ReadUInt64LittleEndian(payload.AsSpan(offset, sizeof(ulong)));
                offset += sizeof(ulong);
            }

            lineFlags[y] = (ScanlineFlags)payload[offset++];
        }

        return new GoldenCompositeSignal(dotsPerLine, lines, stride, dots, lineFlags);
    }
}