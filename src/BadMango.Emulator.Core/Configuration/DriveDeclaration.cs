// <copyright file="DriveDeclaration.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Configuration;

/// <summary>
/// Parsed profile declaration for one storage unit.
/// </summary>
/// <param name="Unit">The 1-based unit number.</param>
/// <param name="Kind">The media kind.</param>
/// <param name="Backing">The backing model.</param>
/// <param name="Image">The optional image path.</param>
/// <param name="SaveImage">The optional save image path.</param>
/// <param name="Blocks">The optional block count.</param>
/// <param name="Removable">Whether media is removable.</param>
/// <param name="WriteProtect">Whether the image should mount read-only.</param>
/// <param name="Mode">The DrivePort mode for <see cref="VolumeKind.Floppy525"/> units.</param>
public sealed record DriveDeclaration(
    int Unit,
    VolumeKind Kind,
    VolumeBacking Backing,
    string? Image,
    string? SaveImage,
    int? Blocks,
    bool Removable,
    bool WriteProtect,
    Floppy525Mode Mode = Floppy525Mode.Auto);