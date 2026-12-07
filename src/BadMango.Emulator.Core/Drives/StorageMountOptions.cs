// <copyright file="StorageMountOptions.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Drives;

/// <summary>
/// Options for one storage-controller mount operation.
/// </summary>
/// <param name="Force">
/// <see langword="true"/> to flush a busy unit and continue the mount.
/// <see langword="false"/> to reject the mount while the unit is busy.
/// </param>
public readonly record struct StorageMountOptions(bool Force)
{
    /// <summary>
    /// Gets mount options that reject a busy unit.
    /// </summary>
    public static StorageMountOptions Normal { get; } = new(Force: false);
}