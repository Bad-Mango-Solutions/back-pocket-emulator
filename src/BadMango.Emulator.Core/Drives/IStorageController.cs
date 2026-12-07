// <copyright file="IStorageController.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Drives;

using System.Diagnostics.CodeAnalysis;

using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Storage.Formats;

/// <summary>
/// Represents one controller that owns profile-numbered storage units.
/// </summary>
public interface IStorageController
{
    /// <summary>
    /// Gets the profile-unit table for this controller.
    /// </summary>
    UnitTable UnitTable { get; }

    /// <summary>
    /// Mounts an opened image on one profile unit.
    /// </summary>
    /// <param name="profileUnit">The 1-based profile unit id.</param>
    /// <param name="openResult">The opened image result.</param>
    /// <param name="resolvedPath">The resolved image path for display and snapshots.</param>
    void Mount(int profileUnit, DiskImageOpenResult openResult, string resolvedPath);

    /// <summary>
    /// Mounts an opened image on one profile unit.
    /// </summary>
    /// <param name="profileUnit">The 1-based profile unit id.</param>
    /// <param name="openResult">The opened image result.</param>
    /// <param name="resolvedPath">The resolved image path for display and snapshots.</param>
    /// <param name="options">Whether a busy unit is flushed and replaced or the mount is rejected.</param>
    /// <remarks>
    /// The default calls <see cref="Mount(int, DiskImageOpenResult, string)"/> and ignores <paramref name="options"/>.
    /// A controller that can be busy overrides this method.
    /// </remarks>
    void Mount(int profileUnit, DiskImageOpenResult openResult, string resolvedPath, StorageMountOptions options)
        => Mount(profileUnit, openResult, resolvedPath);

    /// <summary>
    /// Ejects one profile unit.
    /// </summary>
    /// <param name="profileUnit">The 1-based profile unit id.</param>
    /// <param name="options">The eject behavior options.</param>
    /// <returns>The eject receipt.</returns>
    StorageEjectReceipt Eject(int profileUnit, StorageEjectOptions options);

    /// <summary>
    /// Flushes one profile unit.
    /// </summary>
    /// <param name="profileUnit">The 1-based profile unit id.</param>
    void Flush(int profileUnit);

    /// <summary>
    /// Gets one profile-unit snapshot.
    /// </summary>
    /// <param name="profileUnit">The 1-based profile unit id.</param>
    /// <returns>The snapshot.</returns>
    StorageUnitSnapshot GetUnitSnapshot(int profileUnit);

    /// <summary>
    /// Attempts to get 5.25&quot; track-stream access for one profile unit.
    /// </summary>
    /// <param name="profileUnit">The 1-based profile unit id.</param>
    /// <param name="trackAccess">The track access when supported and mounted.</param>
    /// <returns><see langword="true"/> when track-stream access is available.</returns>
    bool TryGetTrackAccess(int profileUnit, [NotNullWhen(true)] out StorageTrackAccess? trackAccess);
}