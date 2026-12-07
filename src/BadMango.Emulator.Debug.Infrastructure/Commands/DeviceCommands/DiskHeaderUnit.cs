// <copyright file="DiskHeaderUnit.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Commands.DeviceCommands;

/// <summary>
/// How an image that did not open is measured for the whole-block or whole-sector check.
/// </summary>
internal enum DiskHeaderUnit
{
    /// <summary>No size unit is known.</summary>
    Unknown = 0,

    /// <summary>256-byte sectors.</summary>
    Sectors,

    /// <summary>512-byte blocks.</summary>
    Blocks,

    /// <summary>Nibble tracks.</summary>
    Nibbles,
}