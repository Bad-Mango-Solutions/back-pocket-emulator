// <copyright file="BlockUnitSnapshot.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using BadMango.Emulator.Core.Configuration;

/// <summary>
/// Describes the current state of a block-device unit.
/// </summary>
/// <param name="HasMedia">Whether media is mounted in the unit.</param>
/// <param name="Removable">Whether the media can be removed.</param>
/// <param name="WriteProtect">Whether writes to the media are rejected.</param>
/// <param name="DiskSwitched">Whether a disk-switch event was detected.</param>
/// <param name="Kind">The volume kind.</param>
/// <param name="BlockSize">The block size, or zero when no block media is mounted.</param>
/// <param name="BlockCount">The block count, or zero when no block media is mounted.</param>
/// <param name="ImagePath">The mounted image path, if any.</param>
public readonly record struct BlockUnitSnapshot(
    bool HasMedia,
    bool Removable,
    bool WriteProtect,
    bool DiskSwitched,
    VolumeKind Kind,
    int BlockSize,
    int BlockCount,
    string? ImagePath);