// <copyright file="DiskFileSystemInfoPayload.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Abstractions;

/// <summary>
/// JSON payload for <c>disk fsinfo</c>.
/// </summary>
/// <param name="Source"><c>image</c> or <c>drive</c>.</param>
/// <param name="Location">The image path or <c>slot:drive</c>.</param>
/// <param name="Recognized">Whether a volume was selected.</param>
/// <param name="Kind">The selected file-system kind, or <see langword="null"/>.</param>
/// <param name="VolumeName">The selected volume name, or <see langword="null"/>.</param>
/// <param name="Probes">Every probe that ran, in registration order.</param>
/// <param name="Container">The image container. Always present, including when the volume is unrecognized.</param>
/// <param name="Created">The ProDOS volume creation stamp, <c>&lt;NO DATE&gt;</c> when the date word is zero, or <see langword="null"/> for other file systems.</param>
/// <param name="FileCount">The ProDOS or Pascal volume-header file count, or <see langword="null"/> when that field does not apply.</param>
/// <param name="Space">Used, free, and total space, or <see langword="null"/> when no volume was recognized.</param>
public sealed record DiskFileSystemInfoPayload(
    string Source,
    string Location,
    bool Recognized,
    string? Kind,
    string? VolumeName,
    IReadOnlyList<DiskFileSystemProbePayload> Probes,
    DiskContainerInfoPayload Container,
    string? Created,
    int? FileCount,
    DiskSpaceInfoPayload? Space);