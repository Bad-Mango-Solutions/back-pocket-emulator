// <copyright file="VideoStreamHeader.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Contracts;

/// <summary>
/// Parsed <c>BPEVSTR1</c> header, including identity strings.
/// </summary>
/// <param name="Version">Format version. Version 1 is the first stream version.</param>
/// <param name="Kind">Payload kind.</param>
/// <param name="HeaderSize">Header size in bytes, including identity and padding. A multiple of 8.</param>
/// <param name="Flags">Header flags. Bit 0 is identity, bit 1 is RGB side data, bit 2 is display hints.</param>
/// <param name="Sequence">The video-pipeline sequence. Published frames start at 1.</param>
/// <param name="Cycle">The machine cycle.</param>
/// <param name="Width">Dot width (kind 1) or pixel width (kinds 2 and 3).</param>
/// <param name="Height">Line count (kind 1) or pixel height (kinds 2 and 3).</param>
/// <param name="Stride">Word stride (kind 1) or pixel stride (kinds 2 and 3).</param>
/// <param name="PayloadSize">Payload size in bytes, starting at <paramref name="HeaderSize"/>.</param>
/// <param name="BorderColor">Opaque BGRA8888 border color.</param>
/// <param name="PixelAspectX">Source PAR horizontal term.</param>
/// <param name="PixelAspectY">Source PAR vertical term.</param>
/// <param name="FetchesPerLine">RGB side-data fetches per line. <c>0</c> when unused.</param>
/// <param name="HiResColumns">RGB hi-res columns. <c>0</c> when unused.</param>
/// <param name="OutputIndex">0-based index among that machine's live outputs.</param>
/// <param name="HintFetchesPerLine">Hint fetches per line. <c>0</c> when hints are empty.</param>
/// <param name="HintLineCount">Hint line count. <c>0</c> when hints are empty.</param>
/// <param name="MachineId">Opaque machine id.</param>
/// <param name="OutputName">Output name.</param>
public readonly record struct VideoStreamHeader(
    ushort Version,
    VideoStreamKind Kind,
    uint HeaderSize,
    uint Flags,
    ulong Sequence,
    ulong Cycle,
    uint Width,
    uint Height,
    uint Stride,
    uint PayloadSize,
    uint BorderColor,
    int PixelAspectX,
    int PixelAspectY,
    ushort FetchesPerLine,
    ushort HiResColumns,
    ushort OutputIndex,
    ushort HintFetchesPerLine,
    ushort HintLineCount,
    string MachineId,
    string OutputName)
{
    /// <summary>
    /// Flag bit 0: identity is present. Version 1 writers set this.
    /// </summary>
    public const uint IdentityPresentFlag = 1;

    /// <summary>
    /// Flag bit 1: RGB side-data planes are present.
    /// </summary>
    public const uint RgbSideDataFlag = 2;

    /// <summary>
    /// Flag bit 2: packed display hints are present.
    /// </summary>
    public const uint DisplayHintsFlag = 4;

    /// <summary>
    /// Gets a value indicating whether RGB side data is present.
    /// </summary>
    public bool HasRgbSideData => (Flags & RgbSideDataFlag) != 0;

    /// <summary>
    /// Gets a value indicating whether display hints are present.
    /// </summary>
    public bool HasDisplayHints => (Flags & DisplayHintsFlag) != 0;
}