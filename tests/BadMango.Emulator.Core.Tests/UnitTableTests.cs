// <copyright file="UnitTableTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Tests;

using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Drives;

/// <summary>
/// Numbering and lookup tests for <see cref="UnitTable"/>.
/// </summary>
[TestFixture]
public sealed class UnitTableTests
{
    /// <summary>
    /// Verifies descriptors stay in the declaration list's order.
    /// </summary>
    [Test]
    public void Create_PreservesProfileOrder()
    {
        UnitTable table = UnitTable.Create(
        [
            Declaration(4, VolumeKind.Floppy525),
            Declaration(1, VolumeKind.HardDisk),
            Declaration(3, VolumeKind.Ram),
        ]);

        Assert.That(table.Select(descriptor => descriptor.ProfileUnit), Is.EqualTo(new[] { 4, 1, 3 }));
    }

    /// <summary>
    /// Verifies a leading 5.25" unit takes drive index 0 and the later block units are SmartPort 1 and 2.
    /// </summary>
    [Test]
    public void Create_AssignsSmartPortNumbers_WhenFloppy525IsFirst()
    {
        UnitTable table = UnitTable.Create(
        [
            Declaration(4, VolumeKind.Floppy525),
            Declaration(1, VolumeKind.HardDisk),
            Declaration(3, VolumeKind.Ram),
        ]);

        AssertNumbering(
            table,
            expectedProfileUnits: [4, 1, 3],
            expectedSmartPort: [null, 1, 2],
            expectedDriveIndex: [0, null, null]);
    }

    /// <summary>
    /// Verifies a 5.25" unit between block units is skipped and does not open a hole in the SmartPort numbers.
    /// </summary>
    [Test]
    public void Create_AssignsSmartPortNumbers_WhenFloppy525IsInTheMiddle()
    {
        UnitTable table = UnitTable.Create(
        [
            Declaration(1, VolumeKind.HardDisk),
            Declaration(2, VolumeKind.Floppy525),
            Declaration(8, VolumeKind.Ram),
        ]);

        AssertNumbering(
            table,
            expectedProfileUnits: [1, 2, 8],
            expectedSmartPort: [1, null, 2],
            expectedDriveIndex: [null, 0, null]);
    }

    /// <summary>
    /// Verifies trailing 5.25" units stay off SmartPort and keep drive indexes in profile order.
    /// </summary>
    [Test]
    public void Create_AssignsSmartPortNumbers_WhenFloppy525IsLast()
    {
        UnitTable table = UnitTable.Create(
        [
            Declaration(1, VolumeKind.Floppy35),
            Declaration(2, VolumeKind.HardDisk),
            Declaration(3, VolumeKind.Floppy525),
            Declaration(4, VolumeKind.Floppy525),
        ]);

        AssertNumbering(
            table,
            expectedProfileUnits: [1, 2, 3, 4],
            expectedSmartPort: [1, 2, null, null],
            expectedDriveIndex: [null, null, 0, 1]);
        Assert.That(table[2].Removable, Is.True);
        Assert.That(table[2].Backing, Is.EqualTo(VolumeBacking.Image));
        Assert.That(table[0].Kind, Is.EqualTo(VolumeKind.Floppy35));
    }

    /// <summary>
    /// Verifies a 5.25" unit is absent from every SmartPort lookup.
    /// </summary>
    [Test]
    public void Create_LeavesFloppy525Unnumbered()
    {
        UnitTable table = UnitTable.Create(
        [
            Declaration(2, VolumeKind.Floppy525, Floppy525Mode.Sector),
            Declaration(1, VolumeKind.Floppy525, Floppy525Mode.Nibble),
        ]);

        Assert.Multiple(() =>
        {
            Assert.That(table.FloppyDriveCount, Is.EqualTo(2));
            Assert.That(table.Any(descriptor => descriptor.SmartPortNumber.HasValue), Is.False);
            Assert.That(table.TryGetBySmartPortNumber(1, out _), Is.False);
            Assert.That(table.TryGetByFloppyDriveIndex(0, out UnitDescriptor? first), Is.True);
            Assert.That(first!.ProfileUnit, Is.EqualTo(2));
            Assert.That(table.TryGetByFloppyDriveIndex(1, out UnitDescriptor? second), Is.True);
            Assert.That(second!.ProfileUnit, Is.EqualTo(1));
        });
    }

    /// <summary>
    /// Verifies replacing a floppy525 declaration can switch between nibble and sector without changing numbering.
    /// </summary>
    [Test]
    public void WithDeclaration_AllowsNibbleAndSectorCategorySwap()
    {
        UnitTable original = UnitTable.Create([Declaration(2, VolumeKind.Floppy525, Floppy525Mode.Nibble)]);
        UnitTable updated = original.WithDeclaration(Declaration(2, VolumeKind.Floppy525, Floppy525Mode.Sector));

        Assert.Multiple(() =>
        {
            Assert.That(updated[0].Mode, Is.EqualTo(Floppy525Mode.Sector));
            Assert.That(updated[0].SmartPortNumber, Is.Null);
            Assert.That(updated[0].FloppyDriveIndex, Is.EqualTo(0));
        });
    }

    /// <summary>
    /// Verifies floppy525 auto/block units reserve SmartPort numbers after non-floppy units.
    /// </summary>
    [Test]
    public void Create_AppendsSmartPortNumbers_ForAutoAndBlockFloppy525()
    {
        UnitTable table = UnitTable.Create(
        [
            Declaration(4, VolumeKind.Floppy525, Floppy525Mode.Auto),
            Declaration(1, VolumeKind.HardDisk),
            Declaration(8, VolumeKind.Floppy525, Floppy525Mode.Block),
            Declaration(3, VolumeKind.Floppy35),
        ]);

        AssertNumbering(
            table,
            expectedProfileUnits: [4, 1, 8, 3],
            expectedSmartPort: [3, 1, 4, 2],
            expectedDriveIndex: [0, null, 1, null]);
    }

    /// <summary>
    /// Verifies sector-mode floppy525 units stay off SmartPort like nibble units.
    /// </summary>
    [Test]
    public void Create_SectorFloppy525_DoesNotReserveSmartPortNumber()
    {
        UnitTable table = UnitTable.Create(
        [
            Declaration(4, VolumeKind.Floppy525, Floppy525Mode.Sector),
            Declaration(1, VolumeKind.HardDisk),
            Declaration(8, VolumeKind.Floppy525, Floppy525Mode.Block),
        ]);

        AssertNumbering(
            table,
            expectedProfileUnits: [4, 1, 8],
            expectedSmartPort: [null, 1, 2],
            expectedDriveIndex: [0, null, 1]);
    }

    /// <summary>
    /// Verifies the default declaration mode is auto.
    /// </summary>
    [Test]
    public void Create_DefaultFloppy525Mode_IsAuto()
    {
        UnitTable table = UnitTable.Create(
        [
            new DriveDeclaration(1, VolumeKind.Floppy525, VolumeBacking.Image, null, null, null, true, false),
            Declaration(2, VolumeKind.HardDisk),
        ]);

        Assert.Multiple(() =>
        {
            Assert.That(table[0].Mode, Is.EqualTo(Floppy525Mode.Auto));
            Assert.That(table[0].SmartPortNumber, Is.EqualTo(2));
            Assert.That(table[0].FloppyDriveIndex, Is.EqualTo(0));
        });
    }

    /// <summary>
    /// Verifies a third 5.25" unit is rejected with the DrivePort card's error.
    /// </summary>
    [Test]
    public void Create_RejectsThirdFloppy525()
    {
        ArgumentException error = Assert.Throws<ArgumentException>(() => UnitTable.Create(
        [
            Declaration(1, VolumeKind.Floppy525),
            Declaration(2, VolumeKind.Floppy525),
            Declaration(3, VolumeKind.Floppy525),
        ]))!;

        Assert.That(error.Message, Does.Contain("DrivePort supports at most two floppy525 units."));
    }

    /// <summary>
    /// Verifies a repeated profile unit id is rejected with the parser's duplicate error.
    /// </summary>
    [Test]
    public void Create_RejectsDuplicateProfileUnit()
    {
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => UnitTable.Create(
        [
            Declaration(2, VolumeKind.HardDisk),
            Declaration(2, VolumeKind.Floppy525),
        ]))!;

        Assert.That(error.Message, Is.EqualTo("config.drives has duplicate unit 2."));
    }

    /// <summary>
    /// Verifies a profile unit outside 1..8 is rejected with the parser's range error.
    /// </summary>
    /// <param name="unit">The rejected profile unit id.</param>
    [TestCase(0)]
    [TestCase(9)]
    [TestCase(-1)]
    public void Create_RejectsOutOfRangeProfileUnit(int unit)
    {
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => UnitTable.Create([Declaration(unit, VolumeKind.HardDisk)]))!;

        Assert.That(error.Message, Is.EqualTo($"drive unit {unit} is out of range (1..8)."));
    }

    /// <summary>
    /// Verifies custom profile-unit caps survive table updates.
    /// </summary>
    [Test]
    public void Create_CustomMaximumProfileUnit_PreservesCap()
    {
        UnitTable table = UnitTable.Create(
        [
            Declaration(9, VolumeKind.HardDisk),
            Declaration(127, VolumeKind.Ram),
        ],
        maximumProfileUnit: 127);

        UnitTable updated = table.WithDeclaration(Declaration(64, VolumeKind.Floppy35));

        Assert.Multiple(() =>
        {
            Assert.That(table.TryGetByProfileUnit(9, out _), Is.True);
            Assert.That(table.TryGetByProfileUnit(127, out _), Is.True);
            Assert.That(updated.TryGetByProfileUnit(64, out _), Is.True);
            Assert.That(
                () => UnitTable.Create([Declaration(128, VolumeKind.HardDisk)], maximumProfileUnit: 127),
                Throws.TypeOf<InvalidOperationException>()
                    .With.Message.EqualTo("drive unit 128 is out of range (1..127)."));
            Assert.That(
                () => UnitTable.Create([], maximumProfileUnit: 0),
                Throws.TypeOf<ArgumentOutOfRangeException>()
                    .With.Message.Contains("Maximum profile unit must be in the range 1..127."));
            Assert.That(
                () => UnitTable.Create([], maximumProfileUnit: 128),
                Throws.TypeOf<ArgumentOutOfRangeException>()
                    .With.Message.Contains("Maximum profile unit must be in the range 1..127."));
        });
    }

    /// <summary>
    /// Verifies lookups for ids that were not assigned return false.
    /// </summary>
    [Test]
    public void TryGet_MissingIds_ReturnsFalse()
    {
        UnitTable table = UnitTable.Create(
        [
            Declaration(1, VolumeKind.HardDisk),
            Declaration(2, VolumeKind.Floppy525),
        ]);

        Assert.Multiple(() =>
        {
            Assert.That(table.TryGetByProfileUnit(3, out UnitDescriptor? missingProfile), Is.False);
            Assert.That(missingProfile, Is.Null);
            Assert.That(table.TryGetBySmartPortNumber(0, out UnitDescriptor? bus), Is.False);
            Assert.That(bus, Is.Null);
            Assert.That(table.TryGetBySmartPortNumber(2, out _), Is.False);
            Assert.That(table.TryGetByFloppyDriveIndex(1, out _), Is.False);
            Assert.That(table.TryGetByFloppyDriveIndex(-1, out _), Is.False);
            Assert.That(UnitTable.Empty.TryGetByProfileUnit(1, out _), Is.False);
        });
    }

    /// <summary>
    /// Verifies numbering is a pure function of the declaration list, so a reset that keeps the declarations cannot move it.
    /// </summary>
    [Test]
    public void Create_Numbering_IsStableAcrossSimulatedReset()
    {
        DriveDeclaration[] declarations =
        [
            Declaration(1, VolumeKind.Floppy35),
            Declaration(2, VolumeKind.HardDisk),
            Declaration(3, VolumeKind.Floppy525),
            Declaration(4, VolumeKind.Floppy525),
        ];
        UnitTable before = UnitTable.Create(declarations);
        int?[] smartPort = [.. before.Select(descriptor => descriptor.SmartPortNumber)];
        int?[] driveIndex = [.. before.Select(descriptor => descriptor.FloppyDriveIndex)];

        // Reset does not rebuild the table. The same declarations produce the same numbers.
        UnitTable afterReset = UnitTable.Create(declarations);
        DriveDeclaration replaced = declarations[1] with { Image = "big.hdv" };
        UnitTable replacedBacking = before.WithDeclaration(replaced);

        Assert.Multiple(() =>
        {
            Assert.That(before.Select(descriptor => descriptor.SmartPortNumber), Is.EqualTo(smartPort));
            Assert.That(before.Select(descriptor => descriptor.FloppyDriveIndex), Is.EqualTo(driveIndex));
            Assert.That(afterReset.Select(descriptor => descriptor.SmartPortNumber), Is.EqualTo(smartPort));
            Assert.That(afterReset.Select(descriptor => descriptor.FloppyDriveIndex), Is.EqualTo(driveIndex));
            Assert.That(replacedBacking.Select(descriptor => descriptor.SmartPortNumber), Is.EqualTo(smartPort));
            Assert.That(replacedBacking.Select(descriptor => descriptor.FloppyDriveIndex), Is.EqualTo(driveIndex));
            Assert.That(replacedBacking[1].Declaration.Image, Is.EqualTo("big.hdv"));
            Assert.That(replacedBacking[1].ProfileUnit, Is.EqualTo(2));
            Assert.That(before[1].Declaration.Image, Is.Null);
        });
    }

    /// <summary>
    /// Verifies replacing a unit cannot switch it between the 5.25" path and SmartPort.
    /// </summary>
    [Test]
    public void WithDeclaration_RejectsKindCategoryChange()
    {
        UnitTable table = UnitTable.Create([Declaration(2, VolumeKind.HardDisk)]);

        ArgumentException error = Assert.Throws<ArgumentException>(
            () => table.WithDeclaration(Declaration(2, VolumeKind.Floppy525)))!;

        Assert.Multiple(() =>
        {
            Assert.That(error.Message, Does.Contain("kind cannot change"));
            Assert.That(table[0].Kind, Is.EqualTo(VolumeKind.HardDisk));
            Assert.That(table[0].SmartPortNumber, Is.EqualTo(1));
        });
    }

    /// <summary>
    /// Verifies a null declaration list is rejected.
    /// </summary>
    [Test]
    public void Create_RejectsNullDeclarations()
    {
        IReadOnlyList<DriveDeclaration>? declarations = null;

        Assert.Throws<ArgumentNullException>(() => UnitTable.Create(declarations!));
    }

    private static void AssertNumbering(
        UnitTable table,
        int[] expectedProfileUnits,
        int?[] expectedSmartPort,
        int?[] expectedDriveIndex)
    {
        Assert.Multiple(() =>
        {
            Assert.That(table.Select(descriptor => descriptor.ProfileUnit), Is.EqualTo(expectedProfileUnits));
            Assert.That(table.Select(descriptor => descriptor.SmartPortNumber), Is.EqualTo(expectedSmartPort));
            Assert.That(table.Select(descriptor => descriptor.FloppyDriveIndex), Is.EqualTo(expectedDriveIndex));
        });

        for (int index = 0; index < expectedProfileUnits.Length; index++)
        {
            int profileUnit = expectedProfileUnits[index];
            Assert.That(table.TryGetByProfileUnit(profileUnit, out UnitDescriptor? descriptor), Is.True);
            Assert.That(descriptor!.SmartPortNumber, Is.EqualTo(expectedSmartPort[index]));
            Assert.That(descriptor.FloppyDriveIndex, Is.EqualTo(expectedDriveIndex[index]));
            if (expectedSmartPort[index] is int smartPortNumber)
            {
                Assert.That(table.TryGetBySmartPortNumber(smartPortNumber, out UnitDescriptor? bySmartPort), Is.True);
                Assert.That(bySmartPort!.ProfileUnit, Is.EqualTo(profileUnit));
            }

            if (expectedDriveIndex[index] is int floppyDriveIndex)
            {
                Assert.That(table.TryGetByFloppyDriveIndex(floppyDriveIndex, out UnitDescriptor? byDrive), Is.True);
                Assert.That(byDrive!.ProfileUnit, Is.EqualTo(profileUnit));
            }
        }
    }

    private static DriveDeclaration Declaration(int unit, VolumeKind kind, Floppy525Mode mode = Floppy525Mode.Nibble)
    {
        bool removable = kind is VolumeKind.Floppy525 or VolumeKind.Floppy35;
        VolumeBacking backing = kind == VolumeKind.Ram ? VolumeBacking.Ram : VolumeBacking.Image;
        return new DriveDeclaration(
            Unit: unit,
            Kind: kind,
            Backing: backing,
            Image: null,
            SaveImage: null,
            Blocks: null,
            Removable: removable,
            WriteProtect: false,
            Mode: kind == VolumeKind.Floppy525 ? mode : Floppy525Mode.Auto);
    }
}