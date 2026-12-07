// <copyright file="DiskContainerInfoPayload.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Abstractions;

/// <summary>
/// Container metadata carried by <c>disk fsinfo</c>.
/// </summary>
/// <param name="Kind">The container kind, such as <c>2IMG</c>, <c>DiskCopy 4.2</c>, <c>PO</c>, <c>DO</c>, <c>DSK</c>, or <c>HDV</c>.</param>
/// <param name="SizeBytes">The file length, in bytes.</param>
/// <param name="Size">The friendly size and byte count, such as <c>140K (143360 bytes)</c>.</param>
/// <param name="SectorOrder">The 5.25" sector order for a headerless image, or <see langword="null"/>.</param>
/// <param name="TwoImg">The 2IMG header, or <see langword="null"/> when the file is not 2IMG.</param>
/// <param name="DiskCopy">The DiskCopy 4.2 header, or <see langword="null"/> when the file is not DiskCopy 4.2.</param>
public sealed record DiskContainerInfoPayload(
    string Kind,
    long SizeBytes,
    string Size,
    string? SectorOrder,
    DiskTwoImgHeaderPayload? TwoImg,
    DiskCopyHeaderPayload? DiskCopy);