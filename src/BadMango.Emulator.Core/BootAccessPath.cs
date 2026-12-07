// <copyright file="BootAccessPath.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Bus;

/// <summary>
/// How a scan-boot unit is read.
/// </summary>
public enum BootAccessPath
{
    /// <summary>
    /// A 5.25" nibble track read through the drive cache.
    /// </summary>
    Nibble,

    /// <summary>
    /// A 512-byte block read.
    /// </summary>
    Block,
}