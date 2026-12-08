// <copyright file="Floppy525Mode.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Configuration;

/// <summary>
/// Access mode for a DrivePort <see cref="VolumeKind.Floppy525"/> unit.
/// </summary>
public enum Floppy525Mode
{
    /// <summary>
    /// Resolve at mount time from media format and sector order.
    /// </summary>
    Auto,

    /// <summary>
    /// Use the IWM nibble stream path.
    /// </summary>
    Nibble,

    /// <summary>
    /// Use the IWM nibble stream path with DOS 3.3 sector-mode offering.
    /// </summary>
    Sector,

    /// <summary>
    /// Use the SmartPort block path.
    /// </summary>
    Block,
}