// <copyright file="UnitDescriptor.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Drives;

using BadMango.Emulator.Core.Configuration;

/// <summary>
/// One configured storage unit and the numbers assigned to it for the life of the machine.
/// </summary>
public sealed class UnitDescriptor
{
    /// <summary>
    /// Initializes a new instance of the <see cref="UnitDescriptor"/> class.
    /// </summary>
    /// <param name="declaration">The profile declaration. This is the backing the card already holds.</param>
    /// <param name="smartPortNumber">The 1-based SmartPort number, or <see langword="null"/> when the unit is not on SmartPort.</param>
    /// <param name="floppyDriveIndex">The zero-based 5.25" drive index, or <see langword="null"/> when the unit is not a 5.25" drive.</param>
    internal UnitDescriptor(DriveDeclaration declaration, int? smartPortNumber, int? floppyDriveIndex)
    {
        ArgumentNullException.ThrowIfNull(declaration);
        Declaration = declaration;
        SmartPortNumber = smartPortNumber;
        FloppyDriveIndex = floppyDriveIndex;
    }

    /// <summary>
    /// Gets the profile declaration, including the backing this unit already uses.
    /// </summary>
    public DriveDeclaration Declaration { get; }

    /// <summary>
    /// Gets the 1-based profile unit id.
    /// </summary>
    public int ProfileUnit => Declaration.Unit;

    /// <summary>
    /// Gets the media kind.
    /// </summary>
    public VolumeKind Kind => Declaration.Kind;

    /// <summary>
    /// Gets the declared DrivePort mode.
    /// </summary>
    public Floppy525Mode Mode => Declaration.Mode;

    /// <summary>
    /// Gets the 1-based SmartPort unit number, or <see langword="null"/> when this unit is not on the SmartPort bus.
    /// </summary>
    /// <remarks>SmartPort unit 0 is the bus itself and is never a descriptor.</remarks>
    public int? SmartPortNumber { get; }

    /// <summary>
    /// Gets the zero-based 5.25" drive index, or <see langword="null"/> when this unit is not a <see cref="VolumeKind.Floppy525"/> unit.
    /// </summary>
    public int? FloppyDriveIndex { get; }

    /// <summary>
    /// Gets a value indicating whether media in this unit can be ejected.
    /// </summary>
    public bool Removable => Declaration.Removable;

    /// <summary>
    /// Gets the backing model the card already holds for this unit.
    /// </summary>
    public VolumeBacking Backing => Declaration.Backing;
}