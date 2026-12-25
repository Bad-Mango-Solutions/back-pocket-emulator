// <copyright file="Composite560Signal.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using System.Runtime.InteropServices;

using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// One 560-dot composite picture: packed dots plus the burst flag for each line.
/// </summary>
/// <remarks>
/// <para>
/// A sealed class because it owns the dot and flag arrays. Dot <c>x</c> of a line is bit
/// <c>x &amp; <see cref="WordMask"/></c> of word <c>x &gt;&gt; <see cref="WordShift"/></c>,
/// least significant bit first. The bits past <see cref="ActiveDotsPerLine"/> in the last
/// word stay zero. Constructing the signal allocates; filling it does not.
/// </para>
/// <para>
/// <see cref="Sequence"/> and <see cref="Cycle"/> stay 0 until a frame is published.
/// A byte view of the dots requires a little-endian host.
/// </para>
/// </remarks>
public sealed class Composite560Signal : ICompositeSignal, ISignalPublication, IDebugPoisonable
{
    /// <summary>
    /// Dots produced for one scanner fetch. Forty fetches make one active line.
    /// </summary>
    public const int DotsPerFetch = 14;

    /// <summary>
    /// Dots in one active composite line.
    /// </summary>
    public const int ActiveDotsPerLine = ScannerAddress.FetchesPerLine * DotsPerFetch;

    /// <summary>
    /// Bits stored in one word of <see cref="Dots"/>.
    /// </summary>
    public const int BitsPerWord = 64;

    /// <summary>
    /// Shift that selects the word holding dot <c>x</c>. <see cref="BitsPerWord"/> is two to this power.
    /// </summary>
    public const int WordShift = 6;

    /// <summary>
    /// Mask that selects the bit of dot <c>x</c> inside its word.
    /// </summary>
    public const int WordMask = BitsPerWord - 1;

    /// <summary>
    /// Words stored for each line. The last word holds the tail of the line and sixteen zero bits.
    /// </summary>
    public const int WordsPerLine = (ActiveDotsPerLine + BitsPerWord - 1) / BitsPerWord;

    private readonly ulong[] dots = new ulong[ScannerAddress.DisplayLines * WordsPerLine];
    private readonly ScanlineFlags[] lineFlags = new ScanlineFlags[ScannerAddress.DisplayLines];
    private ulong sequenceValue;
    private ulong cycleValue;

    /// <summary>
    /// Gets the number of dots in one active line.
    /// </summary>
    /// <value><see cref="ActiveDotsPerLine"/>.</value>
    public int DotsPerLine => ActiveDotsPerLine;

    /// <summary>
    /// Gets the number of visible lines.
    /// </summary>
    /// <value><see cref="ScannerAddress.DisplayLines"/>.</value>
    public int Lines => ScannerAddress.DisplayLines;

    /// <summary>
    /// Gets the number of 64-bit words stored for each line.
    /// </summary>
    /// <value><see cref="WordsPerLine"/>.</value>
    public int StrideWords => WordsPerLine;

    /// <summary>
    /// Gets the packed dots, least significant bit first within each word.
    /// </summary>
    /// <value>The dot buffer. Valid only while the producing lease is held.</value>
    public ReadOnlyMemory<ulong> Dots => dots;

    /// <summary>
    /// Gets one <see cref="ScanlineFlags"/> value per line.
    /// </summary>
    /// <value>The per-line flags. Valid only while the producing lease is held.</value>
    public ReadOnlyMemory<ScanlineFlags> LineFlags => lineFlags;

    /// <summary>
    /// Gets the frame sequence this signal was generated from.
    /// </summary>
    /// <value>Zero until the hub publishes the signal. Published sequences start at 1.</value>
    public ulong Sequence { get => sequenceValue; }

    /// <summary>
    /// Gets the machine cycle this signal was captured at.
    /// </summary>
    /// <value>Zero until the hub publishes the signal.</value>
    public ulong Cycle { get => cycleValue; }

    /// <summary>
    /// Gets the opaque border color for the area outside the active picture.
    /// </summary>
    /// <value>Opaque black <c>0xFF000000</c>. Pocket2e has no border.</value>
    public uint BorderColor => 0xFF000000;

    /// <summary>
    /// Gets the horizontal term of the source pixel aspect ratio (PAR) hint for one composite dot.
    /// </summary>
    /// <value>
    /// <c>1</c>: Pocket2e composite dots are 1:2. This is the shape of a single pixel,
    /// not the whole visible display aspect ratio.
    /// </value>
    public int PixelAspectX => 1;

    /// <summary>
    /// Gets the vertical term of the source pixel aspect ratio (PAR) hint for one composite dot.
    /// </summary>
    /// <value>
    /// <c>2</c>: Pocket2e composite dots are 1:2, twice as tall as they are wide.
    /// This is the shape of a single pixel, not the whole visible display aspect ratio.
    /// </value>
    public int PixelAspectY => 2;

    /// <summary>
    /// Gets the writable dot buffer. Generation overwrites every word.
    /// </summary>
    internal Span<ulong> DotBuffer => dots;

    /// <summary>
    /// Gets the writable per-line flags. Generation copies the scan's burst gate here.
    /// </summary>
    internal Span<ScanlineFlags> LineFlagBuffer => lineFlags;

    /// <inheritdoc />
    void ISignalPublication.SetPublication(ulong sequence, ulong cycle)
    {
        sequenceValue = sequence;
        cycleValue = cycle;
    }

    /// <inheritdoc />
    void IDebugPoisonable.Poison()
    {
        Array.Fill(dots, VideoPoison.Dot);
        Array.Fill(lineFlags, VideoPoison.Flag);
    }

    /// <summary>
    /// Gets the packed dots as little-endian bytes.
    /// </summary>
    /// <returns>The in-memory bytes of <see cref="Dots"/>. Dot 0 is bit 0 of the first byte.</returns>
    /// <exception cref="NotSupportedException">Thrown when the host is not little-endian.</exception>
    internal ReadOnlySpan<byte> GetDotBytes() =>
        BitConverter.IsLittleEndian
            ? MemoryMarshal.AsBytes(dots.AsSpan())
            : throw new NotSupportedException("A byte view of composite dots requires a little-endian host.");
}