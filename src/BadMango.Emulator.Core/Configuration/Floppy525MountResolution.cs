// <copyright file="Floppy525MountResolution.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Configuration;

/// <summary>
/// Describes the offered and active modes for a mounted <see cref="VolumeKind.Floppy525"/> unit.
/// </summary>
/// <param name="OfferedMode">The mode the mount offers to guest software.</param>
/// <param name="ActiveMode">The mode currently routed by the DrivePort card.</param>
public readonly record struct Floppy525MountResolution(
    Floppy525Mode OfferedMode,
    Floppy525Mode ActiveMode);