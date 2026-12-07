// <copyright file="DiskHeaderRepairPayload.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Abstractions;

/// <summary>
/// JSON payload for <c>disk repair</c>.
/// </summary>
/// <param name="Source">Always <c>image</c>. Repair does not take a mounted drive.</param>
/// <param name="Location">The original image path.</param>
/// <param name="OutputPath">The file that was or would be written, or <see langword="null"/> when there is nothing to patch.</param>
/// <param name="DryRun"><see langword="true"/> when no bytes were written.</param>
/// <param name="InPlace"><see langword="true"/> when the destination is the original path.</param>
/// <param name="WroteFile"><see langword="true"/> when the destination file was written.</param>
/// <param name="PatchCount">The number of byte patches.</param>
/// <param name="Patches">The patches, in file order.</param>
/// <param name="Notes">Repair notes, including bitmap blocks left allocated.</param>
/// <param name="Check">The read-only findings for the original image.</param>
public sealed record DiskHeaderRepairPayload(
    string Source,
    string Location,
    string? OutputPath,
    bool DryRun,
    bool InPlace,
    bool WroteFile,
    int PatchCount,
    IReadOnlyList<DiskHeaderPatchPayload> Patches,
    IReadOnlyList<string> Notes,
    DiskHeaderCheckPayload Check);