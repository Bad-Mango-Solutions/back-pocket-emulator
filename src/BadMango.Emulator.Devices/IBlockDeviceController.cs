// <copyright file="IBlockDeviceController.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Storage.Media;

/// <summary>
/// Defines the controller seam shared by block-oriented storage cards.
/// </summary>
/// <remarks>
/// <see cref="IBlockBootSurface"/> is the scan-initiated boot view. It lives in Core
/// so the SLOOP trap can read units without a Devices reference.
/// </remarks>
public interface IBlockDeviceController : IBlockBootSurface
{
    /// <summary>
    /// Gets the slot number occupied by this controller.
    /// </summary>
    int SlotNumber { get; }

    /// <summary>
    /// Gets a value indicating whether this controller exposes the SmartPort entry.
    /// </summary>
    bool ExposesSmartPort { get; }

    /// <summary>
    /// Mounts media in one unit.
    /// </summary>
    /// <param name="unitIndex">The zero-based unit index.</param>
    /// <param name="media">The block media to mount.</param>
    /// <param name="imagePath">The optional source image path.</param>
    /// <param name="removable">Whether the mounted media is removable.</param>
    void Mount(int unitIndex, IBlockMedia media, string? imagePath, bool removable);

    /// <summary>
    /// Ejects media from one unit.
    /// </summary>
    /// <param name="unitIndex">The zero-based unit index.</param>
    /// <param name="kind">The eject behavior.</param>
    /// <returns><see langword="true"/> if the unit was ejected; otherwise, <see langword="false"/>.</returns>
    bool Eject(int unitIndex, EjectKind kind);

    /// <summary>
    /// Flushes pending writes for one unit.
    /// </summary>
    /// <param name="unitIndex">The zero-based unit index.</param>
    void Flush(int unitIndex);

    /// <summary>
    /// Gets a snapshot of one unit.
    /// </summary>
    /// <param name="unitIndex">The zero-based unit index.</param>
    /// <returns>The unit snapshot.</returns>
    BlockUnitSnapshot GetUnit(int unitIndex);

    /// <summary>
    /// Gets the media mounted in one unit.
    /// </summary>
    /// <param name="unitIndex">The zero-based unit index.</param>
    /// <returns>The mounted media, or <see langword="null"/>.</returns>
    IBlockMedia? GetMedia(int unitIndex);
}