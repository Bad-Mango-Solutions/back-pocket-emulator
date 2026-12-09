// <copyright file="UnitTable.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Drives;

using System.Collections;
using System.Diagnostics.CodeAnalysis;

using BadMango.Emulator.Core.Configuration;

/// <summary>
/// The unit-number source of truth for one storage card.
/// </summary>
/// <remarks>
/// <para>
/// Descriptors stay in profile order. SmartPort numbers first go to units whose kind is not
/// <see cref="VolumeKind.Floppy525"/>, in profile order, starting at 1. Then any
/// <see cref="VolumeKind.Floppy525"/> unit whose declaration mode is not
/// <see cref="Floppy525Mode.Nibble"/> or <see cref="Floppy525Mode.Sector"/> receives a SmartPort number, in profile order, appended
/// after non-5.25&quot; units. Every <see cref="VolumeKind.Floppy525"/> unit receives drive indexes
/// 0 and 1 in profile order. At most two 5.25" units are accepted. Numbers are fixed for the life
/// of a table: a reset that keeps the same declarations builds the same numbers, and replacing a
/// unit's backing does not move them.
/// </para>
/// <para>
/// A profile unit outside the configured range or a duplicate profile unit throws
/// <see cref="InvalidOperationException"/> using the parser's "out of range" and
/// "duplicate unit" wording. The table has no slot, so that message has no slot prefix.
/// A third 5.25" unit throws <see cref="ArgumentException"/> with the DrivePort message
/// "at most two floppy525 units."
/// </para>
/// </remarks>
public sealed class UnitTable : IReadOnlyList<UnitDescriptor>
{
    /// <summary>
    /// The lowest legal profile unit id.
    /// </summary>
    public const int MinimumProfileUnit = 1;

    /// <summary>
    /// The default highest legal profile unit id.
    /// </summary>
    public const int MaximumProfileUnit = 8;

    /// <summary>
    /// The largest supported highest profile unit id.
    /// </summary>
    public const int MaximumSupportedProfileUnit = 127;

    /// <summary>
    /// The Disk II drive-select limit.
    /// </summary>
    public const int MaximumFloppyDrives = 2;

    private static readonly UnitTable EmptyTable = new([], MaximumProfileUnit);

    private readonly UnitDescriptor[] units;
    private readonly Dictionary<int, int> profileOrderByUnit;
    private readonly Dictionary<int, int> orderBySmartPortNumber;
    private readonly Dictionary<int, int> orderByFloppyDriveIndex;
    private readonly int maximumProfileUnit;

    private UnitTable(IReadOnlyList<DriveDeclaration> declarations, int maximumProfileUnit)
    {
        if (maximumProfileUnit is < MinimumProfileUnit or > MaximumSupportedProfileUnit)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maximumProfileUnit),
                maximumProfileUnit,
                $"Maximum profile unit must be in the range {MinimumProfileUnit}..{MaximumSupportedProfileUnit}.");
        }

        this.maximumProfileUnit = maximumProfileUnit;
        var built = new UnitDescriptor[declarations.Count];
        var byProfile = new Dictionary<int, int>(declarations.Count);
        var bySmartPort = new Dictionary<int, int>();
        var byFloppy = new Dictionary<int, int>();
        var smartPortFloppyOrders = new List<int>(declarations.Count);
        int nextSmartPort = 0;
        int nextFloppy = 0;
        for (int index = 0; index < declarations.Count; index++)
        {
            DriveDeclaration declaration = declarations[index];
            ArgumentNullException.ThrowIfNull(declaration);
            if (declaration.Unit < MinimumProfileUnit || declaration.Unit > this.maximumProfileUnit)
            {
                throw new InvalidOperationException(
                    $"drive unit {declaration.Unit} is out of range ({MinimumProfileUnit}..{this.maximumProfileUnit}).");
            }

            if (!byProfile.TryAdd(declaration.Unit, index))
            {
                throw new InvalidOperationException($"config.drives has duplicate unit {declaration.Unit}.");
            }

            int? smartPortNumber = null;
            int? floppyDriveIndex = null;
            if (declaration.Kind == VolumeKind.Floppy525)
            {
                int allocated = AllocateFloppyDrive(declaration, nextFloppy);
                floppyDriveIndex = allocated;
                byFloppy.Add(allocated, index);
                nextFloppy++;
                if (declaration.Mode is Floppy525Mode.Block or Floppy525Mode.Auto)
                {
                    smartPortFloppyOrders.Add(index);
                }
            }
            else
            {
                nextSmartPort++;
                smartPortNumber = nextSmartPort;
                bySmartPort.Add(nextSmartPort, index);
            }

            built[index] = new UnitDescriptor(declaration, smartPortNumber, floppyDriveIndex);
        }

        for (int pendingIndex = 0; pendingIndex < smartPortFloppyOrders.Count; pendingIndex++)
        {
            int order = smartPortFloppyOrders[pendingIndex];
            UnitDescriptor pending = built[order];
            nextSmartPort++;
            built[order] = new UnitDescriptor(pending.Declaration, nextSmartPort, pending.FloppyDriveIndex);
            bySmartPort.Add(nextSmartPort, order);
        }

        units = built;
        profileOrderByUnit = byProfile;
        orderBySmartPortNumber = bySmartPort;
        orderByFloppyDriveIndex = byFloppy;
    }

    /// <summary>
    /// Gets an empty table.
    /// </summary>
    public static UnitTable Empty => EmptyTable;

    /// <inheritdoc />
    public int Count => units.Length;

    /// <summary>
    /// Gets the number of configured 5.25" units.
    /// </summary>
    public int FloppyDriveCount => orderByFloppyDriveIndex.Count;

    /// <inheritdoc />
    public UnitDescriptor this[int index]
        => (uint)index < (uint)units.Length
            ? units[index]
            : throw new ArgumentOutOfRangeException(nameof(index));

    /// <summary>
    /// Builds a table from declarations in profile order.
    /// </summary>
    /// <param name="declarations">The declarations in profile order.</param>
    /// <param name="maximumProfileUnit">The highest legal profile unit id.</param>
    /// <returns>The unit table.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="declarations"/> or an entry is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="maximumProfileUnit"/> is outside 1..127.</exception>
    /// <exception cref="InvalidOperationException">Thrown when a profile unit is duplicated or outside the configured range.</exception>
    /// <exception cref="ArgumentException">Thrown when more than two <see cref="VolumeKind.Floppy525"/> units are present.</exception>
    public static UnitTable Create(
        IReadOnlyList<DriveDeclaration> declarations,
        int maximumProfileUnit = MaximumProfileUnit)
    {
        ArgumentNullException.ThrowIfNull(declarations);
        if (maximumProfileUnit is < MinimumProfileUnit or > MaximumSupportedProfileUnit)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maximumProfileUnit),
                maximumProfileUnit,
                $"Maximum profile unit must be in the range {MinimumProfileUnit}..{MaximumSupportedProfileUnit}.");
        }

        return declarations.Count == 0 && maximumProfileUnit == MaximumProfileUnit
            ? EmptyTable
            : new UnitTable(declarations, maximumProfileUnit);
    }

    /// <summary>
    /// Returns a table that includes <paramref name="declaration"/>.
    /// </summary>
    /// <param name="declaration">The declaration to append, or the replacement for an existing profile unit.</param>
    /// <returns>The updated table. The receiver is left unchanged.</returns>
    /// <remarks>
    /// A repeated profile unit keeps its place in profile order and keeps its SmartPort number
    /// and floppy drive index. The kind category (5.25" versus every other kind) cannot change,
    /// because that would move numbers already handed to the card.
    /// </remarks>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="declaration"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// Thrown when the unit is already configured as a different kind category, or when the result would contain more than two 5.25" units.
    /// </exception>
    /// <exception cref="InvalidOperationException">Thrown when the profile unit is outside the configured range.</exception>
    public UnitTable WithDeclaration(DriveDeclaration declaration)
    {
        ArgumentNullException.ThrowIfNull(declaration);
        var next = new List<DriveDeclaration>(Count + 1);
        bool replaced = false;
        foreach (UnitDescriptor existing in units)
        {
            if (existing.ProfileUnit != declaration.Unit)
            {
                next.Add(existing.Declaration);
                continue;
            }

            if ((existing.Kind == VolumeKind.Floppy525) != (declaration.Kind == VolumeKind.Floppy525))
            {
                throw new ArgumentException(
                    $"Profile unit {declaration.Unit} is already configured and its kind cannot change.",
                    nameof(declaration));
            }

            if (existing.Kind == VolumeKind.Floppy525
                && IsNibbleSideMode(existing.Mode) != IsNibbleSideMode(declaration.Mode))
            {
                throw new ArgumentException(
                    $"Profile unit {declaration.Unit} is already configured and its floppy525 mode cannot change between nibble/sector and block/auto.",
                    nameof(declaration));
            }

            next.Add(declaration);
            replaced = true;
        }

        if (!replaced)
        {
            next.Add(declaration);
        }

        return Create(next, maximumProfileUnit);
    }

    /// <summary>
    /// Looks up a unit by its profile unit id.
    /// </summary>
    /// <param name="profileUnit">The 1-based profile unit id.</param>
    /// <param name="descriptor">The descriptor when the unit is configured.</param>
    /// <returns><see langword="true"/> when the profile unit is in the table.</returns>
    public bool TryGetByProfileUnit(int profileUnit, [NotNullWhen(true)] out UnitDescriptor? descriptor)
        => TryGet(profileOrderByUnit, profileUnit, out descriptor);

    /// <summary>
    /// Looks up a unit by its SmartPort number.
    /// </summary>
    /// <param name="smartPortNumber">The 1-based SmartPort unit number. Zero is the bus and is never present.</param>
    /// <param name="descriptor">The descriptor when that SmartPort number is assigned.</param>
    /// <returns><see langword="true"/> when a non-5.25" unit has this SmartPort number.</returns>
    public bool TryGetBySmartPortNumber(int smartPortNumber, [NotNullWhen(true)] out UnitDescriptor? descriptor)
        => TryGet(orderBySmartPortNumber, smartPortNumber, out descriptor);

    /// <summary>
    /// Looks up a unit by its 5.25" drive index.
    /// </summary>
    /// <param name="floppyDriveIndex">The zero-based drive index.</param>
    /// <param name="descriptor">The descriptor when that drive index is configured.</param>
    /// <returns><see langword="true"/> when a 5.25" unit has this drive index.</returns>
    public bool TryGetByFloppyDriveIndex(int floppyDriveIndex, [NotNullWhen(true)] out UnitDescriptor? descriptor)
        => TryGet(orderByFloppyDriveIndex, floppyDriveIndex, out descriptor);

    /// <inheritdoc />
    public IEnumerator<UnitDescriptor> GetEnumerator()
    {
        foreach (UnitDescriptor descriptor in units)
        {
            yield return descriptor;
        }
    }

    /// <inheritdoc />
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private static int AllocateFloppyDrive(DriveDeclaration declaration, int assignedCount)
    {
        if (assignedCount >= MaximumFloppyDrives)
        {
            throw new ArgumentException("DrivePort supports at most two floppy525 units.", nameof(declaration));
        }

        return assignedCount;
    }

    private static bool IsNibbleSideMode(Floppy525Mode mode)
        => mode is Floppy525Mode.Nibble or Floppy525Mode.Sector;

    private bool TryGet(Dictionary<int, int> indexByKey, int key, [NotNullWhen(true)] out UnitDescriptor? descriptor)
    {
        if (indexByKey.TryGetValue(key, out int index))
        {
            descriptor = units[index];
            return true;
        }

        descriptor = null;
        return false;
    }
}