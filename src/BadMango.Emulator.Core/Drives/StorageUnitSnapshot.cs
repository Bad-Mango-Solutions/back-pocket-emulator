// <copyright file="StorageUnitSnapshot.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Drives;

using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Storage.Media;

/// <summary>
/// Describes one profile unit snapshot through <see cref="IStorageController"/>.
/// </summary>
/// <param name="Kind">The unit kind.</param>
/// <param name="Removable">Whether the unit is removable.</param>
/// <param name="HasMedia">Whether media is currently mounted.</param>
/// <param name="WriteProtect">Whether writes are blocked.</param>
/// <param name="MountedImagePath">The mounted image path, when present.</param>
/// <param name="Geometry">The geometry, when available.</param>
/// <param name="BlockCount">The block count for block units.</param>
/// <param name="Selected">Whether this is the selected drive.</param>
/// <param name="MotorOn">Whether the motor is currently on.</param>
/// <param name="PhaseLatch">The drive phase latch.</param>
/// <param name="QuarterTrack">The current quarter-track position.</param>
/// <param name="MotorOffPending">Whether motor off is pending.</param>
/// <param name="SmartPortUnit">The 1-based SmartPort unit number, when applicable.</param>
/// <param name="Mode">The declared floppy525 mode, when applicable.</param>
/// <param name="OfferedMode">The offered floppy525 mode, when applicable.</param>
/// <param name="ActiveMode">The active floppy525 mode, when applicable.</param>
/// <param name="RwtsEntryAddress">The recognized DOS 3.3 RWTS entry address, when armed.</param>
public readonly record struct StorageUnitSnapshot(
    VolumeKind Kind,
    bool Removable,
    bool HasMedia,
    bool WriteProtect,
    string? MountedImagePath,
    DiskGeometry? Geometry,
    int? BlockCount,
    bool Selected,
    bool MotorOn,
    byte PhaseLatch,
    int QuarterTrack,
    bool MotorOffPending,
    int? SmartPortUnit,
    Floppy525Mode? Mode = null,
    Floppy525Mode? OfferedMode = null,
    Floppy525Mode? ActiveMode = null,
    uint? RwtsEntryAddress = null);