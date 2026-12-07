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
    /// Resolve at mount time: nibble for supported Apple GCR media, block for other known 5.25" block media.
    /// </summary>
    Auto,

    /// <summary>
    /// Use the IWM nibble stream path.
    /// </summary>
    Nibble,

    /// <summary>
    /// Use the SmartPort block path.
    /// </summary>
    Block,
}