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
                    "\"timing\": \"instant\"",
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
                "\"timing\": \"instant\"",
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
                "\"type\": \"disk-ii-compatible\", \"config\": { \"timing\": \"instant\" }",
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
                "\"timing\": \"instant\"",
                "\"drives\": [{\"unit\": 1, \"blocks\": 280}]",
                StringComparison.Ordinal),
            "$.devices.slots.cards[0].config.drives[0].blocks");
    }

    /// <summary>
    /// The DrivePort example from the Machine Profile Configuration Guide parses, including mixed <c>drives[]</c> order and an alias.
    /// </summary>
    [Test]
    public void DrivePortGuideExample_IsValid()
    {
        Assert.Multiple(() =>
        {
            Assert.That(() => MachineProfileSchema.Validate(DrivePortProfile(DrivePortGuideCard())), Throws.Nothing);
            Assert.That(() => MachineProfileSchema.Validate(DrivePortProfile(DrivePortGuideCard(), inSet: true)), Throws.Nothing);
            Assert.That(
                () => MachineProfileSchema.Validate(DrivePortProfile(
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
                DrivePortProfile("""{ "slot": 5, "type": "driveport", "config": { "drives": [ { "unit": 1, "kind": "floppy525", "mode": "sector" } ] } }""")),
            Throws.Nothing);
        AssertInvalid(
            DrivePortProfile("""{ "slot": 5, "type": "driveport", "config": { "drives": [ { "unit": 1, "kind": "floppy525", "blocks": 280 } ] } }"""),
            "$.devices.slots.cards[0].config.drives[0].blocks");
        AssertInvalid(
            DrivePortProfile("""{ "slot": 5, "type": "driveport", "config": { "drives": [ { "unit": 1, "kind": "harddisk", "mode": "block" } ] } }"""),
            "$.devices.slots.cards[0].config.drives[0].kind");
        AssertInvalid(
            DrivePortProfile("""{ "slot": 5, "type": "driveport", "config": { "drives": [ { "unit": 1, "kind": "network" } ] } }"""),
            "$.devices.slots.cards[0].config.drives[0].kind");
        AssertInvalid(
            DrivePortProfile("""{ "slot": 5, "type": "driveport", "config": { "drives": [ { "unit": 9, "kind": "ram", "backing": "ram" } ] } }"""),
            "$.devices.slots.cards[0].config.drives[0].unit");
        AssertInvalid(
            DrivePortProfile("""{ "slot": 5, "type": "driveport", "config": { "timing": "instant", "cyclesPerBlock": 4096 } }"""),
            "$.devices.slots.cards[0].config.timing");
        AssertInvalid(
            DrivePortProfile("""{ "slot": 5, "type": "driveport", "config": { "drive1": "disk.dsk", "drives": [ { "unit": 1, "kind": "floppy525" } ] } }"""),
            "$.devices.slots.cards[0].config.drive1");
        AssertInvalid(
            DrivePortProfile("""{ "slot": 5, "type": "driveport", "config": { "drive2": "disk.dsk" } }"""),
            "$.devices.slots.cards[0].config.drive2");
    }

    /// <summary>
    /// A block-storage drive may declare <c>blocks</c>.
    /// </summary>
    [Test]
    public void BlockDrive_WithBlocks_IsValid()
    {
        string json = SampleProfile().Replace(
            "\"type\": \"disk-ii-compatible\", \"config\": { \"timing\": \"instant\" }",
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

    private static string DrivePortProfile(string card, bool inSet = false)
    {
        string slots = inSet
            ? "{ \"enabled\": true, \"cards\": [], \"sets\": { \"work\": { \"cards\": [ " + card + " ] } } }"
            : "{ \"enabled\": true, \"cards\": [ " + card + " ] }";
        return "{"
            + "\"name\": \"schema-driveport\","
            + "\"cpu\": { \"type\": \"65C02\" },"
            + "\"memory\": { \"regions\": [ { \"name\": \"ram\", \"type\": \"ram\", \"start\": \"0x0000\", \"size\": \"0x1000\", \"permissions\": \"rwx\" } ] },"
            + "\"devices\": { \"slots\": " + slots + " },"
            + "\"boot\": { \"startupSlot\": 5 }"
            + "}";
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
                        "cards": [ { "slot": 6, "type": "disk-ii-compatible", "config": { "timing": "instant" } } ]
                    }
                },
                "boot": { "startupSlot": 6, "powerOnMemory": { "pattern": "zero", "seed": 1 } },
                "guestOs": { "detect": false, "callLog": "off" }
            }
            """;
    }
}