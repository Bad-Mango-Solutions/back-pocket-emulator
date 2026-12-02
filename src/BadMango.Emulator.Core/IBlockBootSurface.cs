// <copyright file="IBlockBootSurface.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Bus;

/// <summary>
/// Block-card view used by the SLOOP boot scan.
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
    /// Gets the highest 1-based configured unit.
    /// </summary>
    int HighestConfiguredUnit { get; }

    /// <summary>
    /// Reads one unit for scan-initiated boot.
    /// </summary>
    /// <param name="unitIndex">The zero-based unit index.</param>
    /// <returns>The unit's media presence and kind.</returns>
    BlockBootUnit GetBootUnit(int unitIndex);

    /// <summary>
    /// Attempts to read media information by 1-based unit number.
    /// </summary>
    /// <param name="unit">The 1-based unit number.</param>
    /// <param name="bootUnit">The unit media information when configured.</param>
    /// <returns><see langword="true"/> when the unit is configured.</returns>
    bool TryGetBootUnit(int unit, out BlockBootUnit bootUnit);

    /// <summary>
    /// Arms scan-initiated boot for one unit.
    /// </summary>
    /// <param name="unit">The 1-based unit number.</param>
    /// <remarks>
    /// For unit 3 or higher, logical unit 1 and <paramref name="unit"/> stay swapped
    /// on ProDOS and SmartPort calls until <see cref="ClearPendingBootUnit"/>.
    /// </remarks>
    void SetPendingBootUnit(int unit);

    /// <summary>
    /// Clears any pending or active boot-unit override state.
    /// </summary>
    void ClearPendingBootUnit();
}