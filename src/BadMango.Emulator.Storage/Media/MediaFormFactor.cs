// <copyright file="MediaFormFactor.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Storage.Media;

/// <summary>
/// Physical shape of a disk, independent of the file container and of the card that mounts it.
/// </summary>
public enum MediaFormFactor
{
    /// <summary>A 5.25" floppy, Apple GCR or PC MFM.</summary>
    Floppy525 = 0,

    /// <summary>A 3.5" floppy, Apple GCR or PC MFM.</summary>
    Floppy35 = 1,

    /// <summary>A hard-disk or RAM volume addressed as a linear run of blocks.</summary>
    Linear = 2,
}