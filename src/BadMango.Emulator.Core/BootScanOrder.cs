// <copyright file="BootScanOrder.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Bus;

using BadMango.Emulator.Core.Configuration;

/// <summary>
/// Shared scan-boot ranking and unit-membership checks.
/// </summary>
public static class BootScanOrder
{
    /// <summary>
    /// Ranks a volume for scan boot: 5.25", then 3.5", then every other kind.
    /// </summary>
    /// <param name="kind">The volume kind.</param>
    /// <returns>Zero for 5.25", one for 3.5", and two for every other kind.</returns>
    public static int Rank(VolumeKind kind) => kind switch
    {
        VolumeKind.Floppy525 => 0,
        VolumeKind.Floppy35 => 1,
        _ => 2,
    };

    /// <summary>
    /// Reports whether <paramref name="unit"/> is one of the declared units.
    /// </summary>
    /// <param name="declarations">The card's unit declarations. An empty list declares no units.</param>
    /// <param name="unit">The 1-based unit id.</param>
    /// <returns><see langword="true"/> when a declaration uses <paramref name="unit"/>.</returns>
    public static bool IsConfiguredUnit(IReadOnlyList<DriveDeclaration> declarations, int unit)
    {
        ArgumentNullException.ThrowIfNull(declarations);
        for (int index = 0; index < declarations.Count; index++)
        {
            if (declarations[index].Unit == unit)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Reports whether <paramref name="unit"/> is one of the configured unit ids.
    /// </summary>
    /// <param name="units">The configured unit ids. An empty list configures no units.</param>
    /// <param name="unit">The 1-based unit id.</param>
    /// <returns><see langword="true"/> when <paramref name="units"/> contains <paramref name="unit"/>.</returns>
    public static bool IsConfiguredUnit(IReadOnlyList<int> units, int unit)
    {
        ArgumentNullException.ThrowIfNull(units);
        for (int index = 0; index < units.Count; index++)
        {
            if (units[index] == unit)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Formats the shared unknown-unit error used by profile validation and the runtime scan.
    /// </summary>
    /// <param name="slot">The slot number.</param>
    /// <param name="unit">The 1-based unit id.</param>
    /// <returns>The error sentence.</returns>
    public static string UnknownUnitMessage(int slot, int unit)
        => $"Slot {slot} unit {unit} is not configured.";
}