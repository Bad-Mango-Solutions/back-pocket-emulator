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
    /// Builds the ordered unit ids for one slot using the profile boot policy.
    /// </summary>
    /// <param name="slot">The slot number.</param>
    /// <param name="candidates">The card's configured candidates in declaration order.</param>
    /// <param name="skipEmptyDrives">Whether candidates without media are omitted.</param>
    /// <param name="removableMediaPrecedence">Whether removable media rank ahead of fixed media.</param>
    /// <param name="configuredOrder">The configured per-slot boot order.</param>
    /// <param name="rankWithinSlot">Whether kind rank always applies within this slot.</param>
    /// <returns>The ordered 1-based unit ids.</returns>
    public static IReadOnlyList<int> BuildSlotOrder(
        int slot,
        IReadOnlyList<BootableUnit> candidates,
        bool skipEmptyDrives,
        bool removableMediaPrecedence,
        IReadOnlyList<BootScanTarget> configuredOrder,
        bool rankWithinSlot)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(configuredOrder);

        var available = candidates
            .Where(candidate => !skipEmptyDrives || candidate.HasMedia)
            .ToDictionary(static candidate => candidate.Unit);
        var fallback = candidates
            .Where(candidate => !skipEmptyDrives || candidate.HasMedia)
            .OrderBy(candidate => rankWithinSlot || removableMediaPrecedence ? Rank(candidate.Kind) : 0)
            .Select(static candidate => candidate.Unit)
            .ToArray();
        var result = new List<int>(candidates.Count);
        var seen = new HashSet<int>();

        foreach (BootScanTarget target in configuredOrder.Where(target => target.Slot == slot))
        {
            if (!target.Unit.HasValue)
            {
                AddFallback();
                return result;
            }

            int unit = target.Unit.Value;
            if (available.ContainsKey(unit) && seen.Add(unit))
            {
                result.Add(unit);
            }
        }

        AddFallback();
        return result;

        void AddFallback()
        {
            foreach (int unit in fallback)
            {
                if (seen.Add(unit))
                {
                    result.Add(unit);
                }
            }
        }
    }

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