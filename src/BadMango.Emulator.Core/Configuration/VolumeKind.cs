// <copyright file="VolumeKind.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Configuration;

/// <summary>
/// Declares the media kind for a slot-card drive entry.
/// </summary>
public enum VolumeKind
{
    /// <summary>
    /// A 5.25" floppy drive.
    /// </summary>
    Floppy525,

    /// <summary>
    /// A 3.5" floppy drive.
    /// </summary>
    Floppy35,

    /// <summary>
    /// A block hard-disk style unit.
    /// </summary>
    HardDisk,

    /// <summary>
    /// A removable block hard-disk style unit.
    /// </summary>
    PocketDrive,

    /// <summary>
    /// A RAM-backed unit.
    /// </summary>
    Ram,

    /// <summary>
    /// A network-backed unit.
    /// </summary>
    Network,
}