// <copyright file="SlotCardDriveParserDrivePortTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Tests;

using System.Text.Json;

using BadMango.Emulator.Core.Configuration;

/// <summary>
/// Tests driveport profile parsing and validation rules.
/// </summary>
[TestFixture]
public sealed class SlotCardDriveParserDrivePortTests
{
    /// <summary>
    /// Verifies a configured maximum permits high DrivePort profile units.
    /// </summary>
    [Test]
    public void Parse_DrivePort_ConfiguredMaximum_AllowsUnitsNineAnd127()
    {
        SlotCardProfile card = CreateCard(
            5,
            "driveport",
            """
            {
              "maxUnits": 127,
              "drives": [
                { "unit": 9, "kind": "harddisk", "removable": false },
                { "unit": 127, "kind": "floppy35", "blocks": 1600 }
              ]
            }
            """);

        IReadOnlyList<DriveDeclaration> declarations = SlotCardDriveParser.Parse(card);

        Assert.That(declarations.Select(declaration => declaration.Unit), Is.EqualTo(new[] { 9, 127 }));
    }

    /// <summary>
    /// Verifies omitting <c>config.maxUnits</c> preserves the default range and message.
    /// </summary>
    [Test]
    public void Parse_DrivePort_DefaultMaximum_RejectsUnitNine()
    {
        SlotCardProfile card = CreateCard(
            5,
            "driveport",
            """{ "drives": [ { "unit": 9, "kind": "harddisk" } ] }""");

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => SlotCardDriveParser.Parse(card))!;

        Assert.That(error.Message, Does.Contain("out of range (1..8)"));
    }

    /// <summary>
    /// Verifies invalid DrivePort maximum values name <c>config.maxUnits</c>.
    /// </summary>
    /// <param name="value">The invalid JSON value.</param>
    [TestCase("0")]
    [TestCase("128")]
    [TestCase("\"127\"")]
    [TestCase("127.5")]
    public void Parse_DrivePort_InvalidMaximum_RejectsClearly(string value)
    {
        SlotCardProfile card = CreateCard(
            5,
            "driveport",
            $$"""{ "maxUnits": {{value}}, "drives": [] }""");

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => SlotCardDriveParser.Parse(card))!;

        Assert.That(error.Message, Does.Contain("config.maxUnits").And.Contain("1..127"));
    }

    /// <summary>
    /// Verifies the DrivePort-only key is unknown on Apple block cards.
    /// </summary>
    /// <param name="cardType">The block card type.</param>
    [TestCase("smartport")]
    [TestCase("scsi")]
    [TestCase("workstation")]
    public void Parse_BlockCard_Maximum_IsUnknown(string cardType)
    {
        SlotCardProfile card = CreateCard(
            5,
            cardType,
            """{ "maxUnits": 127, "drives": [] }""");

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => SlotCardDriveParser.Parse(card))!;

        Assert.That(error.Message, Does.Contain("unknown key 'maxUnits'"));
    }

    /// <summary>
    /// Verifies the DrivePort-only key is unknown on Disk II.
    /// </summary>
    [Test]
    public void Parse_DiskIi_Maximum_IsUnknown()
    {
        SlotCardProfile card = CreateCard(
            6,
            "disk-ii-compatible",
            """{ "maxUnits": 2, "drives": [] }""");

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => SlotCardDriveParser.Parse(card))!;

        Assert.That(error.Message, Does.Contain("unknown key 'maxUnits'"));
    }

    /// <summary>
    /// Verifies an Apple block card keeps the eight-unit parser cap.
    /// </summary>
    [Test]
    public void Parse_SmartPort_UnitNine_IsStillRejected()
    {
        SlotCardProfile card = CreateCard(
            5,
            "smartport",
            """{ "drives": [ { "unit": 9, "kind": "harddisk" } ] }""");

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => SlotCardDriveParser.Parse(card))!;

        Assert.That(error.Message, Does.Contain("out of range (1..8)"));
    }

    /// <summary>
    /// Verifies floppy525 can appear first in a mixed driveport list.
    /// </summary>
    [Test]
    public void Parse_DrivePort_AllowsFloppy525First()
    {
        SlotCardProfile card = CreateCard(
            5,
            "driveport",
            """
            {
              "drives": [
                { "unit": 4, "kind": "floppy525" },
                { "unit": 1, "kind": "harddisk", "removable": false },
                { "unit": 3, "kind": "ram", "backing": "ram", "blocks": 1600 }
              ]
            }
            """);

        IReadOnlyList<DriveDeclaration> declarations = SlotCardDriveParser.Parse(card);

        Assert.Multiple(() =>
        {
            Assert.That(declarations, Has.Count.EqualTo(3));
            Assert.That(declarations[0].Unit, Is.EqualTo(4));
            Assert.That(declarations[0].Kind, Is.EqualTo(VolumeKind.Floppy525));
            Assert.That(declarations[0].Mode, Is.EqualTo(Floppy525Mode.Auto));
            Assert.That(declarations[0].Image, Is.Null);
            Assert.That(declarations[1].Unit, Is.EqualTo(1));
            Assert.That(declarations[1].Kind, Is.EqualTo(VolumeKind.HardDisk));
            Assert.That(declarations[2].Unit, Is.EqualTo(3));
            Assert.That(declarations[2].Kind, Is.EqualTo(VolumeKind.Ram));
        });
    }

    /// <summary>
    /// Verifies floppy525 can appear in the middle of mixed driveport drives.
    /// </summary>
    [Test]
    public void Parse_DrivePort_AllowsFloppy525InTheMiddle()
    {
        SlotCardProfile card = CreateCard(
            5,
            "driveport",
            """
            {
              "drives": [
                { "unit": 1, "kind": "harddisk", "removable": false },
                { "unit": 2, "kind": "floppy525" },
                { "unit": 3, "kind": "ram", "backing": "ram", "blocks": 1600 }
              ]
            }
            """);

        IReadOnlyList<DriveDeclaration> declarations = SlotCardDriveParser.Parse(card);

        Assert.That(declarations.Select(declaration => declaration.Kind), Is.EqualTo(new[]
        {
            VolumeKind.HardDisk,
            VolumeKind.Floppy525,
            VolumeKind.Ram,
        }));
    }

    /// <summary>
    /// Verifies floppy525 can appear last and that two floppy525 units are allowed.
    /// </summary>
    [Test]
    public void Parse_DrivePort_AllowsFloppy525LastAndAtMostTwo()
    {
        SlotCardProfile card = CreateCard(
            5,
            "driveport",
            """
            {
              "drives": [
                { "unit": 1, "kind": "floppy35", "blocks": 1600 },
                { "unit": 3, "kind": "floppy525", "image": "disk1.dsk" },
                { "unit": 7, "kind": "floppy525" }
              ]
            }
            """);

        IReadOnlyList<DriveDeclaration> declarations = SlotCardDriveParser.Parse(card);

        Assert.Multiple(() =>
        {
            Assert.That(declarations, Has.Count.EqualTo(3));
            Assert.That(declarations.Count(declaration => declaration.Kind == VolumeKind.Floppy525), Is.EqualTo(2));
            Assert.That(declarations[2].Kind, Is.EqualTo(VolumeKind.Floppy525));
            Assert.That(declarations[2].Image, Is.Null);
        });
    }

    /// <summary>
    /// Verifies a third floppy525 declaration is rejected.
    /// </summary>
    [Test]
    public void Parse_DrivePort_RejectsThirdFloppy525()
    {
        SlotCardProfile card = CreateCard(
            5,
            "driveport",
            """
            {
              "drives": [
                { "unit": 1, "kind": "floppy525" },
                { "unit": 2, "kind": "floppy525" },
                { "unit": 3, "kind": "floppy525" }
              ]
            }
            """);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => SlotCardDriveParser.Parse(card))!;

        Assert.That(error.Message, Does.Contain("more than two floppy525 units"));
    }

    /// <summary>
    /// Verifies a raised unit cap does not raise the 5.25" mechanism limit.
    /// </summary>
    [Test]
    public void Parse_DrivePort_ConfiguredMaximum_StillRejectsThirdFloppy525()
    {
        SlotCardProfile card = CreateCard(
            5,
            "driveport",
            """
            {
              "maxUnits": 127,
              "drives": [
                { "unit": 9, "kind": "floppy525" },
                { "unit": 10, "kind": "floppy525" },
                { "unit": 127, "kind": "floppy525" }
              ]
            }
            """);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => SlotCardDriveParser.Parse(card))!;

        Assert.That(error.Message, Does.Contain("more than two floppy525 units"));
    }

    /// <summary>
    /// Verifies non-removable floppy525 declarations are rejected.
    /// </summary>
    [Test]
    public void Parse_DrivePort_RejectsNonRemovableFloppy525()
    {
        SlotCardProfile card = CreateCard(
            5,
            "driveport",
            """
            {
              "drives": [
                { "unit": 1, "kind": "floppy525", "removable": false }
              ]
            }
            """);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => SlotCardDriveParser.Parse(card))!;

        Assert.That(error.Message, Does.Contain("kind 'floppy525' requires removable true"));
    }

    /// <summary>
    /// Verifies non-image floppy525 declarations are rejected.
    /// </summary>
    [Test]
    public void Parse_DrivePort_RejectsNonImageFloppy525()
    {
        SlotCardProfile card = CreateCard(
            5,
            "driveport",
            """
            {
              "drives": [
                { "unit": 1, "kind": "floppy525", "backing": "ram" }
              ]
            }
            """);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => SlotCardDriveParser.Parse(card))!;

        Assert.That(error.Message, Does.Contain("kind 'floppy525' requires backing 'image'"));
    }

    /// <summary>
    /// Verifies block-only keys are rejected on floppy525 driveport entries.
    /// </summary>
    [Test]
    public void Parse_DrivePort_RejectsBlocksOnFloppy525()
    {
        SlotCardProfile card = CreateCard(
            5,
            "driveport",
            """
            {
              "drives": [
                { "unit": 1, "kind": "floppy525", "blocks": 1600 }
              ]
            }
            """);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => SlotCardDriveParser.Parse(card))!;

        Assert.That(error.Message, Does.Contain("does not support blocks"));
    }

    /// <summary>
    /// Verifies floppy525 mode parses and defaults to auto.
    /// </summary>
    [Test]
    public void Parse_DrivePort_ParsesFloppy525Mode()
    {
        SlotCardProfile card = CreateCard(
            5,
            "driveport",
            """
            {
              "drives": [
                { "unit": 1, "kind": "floppy525", "mode": "sector" },
                { "unit": 2, "kind": "floppy525", "mode": "block" },
                { "unit": 3, "kind": "floppy525" }
              ]
            }
            """);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => SlotCardDriveParser.Parse(card))!;
        Assert.That(error.Message, Does.Contain("more than two floppy525 units"));

        SlotCardProfile twoDrives = CreateCard(
            5,
            "driveport",
            """
            {
              "drives": [
                { "unit": 1, "kind": "floppy525", "mode": "sector" },
                { "unit": 2, "kind": "floppy525" }
              ]
            }
            """);

        IReadOnlyList<DriveDeclaration> declarations = SlotCardDriveParser.Parse(twoDrives);
        Assert.Multiple(() =>
        {
            Assert.That(declarations[0].Mode, Is.EqualTo(Floppy525Mode.Sector));
            Assert.That(declarations[1].Mode, Is.EqualTo(Floppy525Mode.Auto));
        });
    }

    /// <summary>
    /// Verifies mode is rejected when kind is not floppy525.
    /// </summary>
    [Test]
    public void Parse_DrivePort_RejectsModeOnNonFloppy525()
    {
        SlotCardProfile card = CreateCard(
            5,
            "driveport",
            """
            {
              "drives": [
                { "unit": 1, "kind": "harddisk", "mode": "block" }
              ]
            }
            """);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => SlotCardDriveParser.Parse(card))!;
        Assert.That(error.Message, Does.Contain("mode is supported only for kind 'floppy525'"));
    }

    /// <summary>
    /// Verifies block and sector modes are rejected when config.rom enables P5A override.
    /// </summary>
    /// <param name="mode">The rejected floppy525 mode.</param>
    [TestCase("block")]
    [TestCase("sector")]
    public void Parse_DrivePort_RejectsBlockAndSectorModesWhenP5aOverrideIsEnabled(string mode)
    {
        SlotCardProfile card = CreateCard(
            5,
            "driveport",
            $$"""
            {
              "rom": "driveport-p5a",
              "drives": [
                { "unit": 1, "kind": "floppy525", "mode": "{{mode}}" }
              ]
            }
            """);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => SlotCardDriveParser.Parse(card))!;
        Assert.That(error.Message, Does.Contain($"mode '{mode}' is not allowed"));
    }

    /// <summary>
    /// Verifies duplicate profile unit ids are rejected on driveport.
    /// </summary>
    [Test]
    public void Parse_DrivePort_RejectsDuplicateUnits()
    {
        SlotCardProfile card = CreateCard(
            5,
            "driveport",
            """
            {
              "drives": [
                { "unit": 2, "kind": "harddisk", "removable": false },
                { "unit": 2, "kind": "floppy525" }
              ]
            }
            """);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => SlotCardDriveParser.Parse(card))!;

        Assert.That(error.Message, Does.Contain("duplicate unit 2"));
    }

    /// <summary>
    /// Verifies unknown key hinting remains aligned with the existing parser behavior.
    /// </summary>
    [Test]
    public void Parse_DrivePort_UnknownTypeKey_HintsKind()
    {
        SlotCardProfile card = CreateCard(
            5,
            "driveport",
            """
            {
              "drives": [
                { "unit": 1, "type": "floppy525" }
              ]
            }
            """);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => SlotCardDriveParser.Parse(card))!;

        Assert.That(error.Message, Does.Contain("Did you mean 'kind'?"));
    }

    /// <summary>
    /// Verifies unsupported driveport kinds include a typo hint.
    /// </summary>
    [Test]
    public void Parse_DrivePort_KindTypo_ProvidesHint()
    {
        SlotCardProfile card = CreateCard(
            5,
            "driveport",
            """
            {
              "drives": [
                { "unit": 1, "kind": "flopy35" }
              ]
            }
            """);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => SlotCardDriveParser.Parse(card))!;

        Assert.That(error.Message, Does.Contain("Did you mean 'floppy35'?"));
    }

    /// <summary>
    /// Verifies ram and harddisk rules still apply on the block side of driveport.
    /// </summary>
    [Test]
    public void Parse_DrivePort_BlockSideRules_ArePreserved()
    {
        SlotCardProfile card = CreateCard(
            5,
            "driveport",
            """
            {
              "drives": [
                { "unit": 1, "kind": "ram", "backing": "image" }
              ]
            }
            """);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => SlotCardDriveParser.Parse(card))!;

        Assert.That(error.Message, Does.Contain("kind 'ram' requires backing 'ram'"));
    }

    /// <summary>
    /// Verifies PocketDrive parses on block-card paths with a removable empty image bay by default.
    /// </summary>
    /// <param name="cardType">The card type.</param>
    [TestCase("smartport")]
    [TestCase("scsi")]
    [TestCase("driveport")]
    public void Parse_BlockCard_PocketDrive_DefaultsToRemovableImageAndEmptyBay(string cardType)
    {
        SlotCardProfile card = CreateCard(
            5,
            cardType,
            """{ "drives": [ { "unit": 1, "kind": "pocketdrive" } ] }""");

        IReadOnlyList<DriveDeclaration> declarations = SlotCardDriveParser.Parse(card);

        Assert.Multiple(() =>
        {
            Assert.That(declarations, Has.Count.EqualTo(1));
            Assert.That(declarations[0].Kind, Is.EqualTo(VolumeKind.PocketDrive));
            Assert.That(declarations[0].Backing, Is.EqualTo(VolumeBacking.Image));
            Assert.That(declarations[0].Removable, Is.True);
            Assert.That(declarations[0].Image, Is.Null);
        });
    }

    /// <summary>
    /// Verifies PocketDrive kind parsing is case-insensitive.
    /// </summary>
    /// <param name="cardType">The card type.</param>
    [TestCase("smartport")]
    [TestCase("scsi")]
    [TestCase("driveport")]
    public void Parse_BlockCard_PocketDrive_MixedCaseAccepted(string cardType)
    {
        SlotCardProfile card = CreateCard(
            5,
            cardType,
            """{ "drives": [ { "unit": 1, "kind": "pocketDrive" } ] }""");

        IReadOnlyList<DriveDeclaration> declarations = SlotCardDriveParser.Parse(card);
        Assert.That(declarations[0].Kind, Is.EqualTo(VolumeKind.PocketDrive));
    }

    /// <summary>
    /// Verifies PocketDrive rejects removable=false in every block-card parser path.
    /// </summary>
    /// <param name="cardType">The card type.</param>
    [TestCase("smartport")]
    [TestCase("scsi")]
    [TestCase("driveport")]
    public void Parse_BlockCard_PocketDrive_RejectsRemovableFalse(string cardType)
    {
        SlotCardProfile card = CreateCard(
            5,
            cardType,
            """{ "drives": [ { "unit": 1, "kind": "pocketdrive", "removable": false } ] }""");

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => SlotCardDriveParser.Parse(card))!;
        Assert.That(error.Message, Does.Contain("pocketdrive").And.Contain("removable"));
    }

    /// <summary>
    /// Verifies PocketDrive keeps image backing and cannot be RAM-backed.
    /// </summary>
    /// <param name="cardType">The card type.</param>
    [TestCase("smartport")]
    [TestCase("scsi")]
    [TestCase("driveport")]
    public void Parse_BlockCard_PocketDrive_RejectsRamBacking(string cardType)
    {
        SlotCardProfile card = CreateCard(
            5,
            cardType,
            """{ "drives": [ { "unit": 1, "kind": "pocketdrive", "backing": "ram" } ] }""");

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => SlotCardDriveParser.Parse(card))!;
        Assert.That(error.Message, Does.Contain("backing 'ram' requires kind 'ram'"));
    }

    /// <summary>
    /// Verifies PocketDrive accepts hard-disk-class block counts.
    /// </summary>
    /// <param name="cardType">The card type.</param>
    [TestCase("smartport")]
    [TestCase("scsi")]
    [TestCase("driveport")]
    public void Parse_BlockCard_PocketDrive_AcceptsHardDiskSizeBlocks(string cardType)
    {
        SlotCardProfile card = CreateCard(
            5,
            cardType,
            """
            {
              "drives": [
                { "unit": 1, "kind": "pocketdrive", "blocks": 2048 },
                { "unit": 2, "kind": "pocketdrive", "blocks": 65535 }
              ]
            }
            """);

        IReadOnlyList<DriveDeclaration> declarations = SlotCardDriveParser.Parse(card);
        Assert.Multiple(() =>
        {
            Assert.That(declarations[0].Blocks, Is.EqualTo(2048));
            Assert.That(declarations[1].Blocks, Is.EqualTo(65535));
        });
    }

    private static SlotCardProfile CreateCard(int slot, string type, string config)
    {
        using JsonDocument document = JsonDocument.Parse(config);
        return new SlotCardProfile
        {
            Slot = slot,
            Type = type,
            Config = document.RootElement.Clone(),
        };
    }
}