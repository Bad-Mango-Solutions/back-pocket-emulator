// <copyright file="VolumeBacking.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Configuration;

/// <summary>
/// Declares the storage backing model for a drive entry.
/// </summary>
public enum VolumeBacking
{
    /// <summary>
    /// A file-backed image.
    /// </summary>
    Image,

    /// <summary>
    /// A RAM-backed volume.
    /// </summary>
    Ram,
}