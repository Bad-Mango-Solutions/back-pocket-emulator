// <copyright file="StorageEjectKind.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Drives;

/// <summary>
/// Eject behavior for profile-unit storage controllers.
/// </summary>
public enum StorageEjectKind
{
    /// <summary>
    /// Standard unmount behavior.
    /// </summary>
    Unmount,

    /// <summary>
    /// Soft eject behavior.
    /// </summary>
    Soft,

    /// <summary>
    /// Force eject behavior.
    /// </summary>
    Force,
}