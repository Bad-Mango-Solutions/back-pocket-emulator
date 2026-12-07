// <copyright file="IBootableStorageSurface.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Bus;

using BadMango.Emulator.Core.Configuration;

/// <summary>
/// Scan-boot surface for a card whose units are read as nibble tracks or as blocks.
/// </summary>
/// <remarks>
/// Core cannot reference the Devices assembly. A card implements this surface so scan policy
/// can order its configured units without knowing which transport each unit uses. The access
/// path is data on the unit: a later mode switch changes the path a unit reports.
/// </remarks>
public interface IBootableStorageSurface
{
    /// <summary>
    /// Gets scan-boot candidates in card-declaration order.
    /// </summary>
    /// <returns>Configured units with media presence, kind, and access path.</returns>
    IReadOnlyList<BootableUnit> GetBootCandidates();

    /// <summary>
    /// Arms the next slot entry for scan-initiated boot.
    /// </summary>
    /// <param name="unit">
    /// Optional configured unit id. <see langword="null"/> means the card chooses its default
    /// scan boot unit when the monitor enters the slot.
    /// </param>
    void SetPendingBootCandidate(int? unit);

    /// <summary>
    /// Clears any pending scan-boot unit.
    /// </summary>
    void ClearPendingBootCandidate();
}

/// <summary>
/// One configured unit during scan-initiated boot.
/// </summary>
/// <param name="Unit">The 1-based profile unit id.</param>
/// <param name="HasMedia">Whether media is currently mounted.</param>
/// <param name="Kind">The declared volume kind.</param>
/// <param name="Access">The path used to read the unit. A <c>floppy525</c> unit reports <see cref="BootAccessPath.Nibble"/>.</param>
public readonly record struct BootableUnit(int Unit, bool HasMedia, VolumeKind Kind, BootAccessPath Access);