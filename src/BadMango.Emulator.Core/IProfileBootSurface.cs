// <copyright file="IProfileBootSurface.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Bus;

using BadMango.Emulator.Core.Configuration;

/// <summary>
/// Profile-unit scan-boot surface used by mixed-kind cards such as DrivePort.
/// </summary>
/// <remarks>
/// Core cannot reference the Devices assembly. Cards that expose profile units with mixed
/// transport paths implement this surface so scan policy can evaluate candidates in card order.
/// </remarks>
public interface IProfileBootSurface
{
    /// <summary>
    /// Gets scan-boot candidates in card order.
    /// </summary>
    /// <returns>Configured profile units with their media presence and kind.</returns>
    IReadOnlyList<ProfileBootUnit> GetBootCandidates();

    /// <summary>
    /// Arms the next slot entry for scan-initiated boot.
    /// </summary>
    /// <param name="profileUnit">
    /// Optional profile unit id. <see langword="null"/> means the card should choose its default
    /// scan boot unit when entered from the monitor scan.
    /// </param>
    void SetPendingBootProfileUnit(int? profileUnit);

    /// <summary>
    /// Clears any pending scan-boot unit override.
    /// </summary>
    void ClearPendingBootProfileUnit();
}

/// <summary>
/// Media presence and kind for one configured profile unit during scan-initiated boot.
/// </summary>
/// <param name="ProfileUnit">The 1-based profile unit id.</param>
/// <param name="HasMedia">Whether media is currently mounted.</param>
/// <param name="Kind">The declared volume kind.</param>
public readonly record struct ProfileBootUnit(int ProfileUnit, bool HasMedia, VolumeKind Kind);