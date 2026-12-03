// <copyright file="DiskControllerSnapshot.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Abstractions;

/// <summary>
/// Represents a disk-controller snapshot.
/// </summary>
/// <param name="Slot">Controller slot number.</param>
/// <param name="Name">Controller display name.</param>
/// <param name="DriveCount">Controller drive count.</param>
/// <param name="Drives">Per-drive snapshots.</param>
/// <param name="Alias">
/// The profile alias when the controller registered one. Omitted from JSON when null.
/// A controller with no logical slot is reached only by this alias.
/// </param>
public sealed record DiskControllerSnapshot(
    int Slot,
    string Name,
    int DriveCount,
    IReadOnlyList<DiskDriveSnapshot> Drives,
    string? Alias = null);