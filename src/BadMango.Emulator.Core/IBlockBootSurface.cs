// <copyright file="IBlockBootSurface.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Bus;

/// <summary>
/// Read-only block-card view used by the SLOOP boot scan.
/// </summary>
/// <remarks>
/// Core cannot reference the Devices assembly. Block cards implement this surface
/// (directly, or through <c>IBlockDeviceController</c>) so the scan reads
/// <see cref="UnitCount"/> and <see cref="GetBootUnit"/> with an <c>is</c> check.
/// </remarks>
public interface IBlockBootSurface
{
    /// <summary>
    /// Gets the number of units on the card.
    /// </summary>
    int UnitCount { get; }

    /// <summary>
    /// Reads one unit for scan-initiated boot.
    /// </summary>
    /// <param name="unitIndex">The zero-based unit index.</param>
    /// <returns>The unit's media presence and kind.</returns>
    BlockBootUnit GetBootUnit(int unitIndex);
}