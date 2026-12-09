// <copyright file="DrivePortUnitNumberTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Configuration;

using Serilog;

/// <summary>
/// DrivePort unit numbers stay on <see cref="BadMango.Emulator.Core.Drives.UnitTable"/> across reset.
/// </summary>
[TestFixture]
public sealed class DrivePortUnitNumberTests
{
    /// <summary>
    /// Verifies interleaved profile units keep today's SmartPort numbers, numeric <c>disk drives</c> order, and profile boot order.
    /// </summary>
    [Test]
    public void AddUnit_InterleavedFloppy525_NumbersMatchProfileOrderRules()
    {
        using Serilog.Core.Logger logger = new LoggerConfiguration().CreateLogger();
        using DrivePortCard card = new(logger);
        AddInterleaved(card);
        AssertCardNumbers(card);
    }

    /// <summary>
    /// Verifies reset, reset assert, and reset release leave SmartPort numbers and drive indexes where they were.
    /// </summary>
    [Test]
    public void Reset_PreservesSmartPortNumbersAndDriveIndexes()
    {
        using Serilog.Core.Logger logger = new LoggerConfiguration().CreateLogger();
        using DrivePortCard card = new(logger);
        AddInterleaved(card);

        card.Reset();
        AssertCardNumbers(card);
        card.OnResetAsserted(new Cycle(1));
        card.OnResetReleased(new Cycle(2));
        AssertCardNumbers(card);
    }

    /// <summary>
    /// Verifies block/auto floppy525 units reserve SmartPort numbers after non-floppy units.
    /// </summary>
    [Test]
    public void AddUnit_AutoAndBlockFloppy525_ReserveSmartPortNumbers()
    {
        using Serilog.Core.Logger logger = new LoggerConfiguration().CreateLogger();
        using DrivePortCard card = new(logger);
        card.AddUnit(Declaration(4, VolumeKind.Floppy525, Floppy525Mode.Auto), blockMedia: null, trackMedia: null, imagePath: null);
        card.AddUnit(Declaration(1, VolumeKind.HardDisk), media: null, imagePath: null);
        card.AddUnit(Declaration(3, VolumeKind.Floppy35), blockMedia: null, trackMedia: null, imagePath: null);
        card.AddUnit(Declaration(8, VolumeKind.Floppy525, Floppy525Mode.Block), blockMedia: null, trackMedia: null, imagePath: null);

        Assert.Multiple(() =>
        {
            Assert.That(card.TryGetSmartPortUnitForProfileUnit(1, out int hardDisk), Is.True);
            Assert.That(hardDisk, Is.EqualTo(1));
            Assert.That(card.TryGetSmartPortUnitForProfileUnit(3, out int floppy35), Is.True);
            Assert.That(floppy35, Is.EqualTo(2));
            Assert.That(card.TryGetSmartPortUnitForProfileUnit(4, out int autoFloppy), Is.True);
            Assert.That(autoFloppy, Is.EqualTo(3));
            Assert.That(card.TryGetSmartPortUnitForProfileUnit(8, out int blockFloppy), Is.True);
            Assert.That(blockFloppy, Is.EqualTo(4));
        });
    }

    /// <summary>
    /// Verifies DrivePort carries a custom cap through its table and runtime.
    /// </summary>
    [Test]
    public void AddUnit_CustomMaximumUnits_RoutesHighProfileUnits()
    {
        using Serilog.Core.Logger logger = new LoggerConfiguration().CreateLogger();
        using DrivePortCard card = new(logger, maxUnits: 127);

        card.AddUnit(Declaration(9, VolumeKind.HardDisk), media: null, imagePath: null);
        card.AddUnit(Declaration(127, VolumeKind.HardDisk), media: null, imagePath: null);

        Assert.Multiple(() =>
        {
            Assert.That(card.MaxUnits, Is.EqualTo(127));
            Assert.That(card.UnitTable.MaximumProfileUnit, Is.EqualTo(127));
            Assert.That(card.UnitTable.TryGetByProfileUnit(9, out _), Is.True);
            Assert.That(card.UnitTable.TryGetByProfileUnit(127, out _), Is.True);
            Assert.That(card.TryGetBlockUnitForProfileUnit(9, out int unit9, out _), Is.True);
            Assert.That(unit9, Is.EqualTo(1));
            Assert.That(card.TryGetBlockUnitForProfileUnit(127, out int unit127, out _), Is.True);
            Assert.That(unit127, Is.EqualTo(2));
        });
    }

    /// <summary>
    /// Verifies DrivePort retains the default profile-unit cap.
    /// </summary>
    [Test]
    public void AddUnit_DefaultMaximumUnits_RejectsProfileUnitNine()
    {
        using Serilog.Core.Logger logger = new LoggerConfiguration().CreateLogger();
        using DrivePortCard card = new(logger);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => card.AddUnit(Declaration(9, VolumeKind.HardDisk), media: null, imagePath: null))!;

        Assert.That(error.Message, Is.EqualTo("drive unit 9 is out of range (1..8)."));
    }

    /// <summary>
    /// Verifies slot-ROM regeneration clamps the firmware generator's unit-count input.
    /// </summary>
    [Test]
    public void AddUnit_CustomMaximumUnits_AboveFirmwareLimit_RegeneratesRom()
    {
        using Serilog.Core.Logger logger = new LoggerConfiguration().CreateLogger();
        using DrivePortCard card = new(logger, maxUnits: 127)
        {
            SlotNumber = 7,
        };

        for (int unit = 1; unit <= 16; unit++)
        {
            card.AddUnit(Declaration(unit, VolumeKind.HardDisk), media: null, imagePath: null);
        }

        Assert.Multiple(() =>
        {
            Assert.That(card.HighestConfiguredUnit, Is.EqualTo(16));
            Assert.That(card.ROMRegion, Is.Not.Null);
        });
    }

    private static void AssertCardNumbers(DrivePortCard card)
    {
        Assert.Multiple(() =>
        {
            Assert.That(card.GetProfileUnits(), Is.EqualTo(new[] { 1, 3, 4, 8 }));
            Assert.That(card.TryGetSmartPortUnitForProfileUnit(4, out _), Is.False);
            Assert.That(card.TryGetSmartPortUnitForProfileUnit(8, out _), Is.False);
            Assert.That(card.TryGetSmartPortUnitForProfileUnit(1, out int hardDisk), Is.True);
            Assert.That(hardDisk, Is.EqualTo(1));
            Assert.That(card.TryGetSmartPortUnitForProfileUnit(3, out int floppy35), Is.True);
            Assert.That(floppy35, Is.EqualTo(2));
            Assert.That(card.TryGetProfileUnitForSmartPortUnit(1, out int hardDiskProfile), Is.True);
            Assert.That(hardDiskProfile, Is.EqualTo(1));
            Assert.That(card.TryGetProfileUnitForSmartPortUnit(2, out int floppy35Profile), Is.True);
            Assert.That(floppy35Profile, Is.EqualTo(3));
            Assert.That(card.TryGetProfileUnitForSmartPortUnit(0, out _), Is.False);
            Assert.That(card.TryGetFloppyDriveIndexForProfileUnit(4, out int firstDrive), Is.True);
            Assert.That(firstDrive, Is.EqualTo(0));
            Assert.That(card.TryGetFloppyDriveIndexForProfileUnit(8, out int secondDrive), Is.True);
            Assert.That(secondDrive, Is.EqualTo(1));
            Assert.That(card.TryGetProfileUnitForFloppyDriveIndex(0, out int firstProfile), Is.True);
            Assert.That(firstProfile, Is.EqualTo(4));
            Assert.That(card.TryGetProfileUnitForFloppyDriveIndex(1, out int secondProfile), Is.True);
            Assert.That(secondProfile, Is.EqualTo(8));
            Assert.That(card.TryGetFloppyDriveIndexForProfileUnit(1, out _), Is.False);
            Assert.That(card.FloppyDriveCount, Is.EqualTo(2));
            Assert.That(card.GetBootCandidates().Select(candidate => candidate.Unit), Is.EqualTo(new[] { 4, 1, 3, 8 }));
            Assert.That(card.GetBootCandidates().Select(candidate => candidate.Access), Is.EqualTo(new[]
            {
                BootAccessPath.Nibble,
                BootAccessPath.Block,
                BootAccessPath.Block,
                BootAccessPath.Nibble,
            }));
        });
    }

    private static void AddInterleaved(DrivePortCard card)
    {
        card.AddUnit(Declaration(4, VolumeKind.Floppy525), blockMedia: null, trackMedia: null, imagePath: null);
        card.AddUnit(Declaration(1, VolumeKind.HardDisk), media: null, imagePath: null);
        card.AddUnit(Declaration(3, VolumeKind.Floppy35), blockMedia: null, trackMedia: null, imagePath: null);
        card.AddUnit(Declaration(8, VolumeKind.Floppy525), blockMedia: null, trackMedia: null, imagePath: null);
    }

    private static DriveDeclaration Declaration(int unit, VolumeKind kind, Floppy525Mode mode = Floppy525Mode.Nibble)
    {
        bool removable = kind is VolumeKind.Floppy525 or VolumeKind.Floppy35;
        return new DriveDeclaration(
            Unit: unit,
            Kind: kind,
            Backing: VolumeBacking.Image,
            Image: null,
            SaveImage: null,
            Blocks: null,
            Removable: removable,
            WriteProtect: false,
            Mode: kind == VolumeKind.Floppy525 ? mode : Floppy525Mode.Auto);
    }
}