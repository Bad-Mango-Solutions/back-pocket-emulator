// <copyright file="MachineProfileSchemaTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Contracts.Tests;

using System.Text.Json.Nodes;

using BadMango.Emulator.Host;

/// <summary>
/// Schema keyword coverage and document checks for <see cref="MachineProfileSchema"/>.
/// </summary>
[TestFixture]
public class MachineProfileSchemaTests
{
    /// <summary>
    /// The embedded machine profile schema uses only keywords the checker implements.
    /// </summary>
    [Test]
    public void EmbeddedSchema_Loads()
    {
        Assert.That(MachineProfileSchema.EnsureEmbeddedSchema, Throws.Nothing);
    }

    /// <summary>
    /// A schema keyword the checker does not implement fails at load and names the keyword and path.
    /// </summary>
    [Test]
    public void UnsupportedKeyword_FailsAtLoad()
    {
        JsonObject schema = JsonNode.Parse("""{"oneOf":[{"type":"string"}]}""")!.AsObject();

        InvalidOperationException? error = Assert.Throws<InvalidOperationException>(
            () => MachineProfileSchema.EnsureSupported(schema));

        Assert.Multiple(() =>
        {
            Assert.That(error!.Message, Does.Contain("oneOf"));
            Assert.That(error.Message, Does.Contain("$.oneOf"));
        });
    }

    /// <summary>
    /// The boot profile and a profile that exercises the schema's nested rules both pass.
    /// </summary>
    [Test]
    public void ValidProfiles_Pass()
    {
        Assert.Multiple(() =>
        {
            Assert.That(() => MachineProfileSchema.Validate(BootProfile.Document), Throws.Nothing);
            Assert.That(() => MachineProfileSchema.Validate(SampleProfile()), Throws.Nothing);
            Assert.That(
                () => MachineProfileSchema.Validate(SampleProfile().Replace(
                    "\"startupSlot\": 6",
                    "\"startupSlot\": 6, \"skipEmptyDrives\": true, \"removableMediaPrecedence\": true, \"bootOrder\": [\"6\", \"5:1\"]",
                    StringComparison.Ordinal)),
                Throws.Nothing);
            Assert.That(
                () => MachineProfileSchema.Validate(SampleProfile().Replace(
                    "\"startupSlot\": 6",
                    "\"startupSlot\": 6, \"bootOrder\": [\"5:3\", \"5:8\"]",
                    StringComparison.Ordinal)),
                Throws.Nothing);
            Assert.That(
                () => MachineProfileSchema.Validate(SampleProfile().Replace(
                    "\"drives\": []",
                    "\"drives\": [{\"unit\": 1}]",
                    StringComparison.Ordinal)),
                Throws.Nothing);
        });
    }

    /// <summary>
    /// Each invalid document names the location that failed.
    /// </summary>
    [Test]
    public void InvalidDocuments_NameTheLocation()
    {
        AssertInvalid(SampleProfile().Replace("\"name\": \"schema-sample\",", string.Empty, StringComparison.Ordinal), "$.name");
        AssertInvalid(SampleProfile().Replace("\"65C02\"", "\"z80\"", StringComparison.Ordinal), "$.cpu.type");
        AssertInvalid(SampleProfile().Replace("\"schema-sample\"", "\"Bad_Name\"", StringComparison.Ordinal), "$.name");
        AssertInvalid(
            SampleProfile().Replace("\"callLog\": \"off\"", "\"callLog\": \"off\", \"extra\": true", StringComparison.Ordinal),
            "$.guestOs.extra");
        AssertInvalid(
            SampleProfile().Replace(
                "\"drives\": []",
                "\"drives\": [{\"unit\": 1, \"type\": \"floppy35\"}]",
                StringComparison.Ordinal),
            "$.devices.slots.cards[0].config.drives[0].type");
        AssertInvalid(
            SampleProfile().Replace(
                "\"startupSlot\": 6",
                "\"startupSlot\": 6, \"bootOrder\": [\"0\"]",
                StringComparison.Ordinal),
            "$.boot.bootOrder[0]");
        AssertInvalid(
            SampleProfile().Replace(
                "\"startupSlot\": 6",
                "\"startupSlot\": 6, \"bootOrder\": [\"5:9\"]",
                StringComparison.Ordinal),
            "$.boot.bootOrder[0]");
        AssertInvalid(
            SampleProfile().Replace(
                "\"startupSlot\": 6",
                "\"startupSlot\": 6, \"bootOrder\": [\"5:0\"]",
                StringComparison.Ordinal),
            "$.boot.bootOrder[0]");
        AssertInvalid(
            SampleProfile().Replace(
                "\"type\": \"disk-ii-compatible\", \"config\": { \"drives\": [] }",
                "\"type\": \"smartport\", \"config\": { \"drives\": [{\"unit\": 1, \"type\": \"floppy35\"}] }",
                StringComparison.Ordinal),
            "$.devices.slots.cards[0].config.drives[0].type");
        AssertInvalid(SampleProfile().Replace("\"addressSpace\": 16", "\"addressSpace\": 4", StringComparison.Ordinal), "$.addressSpace");
        AssertInvalid(SampleProfile().Replace("\"start\": \"0x0000\"", "\"start\": \"main\"", StringComparison.Ordinal), "$.memory.regions[0].start");
    }

    /// <summary>
    /// A Disk II drive cannot declare block-storage keys such as <c>blocks</c>.
    /// </summary>
    [Test]
    public void DiskIiDrive_WithBlocks_IsInvalid()
    {
        AssertInvalid(
            SampleProfile().Replace(
                "\"drives\": []",
                "\"drives\": [{\"unit\": 1, \"blocks\": 280}]",
                StringComparison.Ordinal),
            "$.devices.slots.cards[0].config.drives[0].blocks");
    }

    /// <summary>
    /// The storage-card examples from the Machine Profile Configuration Guide parse.
    /// </summary>
    [Test]
    public void StorageCardGuideExamples_AreValid()
    {
        Assert.Multiple(() =>
        {
            Assert.That(() => MachineProfileSchema.Validate(StorageProfile(DiskIiGuideCard())), Throws.Nothing);
            Assert.That(() => MachineProfileSchema.Validate(StorageProfile(SmartPortGuideCard())), Throws.Nothing);
            Assert.That(() => MachineProfileSchema.Validate(StorageProfile(ScsiGuideCard())), Throws.Nothing);
            Assert.That(() => MachineProfileSchema.Validate(StorageProfile(WorkstationGuideCard())), Throws.Nothing);
            Assert.That(
                () => MachineProfileSchema.Validate(StorageProfile(SmartPortGuideCard(), inSet: true)),
                Throws.Nothing);
        });
    }

    /// <summary>
    /// Every checked-in storage example validates against the embedded machine profile schema.
    /// </summary>
    /// <param name="profileFileName">The example profile file name.</param>
    [TestCase("pocket2e-a2-enh-disk.json")]
    [TestCase("pocket2e-a2-enh-hd.json")]
    [TestCase("pocket2e-a2-enh-scsi.json")]
    public void StorageExampleProfile_IsValid(string profileFileName)
    {
        string profilePath = Path.Join(LocateRepositoryRoot(), "profiles", profileFileName);

        Assert.That(() => MachineProfileSchema.Validate(File.ReadAllText(profilePath)), Throws.Nothing);
    }

    /// <summary>
    /// Every shipped profile validates, uses <c>defaultMonitor</c> rather than <c>colorMode</c>,
    /// and the schema accepts the documented video keys.
    /// </summary>
    [Test]
    public void ShippedProfiles_ValidateAndRejectRetiredColorMode()
    {
        string profilesDirectory = Path.Join(LocateRepositoryRoot(), "profiles");
        string[] profilePaths = Directory.EnumerateFiles(profilesDirectory, "*.json")
            .OrderBy(static filePath => filePath, StringComparer.Ordinal)
            .ToArray();
        Assert.That(profilePaths, Is.Not.Empty);

        Assert.Multiple(() =>
        {
            foreach (string profilePath in profilePaths)
            {
                string json = File.ReadAllText(profilePath);
                Assert.That(() => MachineProfileSchema.Validate(json), Throws.Nothing, Path.GetFileName(profilePath));
                Assert.That(json, Does.Not.Contain("\"colorMode\""), Path.GetFileName(profilePath));
            }
        });
    }

    /// <summary>
    /// The schema accepts allowed <c>defaultMonitor</c> and <c>defaultOutput</c> values on a video device.
    /// </summary>
    /// <param name="config">The video device config object.</param>
    [TestCase("""{ "preset": "enhanced", "defaultMonitor": "ntsc" }""")]
    [TestCase("""{ "defaultMonitor": "greyscale" }""")]
    [TestCase("""{ "defaultMonitor": "greenscale" }""")]
    [TestCase("""{ "defaultMonitor": "amberscale" }""")]
    [TestCase("""{ "defaultMonitor": "rgb", "defaultOutput": "rgb" }""")]
    [TestCase("""{ "defaultOutput": "composite" }""")]
    [TestCase("""{ "defaultOutput": "rgb" }""")]
    public void VideoDefaults_AllowedValues_AreValid(string config)
    {
        Assert.That(() => MachineProfileSchema.Validate(VideoProfile(config)), Throws.Nothing);
    }

    /// <summary>
    /// The schema accepts an <c>rgb-card</c> motherboard entry.
    /// </summary>
    [Test]
    public void RgbCardEntry_IsValid()
    {
        Assert.That(() => MachineProfileSchema.Validate(RgbCardProfile()), Throws.Nothing);
    }

    /// <summary>
    /// The schema rejects unknown video default values and a <c>colorMode</c> property.
    /// </summary>
    [Test]
    public void VideoDefaults_UnknownValuesAndColorMode_AreInvalid()
    {
        AssertInvalid(
            VideoProfile("""{ "defaultMonitor": "sepia" }"""),
            "$.devices.motherboard[0].config.defaultMonitor");
        AssertInvalid(
            VideoProfile("""{ "defaultMonitor": "NTSC" }"""),
            "$.devices.motherboard[0].config.defaultMonitor");
        AssertInvalid(
            VideoProfile("""{ "defaultOutput": "hdmi" }"""),
            "$.devices.motherboard[0].config.defaultOutput");
        AssertInvalid(
            VideoProfile("""{ "defaultOutput": "COMPOSITE" }"""),
            "$.devices.motherboard[0].config.defaultOutput");
        AssertInvalid(
            VideoProfile("""{ "colorMode": "ntsc" }"""),
            "$.devices.motherboard[0].config.colorMode");
        AssertInvalid(
            VideoProfile("""{ "preset": "enhanced", "colorMode": "ntsc" }"""),
            "$.devices.motherboard[0].config.colorMode");
    }

    /// <summary>
    /// Storage-card configs reject legacy and unknown card-level keys.
    /// </summary>
    [Test]
    public void StorageCardConfig_RejectsUnsupportedKeys()
    {
        Assert.That(
            () => MachineProfileSchema.Validate(
                StorageProfile("""{ "slot": 4, "type": "pocketwatch", "config": { "custom": true } }""")),
            Throws.Nothing);
        AssertInvalid(
            StorageProfile("""{ "slot": 6, "type": "disk-ii-compatible", "config": { "drive1": "disk.dsk" } }"""),
            "$.devices.slots.cards[0].config.drive1");
        AssertInvalid(
            StorageProfile("""{ "slot": 6, "type": "disk-ii-compatible", "config": { "timing": "instant" } }"""),
            "$.devices.slots.cards[0].config.timing");
        AssertInvalid(
            StorageProfile("""{ "slot": 5, "type": "smartport", "config": { "unknown": true } }"""),
            "$.devices.slots.cards[0].config.unknown");
        AssertInvalid(
            StorageProfile("""{ "slot": 5, "type": "scsi", "config": { "drive2": "disk.po" } }"""),
            "$.devices.slots.cards[0].config.drive2");
        AssertInvalid(
            StorageProfile("""{ "slot": 5, "type": "workstation", "config": { "rom": "future-rom" } }"""),
            "$.devices.slots.cards[0].config.rom");
    }

    /// <summary>
    /// Disk II declarations enforce the controller's floppy-only shape.
    /// </summary>
    [Test]
    public void DiskIiDrive_RulesAreValidated()
    {
        AssertInvalid(
            StorageProfile("""{ "slot": 6, "type": "disk-ii-compatible", "config": { "drives": [ { "unit": 1, "kind": "floppy35" } ] } }"""),
            "$.devices.slots.cards[0].config.drives[0].kind");
        AssertInvalid(
            StorageProfile("""{ "slot": 6, "type": "disk-ii-compatible", "config": { "drives": [ { "unit": 1, "backing": "ram" } ] } }"""),
            "$.devices.slots.cards[0].config.drives[0].backing");
        AssertInvalid(
            StorageProfile("""{ "slot": 6, "type": "disk-ii-compatible", "config": { "drives": [ { "unit": 1, "removable": false } ] } }"""),
            "$.devices.slots.cards[0].config.drives[0].removable");
        AssertInvalid(
            StorageProfile("""{ "slot": 6, "type": "disk-ii-compatible", "config": { "drives": [ { "unit": 3 } ] } }"""),
            "$.devices.slots.cards[0].config.drives[0].unit");
    }

    /// <summary>
    /// Block storage declarations enforce floppy removability and registered block counts.
    /// </summary>
    [Test]
    public void BlockDrive_RulesAreValidated()
    {
        AssertInvalid(
            StorageProfile("""{ "slot": 5, "type": "smartport", "config": { "drives": [ { "unit": 1, "kind": "floppy35", "removable": false } ] } }"""),
            "$.devices.slots.cards[0].config.drives[0].removable");
        AssertInvalid(
            StorageProfile("""{ "slot": 5, "type": "smartport", "config": { "drives": [ { "unit": 1, "kind": "floppy525", "removable": false } ] } }"""),
            "$.devices.slots.cards[0].config.drives[0].removable");
        AssertInvalid(
            StorageProfile("""{ "slot": 5, "type": "smartport", "config": { "drives": [ { "unit": 1, "kind": "pocketdrive", "removable": false } ] } }"""),
            "$.devices.slots.cards[0].config.drives[0].removable");
        AssertInvalid(
            StorageProfile("""{ "slot": 5, "type": "smartport", "config": { "drives": [ { "unit": 1, "kind": "floppy35", "blocks": 280 } ] } }"""),
            "$.devices.slots.cards[0].config.drives[0].blocks");
        AssertInvalid(
            StorageProfile("""{ "slot": 5, "type": "smartport", "config": { "drives": [ { "unit": 1, "kind": "floppy525", "blocks": 1600 } ] } }"""),
            "$.devices.slots.cards[0].config.drives[0].blocks");
        AssertInvalid(
            StorageProfile("""{ "slot": 5, "type": "smartport", "config": { "drives": [ { "unit": 1, "kind": "floppy35", "backing": "ram" } ] } }"""),
            "$.devices.slots.cards[0].config.drives[0].backing");
        AssertInvalid(
            StorageProfile("""{ "slot": 5, "type": "smartport", "config": { "drives": [ { "unit": 1, "kind": "ram", "backing": "image" } ] } }"""),
            "$.devices.slots.cards[0].config.drives[0].backing");
        Assert.That(
            () => MachineProfileSchema.Validate(
                StorageProfile("""{ "slot": 5, "type": "smartport", "config": { "drives": [ { "unit": 1, "kind": "floppy35", "blocks": null }, { "unit": 2, "kind": "floppy525", "blocks": null } ] } }""")),
            Throws.Nothing);
        Assert.That(
            () => MachineProfileSchema.Validate(
                StorageProfile("""{ "slot": 5, "type": "smartport", "config": { "drives": [ { "unit": 1, "kind": "pocketdrive", "blocks": 2048 }, { "unit": 2, "kind": "pocketdrive", "blocks": 65535 } ] } }""")),
            Throws.Nothing);
    }

    /// <summary>
    /// A block drive with no <c>kind</c> and <c>removable</c> true infers <c>floppy35</c>, so its <c>blocks</c> must be a 3.5" size.
    /// A <c>backing</c> of <c>ram</c> infers <c>ram</c> instead, which has no size list.
    /// </summary>
    [Test]
    public void BlockDrive_OmittedKindInfersFloppy35SizeList()
    {
        AssertInvalid(
            StorageProfile("""{ "slot": 5, "type": "smartport", "config": { "drives": [ { "unit": 1, "removable": true, "blocks": 280 } ] } }"""),
            "$.devices.slots.cards[0].config.drives[0].blocks");
        Assert.Multiple(() =>
        {
            Assert.That(
                () => MachineProfileSchema.Validate(
                    StorageProfile("""{ "slot": 5, "type": "smartport", "config": { "drives": [ { "unit": 1, "removable": true, "blocks": 800 } ] } }""")),
                Throws.Nothing);
            Assert.That(
                () => MachineProfileSchema.Validate(
                    StorageProfile("""{ "slot": 5, "type": "smartport", "config": { "drives": [ { "unit": 1, "removable": true, "blocks": null } ] } }""")),
                Throws.Nothing);
            Assert.That(
                () => MachineProfileSchema.Validate(
                    StorageProfile("""{ "slot": 5, "type": "smartport", "config": { "drives": [ { "unit": 1, "removable": true, "backing": "ram", "blocks": 280 } ] } }""")),
                Throws.Nothing);
            Assert.That(
                () => MachineProfileSchema.Validate(
                    StorageProfile("""{ "slot": 5, "type": "smartport", "config": { "drives": [ { "unit": 1, "blocks": 280 } ] } }""")),
                Throws.Nothing);
        });
    }

    /// <summary>
    /// Block-card timing and SCSI kind restrictions match the card parsers.
    /// </summary>
    [Test]
    public void BlockCardRules_AreValidated()
    {
        foreach (string cardType in new[] { "smartport", "scsi", "workstation" })
        {
            AssertInvalid(
                StorageProfile(
                    "{ \"slot\": 5, \"type\": \"" + cardType + "\", \"config\": { \"cyclesPerBlock\": 4096 } }"),
                "$.devices.slots.cards[0].config.timing");
            AssertInvalid(
                StorageProfile(
                    "{ \"slot\": 5, \"type\": \"" + cardType + "\", \"config\": { \"timing\": \"instant\", \"cyclesPerBlock\": 4096 } }"),
                "$.devices.slots.cards[0].config.timing");
        }

        AssertInvalid(
            StorageProfile("""{ "slot": 5, "type": "scsi", "config": { "drives": [ { "unit": 1, "kind": "network" } ] } }"""),
            "$.devices.slots.cards[0].config.drives[0].kind");
        Assert.That(
            () => MachineProfileSchema.Validate(
                StorageProfile("""{ "slot": 5, "type": "smartport", "config": { "drives": [ { "unit": 1, "kind": "network" } ] } }""")),
            Throws.Nothing);
    }

    /// <summary>
    /// The DrivePort example from the Machine Profile Configuration Guide parses, including mixed <c>drives[]</c> order and an alias.
    /// </summary>
    [Test]
    public void DrivePortGuideExample_IsValid()
    {
        Assert.Multiple(() =>
        {
            Assert.That(() => MachineProfileSchema.Validate(StorageProfile(DrivePortGuideCard())), Throws.Nothing);
            Assert.That(() => MachineProfileSchema.Validate(StorageProfile(DrivePortGuideCard(), inSet: true)), Throws.Nothing);
            Assert.That(
                () => MachineProfileSchema.Validate(StorageProfile(
                    """{ "slot": 5, "type": "driveport", "id": "driveport", "config": { "drives": [ { "unit": 1, "kind": "floppy525", "blocks": null, "saveImage": null } ] } }""")),
                Throws.Nothing);
        });
    }

    /// <summary>
    /// A DrivePort <c>floppy525</c> unit rejects a block count, accepts sector mode, and rejects <c>mode</c> on other kinds.
    /// </summary>
    [Test]
    public void DrivePortFloppy525_ModeValidation()
    {
        Assert.That(
            () => MachineProfileSchema.Validate(
                StorageProfile("""{ "slot": 5, "type": "driveport", "config": { "drives": [ { "unit": 1, "kind": "floppy525", "mode": "sector" } ] } }""")),
            Throws.Nothing);
        AssertInvalid(
            StorageProfile("""{ "slot": 5, "type": "driveport", "config": { "drives": [ { "unit": 1, "kind": "floppy525", "blocks": 280 } ] } }"""),
            "$.devices.slots.cards[0].config.drives[0].blocks");
        AssertInvalid(
            StorageProfile("""{ "slot": 5, "type": "driveport", "config": { "drives": [ { "unit": 1, "kind": "harddisk", "mode": "block" } ] } }"""),
            "$.devices.slots.cards[0].config.drives[0].kind");
        Assert.That(
            () => MachineProfileSchema.Validate(
                StorageProfile("""{ "slot": 5, "type": "driveport", "config": { "drives": [ { "unit": 1, "kind": "pocketdrive" } ] } }""")),
            Throws.Nothing);
        AssertInvalid(
            StorageProfile("""{ "slot": 5, "type": "driveport", "config": { "drives": [ { "unit": 1, "kind": "network" } ] } }"""),
            "$.devices.slots.cards[0].config.drives[0].kind");
        AssertInvalid(
            StorageProfile("""{ "slot": 5, "type": "driveport", "config": { "timing": "instant", "cyclesPerBlock": 4096 } }"""),
            "$.devices.slots.cards[0].config.timing");
        AssertInvalid(
            StorageProfile("""{ "slot": 5, "type": "driveport", "config": { "drive1": "disk.dsk", "drives": [ { "unit": 1, "kind": "floppy525" } ] } }"""),
            "$.devices.slots.cards[0].config.drive1");
        AssertInvalid(
            StorageProfile("""{ "slot": 5, "type": "driveport", "config": { "drive2": "disk.dsk" } }"""),
            "$.devices.slots.cards[0].config.drive2");
    }

    /// <summary>
    /// DrivePort permits its 127-unit profile shape while Apple block cards remain capped at 8.
    /// </summary>
    [Test]
    public void DrivePortMaximumUnits_SchemaRangeAndDriveCardIsolation()
    {
        Assert.That(
            () => MachineProfileSchema.Validate(
                StorageProfile("""{ "slot": 5, "type": "driveport", "config": { "maxUnits": 127, "drives": [ { "unit": 127, "kind": "floppy35", "blocks": 1600 } ] } }""")),
            Throws.Nothing);
        AssertInvalid(
            StorageProfile("""{ "slot": 5, "type": "driveport", "config": { "maxUnits": 128, "drives": [] } }"""),
            "$.devices.slots.cards[0].config.maxUnits");

        foreach (string cardType in new[] { "smartport", "scsi", "workstation" })
        {
            AssertInvalid(
                StorageProfile(
                    "{ \"slot\": 5, \"type\": \"" + cardType + "\", \"config\": { \"maxUnits\": 127, \"drives\": [] } }"),
                "$.devices.slots.cards[0].config.maxUnits");
            AssertInvalid(
                StorageProfile(
                    "{ \"slot\": 5, \"type\": \"" + cardType + "\", \"config\": { \"drives\": [ { \"unit\": 9, \"kind\": \"ram\", \"backing\": \"ram\" } ] } }"),
                "$.devices.slots.cards[0].config.drives[0].unit");
        }
    }

    /// <summary>
    /// A DrivePort <c>floppy35</c> unit, explicit or inferred from an omitted <c>kind</c> with <c>removable</c> true,
    /// limits <c>blocks</c> to the 3.5" sizes or null. A <c>backing</c> of <c>ram</c> infers <c>ram</c>, which has no size list.
    /// </summary>
    [Test]
    public void DrivePortFloppy35_SizeListIsValidated()
    {
        AssertInvalid(
            StorageProfile("""{ "slot": 5, "type": "driveport", "config": { "drives": [ { "unit": 1, "kind": "floppy35", "blocks": 280 } ] } }"""),
            "$.devices.slots.cards[0].config.drives[0].blocks");
        AssertInvalid(
            StorageProfile("""{ "slot": 5, "type": "driveport", "config": { "drives": [ { "unit": 1, "removable": true, "blocks": 280 } ] } }"""),
            "$.devices.slots.cards[0].config.drives[0].blocks");
        Assert.Multiple(() =>
        {
            Assert.That(
                () => MachineProfileSchema.Validate(
                    StorageProfile("""{ "slot": 5, "type": "driveport", "config": { "drives": [ { "unit": 1, "kind": "floppy35", "blocks": 800 }, { "unit": 2, "kind": "floppy35", "blocks": null } ] } }""")),
                Throws.Nothing);
            Assert.That(
                () => MachineProfileSchema.Validate(
                    StorageProfile("""{ "slot": 5, "type": "driveport", "config": { "drives": [ { "unit": 1, "removable": true, "blocks": 2880 } ] } }""")),
                Throws.Nothing);
            Assert.That(
                () => MachineProfileSchema.Validate(
                    StorageProfile("""{ "slot": 5, "type": "driveport", "config": { "drives": [ { "unit": 1, "removable": true, "backing": "ram", "blocks": 280 } ] } }""")),
                Throws.Nothing);
            Assert.That(
                () => MachineProfileSchema.Validate(
                    StorageProfile("""{ "slot": 5, "type": "driveport", "config": { "drives": [ { "unit": 1, "blocks": 280 }, { "unit": 2, "kind": "harddisk", "blocks": 8192 } ] } }""")),
                Throws.Nothing);
        });
    }

    /// <summary>
    /// A DrivePort <c>floppy35</c> or <c>floppy525</c> unit rejects <c>removable</c> false, as profile parse does.
    /// </summary>
    [Test]
    public void DrivePortFloppy_RemovableFalseIsRejected()
    {
        AssertInvalid(
            StorageProfile("""{ "slot": 5, "type": "driveport", "config": { "drives": [ { "unit": 1, "kind": "floppy35", "removable": false } ] } }"""),
            "$.devices.slots.cards[0].config.drives[0].removable");
        AssertInvalid(
            StorageProfile("""{ "slot": 5, "type": "driveport", "config": { "drives": [ { "unit": 1, "kind": "floppy525", "removable": false } ] } }"""),
            "$.devices.slots.cards[0].config.drives[0].removable");
        AssertInvalid(
            StorageProfile("""{ "slot": 5, "type": "driveport", "config": { "drives": [ { "unit": 1, "kind": "pocketdrive", "removable": false } ] } }"""),
            "$.devices.slots.cards[0].config.drives[0].removable");
        Assert.That(
            () => MachineProfileSchema.Validate(
                StorageProfile("""{ "slot": 5, "type": "driveport", "config": { "drives": [ { "unit": 1, "kind": "floppy35", "removable": true }, { "unit": 2, "kind": "floppy525", "removable": true }, { "unit": 3, "kind": "pocketdrive", "removable": true } ] } }""")),
            Throws.Nothing);
    }

    /// <summary>
    /// A block-storage drive may declare <c>blocks</c>.
    /// </summary>
    [Test]
    public void BlockDrive_WithBlocks_IsValid()
    {
        string json = SampleProfile().Replace(
            "\"type\": \"disk-ii-compatible\", \"config\": { \"drives\": [] }",
            "\"type\": \"smartport\", \"config\": { \"drives\": [{\"unit\": 1, \"blocks\": 8192}] }",
            StringComparison.Ordinal);

        Assert.That(() => MachineProfileSchema.Validate(json), Throws.Nothing);
    }

    private static void AssertInvalid(string json, string location)
    {
        InvalidOperationException? error = Assert.Throws<InvalidOperationException>(() => MachineProfileSchema.Validate(json));
        Assert.Multiple(() =>
        {
            Assert.That(error!.Message, Does.Contain("schemas/machine-profile.schema.json"));
            Assert.That(error.Message, Does.Contain(location));
        });
    }

    // Mirrors the DrivePort example in specs/reference/Machine Profile Configuration Guide.md; keep the two in sync.
    private static string DrivePortGuideCard()
        => """
            {
                "slot": 5,
                "type": "driveport",
                "id": "driveport",
                "config": {
                    "maxUnits": 127,
                    "timing": "instant",
                    "drives": [
                        { "unit": 4, "kind": "floppy525", "mode": "auto" },
                        { "unit": 1, "kind": "harddisk", "image": "volume.po", "blocks": 8192 },
                        { "unit": 3, "kind": "floppy35" },
                        { "unit": 2, "kind": "ram", "backing": "ram", "blocks": 1600 },
                        { "unit": 8, "kind": "floppy525", "mode": "nibble" }
                    ]
                }
            }
            """;

    private static string DiskIiGuideCard()
        => """
            {
                "slot": 6,
                "type": "disk-ii-compatible",
                "config": {
                    "rom": "a2-enh-diskii-s6-rom",
                    "drives": [
                        { "unit": 1, "kind": "floppy525", "image": "library://disks/game.dsk" },
                        { "unit": 2 }
                    ]
                }
            }
            """;

    private static string SmartPortGuideCard()
        => """
            {
                "slot": 7,
                "type": "smartport",
                "config": {
                    "timing": "approximate",
                    "cyclesPerBlock": 4096,
                    "drives": [
                        { "unit": 1, "kind": "harddisk", "image": "library://disks/hd.po", "blocks": 65535 },
                        { "unit": 2, "kind": "ram", "blocks": 2048, "saveImage": "library://disks/ram.po" },
                        { "unit": 3, "kind": "floppy35" },
                        { "unit": 4, "kind": "floppy525", "blocks": 280 }
                    ]
                }
            }
            """;

    private static string ScsiGuideCard()
        => """
            {
                "slot": 7,
                "type": "scsi",
                "config": {
                    "timing": "instant",
                    "drives": [
                        { "unit": 1, "kind": "harddisk", "image": "library://disks/scsi.po", "blocks": 8192 }
                    ]
                }
            }
            """;

    private static string WorkstationGuideCard()
        => """
            {
                "slot": 5,
                "type": "workstation",
                "config": {
                    "drives": [
                        { "unit": 1, "kind": "network", "image": "library://disks/server.po" }
                    ]
                }
            }
            """;

    private static string StorageProfile(string card, bool inSet = false)
    {
        string slots = inSet
            ? "{ \"enabled\": true, \"cards\": [], \"sets\": { \"work\": { \"cards\": [ " + card + " ] } } }"
            : "{ \"enabled\": true, \"cards\": [ " + card + " ] }";
        return "{"
            + "\"name\": \"schema-storage\","
            + "\"cpu\": { \"type\": \"65C02\" },"
            + "\"memory\": { \"regions\": [ { \"name\": \"ram\", \"type\": \"ram\", \"start\": \"0x0000\", \"size\": \"0x1000\", \"permissions\": \"rwx\" } ] },"
            + "\"devices\": { \"slots\": " + slots + " },"
            + "\"boot\": { \"startupSlot\": 5 }"
            + "}";
    }

    private static string VideoProfile(string config)
    {
        return "{"
            + "\"name\": \"schema-video\","
            + "\"cpu\": { \"type\": \"65C02\" },"
            + "\"memory\": { \"regions\": [ { \"name\": \"ram\", \"type\": \"ram\", \"start\": \"0x0000\", \"size\": \"0x1000\", \"permissions\": \"rwx\" } ] },"
            + "\"devices\": { \"motherboard\": [ { \"type\": \"video\", \"enabled\": true, \"config\": " + config + " } ] }"
            + "}";
    }

    private static string RgbCardProfile()
    {
        return """
            {
                "name": "schema-rgb-card",
                "cpu": { "type": "65C02" },
                "memory": { "regions": [ { "name": "ram", "type": "ram", "start": "0x0000", "size": "0x1000", "permissions": "rwx" } ] },
                "devices": {
                    "motherboard": [
                        { "type": "video", "enabled": true },
                        { "type": "rgb-card", "enabled": true }
                    ]
                }
            }
            """;
    }

    private static string SampleProfile()
    {
        return """
            {
                "name": "schema-sample",
                "cpu": { "type": "65C02", "clockSpeed": 1020484 },
                "addressSpace": 16,
                "memory": {
                    "regions": [
                        { "name": "ram", "type": "ram", "start": "0x0000", "size": "0x1000", "permissions": "rwx" }
                    ]
                },
                "devices": {
                    "slots": {
                        "enabled": true,
                        "cards": [ { "slot": 6, "type": "disk-ii-compatible", "config": { "drives": [] } } ]
                    }
                },
                "boot": { "startupSlot": 6, "powerOnMemory": { "pattern": "zero", "seed": 1 } },
                "guestOs": { "detect": false, "callLog": "off" }
            }
            """;
    }

    /// <summary>
    /// Finds the repository root by walking up from the test output directory.
    /// </summary>
    /// <returns>The directory that contains <c>BackPocketEmulator.slnx</c> and <c>profiles/</c>.</returns>
    private static string LocateRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Join(directory.FullName, "BackPocketEmulator.slnx"))
                && Directory.Exists(Path.Join(directory.FullName, "profiles")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException(
            $"Could not locate the repository root from {AppContext.BaseDirectory}.");
    }
}