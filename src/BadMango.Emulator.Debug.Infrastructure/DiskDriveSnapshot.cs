// <copyright file="DiskDriveSnapshot.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Abstractions;

using System.Text.Json.Serialization;

using BadMango.Emulator.Core.Configuration;

/// <summary>
/// Represents a drive snapshot.
/// </summary>
/// <param name="Drive">1-based drive number.</param>
/// <param name="Kind">
/// <c>floppy525</c>, <c>floppy35</c>, <c>hardDisk</c>, <c>ram</c>, or <c>network</c>.
/// Disk II rows use <c>floppy525</c>.
/// </param>
/// <param name="Removable">Whether the drive accepts insert and eject.</param>
/// <param name="Selected">Whether the drive is selected.</param>
/// <param name="MotorOn">Whether the motor is on. Block rows are <see langword="false"/>.</param>
/// <param name="PhaseLatch">Current phase latch. Block rows are zero.</param>
/// <param name="QuarterTrack">Current quarter-track position. Block rows are zero.</param>
/// <param name="WriteProtect">Whether media is write-protected.</param>
/// <param name="HasMedia">Whether media is present.</param>
/// <param name="MountedImagePath">Mounted image path, if available.</param>
/// <param name="Geometry">
/// Mounted-media geometry, if available. Block rows are null unless the image also has a 5.25" geometry.
/// </param>
/// <param name="BlockSize">
/// Block size in bytes for a block unit, or <see langword="null"/> for a Disk II row.
/// </param>
/// <param name="BlockCount">
/// Mounted block count for a block unit (zero when the bay is empty), or <see langword="null"/> for a Disk II row.
/// </param>
/// <param name="Error">
/// The error reported while reading this drive, when the rest of the controller listing succeeded.
/// </param>
/// <param name="MotorOffPending">
/// Whether this drive holds the motor enable while the NE556 hold is still counting.
/// Block rows are <see langword="false"/>.
/// </param>
/// <param name="SmartPortUnit">
/// 1-based SmartPort unit number when mapped, or <see langword="null"/> when not applicable.
/// </param>
/// <param name="Mode">
/// The declared floppy525 mode, or <see langword="null"/> when the unit is not floppy525.
/// </param>
/// <param name="OfferedMode">
/// The mode a configured floppy525 drive offers, including when the bay is empty.
/// <see langword="null"/> when the unit is not floppy525.
/// </param>
/// <param name="ActiveMode">
/// The mode a configured floppy525 drive is routed on, including when the bay is empty.
/// <see langword="null"/> when the unit is not floppy525.
/// </param>
/// <param name="RwtsEntryAddress">
/// The recognized DOS 3.3 RWTS entry address, when a sector-offered unit is armed.
/// </param>
/// <param name="Rwts">
/// <c>off</c> or the formatted entry address for a sector-offered unit; otherwise
/// <see langword="null"/>.
/// </param>
public sealed record DiskDriveSnapshot(
    int Drive,
    string Kind,
    bool Removable,
    bool Selected,
    bool MotorOn,
    int PhaseLatch,
    int QuarterTrack,
    bool WriteProtect,
    bool HasMedia,
    string? MountedImagePath,
    DiskGeometrySnapshot? Geometry,
    int? BlockSize,
    int? BlockCount,
    string? Error = null,
    bool MotorOffPending = false,
    int? SmartPortUnit = null,
    [property: JsonConverter(typeof(JsonStringEnumConverter<Floppy525Mode>))] Floppy525Mode? Mode = null,
    [property: JsonConverter(typeof(JsonStringEnumConverter<Floppy525Mode>))] Floppy525Mode? OfferedMode = null,
    [property: JsonConverter(typeof(JsonStringEnumConverter<Floppy525Mode>))] Floppy525Mode? ActiveMode = null,
    uint? RwtsEntryAddress = null,
    string? Rwts = null);