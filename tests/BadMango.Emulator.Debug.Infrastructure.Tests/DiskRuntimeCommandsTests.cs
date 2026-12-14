// <copyright file="DiskRuntimeCommandsTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Tests;

using System.Text.Json;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Drives;
using BadMango.Emulator.Core.Interfaces.Signaling;
using BadMango.Emulator.Debug.Abstractions;
using BadMango.Emulator.Debug.Infrastructure;
using BadMango.Emulator.Debug.Infrastructure.Commands.DeviceCommands;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Storage;
using BadMango.Emulator.Storage.Backends;
using BadMango.Emulator.Storage.Formats;
using BadMango.Emulator.Storage.Gcr;
using BadMango.Emulator.Storage.Media;
using BadMango.Unit.Components;

using Moq;

using Serilog;

/// <summary>
/// Unit tests for the runtime <see cref="DiskDrivesCommand"/>, <see cref="DiskInsertCommand"/>,
/// <see cref="DiskEjectCommand"/>, <see cref="DiskForceEjectCommand"/>, and <see cref="DiskFlushCommand"/> debug subcommands
/// (PRD §6.5 FR-DC3..FR-DC6).
/// </summary>
[TestFixture]
public sealed class DiskRuntimeCommandsTests
{
    private string tempRoot = null!;
    private DebugContext debugContext = null!;
    private StringWriter outputWriter = null!;
    private StringWriter errorWriter = null!;
    private Mock<IMachine> machine = null!;
    private Mock<ISlotManager> slotManager = null!;
    private ILogger logger = null!;

    /// <summary>Sets up per-test fixtures including a mocked machine + slot manager.</summary>
    [SetUp]
    public void SetUp()
    {
        this.tempRoot = Path.Join(Path.GetTempPath(), $"bms-disk-rt-{Guid.NewGuid():N}");
        Directory.CreateDirectory(this.tempRoot);

        this.outputWriter = new StringWriter();
        this.errorWriter = new StringWriter();
        this.logger = Generator.Log().Object;

        var dispatcher = new CommandDispatcher();
        this.debugContext = new DebugContext(dispatcher, this.outputWriter, this.errorWriter);
        this.debugContext.AttachDiskImageFactory(new DiskImageFactory());

        this.slotManager = new Mock<ISlotManager>();
        this.machine = new Mock<IMachine>();
        this.machine.Setup(m => m.GetComponent<ISlotManager>()).Returns(this.slotManager.Object);
        this.debugContext.AttachMachine(this.machine.Object);
    }

    /// <summary>Cleans up per-test temp files.</summary>
    [TearDown]
    public void TearDown()
    {
        this.outputWriter.Dispose();
        this.errorWriter.Dispose();
        this.debugContext.Dispose();
        try
        {
            if (Directory.Exists(this.tempRoot))
            {
                Directory.Delete(this.tempRoot, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best effort.
        }
    }

    /// <summary>All four subcommand classes carry the auto-registration attribute.</summary>
    [Test]
    public void RuntimeSubcommands_AreMarkedForAutoRegistration()
    {
        var attr = typeof(BadMango.Emulator.Devices.DeviceDebugCommandAttribute);
        var drives = new DiskDrivesCommand();
        Assert.Multiple(() =>
        {
            Assert.That(typeof(DiskDrivesCommand).GetCustomAttributes(attr, inherit: false), Is.Not.Empty);
            Assert.That(typeof(DiskInsertCommand).GetCustomAttributes(attr, inherit: false), Is.Not.Empty);
            Assert.That(typeof(DiskEjectCommand).GetCustomAttributes(attr, inherit: false), Is.Not.Empty);
            Assert.That(typeof(DiskForceEjectCommand).GetCustomAttributes(attr, inherit: false), Is.Not.Empty);
            Assert.That(typeof(DiskFlushCommand).GetCustomAttributes(attr, inherit: false), Is.Not.Empty);
            Assert.That(typeof(DiskModeCommand).GetCustomAttributes(attr, inherit: false), Is.Not.Empty);
            Assert.That(drives.Name, Is.EqualTo("disk-drives"));
            Assert.That(drives.Aliases, Is.EqualTo(new[] { "diskdrives" }));
        });
    }

    /// <summary>The parent <c>disk</c> command routes the four runtime subcommands.</summary>
    [Test]
    public void DiskCommand_RoutesRuntimeSubcommands()
    {
        var (card, ctl) = MakeMockController(slot: 6, driveCount: 2);
        this.slotManager.Setup(m => m.GetCard(6)).Returns(card.Object);
        ctl.Setup(c => c.GetDriveSnapshot(It.IsAny<int>())).Returns(EmptySnapshot());

        var parent = new DiskCommand();
        var drives = parent.Execute(this.debugContext, ["drives"]);

        Assert.Multiple(() =>
        {
            Assert.That(drives.Success, Is.True, drives.Message);
            Assert.That(this.outputWriter.ToString(), Does.Contain("Slot 6"));
        });
    }

    /// <summary>
    /// <c>disk list</c> is an unknown subcommand so #636 can claim the name.
    /// </summary>
    [Test]
    public void DiskCommand_List_IsUnknownSubcommand()
    {
        var parent = new DiskCommand();
        var result = parent.Execute(this.debugContext, ["list"]);

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.False);
            Assert.That(result.Message, Does.Contain("Unknown 'disk' subcommand: 'list'"));
            Assert.That(result.Message, Does.Contain("'drives'"));
        });
    }

    /// <summary><c>disk drives</c> with no installed disk controllers prints a friendly stub.</summary>
    [Test]
    public void DiskDrives_NoControllers_PrintsNoneInstalled()
    {
        var result = new DiskDrivesCommand().Execute(this.debugContext, []);

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(this.outputWriter.ToString(), Does.Contain("No disk controllers installed"));
        });
    }

    /// <summary><c>disk drives</c> rejects extra positional arguments.</summary>
    [Test]
    public void DiskDrives_RejectsExtraArgs()
    {
        var result = new DiskDrivesCommand().Execute(this.debugContext, ["6:1"]);
        Assert.That(result.Success, Is.False);
    }

    /// <summary><c>disk drives --json</c> emits machine-readable live controller and drive data.</summary>
    [Test]
    public void DiskDrives_Json_PrintsControllerAndDriveSnapshot()
    {
        var (card, ctl) = MakeMockController(slot: 6, driveCount: 1);
        this.slotManager.Setup(m => m.GetCard(6)).Returns(card.Object);
        ctl.Setup(c => c.GetDriveSnapshot(0)).Returns(new DriveSnapshot(
            Selected: true,
            MotorOn: true,
            PhaseLatch: 1,
            QuarterTrack: 16,
            WriteProtect: false,
            HasMedia: true,
            MountedImagePath: "/tmp/json.dsk",
            Geometry: DiskGeometry.Standard525Dos));

        var result = new DiskDrivesCommand().Execute(this.debugContext, ["--json"]);
        Assert.That(result.Success, Is.True, result.Message);

        using JsonDocument json = JsonDocument.Parse(this.outputWriter.ToString());
        JsonElement root = json.RootElement;
        Assert.Multiple(() =>
        {
            Assert.That(root.GetProperty("schema").GetString(), Is.EqualTo("emudbg/v1"));
            JsonElement payload = root.GetProperty("payload");
            Assert.That(payload.ValueKind, Is.EqualTo(JsonValueKind.Array));
            Assert.That(payload.GetArrayLength(), Is.EqualTo(1));
            Assert.That(payload[0].GetProperty("slot").GetInt32(), Is.EqualTo(6));
            Assert.That(payload[0].GetProperty("drives")[0].GetProperty("mountedImagePath").GetString(), Is.EqualTo("/tmp/json.dsk"));
            Assert.That(payload[0].GetProperty("drives")[0].GetProperty("geometry").GetProperty("trackCount").GetInt32(), Is.EqualTo(35));
        });
    }

    /// <summary>
    /// One unreadable drive is reported on its row and does not fail the other drive.
    /// </summary>
    [Test]
    public void DiskDrives_Json_ReportsUnreadableDriveWithoutFailingTheCommand()
    {
        var (card, ctl) = MakeMockController(slot: 6, driveCount: 2);
        this.slotManager.Setup(m => m.GetCard(6)).Returns(card.Object);
        ctl.Setup(c => c.GetDriveSnapshot(0)).Returns(new DriveSnapshot(
            Selected: true,
            MotorOn: false,
            PhaseLatch: 0,
            QuarterTrack: 4,
            WriteProtect: false,
            HasMedia: true,
            MountedImagePath: "/tmp/ok.dsk",
            Geometry: null));
        ctl.Setup(c => c.GetDriveSnapshot(1)).Throws(new InvalidOperationException("drive 2 is unreadable"));

        var result = new DiskDrivesCommand().Execute(this.debugContext, ["--json"]);
        Assert.That(result.Success, Is.True, result.Message);

        using JsonDocument json = JsonDocument.Parse(this.outputWriter.ToString());
        JsonElement drives = json.RootElement.GetProperty("payload")[0].GetProperty("drives");
        Assert.Multiple(() =>
        {
            Assert.That(drives.GetArrayLength(), Is.EqualTo(2));
            Assert.That(drives[0].GetProperty("mountedImagePath").GetString(), Is.EqualTo("/tmp/ok.dsk"));
            Assert.That(drives[1].GetProperty("error").GetString(), Is.EqualTo("drive 2 is unreadable"));
            Assert.That(drives[0].TryGetProperty("error", out _), Is.False);
        });
    }

    /// <summary><c>disk drives --json</c> is an emudbg/v1 envelope.</summary>
    [Test]
    public void DiskDrives_Json_MatchesGoldenEnvelope()
    {
        var (card, ctl) = MakeMockController(slot: 6, driveCount: 1);
        this.slotManager.Setup(m => m.GetCard(6)).Returns(card.Object);
        ctl.Setup(c => c.GetDriveSnapshot(0)).Returns(new DriveSnapshot(
            Selected: true,
            MotorOn: true,
            PhaseLatch: 1,
            QuarterTrack: 16,
            WriteProtect: false,
            HasMedia: true,
            MountedImagePath: "/tmp/json.dsk",
            Geometry: DiskGeometry.Standard525Dos));

        var renderer = new DebugOutputRenderer(
            new EmudbgOptions(JsonOutput: true),
            () => new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var result = new DiskDrivesCommand(null, renderer).Execute(this.debugContext, ["--json"]);

        Assert.That(result.Success, Is.True, result.Message);
        Assert.That(this.outputWriter.ToString().Trim(), Is.EqualTo("""
{
  "schema": "emudbg/v1",
  "payload": [
    {
      "slot": 6,
      "name": "Disk II Controller",
      "driveCount": 1,
      "drives": [
        {
          "drive": 1,
          "kind": "floppy525",
          "removable": true,
          "selected": true,
          "motorOn": true,
          "phaseLatch": 1,
          "quarterTrack": 16,
          "writeProtect": false,
          "hasMedia": true,
          "mountedImagePath": "/tmp/json.dsk",
          "geometry": {
            "trackCount": 35,
            "sectorsPerTrack": 16,
            "bytesPerSector": 256,
            "sectorOrder": "Dos33",
            "totalBytes": 143360
          },
          "motorOffPending": false
        }
      ]
    }
  ],
  "timestamp": "2020-01-01T00:00:00+00:00"
}
""".Trim()));
    }

    /// <summary><c>disk drives</c> rejects unknown options.</summary>
    [Test]
    public void DiskDrives_RejectsUnknownOption()
    {
        var result = new DiskDrivesCommand().Execute(this.debugContext, ["--yaml"]);
        Assert.That(result.Success, Is.False);
    }

    /// <summary><c>disk drives</c> prints a row per drive (mounted and empty) with snapshot fields.</summary>
    [Test]
    public void DiskDrives_PrintsPerDriveSnapshot()
    {
        var (card, ctl) = MakeMockController(slot: 6, driveCount: 2);
        this.slotManager.Setup(m => m.GetCard(6)).Returns(card.Object);

        ctl.Setup(c => c.GetDriveSnapshot(0)).Returns(new DriveSnapshot(
            Selected: true,
            MotorOn: false,
            PhaseLatch: 0,
            QuarterTrack: 12,
            WriteProtect: true,
            HasMedia: true,
            MountedImagePath: "/tmp/img.dsk",
            Geometry: DiskGeometry.Standard525Dos));
        ctl.Setup(c => c.GetDriveSnapshot(1)).Returns(EmptySnapshot());

        var result = new DiskDrivesCommand().Execute(this.debugContext, []);
        Assert.That(result.Success, Is.True, result.Message);

        var output = this.outputWriter.ToString();
        Assert.Multiple(() =>
        {
            Assert.That(output, Does.Contain("Slot 6"));
            Assert.That(output, Does.Contain("Drive 1: mounted '/tmp/img.dsk'"));
            Assert.That(output, Does.Contain("write-protect=yes"));
            Assert.That(output, Does.Contain("quarter-track=12"));
            Assert.That(output, Does.Contain("geometry: 35 tracks × 16 sectors × 256 bytes"));
            Assert.That(output, Does.Contain("Dos33"));
            Assert.That(output, Does.Contain("143360 bytes total"));
            Assert.That(output, Does.Contain("Drive 2: empty"));

            // Empty drive must NOT print a geometry line — exactly one "geometry:"
            // line is expected (for the mounted drive 1). Counting occurrences avoids
            // baking platform-specific line endings into the assertion.
            var geometryLineCount = System.Text.RegularExpressions.Regex.Matches(output, @"\bgeometry:").Count;
            Assert.That(geometryLineCount, Is.EqualTo(1));
        });
    }

    /// <summary><c>disk drives</c> errors clearly when no machine is attached.</summary>
    [Test]
    public void DiskDrives_NoMachine_ReturnsError()
    {
        var dispatcher = new CommandDispatcher();
        using var output = new StringWriter();
        using var error = new StringWriter();
        var bare = new DebugContext(dispatcher, output, error);

        var result = new DiskDrivesCommand().Execute(bare, []);

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.False);
            Assert.That(result.Message, Does.Contain("No machine attached"));
        });
    }

    /// <summary><c>disk insert</c> mounts a 5.25" image and reports success.</summary>
    [Test]
    public void DiskInsert_MountsImage_AndCallsMount()
    {
        var (card, ctl) = MakeMockController(slot: 6, driveCount: 2);
        this.slotManager.Setup(m => m.GetCard(6)).Returns(card.Object);

        var path = this.WriteBlankSectorImage(".dsk");

        var result = new DiskInsertCommand().Execute(this.debugContext, ["6:1", path]);

        Assert.That(result.Success, Is.True, result.Message);
        ctl.Verify(c => c.Mount(0, It.IsAny<I525Media>(), path), Times.Once);
        Assert.That(this.outputWriter.ToString(), Does.Contain($"Inserted '{path}'"));
    }

    /// <summary><c>disk insert --write-protect</c> opens the image read-only.</summary>
    [Test]
    public void DiskInsert_WriteProtect_MountsReadOnlyMedia()
    {
        var (card, ctl) = MakeMockController(slot: 6, driveCount: 2);
        this.slotManager.Setup(m => m.GetCard(6)).Returns(card.Object);
        I525Media? captured = null;
        ctl.Setup(c => c.Mount(It.IsAny<int>(), It.IsAny<I525Media>(), It.IsAny<string>()))
            .Callback<int, I525Media, string?>((_, m, _) => captured = m);

        var path = this.WriteBlankSectorImage(".dsk");

        var result = new DiskInsertCommand().Execute(this.debugContext, ["6:1", path, "--write-protect"]);

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(captured, Is.Not.Null);
            Assert.That(captured!.IsReadOnly, Is.True);
            Assert.That(this.outputWriter.ToString(), Does.Contain("write-protected"));
        });
    }

    /// <summary><c>disk insert</c> rejects a 3.5" / block-only image targeted at a 5.25" controller.</summary>
    [Test]
    public void DiskInsert_BlockOnlyImage_ReturnsFormatMismatchError()
    {
        var (card, ctl) = MakeMockController(slot: 7, driveCount: 2);
        this.slotManager.Setup(m => m.GetCard(7)).Returns(card.Object);

        // .hdv produces a pure ImageBlockResult (no I525Media view).
        var path = Path.Join(this.tempRoot, $"hdv-{Guid.NewGuid():N}.hdv");
        File.WriteAllBytes(path, new byte[1600 * 512]);

        var result = new DiskInsertCommand().Execute(this.debugContext, ["7:1", path]);

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.False);
            Assert.That(result.Message, Does.Contain("no 5.25\" track view"));
        });
        ctl.Verify(c => c.Mount(It.IsAny<int>(), It.IsAny<I525Media>(), It.IsAny<string>()), Times.Never);
    }

    /// <summary><c>disk insert</c> rejects a malformed slot:drive token.</summary>
    /// <param name="token">The malformed slot:drive token under test.</param>
    [TestCase("")]
    [TestCase("6")]
    [TestCase("6:")]
    [TestCase(":1")]
    [TestCase("0:1")]
    [TestCase("8:1")]
    [TestCase("6:0")]
    [TestCase("xx:1")]
    public void DiskInsert_BadSlotDrive_ReturnsError(string token)
    {
        var path = this.WriteBlankSectorImage(".dsk");
        var result = new DiskInsertCommand().Execute(this.debugContext, [token, path]);
        Assert.That(result.Success, Is.False, $"Token '{token}' should have failed parsing.");
    }

    /// <summary><c>disk insert</c> reports a clear error when the targeted slot is empty.</summary>
    [Test]
    public void DiskInsert_EmptySlot_ReturnsError()
    {
        this.slotManager.Setup(m => m.GetCard(It.IsAny<int>())).Returns((ISlotCard?)null);
        var path = this.WriteBlankSectorImage(".dsk");

        var result = new DiskInsertCommand().Execute(this.debugContext, ["6:1", path]);

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.False);
            Assert.That(result.Message, Does.Contain("Slot 6 is empty"));
        });
    }

    /// <summary><c>disk insert</c> rejects a non-disk slot card with a clear error.</summary>
    [Test]
    public void DiskInsert_NonDiskCard_ReturnsError()
    {
        var card = new Mock<ISlotCard>();
        card.SetupGet(c => c.Name).Returns("Mockingbird");
        this.slotManager.Setup(m => m.GetCard(4)).Returns(card.Object);
        var path = this.WriteBlankSectorImage(".dsk");

        var result = new DiskInsertCommand().Execute(this.debugContext, ["4:1", path]);

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.False);
            Assert.That(result.Message, Does.Contain("not a disk controller"));
        });
    }

    /// <summary><c>disk insert</c> reports a clear error when the file does not exist.</summary>
    [Test]
    public void DiskInsert_MissingFile_ReturnsError()
    {
        var (card, _) = MakeMockController(slot: 6, driveCount: 2);
        this.slotManager.Setup(m => m.GetCard(6)).Returns(card.Object);

        var path = Path.Join(this.tempRoot, "no-such.dsk");
        var result = new DiskInsertCommand().Execute(this.debugContext, ["6:1", path]);

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.False);
            Assert.That(result.Message, Does.Contain("File not found"));
        });
    }

    /// <summary><c>disk eject</c> forwards to <see cref="IDiskController.Eject"/> on success.</summary>
    [Test]
    public void DiskEject_Succeeds_CallsControllerAndReportsOk()
    {
        var (card, ctl) = MakeMockController(slot: 6, driveCount: 2);
        this.slotManager.Setup(m => m.GetCard(6)).Returns(card.Object);
        ctl.Setup(c => c.Eject(0)).Returns(true);

        var result = new DiskEjectCommand().Execute(this.debugContext, ["6:1"]);

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(this.outputWriter.ToString(), Does.Contain("Ejected slot 6 drive 1"));
        });
        ctl.Verify(c => c.Eject(0), Times.Once);
    }

    /// <summary>
    /// When <see cref="IDiskController.Eject"/> returns <see langword="false"/> for an empty
    /// drive, the command surfaces an "already empty" error.
    /// </summary>
    [Test]
    public void DiskEject_EmptyDrive_ReturnsAlreadyEmpty()
    {
        var (card, ctl) = MakeMockController(slot: 6, driveCount: 2);
        this.slotManager.Setup(m => m.GetCard(6)).Returns(card.Object);
        ctl.Setup(c => c.Eject(0)).Returns(false);
        ctl.Setup(c => c.GetDriveSnapshot(0)).Returns(EmptySnapshot());

        var result = new DiskEjectCommand().Execute(this.debugContext, ["6:1"]);

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.False);
            Assert.That(result.Message, Does.Contain("already empty"));
        });
    }

    /// <summary>
    /// When <see cref="IDiskController.Eject"/> returns <see langword="false"/> while the
    /// snapshot still reports media present, the command surfaces an FR-R2 flush-rejection
    /// error rather than misreporting success.
    /// </summary>
    [Test]
    public void DiskEject_FlushRejected_ReturnsClearError()
    {
        var (card, ctl) = MakeMockController(slot: 6, driveCount: 2);
        this.slotManager.Setup(m => m.GetCard(6)).Returns(card.Object);
        ctl.Setup(c => c.Eject(0)).Returns(false);
        ctl.Setup(c => c.GetDriveSnapshot(0)).Returns(new DriveSnapshot(
            Selected: false,
            MotorOn: false,
            PhaseLatch: 0,
            QuarterTrack: 0,
            WriteProtect: false,
            HasMedia: true,
            MountedImagePath: "/tmp/x.dsk"));

        var result = new DiskEjectCommand().Execute(this.debugContext, ["6:1"]);

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.False);
            Assert.That(result.Message, Does.Contain("rejected"));
            Assert.That(result.Message, Does.Contain("flush failed"));
        });
    }

    /// <summary><c>disk flush</c> forwards to <see cref="IDiskController.Flush"/>.</summary>
    [Test]
    public void DiskFlush_CallsController()
    {
        var (card, ctl) = MakeMockController(slot: 6, driveCount: 2);
        this.slotManager.Setup(m => m.GetCard(6)).Returns(card.Object);
        ctl.Setup(c => c.GetDriveSnapshot(1)).Returns(new DriveSnapshot(
            Selected: false,
            MotorOn: false,
            PhaseLatch: 0,
            QuarterTrack: 0,
            WriteProtect: false,
            HasMedia: true,
            MountedImagePath: "/tmp/y.dsk"));

        var result = new DiskFlushCommand().Execute(this.debugContext, ["6:2"]);

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(this.outputWriter.ToString(), Does.Contain("Flushed slot 6 drive 2"));
        });
        ctl.Verify(c => c.Flush(1), Times.Once);
    }

    /// <summary><c>disk flush</c> rejects a flush against an empty drive.</summary>
    [Test]
    public void DiskFlush_EmptyDrive_ReturnsError()
    {
        var (card, ctl) = MakeMockController(slot: 6, driveCount: 2);
        this.slotManager.Setup(m => m.GetCard(6)).Returns(card.Object);
        ctl.Setup(c => c.GetDriveSnapshot(0)).Returns(EmptySnapshot());

        var result = new DiskFlushCommand().Execute(this.debugContext, ["6:1"]);

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.False);
            Assert.That(result.Message, Does.Contain("nothing to flush"));
        });
        ctl.Verify(c => c.Flush(It.IsAny<int>()), Times.Never);
    }

    /// <summary><c>disk flush</c> flushes SmartPort RAM units through the block-controller path.</summary>
    [Test]
    public void DiskFlush_SmartPortRamUnit_WritesSaveImage()
    {
        string savePath = Path.Join(this.tempRoot, "ram.po");
        using var card = new SmartPortCard(this.logger);
        var media = new RamVolumeMedia(blockCount: 2, writeProtected: false, savePath);
        card.AddUnit(
            new DriveDeclaration(1, VolumeKind.Ram, VolumeBacking.Ram, null, savePath, 2, false, false),
            media,
            imagePath: null);
        var block = Enumerable.Repeat((byte)0x4C, 512).ToArray();
        media.WriteBlock(1, block);
        this.slotManager.Setup(m => m.GetCard(6)).Returns(card);

        var result = new DiskFlushCommand().Execute(this.debugContext, ["6:1"]);

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(File.Exists(savePath), Is.True);
            Assert.That(File.ReadAllBytes(savePath).Skip(512), Is.EqualTo(block));
        });
    }

    /// <summary>
    /// Verifies a gap in the unit list still flushes the configured unit, and a missing unit reports nothing to flush.
    /// </summary>
    [Test]
    public void DiskFlush_UnconfiguredSmartPortUnit_ReportsNothingToFlush()
    {
        string savePath = Path.Join(this.tempRoot, "unit3.po");
        using var card = new SmartPortCard(this.logger);
        var media = new RamVolumeMedia(blockCount: 1, writeProtected: false, savePath);
        card.AddUnit(
            new DriveDeclaration(3, VolumeKind.Ram, VolumeBacking.Ram, null, savePath, 1, false, false),
            media,
            imagePath: null);
        media.WriteBlock(0, Enumerable.Repeat((byte)0x6E, 512).ToArray());
        this.slotManager.Setup(m => m.GetCard(7)).Returns(card);

        var missing = new DiskFlushCommand().Execute(this.debugContext, ["7:2"]);
        var present = new DiskFlushCommand().Execute(this.debugContext, ["7:3"]);
        var outOfRange = new DiskFlushCommand().Execute(this.debugContext, ["7:9"]);

        Assert.Multiple(() =>
        {
            Assert.That(missing.Success, Is.False);
            Assert.That(missing.Message, Does.Contain("nothing to flush"));
            Assert.That(present.Success, Is.True, present.Message);
            Assert.That(File.ReadAllBytes(savePath), Is.All.EqualTo(0x6E));
            Assert.That(outOfRange.Success, Is.False);
            Assert.That(outOfRange.Message, Does.Contain("1..8"));
        });
    }

    /// <summary><c>disk eject</c> rejects out-of-range drive numbers with a clear error.</summary>
    [Test]
    public void DiskEject_DriveOutOfRange_ReturnsError()
    {
        var (card, _) = MakeMockController(slot: 6, driveCount: 2);
        this.slotManager.Setup(m => m.GetCard(6)).Returns(card.Object);

        var result = new DiskEjectCommand().Execute(this.debugContext, ["6:3"]);

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.False);
            Assert.That(result.Message, Does.Contain("Drive must be in 1..2"));
        });
    }

    /// <summary><c>disk insert</c> mounts a 1600-block <c>.po</c> into a removable Floppy35 SmartPort unit.</summary>
    [Test]
    public void DiskInsert_SmartPortFloppy35Po_MountsBlockMedia()
    {
        using var card = new SmartPortCard(this.logger);
        card.AddUnit(
            new DriveDeclaration(1, VolumeKind.Floppy35, VolumeBacking.Image, null, null, null, true, false),
            media: null,
            imagePath: null);
        this.slotManager.Setup(m => m.GetCard(5)).Returns(card);

        var path = this.WriteBlankBlockImage(".po", 1600);
        var result = new DiskInsertCommand().Execute(this.debugContext, ["5:1", path]);

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(card.GetUnit(0).HasMedia, Is.True);
            Assert.That(card.GetUnit(0).BlockCount, Is.EqualTo(1600));
            Assert.That(this.debugContext.MountedDisks.Count, Is.EqualTo(1));
        });
    }

    /// <summary><c>disk insert</c> rejects non-removable SmartPort units with a clear error.</summary>
    [Test]
    public void DiskInsert_SmartPortNonRemovableUnit_ReturnsError()
    {
        using var card = new SmartPortCard(this.logger);
        card.AddUnit(
            new DriveDeclaration(1, VolumeKind.HardDisk, VolumeBacking.Image, null, null, null, false, false),
            media: null,
            imagePath: null);
        this.slotManager.Setup(m => m.GetCard(5)).Returns(card);

        var path = this.WriteBlankBlockImage(".hdv", 1600);
        var result = new DiskInsertCommand().Execute(this.debugContext, ["5:1", path]);

        Assert.That(result.Success, Is.False);
        Assert.That(result.Message, Does.Contain("not removable").And.Contain("HardDisk"));
    }

    /// <summary>
    /// <c>disk drives</c> and <see cref="IMachineIoSession"/> include SCSI controllers, and non-removable insert/flush behavior works.
    /// </summary>
    [Test]
    public void DiskCommandsAndSession_IncludeScsiControllerAndDrive()
    {
        string savePath = Path.Join(this.tempRoot, "scsi-ram.po");
        using var card = new ScsiCard(this.logger);
        var media = new RamVolumeMedia(blockCount: 2, writeProtected: false, savePath);
        card.AddUnit(
            new DriveDeclaration(1, VolumeKind.HardDisk, VolumeBacking.Image, null, null, null, false, false),
            new RamVolumeMedia(2, writeProtected: false, null),
            "/tmp/fixed.hdv");
        card.AddUnit(
            new DriveDeclaration(2, VolumeKind.Ram, VolumeBacking.Ram, null, savePath, 2, false, false),
            media,
            imagePath: null);
        media.WriteBlock(1, Enumerable.Repeat((byte)0x3E, 512).ToArray());
        this.slotManager.Setup(m => m.GetCard(5)).Returns(card);

        var session = new MachineDebugSession(this.debugContext, this.logger);
        DiskControllerSnapshot controller = session.ListDisks().Single(row => row.Slot == 5);
        Assert.Multiple(() =>
        {
            Assert.That(controller.Name, Is.EqualTo("SCSI"));
            Assert.That(controller.Drives[0].Kind, Is.EqualTo("hardDisk"));
            Assert.That(controller.Drives[0].BlockCount, Is.EqualTo(2));
        });

        string path = this.WriteBlankBlockImage(".hdv", 2);
        CommandResult insert = new DiskInsertCommand().Execute(this.debugContext, ["5:1", path]);
        Assert.That(insert.Success, Is.False);
        Assert.That(insert.Message, Does.Contain("not removable").And.Contain("HardDisk"));

        CommandResult flush = new DiskFlushCommand().Execute(this.debugContext, ["5:2"]);
        Assert.Multiple(() =>
        {
            Assert.That(flush.Success, Is.True, flush.Message);
            Assert.That(File.ReadAllBytes(savePath).Skip(512), Is.All.EqualTo(0x3E));
        });
    }

    /// <summary><c>disk insert</c> rejects block-count mismatches for Floppy35 units.</summary>
    [Test]
    public void DiskInsert_SmartPortFloppy35WrongBlockCount_ReturnsError()
    {
        using var card = new SmartPortCard(this.logger);
        card.AddUnit(
            new DriveDeclaration(1, VolumeKind.Floppy35, VolumeBacking.Image, null, null, null, true, false),
            media: null,
            imagePath: null);
        this.slotManager.Setup(m => m.GetCard(5)).Returns(card);

        var path = this.WriteBlankSectorImage(".po");
        var result = new DiskInsertCommand().Execute(this.debugContext, ["5:1", path]);

        Assert.That(result.Success, Is.False);
        Assert.That(result.Message, Does.Contain("not an allowed size").And.Contain("280").And.Contain("1600"));
    }

    /// <summary><c>disk insert</c> over mounted SmartPort media rejects on flush failure and leaves existing media.</summary>
    [Test]
    public void DiskInsert_SmartPortReplaceWhenFlushFails_LeavesExistingMedia()
    {
        using var card = new SmartPortCard(this.logger);
        var failing = new ThrowOnFlushBlockMedia(blockCount: 1600);
        card.AddUnit(
            new DriveDeclaration(1, VolumeKind.Floppy35, VolumeBacking.Image, null, null, null, true, false),
            failing,
            "/tmp/old.po");
        this.slotManager.Setup(m => m.GetCard(5)).Returns(card);

        var path = this.WriteBlankBlockImage(".po", 1600);
        var result = new DiskInsertCommand().Execute(this.debugContext, ["5:1", path]);

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.False);
            Assert.That(result.Message, Does.Contain("flush failed").And.Contain("remains mounted"));
            Assert.That(card.GetUnit(0).HasMedia, Is.True);
            Assert.That(card.GetUnit(0).DiskSwitched, Is.False);
            Assert.That(card.GetUnit(0).ImagePath, Is.EqualTo("/tmp/old.po"));
        });
    }

    /// <summary><c>disk insert</c> replacing mounted SmartPort media sets the disk-switched latch.</summary>
    [Test]
    public void DiskInsert_SmartPortReplaceMountedMedia_SetsDiskSwitchedLatch()
    {
        using var card = new SmartPortCard(this.logger);
        card.AddUnit(
            new DriveDeclaration(1, VolumeKind.Floppy35, VolumeBacking.Image, null, null, null, true, false),
            new RamVolumeMedia(1600, writeProtected: false, null),
            "/tmp/old.po");
        this.slotManager.Setup(m => m.GetCard(5)).Returns(card);

        var path = this.WriteBlankBlockImage(".po", 1600);
        var result = new DiskInsertCommand().Execute(this.debugContext, ["5:1", path]);

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(card.GetUnit(0).HasMedia, Is.True);
            Assert.That(card.GetUnit(0).DiskSwitched, Is.True);
            Assert.That(card.GetUnit(0).ImagePath, Is.EqualTo(path));
        });
    }

    /// <summary><c>disk eject</c> soft-ejects removable SmartPort media.</summary>
    [Test]
    public void DiskEject_SmartPortFloppy35_SoftEjects()
    {
        using var card = new SmartPortCard(this.logger);
        card.AddUnit(
            new DriveDeclaration(1, VolumeKind.Floppy35, VolumeBacking.Image, null, null, null, true, false),
            new RamVolumeMedia(1600, writeProtected: false, null),
            "/tmp/eject.po");
        this.slotManager.Setup(m => m.GetCard(5)).Returns(card);

        var result = new DiskEjectCommand().Execute(this.debugContext, ["5:1"]);

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(card.GetUnit(0).HasMedia, Is.False);
        });
    }

    /// <summary>
    /// Running-machine block eject defers completion work and releases mounts only after queued callbacks drain.
    /// </summary>
    /// <param name="smartPort"><see langword="true"/> for SmartPort; <see langword="false"/> for SCSI.</param>
    [TestCase(true)]
    [TestCase(false)]
    public void DiskEject_RunningMachineBlockCards_DeferRegistryReleaseUntilQueuedFinish(bool smartPort)
    {
        var (machineMock, queuedRequests, state) = this.AttachMachineWithQueuedPostBehavior();
        int slot = 5;
        IBlockDeviceController card;
        ISlotCard slotCard;
        if (smartPort)
        {
            var smartPortCard = new SmartPortCard(this.logger);
            smartPortCard.Initialize(machineMock.Object);
            smartPortCard.AddUnit(
                new DriveDeclaration(1, VolumeKind.Floppy35, VolumeBacking.Image, null, null, null, true, false),
                media: null,
                imagePath: null);
            card = smartPortCard;
            slotCard = smartPortCard;
        }
        else
        {
            var scsiCard = new ScsiCard(this.logger);
            scsiCard.Initialize(machineMock.Object);
            scsiCard.AddUnit(
                new DriveDeclaration(1, VolumeKind.Floppy35, VolumeBacking.Image, null, null, null, true, false),
                media: null,
                imagePath: null);
            card = scsiCard;
            slotCard = scsiCard;
        }

        using var cardScope = (IDisposable)slotCard;
        this.slotManager.Setup(m => m.GetCard(slot)).Returns(slotCard);
        string path = this.WriteBlankBlockImage(".po", 1600);
        Assert.That(new DiskInsertCommand().Execute(this.debugContext, [$"{slot}:1", path]).Success, Is.True);
        Assert.That(this.debugContext.MountedDisks.Count, Is.EqualTo(1));

        state.Value = MachineState.Running;

        var result = new DiskEjectCommand().Execute(this.debugContext, [$"{slot}:1"]);

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(card.GetUnit(0).HasMedia, Is.True, "Queued finish has not run yet.");
            Assert.That(this.debugContext.MountedDisks.Count, Is.EqualTo(1), "Registry release must wait for queued finish.");
            Assert.That(queuedRequests.Count, Is.EqualTo(2), "Expected finish-eject then release follow-up.");
        });

        Assert.DoesNotThrow(() =>
        {
            foreach (Action request in queuedRequests.ToArray())
            {
                queuedRequests.RemoveAt(0);
                request();
            }
        });

        Assert.Multiple(() =>
        {
            Assert.That(card.GetUnit(0).HasMedia, Is.False);
            Assert.That(this.debugContext.MountedDisks.Count, Is.Zero);
        });
    }

    /// <summary>
    /// Running-machine insert-over keeps the previous backend alive until the queued mount callback swaps media.
    /// </summary>
    /// <param name="smartPort"><see langword="true"/> for SmartPort; <see langword="false"/> for SCSI.</param>
    [TestCase(true)]
    [TestCase(false)]
    public void DiskInsert_RunningMachineInsertOver_DefersPriorBackendDisposeUntilQueuedMount(bool smartPort)
    {
        var (machineMock, queuedRequests, state) = this.AttachMachineWithQueuedPostBehavior();
        ISlotCard slotCard;
        IBlockDeviceController card;
        if (smartPort)
        {
            var smartPortCard = new SmartPortCard(this.logger);
            smartPortCard.AddUnit(
                new DriveDeclaration(1, VolumeKind.Floppy35, VolumeBacking.Image, null, null, null, true, false),
                media: null,
                imagePath: null);
            smartPortCard.Initialize(machineMock.Object);
            card = smartPortCard;
            slotCard = smartPortCard;
        }
        else
        {
            var scsiCard = new ScsiCard(this.logger);
            scsiCard.AddUnit(
                new DriveDeclaration(1, VolumeKind.Floppy35, VolumeBacking.Image, null, null, null, true, false),
                media: null,
                imagePath: null);
            scsiCard.Initialize(machineMock.Object);
            card = scsiCard;
            slotCard = scsiCard;
        }

        using var cardScope = (IDisposable)slotCard;
        this.slotManager.Setup(m => m.GetCard(5)).Returns(slotCard);

        string first = this.WriteBlankBlockImage(".po", 1600);
        Assert.That(new DiskInsertCommand().Execute(this.debugContext, ["5:1", first]).Success, Is.True);
        Assert.That(this.debugContext.MountedDisks.Count, Is.EqualTo(1));

        state.Value = MachineState.Running;
        string second = this.WriteBlankBlockImage(".po", 1600);
        var replace = new DiskInsertCommand().Execute(this.debugContext, ["5:1", second]);
        Assert.That(replace.Success, Is.True, replace.Message);

        Assert.Multiple(() =>
        {
            Assert.That(queuedRequests.Count, Is.EqualTo(2), "Expected deferred mount then deferred tracking.");
            Assert.That(card.GetUnit(0).ImagePath, Is.EqualTo(first));
        });

        Assert.Throws<IOException>(() =>
        {
            using var _ = new FileStream(first, FileMode.Open, FileAccess.Read, FileShare.None);
        });

        foreach (Action request in queuedRequests.ToArray())
        {
            queuedRequests.RemoveAt(0);
            request();
        }

        Assert.Multiple(() =>
        {
            Assert.That(card.GetUnit(0).ImagePath, Is.EqualTo(second));
            Assert.That(this.debugContext.MountedDisks.Count, Is.EqualTo(1));
        });
        Assert.DoesNotThrow(() =>
        {
            using var _ = new FileStream(first, FileMode.Open, FileAccess.Read, FileShare.None);
        });
    }

    /// <summary>
    /// A running Disk II with a dirty track flushes that track before the registry closes the file,
    /// and the release runs only after the deferred eject (including the motor-on one-cycle delay).
    /// </summary>
    [Test]
    public void DiskEject_RunningMachineDiskII_FlushesDirtyTrackBeforeRegistryRelease()
    {
        const byte Marker = 0xD5;
        var (controller, queued, state, scheduler) = this.AttachQueuingDiskII();
        string path = this.WriteBlankNibbleImage();
        Assert.That(new DiskInsertCommand().Execute(this.debugContext, ["6:1", path]).Success, Is.True);
        DirtyDiskTrack(controller, Marker, motorOn: true);
        Assert.That(controller.GetDriveSnapshot(0).UnflushedChanges, Is.True);
        Assert.That(ReadShared(path)[0], Is.EqualTo(0), "The dirty nibble is still only in the controller cache.");

        state.Value = MachineState.Running;
        var result = new DiskEjectCommand().Execute(this.debugContext, ["6:1"]);

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(controller.GetDriveSnapshot(0).HasMedia, Is.True, "Deferred ApplyEject has not run.");
            Assert.That(this.debugContext.MountedDisks.Count, Is.EqualTo(1));
            Assert.That(queued, Has.Count.EqualTo(1));
            Assert.That(ReadShared(path)[0], Is.EqualTo(Marker), "Probe flush must hit the file before the backend is disposed.");
            Assert.That(ExclusiveOpenThrows(path), Is.True, "The registry must still hold the file.");
        });

        Assert.DoesNotThrow(() => queued[0]());
        Assert.Multiple(() =>
        {
            Assert.That(controller.GetDriveSnapshot(0).HasMedia, Is.True, "Motor-on eject only schedules ApplyEject.");
            Assert.That(this.debugContext.MountedDisks.Count, Is.EqualTo(1));
        });

        Assert.DoesNotThrow(() => scheduler.JumpToNextEventAndDispatch());
        Assert.Multiple(() =>
        {
            Assert.That(controller.GetDriveSnapshot(0).HasMedia, Is.False);
            Assert.That(this.debugContext.MountedDisks.Count, Is.Zero);
            Assert.That(ReadShared(path)[0], Is.EqualTo(Marker));
            Assert.That(ExclusiveOpenThrows(path), Is.False);
        });
    }

    /// <summary>
    /// Running-machine Disk II insert-over keeps the previous file open until the deferred swap drops it.
    /// </summary>
    [Test]
    public void DiskInsert_RunningMachineDiskII_DefersPriorBackendDisposeUntilDeferredMount()
    {
        var (controller, queued, state, _) = this.AttachQueuingDiskII();
        string first = this.WriteBlankNibbleImage();
        Assert.That(new DiskInsertCommand().Execute(this.debugContext, ["6:1", first]).Success, Is.True);

        state.Value = MachineState.Running;
        string second = this.WriteBlankNibbleImage();
        var replace = new DiskInsertCommand().Execute(this.debugContext, ["6:1", second]);

        Assert.Multiple(() =>
        {
            Assert.That(replace.Success, Is.True, replace.Message);
            Assert.That(controller.GetDriveSnapshot(0).MountedImagePath, Is.EqualTo(first));
            Assert.That(this.debugContext.MountedDisks.Count, Is.EqualTo(1));
            Assert.That(queued, Has.Count.EqualTo(2), "Expected deferred eject of the old disk, then deferred mount.");
            Assert.That(ExclusiveOpenThrows(first), Is.True);
        });

        Assert.DoesNotThrow(() =>
        {
            foreach (Action request in queued.ToArray())
            {
                request();
            }
        });

        Assert.Multiple(() =>
        {
            Assert.That(controller.GetDriveSnapshot(0).MountedImagePath, Is.EqualTo(second));
            Assert.That(this.debugContext.MountedDisks.Count, Is.EqualTo(1));
            Assert.That(ExclusiveOpenThrows(first), Is.False);
        });
    }

    /// <summary>
    /// A stopped block card still flushes a dirty block to the image file before the eject releases it.
    /// </summary>
    /// <param name="smartPort"><see langword="true"/> for SmartPort; <see langword="false"/> for SCSI.</param>
    [TestCase(true)]
    [TestCase(false)]
    public void DiskEject_StoppedMachine_FlushesDirtyBlockToFile(bool smartPort)
    {
        ISlotCard slotCard;
        IBlockDeviceController card;
        if (smartPort)
        {
            var smartPortCard = new SmartPortCard(this.logger);
            smartPortCard.AddUnit(
                new DriveDeclaration(1, VolumeKind.Floppy35, VolumeBacking.Image, null, null, null, true, false),
                media: null,
                imagePath: null);
            card = smartPortCard;
            slotCard = smartPortCard;
        }
        else
        {
            var scsiCard = new ScsiCard(this.logger);
            scsiCard.AddUnit(
                new DriveDeclaration(1, VolumeKind.Floppy35, VolumeBacking.Image, null, null, null, true, false),
                media: null,
                imagePath: null);
            card = scsiCard;
            slotCard = scsiCard;
        }

        using var cardScope = (IDisposable)slotCard;
        this.slotManager.Setup(m => m.GetCard(5)).Returns(slotCard);
        string path = this.WriteBlankBlockImage(".po", 800);
        Assert.That(new DiskInsertCommand().Execute(this.debugContext, ["5:1", path]).Success, Is.True);

        byte[] block = new byte[512];
        block[0] = 0xA5;
        block[511] = 0x5A;
        card.GetMedia(0)!.WriteBlock(0, block);

        var result = new DiskEjectCommand().Execute(this.debugContext, ["5:1"]);
        byte[] file = File.ReadAllBytes(path);
        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(card.GetUnit(0).HasMedia, Is.False);
            Assert.That(this.debugContext.MountedDisks.Count, Is.Zero);
            Assert.That(file[0], Is.EqualTo(0xA5));
            Assert.That(file[511], Is.EqualTo(0x5A));
        });
    }

    /// <summary>
    /// A stopped Disk II eject flushes a dirty cached track into the nibble image before releasing the file.
    /// </summary>
    [Test]
    public void DiskEject_StoppedMachineDiskII_FlushesDirtyTrackToFile()
    {
        const byte Marker = 0xD5;
        var controller = new DiskIIController(this.logger, motorSettleCycles: 0);
        controller.SlotNumber = 6;
        this.slotManager.Setup(m => m.GetCard(6)).Returns(controller);
        string path = this.WriteBlankNibbleImage();
        Assert.That(new DiskInsertCommand().Execute(this.debugContext, ["6:1", path]).Success, Is.True);
        DirtyDiskTrack(controller, Marker, motorOn: false);
        Assert.That(controller.GetDriveSnapshot(0).UnflushedChanges, Is.True);

        var result = new DiskEjectCommand().Execute(this.debugContext, ["6:1"]);
        byte[] file = File.ReadAllBytes(path);
        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(controller.GetDriveSnapshot(0).HasMedia, Is.False);
            Assert.That(this.debugContext.MountedDisks.Count, Is.Zero);
            Assert.That(file[0], Is.EqualTo(Marker));
            Assert.That(ExclusiveOpenThrows(path), Is.False);
        });
    }

    /// <summary>
    /// A stuck unit with a closed backend is recovered by plain eject with a friendly user-facing message.
    /// </summary>
    [Test]
    public void DiskEject_StuckClosedBackend_PrintsFriendlyMessageAndClearsUnit()
    {
        using var card = new SmartPortCard(this.logger);
        card.AddUnit(
            new DriveDeclaration(1, VolumeKind.Floppy35, VolumeBacking.Image, null, null, null, true, false),
            media: null,
            imagePath: null);
        this.slotManager.Setup(m => m.GetCard(5)).Returns(card);

        string path = this.WriteBlankBlockImage(".po", 1600);
        Assert.That(new DiskInsertCommand().Execute(this.debugContext, ["5:1", path]).Success, Is.True);
        Assert.That(this.debugContext.MountedDisks.Release(5, 0), Is.True);
        this.outputWriter.GetStringBuilder().Clear();

        var result = new DiskEjectCommand().Execute(this.debugContext, ["5:1"]);

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(card.GetUnit(0).HasMedia, Is.False);
            Assert.That(this.outputWriter.ToString(), Does.Contain("image file was already closed"));
            Assert.That(this.outputWriter.ToString(), Does.Not.Contain("ObjectDisposedException"));
            Assert.That(this.outputWriter.ToString(), Does.Not.Contain("BadMango."));
        });
    }

    /// <summary>
    /// Insert-over succeeds when the currently mounted media points to a closed backend.
    /// </summary>
    [Test]
    public void DiskInsert_StuckClosedBackend_StillMountsNewImage()
    {
        using var card = new SmartPortCard(this.logger);
        card.AddUnit(
            new DriveDeclaration(1, VolumeKind.Floppy35, VolumeBacking.Image, null, null, null, true, false),
            media: null,
            imagePath: null);
        this.slotManager.Setup(m => m.GetCard(5)).Returns(card);

        string first = this.WriteBlankBlockImage(".po", 1600);
        Assert.That(new DiskInsertCommand().Execute(this.debugContext, ["5:1", first]).Success, Is.True);
        Assert.That(this.debugContext.MountedDisks.Release(5, 0), Is.True);

        string second = this.WriteBlankBlockImage(".po", 1600);
        var result = new DiskInsertCommand().Execute(this.debugContext, ["5:1", second]);

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(card.GetUnit(0).HasMedia, Is.True);
            Assert.That(card.GetUnit(0).ImagePath, Is.EqualTo(second));
        });
    }

    /// <summary><c>disk force-eject</c> drops SmartPort media even when flush throws.</summary>
    [Test]
    public void DiskForceEject_SmartPortFloppy35_DropsMediaWhenFlushFails()
    {
        using var card = new SmartPortCard(this.logger);
        card.AddUnit(
            new DriveDeclaration(1, VolumeKind.Floppy35, VolumeBacking.Image, null, null, null, true, false),
            new ThrowOnFlushBlockMedia(blockCount: 1600),
            "/tmp/force.po");
        this.slotManager.Setup(m => m.GetCard(5)).Returns(card);

        var result = new DiskForceEjectCommand().Execute(this.debugContext, ["5:1"]);

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(card.GetUnit(0).HasMedia, Is.False);
        });
    }

    /// <summary>
    /// <c>disk force-eject</c> still drops media when flush throws disposed, I/O, or authorization errors.
    /// </summary>
    /// <param name="failureKind">The flush-failure mode to exercise.</param>
    [TestCase("disposed")]
    [TestCase("io")]
    [TestCase("unauthorized")]
    public void DiskForceEject_WhenFlushThrowsRecoverableException_StillDropsMedia(string failureKind)
    {
        using var card = new SmartPortCard(this.logger);
        this.slotManager.Setup(m => m.GetCard(5)).Returns(card);

        switch (failureKind)
        {
            case "disposed":
            {
                card.AddUnit(
                    new DriveDeclaration(1, VolumeKind.Floppy35, VolumeBacking.Image, null, null, null, true, false),
                    media: null,
                    imagePath: null);
                string path = this.WriteBlankBlockImage(".po", 1600);
                Assert.That(new DiskInsertCommand().Execute(this.debugContext, ["5:1", path]).Success, Is.True);
                Assert.That(this.debugContext.MountedDisks.Release(5, 0), Is.True);
                break;
            }

            case "io":
                card.AddUnit(
                    new DriveDeclaration(1, VolumeKind.Floppy35, VolumeBacking.Image, null, null, null, true, false),
                    new ThrowOnFlushBlockMedia(1600),
                    "/tmp/force-io.po");
                break;

            default:
                card.AddUnit(
                    new DriveDeclaration(1, VolumeKind.Floppy35, VolumeBacking.Image, null, null, null, true, false),
                    new ThrowOnUnauthorizedFlushBlockMedia(1600),
                    "/tmp/force-auth.po");
                break;
        }

        var result = new DiskForceEjectCommand().Execute(this.debugContext, ["5:1"]);
        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(card.GetUnit(0).HasMedia, Is.False);
        });
    }

    /// <summary><c>disk force-eject</c> on Disk II mirrors <c>disk eject</c> behavior.</summary>
    [Test]
    public void DiskForceEject_DiskIiFlushFailure_LeavesMounted()
    {
        var (card, ctl) = MakeMockController(slot: 6, driveCount: 2);
        this.slotManager.Setup(m => m.GetCard(6)).Returns(card.Object);
        ctl.Setup(c => c.Eject(0)).Returns(false);
        ctl.Setup(c => c.GetDriveSnapshot(0)).Returns(EmptySnapshot() with
        {
            HasMedia = true,
            MountedImagePath = "/tmp/disk.dsk",
        });

        var result = new DiskForceEjectCommand().Execute(this.debugContext, ["6:1"]);

        Assert.That(result.Success, Is.False);
        Assert.That(result.Message, Does.Contain("flush failed").And.Contain("remains mounted"));
    }

    /// <summary><c>disk eject</c> and <c>disk force-eject</c> reject non-removable SmartPort units.</summary>
    [Test]
    public void DiskEjectCommands_SmartPortNonRemovableUnit_ReturnsError()
    {
        using var card = new SmartPortCard(this.logger);
        card.AddUnit(
            new DriveDeclaration(1, VolumeKind.HardDisk, VolumeBacking.Image, null, null, null, false, false),
            new RamVolumeMedia(16, writeProtected: false, null),
            "/tmp/fixed.hdv");
        this.slotManager.Setup(m => m.GetCard(5)).Returns(card);

        var soft = new DiskEjectCommand().Execute(this.debugContext, ["5:1"]);
        var force = new DiskForceEjectCommand().Execute(this.debugContext, ["5:1"]);

        Assert.Multiple(() =>
        {
            Assert.That(soft.Success, Is.False);
            Assert.That(force.Success, Is.False);
            Assert.That(soft.Message, Does.Contain("not removable").And.Contain("HardDisk"));
            Assert.That(force.Message, Does.Contain("not removable").And.Contain("HardDisk"));
            Assert.That(card.GetUnit(0).HasMedia, Is.True);
        });
    }

    /// <summary>
    /// <c>disk insert</c> registers the open result with the debug context's
    /// <see cref="MountedDiskRegistry"/> so the file handle can be released later.
    /// </summary>
    [Test]
    public void DiskInsert_TracksOpenResultInRegistry()
    {
        var (card, _) = MakeMockController(slot: 6, driveCount: 2);
        this.slotManager.Setup(m => m.GetCard(6)).Returns(card.Object);
        var path = this.WriteBlankSectorImage(".dsk");

        Assert.That(this.debugContext.MountedDisks.Count, Is.Zero);
        var result = new DiskInsertCommand().Execute(this.debugContext, ["6:1", path]);
        Assert.That(result.Success, Is.True, result.Message);
        Assert.That(this.debugContext.MountedDisks.Count, Is.EqualTo(1));
    }

    /// <summary>
    /// <c>disk boot</c> updates a mounted block unit through live media so subsequent reads see new boot bytes immediately.
    /// </summary>
    [Test]
    public void DiskBoot_MountedBlockUnit_WritesThroughLiveMedia()
    {
        using var card = new SmartPortCard(this.logger);
        card.AddUnit(
            new DriveDeclaration(1, VolumeKind.Floppy35, VolumeBacking.Image, null, null, null, true, false),
            media: null,
            imagePath: null);
        this.slotManager.Setup(m => m.GetCard(5)).Returns(card);

        var destinationPath = this.WriteBlankBlockImage(".po", 1600);
        Assert.That(new DiskInsertCommand().Execute(this.debugContext, ["5:1", destinationPath]).Success, Is.True);

        var sourcePath = this.WriteBlankBlockImage(".po", 1600);
        var source = File.ReadAllBytes(sourcePath);
        source[0] = 0x01;
        source[1] = 0x38;
        source[2] = 0xB0;
        source[3] = 0x03;
        source.AsSpan(4, 508).Fill(0x31);
        source.AsSpan(512, 512).Fill(0x32);
        File.WriteAllBytes(sourcePath, source);

        var result = new DiskBootCommand().Execute(this.debugContext, ["5:1", "--from", sourcePath]);
        Assert.That(result.Success, Is.True, result.Message);

        var block0 = new byte[512];
        var block1 = new byte[512];
        card.GetMedia(0)!.ReadBlock(0, block0);
        card.GetMedia(0)!.ReadBlock(1, block1);
        Assert.Multiple(() =>
        {
            Assert.That(block0[0], Is.EqualTo(0x01));
            Assert.That(block0[1], Is.EqualTo(0x38));
            Assert.That(block0[2], Is.EqualTo(0xB0));
            Assert.That(block0[3], Is.EqualTo(0x03));
            Assert.That(block0.AsSpan(4).ToArray(), Is.All.EqualTo(0x31));
            Assert.That(block1, Is.All.EqualTo(0x32));
        });
    }

    /// <summary>
    /// A mounted destination path routes through live media and does not reopen that destination image handle.
    /// </summary>
    [Test]
    public void DiskBoot_MountedDestinationPath_RoutesThroughLiveMediaWithoutDestinationReopen()
    {
        using var card = new SmartPortCard(this.logger);
        card.AddUnit(
            new DriveDeclaration(1, VolumeKind.Floppy35, VolumeBacking.Image, null, null, null, true, false),
            media: null,
            imagePath: null);
        this.slotManager.Setup(m => m.GetCard(5)).Returns(card);

        var factory = new CountingDiskImageFactory();
        this.debugContext.AttachDiskImageFactory(factory);

        var destinationPath = this.WriteBlankBlockImage(".po", 1600);
        Assert.That(new DiskInsertCommand().Execute(this.debugContext, ["5:1", destinationPath]).Success, Is.True);
        var opensAfterMount = factory.OpenCount;

        var sourcePath = this.WriteBlankBlockImage(".po", 1600);
        var source = File.ReadAllBytes(sourcePath);
        source.AsSpan(0, 512).Fill(0x44);
        source[0] = 0x01;
        source[1] = 0x38;
        source[2] = 0xB0;
        source[3] = 0x03;
        File.WriteAllBytes(sourcePath, source);

        var result = new DiskBootCommand().Execute(this.debugContext, [destinationPath, "--from", sourcePath]);
        Assert.That(result.Success, Is.True, result.Message);
        Assert.That(factory.OpenCount, Is.EqualTo(opensAfterMount + 1), "Only the source image should be reopened.");
    }

    /// <summary>
    /// Disk II boot copies flush dirty cache first, invalidate stale cache, and do not revert boot bytes on later flushes.
    /// </summary>
    [Test]
    public void DiskBoot_MountedDiskIi_FlushesDirtyCacheAndDoesNotRevertOnLaterFlush()
    {
        var controller = new DiskIIController(this.logger, motorSettleCycles: 0);
        controller.SlotNumber = 6;
        this.slotManager.Setup(m => m.GetCard(6)).Returns(controller);

        var destinationPath = this.WriteBlankSectorImage(".do");
        Assert.That(new DiskInsertCommand().Execute(this.debugContext, ["6:1", destinationPath]).Success, Is.True);

        DirtyDiskTrack(controller, marker: 0xD5, motorOn: false);
        Assert.That(controller.GetDriveSnapshot(0).UnflushedChanges, Is.True);

        var sourcePath = this.WriteBlankSectorImage(".do");
        var source = File.ReadAllBytes(sourcePath);
        source.AsSpan(0, 256).Fill(0x5C);
        source[0] = 0x01;
        source[1] = 0xA5;
        source[2] = 0x27;
        source[3] = 0xC9;
        source[4] = 0x09;
        File.WriteAllBytes(sourcePath, source);

        var result = new DiskBootCommand().Execute(this.debugContext, ["6:1", "--from", sourcePath]);
        Assert.That(result.Success, Is.True, result.Message);

        DirtyDiskTrack(controller, marker: 0x99, motorOn: false);
        Assert.That(new DiskFlushCommand().Execute(this.debugContext, ["6:1"]).Success, Is.True);

        var updated = File.ReadAllBytes(destinationPath);
        Assert.Multiple(() =>
        {
            Assert.That(updated[0], Is.EqualTo(0x01));
            Assert.That(updated[1], Is.EqualTo(0xA5));
            Assert.That(updated[2], Is.EqualTo(0x27));
            Assert.That(updated[3], Is.EqualTo(0xC9));
            Assert.That(updated[4], Is.EqualTo(0x09));
        });
    }

    /// <summary>
    /// Write-protected mounted destinations are rejected by <c>disk boot</c>.
    /// </summary>
    [Test]
    public void DiskBoot_WriteProtectedDestination_IsRejected()
    {
        using var card = new SmartPortCard(this.logger);
        card.AddUnit(
            new DriveDeclaration(1, VolumeKind.Floppy35, VolumeBacking.Image, null, null, null, true, false),
            media: null,
            imagePath: null);
        this.slotManager.Setup(m => m.GetCard(5)).Returns(card);

        var destinationPath = this.WriteBlankBlockImage(".po", 1600);
        Assert.That(new DiskInsertCommand().Execute(this.debugContext, ["5:1", destinationPath, "--write-protect"]).Success, Is.True);

        var sourcePath = this.WriteBlankBlockImage(".po", 1600);
        var source = File.ReadAllBytes(sourcePath);
        source[0] = 0x01;
        source[1] = 0x38;
        source[2] = 0xB0;
        source[3] = 0x03;
        File.WriteAllBytes(sourcePath, source);

        var result = new DiskBootCommand().Execute(this.debugContext, ["5:1", "--from", sourcePath]);
        Assert.That(result.Success, Is.False);
        Assert.That(result.Message, Does.Contain("write-protected"));
    }

    /// <summary>
    /// Forced <c>--blocks</c> on a mounted Disk II drive flushes a dirty track first,
    /// writes through the live sector image, and does not let a later flush revert the boot blocks.
    /// </summary>
    [Test]
    public void DiskBoot_MountedDiskIiBlocks_FlushesDirtyCacheAndDoesNotRevert()
    {
        var controller = new DiskIIController(this.logger, motorSettleCycles: 0);
        controller.SlotNumber = 6;
        this.slotManager.Setup(m => m.GetCard(6)).Returns(controller);

        var destinationPath = this.WriteBlankSectorImage(".do");
        Assert.That(new DiskInsertCommand().Execute(this.debugContext, ["6:1", destinationPath]).Success, Is.True);
        this.WriteEncodedDirtyTrack(controller, this.EncodeFilledTrack(0xEE, prefix: null));
        Assert.That(controller.GetDriveSnapshot(0).UnflushedChanges, Is.True);

        var sourcePath = this.WriteBlankBlockImage(".hdv", 4);
        var source = File.ReadAllBytes(sourcePath);
        source.AsSpan(0, 512).Fill(0x31);
        source[0] = 0x01;
        source[1] = 0x38;
        source[2] = 0xB0;
        source[3] = 0x03;
        source.AsSpan(512, 512).Fill(0x32);
        File.WriteAllBytes(sourcePath, source);

        var result = new DiskBootCommand().Execute(this.debugContext, ["6:1", "--from", sourcePath, "--blocks", "0-1"]);
        Assert.That(result.Success, Is.True, result.Message);
        controller.Flush(0);

        Assert.That(this.debugContext.MountedDisks.TryGet(6, 0, out var mounted), Is.True);
        var tracked = (Image525AndBlockResult)mounted!;
        var block0 = new byte[512];
        var block1 = new byte[512];
        tracked.BlockMedia.ReadBlock(0, block0);
        tracked.BlockMedia.ReadBlock(1, block1);
        var markerSector = -1;
        for (var physical = 0; physical < SectorSkew.SectorsPerTrack; physical++)
        {
            var used = false;
            for (var logical = 0; logical < 4; logical++)
            {
                if (SectorSkew.LogicalToPhysical(SectorOrder.ProDos, logical) == physical)
                {
                    used = true;
                }
            }

            if (!used)
            {
                markerSector = physical;
                break;
            }
        }

        var marker = new byte[256];
        tracked.SectorImage!.ReadSectorPhysical(0, markerSector, marker);
        Assert.Multiple(() =>
        {
            Assert.That(controller.GetDriveSnapshot(0).UnflushedChanges, Is.False);
            Assert.That(block0[0], Is.EqualTo(0x01));
            Assert.That(block0[1], Is.EqualTo(0x38));
            Assert.That(block0[2], Is.EqualTo(0xB0));
            Assert.That(block0[3], Is.EqualTo(0x03));
            Assert.That(block0.AsSpan(4).ToArray(), Is.All.EqualTo(0x31));
            Assert.That(block1, Is.All.EqualTo(0x32));
            Assert.That(marker, Is.All.EqualTo(0xEE));
        });
    }

    /// <summary>A read of a mounted Disk II source includes bytes that were only in the dirty cache.</summary>
    [Test]
    public void DiskBoot_MountedDiskIiSource_FlushesDirtyCacheBeforeReading()
    {
        var controller = new DiskIIController(this.logger, motorSettleCycles: 0);
        controller.SlotNumber = 6;
        this.slotManager.Setup(m => m.GetCard(6)).Returns(controller);

        var sourcePath = this.WriteBlankSectorImage(".do");
        var onDisk = File.ReadAllBytes(sourcePath);
        onDisk.AsSpan(0, 256).Fill(0x11);
        onDisk[0] = 0x01;
        onDisk[1] = 0xA5;
        onDisk[2] = 0x27;
        onDisk[3] = 0xC9;
        onDisk[4] = 0x09;
        File.WriteAllBytes(sourcePath, onDisk);
        Assert.That(new DiskInsertCommand().Execute(this.debugContext, ["6:1", sourcePath]).Success, Is.True);

        var prefix = new byte[] { 0x01, 0xA5, 0x27, 0xC9, 0x09 };
        this.WriteEncodedDirtyTrack(controller, this.EncodeFilledTrack(0x5A, prefix));
        var destinationPath = this.WriteBlankSectorImage(".do");
        var result = new DiskBootCommand().Execute(this.debugContext, [destinationPath, "--from", "6:1", "--tracks", "0"]);
        Assert.That(result.Success, Is.True, result.Message);

        var copied = File.ReadAllBytes(destinationPath);
        var flushed = this.ReadShared(sourcePath);
        Assert.Multiple(() =>
        {
            Assert.That(copied[0], Is.EqualTo(0x01));
            Assert.That(copied[5], Is.EqualTo(0x5A));
            Assert.That(flushed[5], Is.EqualTo(0x5A));
        });
    }

    /// <summary><c>--dry-run</c> does not flush a dirty source track or write the destination.</summary>
    [Test]
    public void DiskBoot_DryRun_DoesNotFlushDirtySource()
    {
        var controller = new DiskIIController(this.logger, motorSettleCycles: 0);
        controller.SlotNumber = 6;
        this.slotManager.Setup(m => m.GetCard(6)).Returns(controller);

        var sourcePath = this.WriteBlankSectorImage(".do");
        var onDisk = File.ReadAllBytes(sourcePath);
        onDisk.AsSpan(0, 256).Fill(0x11);
        onDisk[0] = 0x01;
        onDisk[1] = 0xA5;
        onDisk[2] = 0x27;
        onDisk[3] = 0xC9;
        onDisk[4] = 0x09;
        File.WriteAllBytes(sourcePath, onDisk);
        Assert.That(new DiskInsertCommand().Execute(this.debugContext, ["6:1", sourcePath]).Success, Is.True);
        this.WriteEncodedDirtyTrack(controller, this.EncodeFilledTrack(0x5A, prefix: null));

        var destinationPath = this.WriteBlankSectorImage(".do");
        var before = File.ReadAllBytes(destinationPath);
        var result = new DiskBootCommand().Execute(this.debugContext, [destinationPath, "--from", "6:1", "--dry-run"]);
        Assert.That(result.Success, Is.True, result.Message);
        Assert.Multiple(() =>
        {
            Assert.That(this.outputWriter.ToString(), Does.Contain("did not flush"));
            Assert.That(controller.GetDriveSnapshot(0).UnflushedChanges, Is.True);
            Assert.That(this.ReadShared(sourcePath)[5], Is.EqualTo(0x11));
            Assert.That(File.ReadAllBytes(destinationPath), Is.EqualTo(before));
        });
    }

    /// <summary>A Disk II drive mounted outside <c>disk insert</c> is refused and the file is left untouched.</summary>
    [Test]
    public void DiskBoot_UntrackedDiskIi_IsRejected()
    {
        var controller = new DiskIIController(this.logger, motorSettleCycles: 0);
        controller.SlotNumber = 6;
        this.slotManager.Setup(m => m.GetCard(6)).Returns(controller);
        var destinationPath = this.WriteBlankSectorImage(".do");
        var image = File.ReadAllBytes(destinationPath);
        image.AsSpan().Fill(0x11);
        File.WriteAllBytes(destinationPath, image);
        using var open = new DiskImageFactory().Open(destinationPath);
        controller.Mount(0, ((Image525AndBlockResult)open).TrackMedia, destinationPath);

        var sourcePath = this.WriteBlankBlockImage(".hdv", 2);
        var source = File.ReadAllBytes(sourcePath);
        source[0] = 0x01;
        source[1] = 0x38;
        source[2] = 0xB0;
        source[3] = 0x03;
        File.WriteAllBytes(sourcePath, source);

        var result = new DiskBootCommand().Execute(this.debugContext, ["6:1", "--from", sourcePath, "--blocks", "0"]);
        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.False);
            Assert.That(result.Message, Does.Contain("not tracked").And.Contain("disk insert"));
            Assert.That(this.ReadShared(destinationPath), Is.All.EqualTo(0x11));
        });
    }

    /// <summary>An empty Disk II drive is refused.</summary>
    [Test]
    public void DiskBoot_EmptyDiskIi_IsRejected()
    {
        var controller = new DiskIIController(this.logger, motorSettleCycles: 0);
        controller.SlotNumber = 6;
        this.slotManager.Setup(m => m.GetCard(6)).Returns(controller);
        var sourcePath = this.WriteBlankBlockImage(".hdv", 2);
        var source = File.ReadAllBytes(sourcePath);
        source[0] = 0x01;
        source[1] = 0x38;
        source[2] = 0xB0;
        source[3] = 0x03;
        File.WriteAllBytes(sourcePath, source);

        var result = new DiskBootCommand().Execute(this.debugContext, ["6:1", "--from", sourcePath]);
        Assert.That(result.Success, Is.False);
        Assert.That(result.Message, Does.Contain("empty"));
    }

    /// <summary>A mounted nibble image is rejected.</summary>
    [Test]
    public void DiskBoot_MountedNibble_IsRejected()
    {
        var controller = new DiskIIController(this.logger, motorSettleCycles: 0);
        controller.SlotNumber = 6;
        this.slotManager.Setup(m => m.GetCard(6)).Returns(controller);
        var nibblePath = this.WriteBlankNibbleImage();
        Assert.That(new DiskInsertCommand().Execute(this.debugContext, ["6:1", nibblePath]).Success, Is.True);
        var sourcePath = this.WriteBlankSectorImage(".do");
        var source = File.ReadAllBytes(sourcePath);
        source[0] = 0x01;
        source[1] = 0xA5;
        source[2] = 0x27;
        source[3] = 0xC9;
        source[4] = 0x09;
        File.WriteAllBytes(sourcePath, source);

        var result = new DiskBootCommand().Execute(this.debugContext, ["6:1", "--from", sourcePath]);
        Assert.That(result.Success, Is.False);
        Assert.That(result.Message, Does.Contain("nibble").IgnoreCase);
    }

    /// <summary>A write-protected Disk II mount is refused through <see cref="I525Media.IsReadOnly"/>.</summary>
    [Test]
    public void DiskBoot_WriteProtectedDiskIi_IsRejected()
    {
        var controller = new DiskIIController(this.logger, motorSettleCycles: 0);
        controller.SlotNumber = 6;
        this.slotManager.Setup(m => m.GetCard(6)).Returns(controller);
        var destinationPath = this.WriteBlankSectorImage(".do");
        Assert.That(new DiskInsertCommand().Execute(this.debugContext, ["6:1", destinationPath, "--write-protect"]).Success, Is.True);
        var sourcePath = this.WriteBlankSectorImage(".do");
        var source = File.ReadAllBytes(sourcePath);
        source[0] = 0x01;
        source[1] = 0xA5;
        source[2] = 0x27;
        source[3] = 0xC9;
        source[4] = 0x09;
        File.WriteAllBytes(sourcePath, source);

        var result = new DiskBootCommand().Execute(this.debugContext, ["6:1", "--from", sourcePath]);
        Assert.That(result.Success, Is.False);
        Assert.That(result.Message, Does.Contain("write-protected"));
    }

    /// <summary>Copying a mounted unit onto itself keeps the live boot bytes.</summary>
    [Test]
    public void DiskBoot_SameMountedUnit_KeepsBootBytes()
    {
        using var card = new SmartPortCard(this.logger);
        card.AddUnit(
            new DriveDeclaration(1, VolumeKind.Floppy35, VolumeBacking.Image, null, null, null, true, false),
            media: null,
            imagePath: null);
        this.slotManager.Setup(m => m.GetCard(5)).Returns(card);
        var path = this.WriteBlankBlockImage(".po", 1600);
        var image = File.ReadAllBytes(path);
        image.AsSpan(0, 512).Fill(0x31);
        image[0] = 0x01;
        image[1] = 0x38;
        image[2] = 0xB0;
        image[3] = 0x03;
        image.AsSpan(512, 512).Fill(0x32);
        image.AsSpan(1024, 512).Fill(0x44);
        File.WriteAllBytes(path, image);
        Assert.That(new DiskInsertCommand().Execute(this.debugContext, ["5:1", path]).Success, Is.True);

        var result = new DiskBootCommand().Execute(this.debugContext, ["5:1", "--from", "5:1"]);
        Assert.That(result.Success, Is.True, result.Message);
        var block2 = new byte[512];
        card.GetMedia(0)!.ReadBlock(2, block2);
        var block0 = new byte[512];
        card.GetMedia(0)!.ReadBlock(0, block0);
        Assert.Multiple(() =>
        {
            Assert.That(block0[3], Is.EqualTo(0x03));
            Assert.That(block0.AsSpan(4).ToArray(), Is.All.EqualTo(0x31));
            Assert.That(block2, Is.All.EqualTo(0x44));
        });
    }

    /// <summary>Booting a mounted path onto itself does not reopen the image.</summary>
    [Test]
    public void DiskBoot_SameMountedPath_DoesNotReopen()
    {
        using var card = new SmartPortCard(this.logger);
        card.AddUnit(
            new DriveDeclaration(1, VolumeKind.Floppy35, VolumeBacking.Image, null, null, null, true, false),
            media: null,
            imagePath: null);
        this.slotManager.Setup(m => m.GetCard(5)).Returns(card);
        var factory = new CountingDiskImageFactory();
        this.debugContext.AttachDiskImageFactory(factory);
        var path = this.WriteBlankBlockImage(".po", 1600);
        var image = File.ReadAllBytes(path);
        image[0] = 0x01;
        image[1] = 0x38;
        image[2] = 0xB0;
        image[3] = 0x03;
        File.WriteAllBytes(path, image);
        Assert.That(new DiskInsertCommand().Execute(this.debugContext, ["5:1", path]).Success, Is.True);
        var opensAfterMount = factory.OpenCount;

        var result = new DiskBootCommand().Execute(this.debugContext, [path, "--from", path]);
        Assert.That(result.Success, Is.True, result.Message);
        Assert.That(factory.OpenCount, Is.EqualTo(opensAfterMount));
        Assert.That(this.outputWriter.ToString(), Does.Contain("writing through live media").And.Contain("reading through live media"));
    }

    /// <summary>A sharing violation on an untracked path names <c>slot:drive</c> and <c>disk insert</c>.</summary>
    [Test]
    public void DiskBoot_SharingViolation_ReportsUntrackedMount()
    {
        var destinationPath = this.WriteBlankBlockImage(".po", 8);
        var before = File.ReadAllBytes(destinationPath);
        var sourcePath = this.WriteBlankBlockImage(".hdv", 2);
        var source = File.ReadAllBytes(sourcePath);
        source[0] = 0x01;
        source[1] = 0x38;
        source[2] = 0xB0;
        source[3] = 0x03;
        File.WriteAllBytes(sourcePath, source);
        this.debugContext.AttachDiskImageFactory(new SelectiveOpenFailureFactory(
            destinationPath,
            new IOException("sharing", unchecked((int)0x80070020))));

        var result = new DiskBootCommand().Execute(this.debugContext, [destinationPath, "--from", sourcePath]);
        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.False);
            Assert.That(result.Message, Does.Contain("not tracked").And.Contain("slot:drive").And.Contain("disk insert"));
            Assert.That(File.ReadAllBytes(destinationPath), Is.EqualTo(before));
        });
    }

    /// <summary>An ordinary I/O failure stays a generic open error.</summary>
    [Test]
    public void DiskBoot_OrdinaryIoFailure_IsNotReportedAsUntracked()
    {
        var destinationPath = this.WriteBlankBlockImage(".po", 8);
        var sourcePath = this.WriteBlankBlockImage(".hdv", 2);
        var source = File.ReadAllBytes(sourcePath);
        source[0] = 0x01;
        source[1] = 0x38;
        source[2] = 0xB0;
        source[3] = 0x03;
        File.WriteAllBytes(sourcePath, source);
        this.debugContext.AttachDiskImageFactory(new SelectiveOpenFailureFactory(
            destinationPath,
            new IOException("disk full", unchecked((int)0x80131620))));

        var result = new DiskBootCommand().Execute(this.debugContext, [destinationPath, "--from", sourcePath]);
        Assert.That(result.Success, Is.False);
        Assert.That(result.Message, Does.Contain("Cannot open").And.Contain("disk full"));
        Assert.That(result.Message, Does.Not.Contain("not tracked"));
    }

    /// <summary>A later block failure restores blocks that were already written.</summary>
    [Test]
    public void DiskBoot_PartialBlockWrite_RestoresEarlierBlocks()
    {
        using var card = new SmartPortCard(this.logger);
        var media = new FailSecondBlockMedia(800);
        card.AddUnit(
            new DriveDeclaration(1, VolumeKind.Floppy35, VolumeBacking.Image, null, null, null, true, false),
            media,
            "/tmp/partial.po");
        this.slotManager.Setup(m => m.GetCard(5)).Returns(card);
        var sourcePath = this.WriteBlankBlockImage(".hdv", 2);
        var source = File.ReadAllBytes(sourcePath);
        source.AsSpan(0, 512).Fill(0x31);
        source[0] = 0x01;
        source[1] = 0x38;
        source[2] = 0xB0;
        source[3] = 0x03;
        source.AsSpan(512, 512).Fill(0x32);
        File.WriteAllBytes(sourcePath, source);

        var result = new DiskBootCommand().Execute(this.debugContext, ["5:1", "--from", sourcePath]);
        var block0 = new byte[512];
        var block1 = new byte[512];
        media.ReadBlock(0, block0);
        media.ReadBlock(1, block1);
        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.False);
            Assert.That(result.Message, Does.Contain("simulated block write failure"));
            Assert.That(result.ExitCode, Is.EqualTo(1));
            Assert.That(block0, Is.All.EqualTo(0xAB));
            Assert.That(block1, Is.All.EqualTo(0xCD));
        });
    }

    /// <summary>
    /// <c>disk info</c> reports a mounted image from the retained open result without reopening the file.
    /// </summary>
    [Test]
    public void DiskInfo_MountedImage_ReportsMountedDriveAndDoesNotReopen()
    {
        var (card, controller) = MakeMockController(slot: 6, driveCount: 2);
        this.slotManager.Setup(m => m.GetCard(6)).Returns(card.Object);
        var path = this.WriteBlankSectorImage(".dsk");
        controller.Setup(c => c.GetDriveSnapshot(0)).Returns(EmptySnapshot() with
        {
            HasMedia = true,
            MountedImagePath = path,
            UnflushedChanges = true,
        });

        var factory = new CountingDiskImageFactory();
        this.debugContext.AttachDiskImageFactory(factory);

        Assert.That(new DiskInsertCommand().Execute(this.debugContext, ["6:1", path]).Success, Is.True);
        var opensAfterMount = factory.OpenCount;

        var result = new DiskInfoCommand().Execute(this.debugContext, [path]);

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(this.outputWriter.ToString(), Does.Contain("Mounted:          yes (slot 6, drive 1)"));
            Assert.That(this.outputWriter.ToString(), Does.Contain("Unflushed changes: yes"));
            Assert.That(factory.OpenCount, Is.EqualTo(opensAfterMount), "disk info must not reopen a mounted image.");
        });
    }

    /// <summary>
    /// Re-inserting on the same drive disposes the prior open result rather than leaking
    /// its file handle.
    /// </summary>
    [Test]
    public void DiskInsert_ReplacingPriorMount_DisposesPriorOpen()
    {
        var (card, _) = MakeMockController(slot: 6, driveCount: 2);
        this.slotManager.Setup(m => m.GetCard(6)).Returns(card.Object);
        var first = this.WriteBlankSectorImage(".dsk");
        var second = this.WriteBlankSectorImage(".dsk");

        Assert.That(new DiskInsertCommand().Execute(this.debugContext, ["6:1", first]).Success, Is.True);
        Assert.That(new DiskInsertCommand().Execute(this.debugContext, ["6:1", second]).Success, Is.True);

        // Still exactly one tracked entry for this drive — the prior open was disposed.
        Assert.That(this.debugContext.MountedDisks.Count, Is.EqualTo(1));

        // And the prior file is no longer locked: we can take an exclusive (FileShare.None)
        // handle on it. If the prior open had leaked, FileStorageBackend's FileShare.None
        // hold would still be active and this would throw IOException.
        Assert.DoesNotThrow(() =>
        {
            using var fs = new FileStream(first, FileMode.Open, FileAccess.Read, FileShare.None);
        });
    }

    /// <summary>
    /// A successful eject releases the registry entry (and therefore the file handle) for
    /// the targeted drive.
    /// </summary>
    [Test]
    public void DiskEject_Success_ReleasesRegistryEntry()
    {
        var (card, ctl) = MakeMockController(slot: 6, driveCount: 2);
        this.slotManager.Setup(m => m.GetCard(6)).Returns(card.Object);
        ctl.Setup(c => c.Eject(0)).Returns(true);

        var path = this.WriteBlankSectorImage(".dsk");
        Assert.That(new DiskInsertCommand().Execute(this.debugContext, ["6:1", path]).Success, Is.True);
        Assert.That(this.debugContext.MountedDisks.Count, Is.EqualTo(1));

        Assert.That(new DiskEjectCommand().Execute(this.debugContext, ["6:1"]).Success, Is.True);
        Assert.That(this.debugContext.MountedDisks.Count, Is.Zero);

        // Underlying file is no longer locked by the now-disposed open result.
        Assert.DoesNotThrow(() =>
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        });
    }

    /// <summary>
    /// Disposing the <see cref="DebugContext"/> disposes every retained open result so
    /// the host filesystem no longer holds the image files.
    /// </summary>
    [Test]
    public void DebugContext_Dispose_ReleasesAllRetainedOpens()
    {
        var path = this.WriteBlankSectorImage(".dsk");

        // Use a freshly-scoped context so disposing it does not interfere with TearDown.
        var dispatcher = new CommandDispatcher();
        using (var output = new StringWriter())
        using (var error = new StringWriter())
        {
            var ctx = new DebugContext(dispatcher, output, error);
            ctx.AttachDiskImageFactory(new DiskImageFactory());
            var localManager = new Mock<ISlotManager>();
            var localMachine = new Mock<IMachine>();
            localMachine.Setup(m => m.GetComponent<ISlotManager>()).Returns(localManager.Object);
            ctx.AttachMachine(localMachine.Object);

            var (card, _) = MakeMockController(slot: 6, driveCount: 2);
            localManager.Setup(m => m.GetCard(6)).Returns(card.Object);

            Assert.That(new DiskInsertCommand().Execute(ctx, ["6:1", path]).Success, Is.True);
            Assert.That(ctx.MountedDisks.Count, Is.EqualTo(1));

            ctx.Dispose();
            Assert.That(ctx.MountedDisks.Count, Is.Zero);
        }

        // After the context is disposed, the file is no longer locked.
        Assert.DoesNotThrow(() =>
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        });
    }

    /// <summary>
    /// <see cref="DebugContext.DetachSystem"/> clears the registry (releasing handles)
    /// but leaves it usable for a subsequent re-attach.
    /// </summary>
    [Test]
    public void DetachSystem_ClearsRegistry_ButLeavesItUsable()
    {
        var (card, _) = MakeMockController(slot: 6, driveCount: 2);
        this.slotManager.Setup(m => m.GetCard(6)).Returns(card.Object);
        var path = this.WriteBlankSectorImage(".dsk");

        Assert.That(new DiskInsertCommand().Execute(this.debugContext, ["6:1", path]).Success, Is.True);
        Assert.That(this.debugContext.MountedDisks.Count, Is.EqualTo(1));

        this.debugContext.DetachSystem();
        Assert.That(this.debugContext.MountedDisks.Count, Is.Zero);

        // Reattach and re-insert: registry must still accept new entries.
        this.debugContext.AttachMachine(this.machine.Object);
        var second = this.WriteBlankSectorImage(".dsk");
        Assert.That(new DiskInsertCommand().Execute(this.debugContext, ["6:1", second]).Success, Is.True);
        Assert.That(this.debugContext.MountedDisks.Count, Is.EqualTo(1));
    }

    /// <summary>
    /// <see cref="MountedDiskRegistry.IsDisposed"/> reflects the registry's disposed state
    /// — <see langword="false"/> until <see cref="MountedDiskRegistry.Dispose"/> runs,
    /// then <see langword="true"/> permanently. <see cref="MountedDiskRegistry.Clear"/>
    /// does NOT mark the registry disposed.
    /// </summary>
    [Test]
    public void MountedDiskRegistry_IsDisposed_ReflectsLifecycle()
    {
        using var registry = new MountedDiskRegistry();
        Assert.That(registry.IsDisposed, Is.False);

        registry.Clear();
        Assert.That(registry.IsDisposed, Is.False, "Clear must not mark the registry disposed.");

        registry.Dispose();
        Assert.That(registry.IsDisposed, Is.True);

        // Idempotent.
        registry.Dispose();
        Assert.That(registry.IsDisposed, Is.True);
    }

    /// <summary>
    /// Ejecting through a debug context whose <see cref="MountedDiskRegistry"/> has
    /// already been disposed must still complete cleanly: the controller's media
    /// reference is dropped (Disk II has no latch interlock) and the command must NOT
    /// crash with <see cref="ObjectDisposedException"/>.
    /// </summary>
    [Test]
    public void DiskEject_DisposedRegistry_DoesNotCrashAndStillSucceeds()
    {
        var (card, ctl) = MakeMockController(slot: 6, driveCount: 2);
        this.slotManager.Setup(m => m.GetCard(6)).Returns(card.Object);
        ctl.Setup(c => c.Eject(0)).Returns(true);

        // Force the registry into a disposed state before issuing eject.
        this.debugContext.MountedDisks.Dispose();
        Assert.That(this.debugContext.MountedDisks.IsDisposed, Is.True);

        CommandResult? result = null;
        Assert.DoesNotThrow(() => result = new DiskEjectCommand().Execute(this.debugContext, ["6:1"]));

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.Not.Null);
            Assert.That(result!.Success, Is.True, result.Message);
            Assert.That(this.outputWriter.ToString(), Does.Contain("Ejected slot 6 drive 1"));
        });
        ctl.Verify(c => c.Eject(0), Times.Once);
    }

    /// <summary>
    /// Inserting through a debug context whose <see cref="MountedDiskRegistry"/> has
    /// already been disposed must surface a clean <see cref="CommandResult.Error"/>
    /// rather than crashing with <see cref="ObjectDisposedException"/>.
    /// </summary>
    [Test]
    public void DiskInsert_DisposedRegistry_ReturnsCleanError()
    {
        var (card, ctl) = MakeMockController(slot: 6, driveCount: 2);
        this.slotManager.Setup(m => m.GetCard(6)).Returns(card.Object);
        ctl.Setup(c => c.Eject(0)).Returns(true);
        var path = this.WriteBlankSectorImage(".dsk");

        this.debugContext.MountedDisks.Dispose();

        CommandResult? result = null;
        Assert.DoesNotThrow(() => result = new DiskInsertCommand().Execute(this.debugContext, ["6:1", path]));

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.Not.Null);
            Assert.That(result!.Success, Is.False);
            Assert.That(result.Message, Does.Contain("disposed"));
        });

        // Rollback: the controller must NOT remain holding the media reference.
        ctl.Verify(c => c.Eject(0), Times.Once);

        // And the file handle must be released so the file is no longer locked.
        Assert.DoesNotThrow(() =>
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        });
    }

    /// <summary><see cref="DiskDumpTrackCommand"/> and <see cref="DiskReadSectorCommand"/> carry the auto-registration attribute.</summary>
    [Test]
    public void DiagnosticSubcommands_AreMarkedForAutoRegistration()
    {
        var attr = typeof(BadMango.Emulator.Devices.DeviceDebugCommandAttribute);
        Assert.Multiple(() =>
        {
            Assert.That(typeof(DiskDumpTrackCommand).GetCustomAttributes(attr, inherit: false), Is.Not.Empty);
            Assert.That(typeof(DiskReadSectorCommand).GetCustomAttributes(attr, inherit: false), Is.Not.Empty);
        });
    }

    /// <summary>The parent <c>disk</c> command routes <c>dump-track</c> and <c>read-sector</c>.</summary>
    [Test]
    public void DiskCommand_RoutesDiagnosticSubcommands()
    {
        var (card, ctl) = MakeMockController(slot: 6, driveCount: 2);
        this.slotManager.Setup(m => m.GetCard(6)).Returns(card.Object);
        var media = new InMemoryMedia(new byte[GcrEncoder.StandardTrackLength], DiskGeometry.Standard525Dos, this.logger);
        ctl.Setup(c => c.GetMedia(0)).Returns(media);
        ctl.Setup(c => c.GetDriveSnapshot(0)).Returns(EmptySnapshot() with { HasMedia = true });

        var parent = new DiskCommand();
        var result = parent.Execute(this.debugContext, ["dump-track", "6:1", "--track", "0", "--length", "16"]);

        Assert.That(result.Success, Is.True, result.Message);
        Assert.That(this.outputWriter.ToString(), Does.Contain("track 0"));
    }

    /// <summary><c>disk dump-track</c> prints the requested slice as a hex+ASCII dump.</summary>
    [Test]
    public void DiskDumpTrack_PrintsTrackBytesAsHexAscii()
    {
        var (card, ctl) = MakeMockController(slot: 6, driveCount: 2);
        this.slotManager.Setup(m => m.GetCard(6)).Returns(card.Object);

        var buffer = new byte[GcrEncoder.StandardTrackLength];
        buffer[0] = 0xD5;
        buffer[1] = 0xAA;
        buffer[2] = 0x96;
        var media = new InMemoryMedia(buffer, DiskGeometry.Standard525Dos, this.logger);
        ctl.Setup(c => c.GetMedia(0)).Returns(media);
        ctl.Setup(c => c.GetDriveSnapshot(0)).Returns(EmptySnapshot() with { HasMedia = true });

        var result = new DiskDumpTrackCommand().Execute(this.debugContext, ["6:1", "--track", "0", "--length", "16"]);

        Assert.That(result.Success, Is.True, result.Message);
        var output = this.outputWriter.ToString();
        Assert.Multiple(() =>
        {
            Assert.That(output, Does.Contain("track 0 (quarter-track 0)"));
            Assert.That(output, Does.Contain("D5 AA 96"));
            Assert.That(output, Does.Contain("0000:"));
        });
    }

    /// <summary><c>disk dump-track</c> defaults to the drive's current head position when no track is specified.</summary>
    [Test]
    public void DiskDumpTrack_DefaultsToCurrentQuarterTrack()
    {
        var (card, ctl) = MakeMockController(slot: 6, driveCount: 2);
        this.slotManager.Setup(m => m.GetCard(6)).Returns(card.Object);

        var media = new InMemoryMedia(new byte[GcrEncoder.StandardTrackLength], DiskGeometry.Standard525Dos, this.logger);
        ctl.Setup(c => c.GetMedia(0)).Returns(media);
        ctl.Setup(c => c.GetDriveSnapshot(0)).Returns(new DriveSnapshot(
            Selected: true,
            MotorOn: true,
            PhaseLatch: 0,
            QuarterTrack: 9,
            WriteProtect: false,
            HasMedia: true,
            MountedImagePath: null));

        var result = new DiskDumpTrackCommand().Execute(this.debugContext, ["6:1", "--length", "16"]);

        Assert.That(result.Success, Is.True, result.Message);
        Assert.That(this.outputWriter.ToString(), Does.Contain("quarter-track 9"));
    }

    /// <summary><c>disk dump-track</c> rejects an empty drive with a clear error.</summary>
    [Test]
    public void DiskDumpTrack_EmptyDrive_ReturnsError()
    {
        var (card, ctl) = MakeMockController(slot: 6, driveCount: 2);
        this.slotManager.Setup(m => m.GetCard(6)).Returns(card.Object);
        ctl.Setup(c => c.GetMedia(0)).Returns((I525Media?)null);

        var result = new DiskDumpTrackCommand().Execute(this.debugContext, ["6:1", "--track", "0"]);

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.False);
            Assert.That(result.Message, Does.Contain("empty"));
        });
    }

    /// <summary><c>disk dump-track</c> validates the quarter-track range.</summary>
    [Test]
    public void DiskDumpTrack_TrackOutOfRange_ReturnsError()
    {
        var (card, ctl) = MakeMockController(slot: 6, driveCount: 2);
        this.slotManager.Setup(m => m.GetCard(6)).Returns(card.Object);
        var media = new InMemoryMedia(new byte[GcrEncoder.StandardTrackLength], DiskGeometry.Standard525Dos, this.logger);
        ctl.Setup(c => c.GetMedia(0)).Returns(media);

        var result = new DiskDumpTrackCommand().Execute(this.debugContext, ["6:1", "--track", "999"]);
        Assert.That(result.Success, Is.False);
    }

    /// <summary><c>disk read-sector</c> decodes and prints a sector that was just encoded by <see cref="GcrEncoder"/>.</summary>
    [Test]
    public void DiskReadSector_DecodesEncodedSector()
    {
        var (card, ctl) = MakeMockController(slot: 6, driveCount: 2);
        this.slotManager.Setup(m => m.GetCard(6)).Returns(card.Object);

        // Build a single-track nibble stream with a well-known marker byte in sector 0.
        var sectors = new byte[16 * GcrEncoder.BytesPerSector];
        for (var i = 0; i < GcrEncoder.BytesPerSector; i++)
        {
            sectors[i] = (byte)i;
        }

        var nibbles = new byte[GcrEncoder.StandardTrackLength];
        GcrEncoder.EncodeTrack(volume: 254, track: 0, sectors, nibbles);
        var media = new InMemoryMedia(nibbles, DiskGeometry.Standard525Dos, this.logger);
        ctl.Setup(c => c.GetMedia(0)).Returns(media);

        var result = new DiskReadSectorCommand().Execute(this.debugContext, ["6:1", "0", "0"]);

        Assert.That(result.Success, Is.True, result.Message);
        var output = this.outputWriter.ToString();
        Assert.Multiple(() =>
        {
            Assert.That(output, Does.Contain("physical sector 0"));
            Assert.That(output, Does.Contain("0000:"));

            // First byte is 0x00, second 0x01, ... so the second hex line should begin "0010: 10 11 ..."
            Assert.That(output, Does.Contain("0010: 10 11 12 13"));
        });
    }

    /// <summary><c>disk read-sector --logical</c> translates through the medium's sector order.</summary>
    [Test]
    public void DiskReadSector_LogicalFlag_UsesSectorSkew()
    {
        var (card, ctl) = MakeMockController(slot: 6, driveCount: 2);
        this.slotManager.Setup(m => m.GetCard(6)).Returns(card.Object);

        var sectors = new byte[16 * GcrEncoder.BytesPerSector];
        var nibbles = new byte[GcrEncoder.StandardTrackLength];
        GcrEncoder.EncodeTrack(volume: 254, track: 0, sectors, nibbles);
        var media = new InMemoryMedia(nibbles, DiskGeometry.Standard525Dos, this.logger);
        ctl.Setup(c => c.GetMedia(0)).Returns(media);

        // DOS 3.3 logical sector 1 maps to physical sector 7.
        var expectedPhysical = SectorSkew.LogicalToPhysical(SectorOrder.Dos33, 1);

        var result = new DiskReadSectorCommand().Execute(this.debugContext, ["6:1", "0", "1", "--logical"]);

        Assert.That(result.Success, Is.True, result.Message);
        Assert.That(this.outputWriter.ToString(), Does.Contain($"physical {expectedPhysical}"));
    }

    /// <summary><c>disk read-sector</c> reports a clear error when decoding fails.</summary>
    [Test]
    public void DiskReadSector_UnreadableSector_ReturnsError()
    {
        var (card, ctl) = MakeMockController(slot: 6, driveCount: 2);
        this.slotManager.Setup(m => m.GetCard(6)).Returns(card.Object);

        // All-zero nibble stream contains no valid prologue: nothing decodes.
        var media = new InMemoryMedia(new byte[GcrEncoder.StandardTrackLength], DiskGeometry.Standard525Dos, this.logger);
        ctl.Setup(c => c.GetMedia(0)).Returns(media);

        var result = new DiskReadSectorCommand().Execute(this.debugContext, ["6:1", "0", "0"]);

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.False);
            Assert.That(result.Message, Does.Contain("Failed to decode"));
        });
    }

    /// <summary><c>disk read-sector</c> rejects bad arguments.</summary>
    [Test]
    public void DiskReadSector_BadArgs_ReturnsError()
    {
        var result = new DiskReadSectorCommand().Execute(this.debugContext, ["6:1", "0"]);
        Assert.That(result.Success, Is.False);
    }

    /// <summary>
    /// Verifies that <c>diskmon</c> reports "no disk controllers installed" when the
    /// slot manager has nothing wired in slots 1..7 (FR-D10 diagnostic surface).
    /// </summary>
    [Test]
    public void DiskMonCommand_NoControllers_ReportsEmpty()
    {
        this.slotManager.Setup(m => m.GetCard(It.IsAny<int>())).Returns((ISlotCard?)null);

        var result = new DiskMonCommand().Execute(this.debugContext, []);

        Assert.That(result.Success, Is.True);
        Assert.That(this.outputWriter.ToString(), Does.Contain("No disk controllers installed."));
    }

    /// <summary>
    /// Verifies that <c>diskmon</c> walks every installed controller, snapshots its
    /// activity counters, and renders the controller-wide and per-drive sections —
    /// including the decoded "last address field" when the stream parser has seen
    /// at least one prologue.
    /// </summary>
    [Test]
    public void DiskMonCommand_RendersControllerAndDriveActivity()
    {
        var (card, ctl) = MakeMockController(slot: 6, driveCount: 2);
        this.slotManager.Setup(m => m.GetCard(6)).Returns(card.Object);
        ctl.Setup(c => c.GetDriveSnapshot(0)).Returns(EmptySnapshot() with
        {
            Selected = true,
            MotorOn = true,
            MotorOffPending = true,
        });
        ctl.Setup(c => c.GetDriveSnapshot(1)).Returns(EmptySnapshot());
        ctl.Setup(c => c.GetActivitySnapshot()).Returns(new DiskActivitySnapshot(
            dataReadCount: 123,
            freshByteCount: 80,
            settleSuppressedReadCount: 30,
            staleByteCount: 13,
            dataWriteCount: 5,
            phasePulseCount: 17,
            phaseNoOpCount: 2,
            trackChangeCount: 4,
            motorOnCount: 1,
            motorOffCount: 0,
            driveSelectCount: 1,
            cacheLoadCount: 6,
            cacheFlushCount: 0,
            motorOffPending: true,
            drives: new[]
            {
                new DiskDriveActivity(
                    ObservedAddressFields: 11,
                    ObservedAddressFieldChecksumErrors: 1,
                    LastObservedVolume: 0xFE,
                    LastObservedTrack: 0x11,
                    LastObservedSector: 0x05,
                    LastObservedChecksum: 0xEA,
                    LastObservedChecksumValid: true,
                    BytesServedOnCurrentTrack: 4200,
                    ObservedDataPrologues: 9,
                    ObservedDataFieldDecodeSuccesses: 7,
                    ObservedDataFieldChecksumErrors: 2,
                    ObservedDataFieldDecodeErrors: 1,
                    ObservedDataFieldEpilogueMismatches: 3,
                    LastDataPrologueGapBytes: 5,
                    MinDataPrologueGapBytes: 4,
                    MaxDataPrologueGapBytes: 18),
                default(DiskDriveActivity),
            }));

        var result = new DiskMonCommand().Execute(this.debugContext, []);

        Assert.That(result.Success, Is.True);
        var text = this.outputWriter.ToString();
        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Contain("Slot 6"));
            Assert.That(text, Does.Contain("reads=123"));
            Assert.That(text, Does.Contain("fresh=80"));
            Assert.That(text, Does.Contain("stale=13"));
            Assert.That(text, Does.Contain("settle=30"));
            Assert.That(text, Does.Contain("phase-pulses=17"));
            Assert.That(text, Does.Contain("track-changes=4"));
            Assert.That(text, Does.Contain("motor-on=1"));
            Assert.That(text, Does.Contain("transport : motor-on=1 motor-off=0 drive-select=1 motor-off-pending=yes"));
            Assert.That(text, Does.Contain("Drive 1: empty selected=yes motor=yes motor-off-pending=yes qt=0 bytes-on-track=4200"));
            Assert.That(text, Does.Contain("Drive 2: empty selected=no motor=no motor-off-pending=no qt=0 bytes-on-track=0"));
            Assert.That(text, Does.Contain("cache     : loads=6 flushes=0"));
            Assert.That(text, Does.Contain("vol=$FE"));
            Assert.That(text, Does.Contain("trk=$11"));
            Assert.That(text, Does.Contain("sec=$05"));
            Assert.That(text, Does.Contain("checksum ok"));
            Assert.That(text, Does.Contain("bytes-on-track=4200"));
            Assert.That(text, Does.Contain("<none observed since reset>"));
            Assert.That(text, Does.Contain("data fields  : prologues=9 decoded-ok=7 checksum-err=2 decode-err=1 epilogue-mismatch=3"));
            Assert.That(text, Does.Contain("addr→data gap (bytes): last=5 min=4 max=18"));
            Assert.That(text, Does.Contain("<no paired gap measured>"));
        });
    }

    /// <summary>
    /// Verifies that <c>diskmon</c> takes no arguments and rejects extras.
    /// </summary>
    [Test]
    public void DiskMonCommand_RejectsArguments()
    {
        var result = new DiskMonCommand().Execute(this.debugContext, ["unexpected"]);
        Assert.That(result.Success, Is.False);
    }

    /// <summary>Each listed floppy size mounts into the matching empty unit. One 3.5" image is DiskCopy 4.2 and the 140K image is DOS order.</summary>
    [Test]
    public void DiskInsert_ListedSizes_MountIntoTheMatchingUnit()
    {
        (VolumeKind Kind, int Blocks, string Extension)[] cases =
        [
            (VolumeKind.Floppy35, 800, ".dc42"),
            (VolumeKind.Floppy35, 1440, ".po"),
            (VolumeKind.Floppy35, 1600, ".hdv"),
            (VolumeKind.Floppy35, 2880, ".po"),
            (VolumeKind.Floppy525, 280, ".do"),
            (VolumeKind.Floppy525, 288, ".po"),
            (VolumeKind.Floppy525, 320, ".po"),
            (VolumeKind.Floppy525, 360, ".hdv"),
            (VolumeKind.Floppy525, 640, ".po"),
            (VolumeKind.Floppy525, 720, ".po"),
            (VolumeKind.Floppy525, 1440, ".po"),
            (VolumeKind.Floppy525, 2400, ".po"),
        ];

        Assert.Multiple(() =>
        {
            foreach ((VolumeKind kind, int blocks, string extension) in cases)
            {
                using var card = new SmartPortCard(this.logger);
                card.AddUnit(
                    new DriveDeclaration(1, kind, VolumeBacking.Image, null, null, null, true, false),
                    media: null,
                    imagePath: null);
                this.slotManager.Setup(m => m.GetCard(5)).Returns(card);
                string path = this.WriteSizedImage(extension, blocks);
                var result = new DiskInsertCommand().Execute(this.debugContext, ["5:1", path, "--write-protect"]);
                Assert.That(result.Success, Is.True, $"{kind} {blocks} {extension}: {result.Message}");
                Assert.That(card.GetUnit(0).BlockCount, Is.EqualTo(blocks), $"{kind} {blocks}");
                Assert.That(card.GetUnit(0).WriteProtect, Is.True, $"{kind} {blocks}");
            }
        });
    }

    /// <summary>An 800K image is rejected by Floppy525, and a 140K image is rejected by Floppy35.</summary>
    [Test]
    public void DiskInsert_KindMismatch_NamesTheAllowedSizes()
    {
        using var floppy35 = new SmartPortCard(this.logger);
        floppy35.AddUnit(new DriveDeclaration(1, VolumeKind.Floppy35, VolumeBacking.Image, null, null, null, true, false), null, null);
        this.slotManager.Setup(m => m.GetCard(5)).Returns(floppy35);
        string dos = this.WriteSizedImage(".do", 280);
        var tooSmall = new DiskInsertCommand().Execute(this.debugContext, ["5:1", dos]);

        using var floppy525 = new SmartPortCard(this.logger);
        floppy525.AddUnit(new DriveDeclaration(1, VolumeKind.Floppy525, VolumeBacking.Image, null, null, null, true, false, Floppy525Mode.Nibble), null, null);
        this.slotManager.Setup(m => m.GetCard(5)).Returns(floppy525);
        string eightHundred = this.WriteSizedImage(".dc42", 1600);
        var tooBig = new DiskInsertCommand().Execute(this.debugContext, ["5:1", eightHundred]);

        Assert.Multiple(() =>
        {
            Assert.That(tooSmall.Success, Is.False);
            Assert.That(tooSmall.Message, Does.Contain("floppy35").And.Contain("280").And.Contain("1600"));
            Assert.That(tooBig.Success, Is.False);
            Assert.That(tooBig.Message, Does.Contain("floppy525").And.Contain("1600").And.Contain("280"));
            Assert.That(floppy35.GetUnit(0).HasMedia, Is.False);
            Assert.That(floppy525.GetUnit(0).HasMedia, Is.False);
        });
    }

    /// <summary>A removable hard-disk bay accepts a block count that is not a floppy size.</summary>
    [Test]
    public void DiskInsert_RemovableHardDisk_AcceptsNonFloppySize()
    {
        using var card = new SmartPortCard(this.logger);
        card.AddUnit(new DriveDeclaration(1, VolumeKind.HardDisk, VolumeBacking.Image, null, null, null, true, false), null, null);
        this.slotManager.Setup(m => m.GetCard(5)).Returns(card);
        string path = this.WriteSizedImage(".hdv", 32);
        var result = new DiskInsertCommand().Execute(this.debugContext, ["5:1", path]);
        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(card.GetUnit(0).BlockCount, Is.EqualTo(32));
        });
    }

    /// <summary>
    /// <c>disk insert</c>, <c>disk flush</c>, <c>disk eject</c>, and <c>disk force-eject</c> work for PocketDrive.
    /// Non-removable hard disks still reject removable-media commands.
    /// </summary>
    [Test]
    public void DiskRuntimeCommands_PocketDrive_RemovableLifecycle()
    {
        using var card = new SmartPortCard(this.logger);
        card.AddUnit(new DriveDeclaration(1, VolumeKind.PocketDrive, VolumeBacking.Image, null, null, null, true, false), null, null);
        card.AddUnit(new DriveDeclaration(2, VolumeKind.HardDisk, VolumeBacking.Image, null, null, null, false, false), null, null);
        this.slotManager.Setup(m => m.GetCard(5)).Returns(card);

        string pocketDriveImage = this.WriteSizedImage(".hdv", 2048);
        CommandResult firstInsert = new DiskInsertCommand().Execute(this.debugContext, ["5:1", pocketDriveImage]);
        CommandResult flush = new DiskFlushCommand().Execute(this.debugContext, ["5:1"]);
        CommandResult eject = new DiskEjectCommand().Execute(this.debugContext, ["5:1"]);
        CommandResult secondInsert = new DiskInsertCommand().Execute(this.debugContext, ["5:1", pocketDriveImage]);
        CommandResult forceEject = new DiskForceEjectCommand().Execute(this.debugContext, ["5:1"]);
        CommandResult fixedInsert = new DiskInsertCommand().Execute(this.debugContext, ["5:2", pocketDriveImage]);
        CommandResult fixedEject = new DiskEjectCommand().Execute(this.debugContext, ["5:2"]);
        CommandResult fixedForceEject = new DiskForceEjectCommand().Execute(this.debugContext, ["5:2"]);

        Assert.Multiple(() =>
        {
            Assert.That(firstInsert.Success, Is.True, firstInsert.Message);
            Assert.That(flush.Success, Is.True, flush.Message);
            Assert.That(eject.Success, Is.True, eject.Message);
            Assert.That(secondInsert.Success, Is.True, secondInsert.Message);
            Assert.That(forceEject.Success, Is.True, forceEject.Message);
            Assert.That(fixedInsert.Success, Is.False);
            Assert.That(fixedInsert.Message, Does.Contain("not removable").And.Contain("HardDisk"));
            Assert.That(fixedEject.Success, Is.False);
            Assert.That(fixedEject.Message, Does.Contain("not removable").And.Contain("HardDisk"));
            Assert.That(fixedForceEject.Success, Is.False);
            Assert.That(fixedForceEject.Message, Does.Contain("not removable").And.Contain("HardDisk"));
        });
    }

    /// <summary><c>disk eject</c> and <c>disk force-eject</c> work for a block-mode Floppy525 unit.</summary>
    [Test]
    public void DiskEject_Floppy525_SoftAndForce()
    {
        using var card = new SmartPortCard(this.logger);
        card.AddUnit(
            new DriveDeclaration(1, VolumeKind.Floppy525, VolumeBacking.Image, null, null, null, true, false, Floppy525Mode.Nibble),
            new RamVolumeMedia(280, writeProtected: false, null),
            "/tmp/floppy525.do");
        this.slotManager.Setup(m => m.GetCard(5)).Returns(card);
        var soft = new DiskEjectCommand().Execute(this.debugContext, ["5:1"]);
        Assert.That(soft.Success, Is.True, soft.Message);
        Assert.That(card.GetUnit(0).HasMedia, Is.False);

        card.AddUnit(
            new DriveDeclaration(1, VolumeKind.Floppy525, VolumeBacking.Image, null, null, null, true, false, Floppy525Mode.Nibble),
            new ThrowOnFlushBlockMedia(blockCount: 280),
            "/tmp/force525.do");
        var force = new DiskForceEjectCommand().Execute(this.debugContext, ["5:1"]);
        Assert.That(force.Success, Is.True, force.Message);
        Assert.That(card.GetUnit(0).HasMedia, Is.False);
    }

    /// <summary><c>disk drives</c> and <see cref="IMachineIoSession"/> list Floppy35 and Floppy525, and force-eject matches the command.</summary>
    [Test]
    public void DiskDrivesAndSession_IncludeBlockRemovableUnits()
    {
        using var card = new SmartPortCard(this.logger);
        card.AddUnit(new DriveDeclaration(1, VolumeKind.Floppy35, VolumeBacking.Image, null, null, null, true, false), null, null);
        card.AddUnit(new DriveDeclaration(2, VolumeKind.Floppy525, VolumeBacking.Image, null, null, null, true, false, Floppy525Mode.Nibble), null, null);
        this.slotManager.Setup(m => m.GetCard(5)).Returns(card);
        var (diskCard, disk) = MakeMockController(slot: 6, driveCount: 2);
        this.slotManager.Setup(m => m.GetCard(6)).Returns(diskCard.Object);
        disk.Setup(c => c.GetDriveSnapshot(It.IsAny<int>())).Returns(EmptySnapshot());
        disk.Setup(c => c.Eject(It.IsAny<int>())).Returns(true);

        var session = new MachineDebugSession(this.debugContext, this.logger);
        IReadOnlyList<DiskControllerSnapshot> empty = session.ListDisks();
        DiskDriveSnapshot empty35 = FindDrive(empty, slot: 5, drive: 1);
        DiskDriveSnapshot empty525 = FindDrive(empty, slot: 5, drive: 2);
        DiskDriveSnapshot diskIi = FindDrive(empty, slot: 6, drive: 1);
        Assert.Multiple(() =>
        {
            Assert.That(empty35.Kind, Is.EqualTo("floppy35"));
            Assert.That(empty35.BlockCount, Is.EqualTo(0));
            Assert.That(empty35.BlockSize, Is.EqualTo(512));
            Assert.That(empty35.MountedImagePath, Is.Null);
            Assert.That(empty525.Kind, Is.EqualTo("floppy525"));
            Assert.That(empty525.Removable, Is.True);
            Assert.That(diskIi.Kind, Is.EqualTo("floppy525"));
            Assert.That(diskIi.Removable, Is.True);
            Assert.That(diskIi.BlockSize, Is.Null);
            Assert.That(diskIi.BlockCount, Is.Null);
        });

        string image35 = this.WriteSizedImage(".dc42", 800);
        string image525 = this.WriteSizedImage(".do", 280);
        session.MountDisk(5, 1, image35);
        session.MountDisk(5, 2, image525, writeProtect: true);
        DiskDriveSnapshot mounted35 = FindDrive(session.ListDisks(), 5, 1);
        DiskDriveSnapshot mounted525 = FindDrive(session.ListDisks(), 5, 2);
        Assert.Multiple(() =>
        {
            Assert.That(mounted35.BlockCount, Is.EqualTo(800));
            Assert.That(mounted35.MountedImagePath, Is.EqualTo(image35));
            Assert.That(mounted525.BlockCount, Is.EqualTo(280));
            Assert.That(mounted525.MountedImagePath, Is.EqualTo(image525));
            Assert.That(mounted525.WriteProtect, Is.True);
            Assert.That(mounted525.Geometry, Is.Not.Null);
        });

        this.outputWriter.GetStringBuilder().Clear();
        var drives = new DiskDrivesCommand().Execute(this.debugContext, ["--json"]);
        Assert.That(drives.Success, Is.True, drives.Message);
        string json = this.outputWriter.ToString();
        Assert.That(json, Does.Contain("\"kind\": \"floppy35\"").And.Contain("\"kind\": \"floppy525\""));

        session.EjectDisk(5, 1, EjectKind.Force);
        Assert.That(card.GetUnit(0).HasMedia, Is.False);
        var command = new DiskEjectCommand().Execute(this.debugContext, ["5:2"]);
        Assert.That(command.Success, Is.True, command.Message);
        Assert.That(card.GetUnit(1).HasMedia, Is.False);
    }

    /// <summary>
    /// DrivePort runtime commands address profile units by slot or alias for both floppy525 and block units.
    /// </summary>
    [Test]
    public void DrivePortCommands_ProfileUnitAddressing_CoversFloppyAndBlockUnits()
    {
        using var card = new DrivePortCard(this.logger)
        {
            SlotNumber = 5,
            ProfileId = "driveport",
        };
        card.AddUnit(new DriveDeclaration(1, VolumeKind.HardDisk, VolumeBacking.Image, null, null, null, false, false), null, null, null);
        card.AddUnit(new DriveDeclaration(2, VolumeKind.Floppy35, VolumeBacking.Image, null, null, null, true, false), null, null, null);
        card.AddUnit(new DriveDeclaration(3, VolumeKind.Floppy525, VolumeBacking.Image, null, null, null, true, false, Floppy525Mode.Nibble), null, null, null);
        AttachRegistryBinding(this.slotManager, this.machine, card, slot: 5, alias: "driveport");

        string floppyPath = this.WriteSizedImage(".do", 280);
        string blockPath = this.WriteSizedImage(".dc42", 1600);

        CommandResult insertFloppy = new DiskInsertCommand().Execute(this.debugContext, ["5:3", floppyPath]);
        CommandResult flushFloppy = new DiskFlushCommand().Execute(this.debugContext, ["driveport:3"]);
        CommandResult ejectFloppy = new DiskEjectCommand().Execute(this.debugContext, ["driveport:3"]);
        CommandResult insertBlock = new DiskInsertCommand().Execute(this.debugContext, ["driveport:2", blockPath]);
        CommandResult flushBlock = new DiskFlushCommand().Execute(this.debugContext, ["5:2"]);
        CommandResult forceEjectBlock = new DiskForceEjectCommand().Execute(this.debugContext, ["5:2"]);
        CommandResult rejectHardDiskEject = new DiskEjectCommand().Execute(this.debugContext, ["5:1"]);
        CommandResult rejectHardDiskForce = new DiskForceEjectCommand().Execute(this.debugContext, ["driveport:1"]);

        Assert.Multiple(() =>
        {
            Assert.That(insertFloppy.Success, Is.True, insertFloppy.Message);
            Assert.That(flushFloppy.Success, Is.True, flushFloppy.Message);
            Assert.That(ejectFloppy.Success, Is.True, ejectFloppy.Message);
            Assert.That(insertBlock.Success, Is.True, insertBlock.Message);
            Assert.That(flushBlock.Success, Is.True, flushBlock.Message);
            Assert.That(forceEjectBlock.Success, Is.True, forceEjectBlock.Message);
            Assert.That(rejectHardDiskEject.Success, Is.False);
            Assert.That(rejectHardDiskEject.Message, Does.Contain("not removable").And.Contain("HardDisk"));
            Assert.That(rejectHardDiskForce.Success, Is.False);
            Assert.That(rejectHardDiskForce.Message, Does.Contain("not removable").And.Contain("HardDisk"));
            Assert.That(card.GetFloppyMedia(0), Is.Null);
            Assert.That(card.GetUnit(0).HasMedia, Is.False);
        });
    }

    /// <summary>
    /// DrivePort floppy525 units can switch runtime mode and keep block and nibble writes in sync.
    /// </summary>
    [Test]
    public void DiskMode_DrivePortFloppy_RoundTripPreservesWritesAcrossModes()
    {
        using var card = new DrivePortCard(this.logger)
        {
            SlotNumber = 5,
            ProfileId = "driveport",
        };
        card.AddUnit(new DriveDeclaration(1, VolumeKind.Floppy525, VolumeBacking.Image, null, null, null, true, false, Floppy525Mode.Auto), null, null, null);
        AttachRegistryBinding(this.slotManager, this.machine, card, slot: 5, alias: "driveport");
        Assert.That(card.GetUnitSnapshot(1).SmartPortUnit, Is.EqualTo(1));

        string path = this.WriteSizedImage(".do", 280);
        CommandResult insert = new DiskInsertCommand().Execute(this.debugContext, ["5:1", path]);
        CommandResult switchToBlock = new DiskModeCommand().Execute(this.debugContext, ["driveport:1", "block"]);
        Assert.That(insert.Success, Is.True, insert.Message);
        Assert.That(switchToBlock.Success, Is.True, switchToBlock.Message);
        Assert.That(card.GetUnitSnapshot(1).SmartPortUnit, Is.EqualTo(1));

        byte[] fromBlock = new byte[512];
        fromBlock[0] = 0xA5;
        fromBlock[1] = 0x5A;
        IBlockMedia blockMedia = card.GetMedia(0) ?? throw new InvalidOperationException("Block media was not routed.");
        blockMedia.WriteBlock(0, fromBlock);
        blockMedia.Flush();

        CommandResult switchToNibble = new DiskModeCommand().Execute(this.debugContext, ["5:1", "nibble"]);
        Assert.That(switchToNibble.Success, Is.True, switchToNibble.Message);
        Assert.That(card.GetUnitSnapshot(1).SmartPortUnit, Is.EqualTo(1));
        I525Media trackMedia = card.GetFloppyMedia(0) ?? throw new InvalidOperationException("Nibble media was not routed.");
        byte[] sectors = new byte[SectorSkew.SectorsPerTrack * GcrEncoder.BytesPerSector];
        sectors[0] = 0x11;
        sectors[1] = 0x22;
        byte[] nibbles = new byte[GcrEncoder.StandardTrackLength];
        GcrEncoder.EncodeTrack(254, 0, sectors, nibbles);
        trackMedia.WriteTrack(0, nibbles);
        trackMedia.Flush();

        CommandResult switchBackToBlock = new DiskModeCommand().Execute(this.debugContext, ["5:1", "block"]);
        Assert.That(switchBackToBlock.Success, Is.True, switchBackToBlock.Message);
        Assert.That(card.GetUnitSnapshot(1).SmartPortUnit, Is.EqualTo(1));

        byte[] blockRead = new byte[512];
        IBlockMedia updatedBlock = card.GetMedia(0) ?? throw new InvalidOperationException("Block media was not routed after switch.");
        updatedBlock.ReadBlock(0, blockRead);
        Assert.Multiple(() =>
        {
            Assert.That(card.TryGetSmartPortUnitForProfileUnit(1, out int smartPortUnit), Is.True);
            Assert.That(smartPortUnit, Is.EqualTo(1));
            Assert.That(blockRead[0], Is.EqualTo(0x11));
            Assert.That(blockRead[1], Is.EqualTo(0x22));
        });
    }

    /// <summary>
    /// DrivePort disk mode accepts the sector token and keeps floppy525 media on the nibble side.
    /// </summary>
    [Test]
    public void DiskMode_DrivePortFloppy_AcceptsSectorToken()
    {
        using var card = new DrivePortCard(this.logger)
        {
            SlotNumber = 5,
            ProfileId = "driveport",
        };
        card.AddUnit(new DriveDeclaration(1, VolumeKind.Floppy525, VolumeBacking.Image, null, null, null, true, false, Floppy525Mode.Nibble), null, null, null);
        AttachRegistryBinding(this.slotManager, this.machine, card, slot: 5, alias: "driveport");

        string path = this.WriteSizedImage(".do", 280);
        CommandResult insert = new DiskInsertCommand().Execute(this.debugContext, ["5:1", path]);
        CommandResult switchToSector = new DiskModeCommand().Execute(this.debugContext, ["driveport:1", "sector"]);

        Assert.Multiple(() =>
        {
            Assert.That(insert.Success, Is.True, insert.Message);
            Assert.That(switchToSector.Success, Is.True, switchToSector.Message);
            Assert.That(card.TryGetFloppyProfileUnitMode(1, out Floppy525Mode mode), Is.True);
            Assert.That(mode, Is.EqualTo(Floppy525Mode.Sector));
            Assert.That(card.GetFloppyMedia(0), Is.Not.Null);
            Assert.That(card.TryGetSmartPortUnitForProfileUnit(1, out _), Is.False);
        });
    }

    /// <summary>
    /// A dirty DrivePort nibble unit rejects insert, eject, and mode switch until <c>--force</c>.
    /// </summary>
    [Test]
    public void DrivePortBusyLock_InsertEjectAndMode_NamesThePhraseUntilForced()
    {
        using var card = new DrivePortCard(this.logger)
        {
            SlotNumber = 5,
            ProfileId = "driveport",
        };
        card.AddUnit(new DriveDeclaration(1, VolumeKind.Floppy525, VolumeBacking.Image, null, null, null, true, false, Floppy525Mode.Auto), null, null, null);
        AttachRegistryBinding(this.slotManager, this.machine, card, slot: 5, alias: "driveport");
        string first = this.WriteSizedImage(".do", 280);
        string second = this.WriteSizedImage(".do", 280);
        const string busy = "unit is busy (motor is on).";

        CommandResult insert = new DiskInsertCommand().Execute(this.debugContext, ["5:1", first]);
        Assert.That(insert.Success, Is.True, insert.Message);
        DirtyDrivePortTrack(card);

        CommandResult rejectedInsert = new DiskInsertCommand().Execute(this.debugContext, ["5:1", second]);
        CommandResult rejectedEject = new DiskEjectCommand().Execute(this.debugContext, ["5:1"]);
        CommandResult rejectedMode = new DiskModeCommand().Execute(this.debugContext, ["5:1", "block"]);
        Assert.Multiple(() =>
        {
            Assert.That(rejectedInsert.Success, Is.False);
            Assert.That(rejectedInsert.Message, Is.EqualTo($"Insert of slot 5 drive 1 rejected: {busy}"));
            Assert.That(rejectedEject.Success, Is.False);
            Assert.That(rejectedEject.Message, Is.EqualTo($"Eject of slot 5 drive 1 rejected: {busy}"));
            Assert.That(rejectedMode.Success, Is.False);
            Assert.That(rejectedMode.Message, Is.EqualTo($"Mode switch of slot 5 drive 1 rejected: {busy}"));
            Assert.That(card.GetFloppyMedia(0), Is.Not.Null);
            Assert.That(card.TryGetFloppyProfileUnitMode(1, out Floppy525Mode mode), Is.True);
            Assert.That(mode, Is.EqualTo(Floppy525Mode.Nibble));
        });

        CommandResult forcedMode = new DiskModeCommand().Execute(this.debugContext, ["driveport:1", "block", "--force"]);
        Assert.That(forcedMode.Success, Is.True, forcedMode.Message);
        Assert.That(card.GetMedia(0), Is.Not.Null);
        Assert.That(card.GetFloppyMedia(0), Is.Null);

        CommandResult forcedEject = new DiskForceEjectCommand().Execute(this.debugContext, ["5:1"]);
        Assert.That(forcedEject.Success, Is.True, forcedEject.Message);
        Assert.That(card.GetMedia(0), Is.Null);
    }

    /// <summary>
    /// Block-mode DrivePort insert, flush, and eject stay on the SmartPort side.
    /// </summary>
    [Test]
    public void DiskInsert_DrivePortBlockMode_RoutesThroughSmartPort()
    {
        using var card = new DrivePortCard(this.logger)
        {
            SlotNumber = 5,
            ProfileId = "driveport",
        };
        card.AddUnit(new DriveDeclaration(1, VolumeKind.Floppy525, VolumeBacking.Image, null, null, null, true, false, Floppy525Mode.Block), null, null, null);
        AttachRegistryBinding(this.slotManager, this.machine, card, slot: 5, alias: "driveport");
        string path = this.WriteSizedImage(".do", 280);

        CommandResult insert = new DiskInsertCommand().Execute(this.debugContext, ["5:1", path]);
        CommandResult flush = new DiskFlushCommand().Execute(this.debugContext, ["driveport:1"]);
        StorageUnitSnapshot mounted = card.GetUnitSnapshot(1);
        bool foundSmartPort = card.TryGetSmartPortUnitForProfileUnit(1, out int smartPortUnit);
        IBlockMedia? blockMedia = foundSmartPort ? card.GetMedia(smartPortUnit - 1) : null;
        I525Media? trackMedia = card.GetFloppyMedia(0);
        bool foundMode = card.TryGetFloppyProfileUnitMode(1, out Floppy525Mode active);

        CommandResult eject = new DiskEjectCommand().Execute(this.debugContext, ["5:1"]);

        Assert.Multiple(() =>
        {
            Assert.That(insert.Success, Is.True, insert.Message);
            Assert.That(flush.Success, Is.True, flush.Message);
            Assert.That(foundMode, Is.True);
            Assert.That(active, Is.EqualTo(Floppy525Mode.Block));
            Assert.That(foundSmartPort, Is.True);
            Assert.That(smartPortUnit, Is.EqualTo(1));
            Assert.That(trackMedia, Is.Null);
            Assert.That(blockMedia, Is.Not.Null);
            Assert.That(mounted.HasMedia, Is.True);
            Assert.That(mounted.MountedImagePath, Is.EqualTo(path));
            Assert.That(mounted.Kind, Is.EqualTo(VolumeKind.Floppy525));
            Assert.That(card.TryGetFloppyProfileUnitModes(1, out Floppy525Mode offered, out Floppy525Mode storedActive), Is.True);
            Assert.That(mounted.OfferedMode, Is.EqualTo(offered));
            Assert.That(mounted.ActiveMode, Is.EqualTo(storedActive));
            Assert.That(offered, Is.EqualTo(Floppy525Mode.Block));
            Assert.That(storedActive, Is.EqualTo(Floppy525Mode.Block));
            Assert.That(eject.Success, Is.True, eject.Message);
            Assert.That(card.GetMedia(0), Is.Null);
            Assert.That(card.GetUnitSnapshot(1).HasMedia, Is.False);
        });
    }

    /// <summary>
    /// DrivePort listings expose profile units for addressing and SmartPort numbers only on non-5.25" rows.
    /// </summary>
    [Test]
    public void DiskDrives_DrivePortMixedUnits_ListsProfileUnitsAndSmartPortNumbers()
    {
        using var card = new DrivePortCard(this.logger)
        {
            SlotNumber = 5,
            ProfileId = "driveport",
        };
        card.AddUnit(
            new DriveDeclaration(1, VolumeKind.Floppy525, VolumeBacking.Image, null, null, null, true, false, Floppy525Mode.Nibble),
            null,
            new InMemoryMedia(new byte[GcrEncoder.StandardTrackLength], DiskGeometry.Standard525Dos, this.logger),
            "/tmp/driveport-a.do");
        card.AddUnit(new DriveDeclaration(2, VolumeKind.Floppy35, VolumeBacking.Image, null, null, null, true, false), null, null, null);
        card.AddUnit(new DriveDeclaration(3, VolumeKind.HardDisk, VolumeBacking.Image, null, null, null, false, false), null, null, null);
        AttachRegistryBinding(this.slotManager, this.machine, card, slot: 5, alias: "driveport");

        CommandResult result = new DiskDrivesCommand().Execute(this.debugContext, ["--json"]);

        Assert.That(result.Success, Is.True, result.Message);
        using JsonDocument json = JsonDocument.Parse(this.outputWriter.ToString());
        JsonElement controller = json.RootElement.GetProperty("payload")[0];
        JsonElement drives = controller.GetProperty("drives");
        Assert.Multiple(() =>
        {
            Assert.That(controller.GetProperty("slot").GetInt32(), Is.EqualTo(5));
            Assert.That(drives.GetArrayLength(), Is.EqualTo(3));
            Assert.That(drives[0].GetProperty("drive").GetInt32(), Is.EqualTo(1));
            Assert.That(drives[0].GetProperty("kind").GetString(), Is.EqualTo("floppy525"));
            Assert.That(drives[0].TryGetProperty("smartPortUnit", out _), Is.False);
            Assert.That(drives[1].GetProperty("drive").GetInt32(), Is.EqualTo(2));
            Assert.That(drives[1].GetProperty("kind").GetString(), Is.EqualTo("floppy35"));
            Assert.That(drives[1].GetProperty("smartPortUnit").GetInt32(), Is.EqualTo(1));
            Assert.That(drives[2].GetProperty("drive").GetInt32(), Is.EqualTo(3));
            Assert.That(drives[2].GetProperty("kind").GetString(), Is.EqualTo("hardDisk"));
            Assert.That(drives[2].GetProperty("smartPortUnit").GetInt32(), Is.EqualTo(2));
        });
    }

    /// <summary>
    /// DrivePort <c>floppy525</c> rows print SmartPort numbers when profile mode reserves them.
    /// </summary>
    [Test]
    public void DiskDrives_DrivePortFloppy525BlockAndAuto_ShowSmartPortUnit()
    {
        using var card = new DrivePortCard(this.logger)
        {
            SlotNumber = 5,
            ProfileId = "driveport",
        };
        card.AddUnit(new DriveDeclaration(1, VolumeKind.HardDisk, VolumeBacking.Image, null, null, null, false, false), null, null, null);
        card.AddUnit(new DriveDeclaration(4, VolumeKind.Floppy525, VolumeBacking.Image, null, null, null, true, false, Floppy525Mode.Auto), null, null, null);
        card.AddUnit(new DriveDeclaration(8, VolumeKind.Floppy525, VolumeBacking.Image, null, null, null, true, false, Floppy525Mode.Block), null, null, null);
        AttachRegistryBinding(this.slotManager, this.machine, card, slot: 5, alias: "driveport");

        CommandResult textResult = new DiskDrivesCommand().Execute(this.debugContext, []);
        Assert.That(textResult.Success, Is.True, textResult.Message);
        string listing = this.outputWriter.ToString();
        string emptyAuto = DriveListing(listing, 4);
        string emptyBlock = DriveListing(listing, 8);
        Assert.That(emptyAuto, Does.Contain("Drive 4: empty (kind=floppy525 smartport-unit=2"));
        Assert.That(emptyAuto, Does.Contain("mode=auto active=block"));
        Assert.That(emptyAuto, Does.Not.Contain("rwts="));
        Assert.That(emptyBlock, Does.Contain("Drive 8: empty (kind=floppy525 smartport-unit=3"));
        Assert.That(emptyBlock, Does.Contain("mode=block active=block"));
        Assert.That(emptyBlock, Does.Not.Contain("rwts="));

        this.outputWriter.GetStringBuilder().Clear();
        CommandResult jsonResult = new DiskDrivesCommand().Execute(this.debugContext, ["--json"]);
        Assert.That(jsonResult.Success, Is.True, jsonResult.Message);
        using JsonDocument json = JsonDocument.Parse(this.outputWriter.ToString());
        JsonElement drives = json.RootElement.GetProperty("payload")[0].GetProperty("drives");
        Assert.Multiple(() =>
        {
            Assert.That(drives[0].GetProperty("drive").GetInt32(), Is.EqualTo(1));
            Assert.That(drives[0].GetProperty("smartPortUnit").GetInt32(), Is.EqualTo(1));
            Assert.That(drives[1].GetProperty("drive").GetInt32(), Is.EqualTo(4));
            Assert.That(drives[1].GetProperty("smartPortUnit").GetInt32(), Is.EqualTo(2));
            Assert.That(drives[2].GetProperty("drive").GetInt32(), Is.EqualTo(8));
            Assert.That(drives[2].GetProperty("smartPortUnit").GetInt32(), Is.EqualTo(3));
        });
    }

    /// <summary>
    /// An auto DOS-order mount retains its reserved SmartPort number while active nibble, and a declared sector unit does not.
    /// </summary>
    [Test]
    public void DiskDrives_DrivePortAutoNibbleAndDeclaredSector_ShowExpectedReservations()
    {
        using var card = new DrivePortCard(this.logger)
        {
            SlotNumber = 5,
            ProfileId = "driveport",
        };
        card.AddUnit(new DriveDeclaration(4, VolumeKind.Floppy525, VolumeBacking.Image, null, null, null, true, false, Floppy525Mode.Auto), null, null, null);
        card.AddUnit(new DriveDeclaration(8, VolumeKind.Floppy525, VolumeBacking.Image, null, null, null, true, false, Floppy525Mode.Sector), null, null, null);
        AttachRegistryBinding(this.slotManager, this.machine, card, slot: 5, alias: "driveport");

        string image = this.WriteSizedImage(".do", 280);
        CommandResult autoInsert = new DiskInsertCommand().Execute(this.debugContext, ["5:4", image]);
        CommandResult sectorInsert = new DiskInsertCommand().Execute(this.debugContext, ["5:8", image]);
        CommandResult result = new DiskDrivesCommand().Execute(this.debugContext, []);
        string listing = this.outputWriter.ToString();
        string autoDrive = DriveListing(listing, 4);
        string sectorDrive = DriveListing(listing, 8);

        Assert.Multiple(() =>
        {
            Assert.That(autoInsert.Success, Is.True, autoInsert.Message);
            Assert.That(sectorInsert.Success, Is.True, sectorInsert.Message);
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(card.TryGetFloppyProfileUnitModes(4, out Floppy525Mode offered, out Floppy525Mode active), Is.True);
            Assert.That(offered, Is.EqualTo(Floppy525Mode.Sector));
            Assert.That(active, Is.EqualTo(Floppy525Mode.Nibble));
            Assert.That(card.TryGetSmartPortUnitForProfileUnit(4, out int autoSmartPort), Is.True);
            Assert.That(autoSmartPort, Is.EqualTo(1));
            Assert.That(card.TryGetSmartPortUnitForProfileUnit(8, out _), Is.False);
            Assert.That(autoDrive, Does.Contain("Drive 4: mounted"));
            Assert.That(autoDrive, Does.Contain("kind=floppy525 smartport-unit=1"));
            Assert.That(autoDrive, Does.Contain("mode=auto active=nibble rwts=off"));
            Assert.That(sectorDrive, Does.Contain("Drive 8: mounted"));
            Assert.That(sectorDrive, Does.Contain("kind=floppy525 blocks="));
            Assert.That(sectorDrive, Does.Not.Contain("smartport-unit="));
            Assert.That(sectorDrive, Does.Contain("mode=sector active=sector rwts=off"));
        });
    }

    /// <summary>
    /// A declared nibble unit prints its active path and omits <c>rwts=</c>.
    /// </summary>
    [Test]
    public void DiskDrives_DeclaredNibble_PrintsActivePathWithoutRwts()
    {
        using var card = new DrivePortCard(this.logger)
        {
            SlotNumber = 5,
            ProfileId = "driveport",
        };
        card.AddUnit(
            new DriveDeclaration(1, VolumeKind.Floppy525, VolumeBacking.Image, null, null, null, true, false, Floppy525Mode.Nibble),
            null,
            null,
            null);
        AttachRegistryBinding(this.slotManager, this.machine, card, slot: 5, alias: "driveport");

        CommandResult result = new DiskDrivesCommand().Execute(this.debugContext, []);
        string listing = DriveListing(this.outputWriter.ToString(), 1);

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(card.TryGetFloppyProfileUnitModes(1, out Floppy525Mode offered, out Floppy525Mode active), Is.True);
            Assert.That(offered, Is.EqualTo(Floppy525Mode.Nibble));
            Assert.That(active, Is.EqualTo(Floppy525Mode.Nibble));
            Assert.That(listing, Does.Contain("mode=nibble active=nibble"));
            Assert.That(listing, Does.Not.Contain("rwts="));
        });
    }

    /// <summary>
    /// <c>disk drives --json</c> writes floppy525 modes as enum names, matching the other debug enum fields.
    /// </summary>
    [Test]
    public void DiskDrives_Json_FloppyModesSerializeAsEnumNames()
    {
        using var card = new DrivePortCard(this.logger)
        {
            SlotNumber = 5,
            ProfileId = "driveport",
        };
        card.AddUnit(new DriveDeclaration(4, VolumeKind.Floppy525, VolumeBacking.Image, null, null, null, true, false, Floppy525Mode.Auto), null, null, null);
        card.AddUnit(new DriveDeclaration(8, VolumeKind.Floppy525, VolumeBacking.Image, null, null, null, true, false, Floppy525Mode.Sector), null, null, null);
        AttachRegistryBinding(this.slotManager, this.machine, card, slot: 5, alias: "driveport");
        string image = this.WriteSizedImage(".do", 280);

        CommandResult autoInsert = new DiskInsertCommand().Execute(this.debugContext, ["5:4", image]);
        CommandResult sectorInsert = new DiskInsertCommand().Execute(this.debugContext, ["5:8", image]);
        this.outputWriter.GetStringBuilder().Clear();
        CommandResult result = new DiskDrivesCommand().Execute(this.debugContext, ["--json"]);

        Assert.That(autoInsert.Success, Is.True, autoInsert.Message);
        Assert.That(sectorInsert.Success, Is.True, sectorInsert.Message);
        Assert.That(result.Success, Is.True, result.Message);
        using JsonDocument json = JsonDocument.Parse(this.outputWriter.ToString());
        JsonElement drives = json.RootElement.GetProperty("payload")[0].GetProperty("drives");
        JsonElement auto = DriveElement(drives, 4);
        JsonElement sector = DriveElement(drives, 8);
        Assert.Multiple(() =>
        {
            Assert.That(auto.GetProperty("offeredMode").ValueKind, Is.EqualTo(JsonValueKind.String));
            Assert.That(auto.GetProperty("activeMode").ValueKind, Is.EqualTo(JsonValueKind.String));
            Assert.That(auto.GetProperty("mode").GetString(), Is.EqualTo("Auto"));
            Assert.That(auto.GetProperty("offeredMode").GetString(), Is.EqualTo("Sector"));
            Assert.That(auto.GetProperty("activeMode").GetString(), Is.EqualTo("Nibble"));
            Assert.That(auto.GetProperty("smartPortUnit").GetInt32(), Is.EqualTo(1));
            Assert.That(auto.TryGetProperty("rwts", out _), Is.False);
            Assert.That(auto.TryGetProperty("rwtsEntryAddress", out _), Is.False);
            Assert.That(sector.GetProperty("mode").GetString(), Is.EqualTo("Sector"));
            Assert.That(sector.GetProperty("offeredMode").GetString(), Is.EqualTo("Sector"));
            Assert.That(sector.GetProperty("activeMode").GetString(), Is.EqualTo("Sector"));
            Assert.That(sector.TryGetProperty("smartPortUnit", out _), Is.False);
            Assert.That(sector.TryGetProperty("rwts", out _), Is.False);
            Assert.That(sector.TryGetProperty("rwtsEntryAddress", out _), Is.False);
        });
    }

    /// <summary>
    /// Text formats an armed RWTS entry from the numeric address alone.
    /// </summary>
    [Test]
    public void DiskDrives_ArmedSector_ShowsRwtsEntryAddress()
    {
        const uint entryAddress = 0xA123;
        var session = new Mock<IMachineIoSession>();
        session.Setup(s => s.ListDisks()).Returns(
        [
            new DiskControllerSnapshot(
                5,
                "DrivePort",
                1,
                [
                    new DiskDriveSnapshot(
                        Drive: 1,
                        Kind: "floppy525",
                        Removable: true,
                        Selected: false,
                        MotorOn: false,
                        PhaseLatch: 0,
                        QuarterTrack: 0,
                        WriteProtect: false,
                        HasMedia: true,
                        MountedImagePath: "/tmp/sector.do",
                        Geometry: null,
                        BlockSize: null,
                        BlockCount: null,
                        Mode: Floppy525Mode.Auto,
                        OfferedMode: Floppy525Mode.Sector,
                        ActiveMode: Floppy525Mode.Sector,
                        RwtsEntryAddress: entryAddress),
                ],
                "driveport"),
        ]);

        CommandResult textResult = new DiskDrivesCommand(session.Object).Execute(this.debugContext, []);
        Assert.That(textResult.Success, Is.True, textResult.Message);
        Assert.That(this.outputWriter.ToString(), Does.Contain("mode=auto active=sector rwts=$A123"));

        this.outputWriter.GetStringBuilder().Clear();
        CommandResult jsonResult = new DiskDrivesCommand(session.Object).Execute(this.debugContext, ["--json"]);
        Assert.That(jsonResult.Success, Is.True, jsonResult.Message);
        using JsonDocument json = JsonDocument.Parse(this.outputWriter.ToString());
        JsonElement drive = json.RootElement.GetProperty("payload")[0].GetProperty("drives")[0];
        Assert.Multiple(() =>
        {
            Assert.That(drive.GetProperty("mode").GetString(), Is.EqualTo("Auto"));
            Assert.That(drive.GetProperty("activeMode").GetString(), Is.EqualTo("Sector"));
            Assert.That(drive.TryGetProperty("rwts", out _), Is.False);
            Assert.That(drive.GetProperty("rwtsEntryAddress").GetUInt32(), Is.EqualTo(entryAddress));
        });
    }

    /// <summary>
    /// <c>disk mode</c> confirms both the offered mode and the active mode.
    /// </summary>
    [Test]
    public void DiskMode_AutoDosOrder_ConfirmationReportsOfferedAndActive()
    {
        using var card = new DrivePortCard(this.logger)
        {
            SlotNumber = 5,
            ProfileId = "driveport",
        };
        card.AddUnit(new DriveDeclaration(1, VolumeKind.Floppy525, VolumeBacking.Image, null, null, null, true, false, Floppy525Mode.Auto), null, null, null);
        AttachRegistryBinding(this.slotManager, this.machine, card, slot: 5, alias: "driveport");
        string image = this.WriteSizedImage(".do", 280);

        CommandResult insert = new DiskInsertCommand().Execute(this.debugContext, ["5:1", image]);
        this.outputWriter.GetStringBuilder().Clear();
        CommandResult mode = new DiskModeCommand().Execute(this.debugContext, ["5:1", "auto"]);

        Assert.Multiple(() =>
        {
            Assert.That(insert.Success, Is.True, insert.Message);
            Assert.That(mode.Success, Is.True, mode.Message);
            Assert.That(
                this.outputWriter.ToString().Trim(),
                Is.EqualTo("Set slot 5 drive 1 mode: offered=sector active=nibble."));
        });
    }

    /// <summary>
    /// <see cref="MachineDebugSession.TryGetDiskModes"/> returns false for a bad drive, an empty slot, or a non-DrivePort controller.
    /// </summary>
    [Test]
    public void TryGetDiskModes_InvalidSlotDriveOrController_ReturnsFalse()
    {
        var (card, _) = MakeMockController(slot: 6, driveCount: 2);
        this.slotManager.Setup(m => m.GetCard(6)).Returns(card.Object);
        var session = new MachineDebugSession(this.debugContext, this.logger);

        Assert.Multiple(() =>
        {
            Assert.That(session.TryGetDiskModes(new LogicalSlotAddress(4), 1, out _, out _), Is.False);
            Assert.That(session.TryGetDiskModes(new LogicalSlotAddress(6), 1, out _, out _), Is.False);
            Assert.That(session.TryGetDiskModes(new LogicalSlotAddress(6), 0, out _, out _), Is.False);
            Assert.That(session.TryGetDiskModes(new LogicalSlotAddress(6), 3, out _, out _), Is.False);
            Assert.That(session.TryGetDiskModes(new ProfileAliasAddress("missing"), 1, out _, out _), Is.False);
        });
    }

    /// <summary>
    /// An auto DOS-order mount is readable as offered sector and active nibble.
    /// </summary>
    [Test]
    public void TryGetDiskModes_AutoDosOrder_ReturnsOfferedSectorAndActiveNibble()
    {
        using var card = new DrivePortCard(this.logger)
        {
            SlotNumber = 5,
            ProfileId = "driveport",
        };
        card.AddUnit(new DriveDeclaration(1, VolumeKind.Floppy525, VolumeBacking.Image, null, null, null, true, false, Floppy525Mode.Auto), null, null, null);
        AttachRegistryBinding(this.slotManager, this.machine, card, slot: 5, alias: "driveport");
        string image = this.WriteSizedImage(".do", 280);
        var session = new MachineDebugSession(this.debugContext, this.logger);
        session.MountDisk(new LogicalSlotAddress(5), 1, image);

        bool found = session.TryGetDiskModes(new LogicalSlotAddress(5), 1, out Floppy525Mode offered, out Floppy525Mode active);
        Assert.Multiple(() =>
        {
            Assert.That(found, Is.True);
            Assert.That(offered, Is.EqualTo(Floppy525Mode.Sector));
            Assert.That(active, Is.EqualTo(Floppy525Mode.Nibble));
            Assert.That(session.TryGetDiskModes(new LogicalSlotAddress(5), 2, out _, out _), Is.False);
            Assert.That(session.TryGetDiskModes(new ProfileAliasAddress("driveport"), 1, out Floppy525Mode aliasOffered, out Floppy525Mode aliasActive), Is.True);
            Assert.That(aliasOffered, Is.EqualTo(Floppy525Mode.Sector));
            Assert.That(aliasActive, Is.EqualTo(Floppy525Mode.Nibble));
        });
    }

    /// <summary>
    /// DrivePort diagnostics accept alias addressing on floppy525 units and reject non-5.25" units.
    /// </summary>
    [Test]
    public void DiskDiagnostics_DrivePortAlias_FloppyOnly()
    {
        using var card = new DrivePortCard(this.logger)
        {
            SlotNumber = 5,
            ProfileId = "driveport",
        };
        byte[] sectors = new byte[16 * GcrEncoder.BytesPerSector];
        byte[] nibbles = new byte[GcrEncoder.StandardTrackLength];
        GcrEncoder.EncodeTrack(volume: 254, track: 0, sectors, nibbles);
        card.AddUnit(new DriveDeclaration(1, VolumeKind.Floppy35, VolumeBacking.Image, null, null, null, true, false), null, null, null);
        card.AddUnit(new DriveDeclaration(2, VolumeKind.Floppy525, VolumeBacking.Image, null, null, null, true, false, Floppy525Mode.Nibble), null, new InMemoryMedia(nibbles, DiskGeometry.Standard525Dos, this.logger), null);
        AttachRegistryBinding(this.slotManager, this.machine, card, slot: 5, alias: "driveport");

        this.outputWriter.GetStringBuilder().Clear();
        CommandResult dumpOk = new DiskDumpTrackCommand().Execute(this.debugContext, ["driveport:2", "--track", "0", "--length", "16"]);
        CommandResult readOk = new DiskReadSectorCommand().Execute(this.debugContext, ["driveport:2", "0", "0"]);
        CommandResult dumpBad = new DiskDumpTrackCommand().Execute(this.debugContext, ["driveport:1", "--track", "0"]);
        CommandResult readBad = new DiskReadSectorCommand().Execute(this.debugContext, ["driveport:1", "0", "0"]);

        Assert.Multiple(() =>
        {
            Assert.That(dumpOk.Success, Is.True, dumpOk.Message);
            Assert.That(readOk.Success, Is.True, readOk.Message);
            Assert.That(dumpBad.Success, Is.False);
            Assert.That(dumpBad.Message, Does.Contain("does not expose a 5.25\" nibble stream").And.Contain("floppy35"));
            Assert.That(readBad.Success, Is.False);
            Assert.That(readBad.Message, Does.Contain("does not expose a 5.25\" nibble stream").And.Contain("floppy35"));
        });
    }

    /// <summary>
    /// Machine I/O session listing and mount flows see both DrivePort floppy and block profile units.
    /// </summary>
    [Test]
    public void MachineIoSession_DrivePort_ListsAndMountsUnion()
    {
        using var card = new DrivePortCard(this.logger)
        {
            SlotNumber = 5,
            ProfileId = "driveport",
        };
        card.AddUnit(new DriveDeclaration(1, VolumeKind.Floppy525, VolumeBacking.Image, null, null, null, true, false, Floppy525Mode.Nibble), null, null, null);
        card.AddUnit(new DriveDeclaration(2, VolumeKind.Floppy35, VolumeBacking.Image, null, null, null, true, false), null, null, null);
        AttachRegistryBinding(this.slotManager, this.machine, card, slot: 5, alias: "driveport");

        var session = new MachineDebugSession(this.debugContext, this.logger);
        IReadOnlyList<DiskControllerSnapshot> listed = session.ListDisks();
        Assert.Multiple(() =>
        {
            Assert.That(FindDrive(listed, slot: 5, drive: 1).Kind, Is.EqualTo("floppy525"));
            Assert.That(FindDrive(listed, slot: 5, drive: 2).Kind, Is.EqualTo("floppy35"));
            Assert.That(FindDrive(listed, slot: 5, drive: 2).SmartPortUnit, Is.EqualTo(1));
        });

        string floppyPath = this.WriteSizedImage(".do", 280);
        string blockPath = this.WriteSizedImage(".dc42", 1600);
        session.MountDisk(new LogicalSlotAddress(5), 1, floppyPath);
        session.MountDisk(new ProfileAliasAddress("driveport"), 2, blockPath);

        Assert.Multiple(() =>
        {
            Assert.That(card.GetFloppyMedia(0), Is.Not.Null);
            Assert.That(card.GetUnit(0).HasMedia, Is.True);
            Assert.That(FindDrive(session.ListDisks(), 5, 1).MountedImagePath, Is.EqualTo(floppyPath));
            Assert.That(FindDrive(session.ListDisks(), 5, 2).MountedImagePath, Is.EqualTo(blockPath));
        });
    }

    /// <summary>
    /// DrivePort debugger flows list and mount a configured profile unit above 8.
    /// </summary>
    [Test]
    public void MachineIoSession_DrivePortHighUnit_ListsAndInsertsByProfileUnit()
    {
        using var card = new DrivePortCard(this.logger, maxUnits: 127)
        {
            SlotNumber = 5,
            ProfileId = "driveport",
        };
        card.AddUnit(
            new DriveDeclaration(127, VolumeKind.Floppy35, VolumeBacking.Image, null, null, 1600, true, false),
            media: null,
            imagePath: null);
        AttachRegistryBinding(this.slotManager, this.machine, card, slot: 5, alias: "driveport");

        var session = new MachineDebugSession(this.debugContext, this.logger);
        DiskDriveSnapshot listed = FindDrive(session.ListDisks(), slot: 5, drive: 127);
        string path = this.WriteSizedImage(".dc42", 1600);
        CommandResult insert = new DiskInsertCommand().Execute(this.debugContext, ["driveport:127", path]);

        Assert.Multiple(() =>
        {
            Assert.That(listed.Kind, Is.EqualTo("floppy35"));
            Assert.That(listed.SmartPortUnit, Is.EqualTo(1));
            Assert.That(insert.Success, Is.True, insert.Message);
            Assert.That(FindDrive(session.ListDisks(), 5, 127).MountedImagePath, Is.EqualTo(path));
        });
    }

    private static void DirtyDrivePortTrack(DrivePortCard card)
    {
        IOPageDispatcher io = new();
        SlotIOHandlers handlers = card.IOHandlers ?? throw new InvalidOperationException("DrivePort I/O handlers are missing.");
        io.InstallSlotHandlers(6, handlers);
        BusAccess access = new(
            Address: 0,
            Value: 0,
            WidthBits: 8,
            Mode: BusAccessMode.Decomposed,
            EmulationFlag: true,
            Intent: AccessIntent.DataWrite,
            SourceId: 0,
            Cycle: 0,
            Flags: AccessFlags.None);
        io.Write(0xE9, 0, in access);
        io.Write(0xEF, 0, in access);
        io.Write(0xED, 0xD5, in access);
        io.Write(0xEC, 0, in access);
    }

    private static void AttachRegistryBinding(Mock<ISlotManager> slotManager, Mock<IMachine> machine, ISlotCard card, int slot, string alias)
    {
        slotManager.Setup(m => m.GetCard(slot)).Returns(card);
        var registry = new DriveControllerRegistry();
        registry.Replace(card, card, card.Name, [slot], alias);
        machine.Setup(m => m.GetComponent<IDriveControllerRegistry>()).Returns(registry);
    }

    private static string DriveListing(string listing, int drive)
    {
        string header = $"Drive {drive}:";
        int start = listing.IndexOf(header, StringComparison.Ordinal);
        Assert.That(start, Is.GreaterThanOrEqualTo(0), header);
        int next = listing.IndexOf("Drive ", start + header.Length, StringComparison.Ordinal);
        return next < 0 ? listing[start..] : listing[start..next];
    }

    private static JsonElement DriveElement(JsonElement drives, int drive)
    {
        foreach (JsonElement row in drives.EnumerateArray())
        {
            if (row.GetProperty("drive").GetInt32() == drive)
            {
                return row;
            }
        }

        Assert.Fail($"Drive {drive} was not listed.");
        return default;
    }

    private static DiskDriveSnapshot FindDrive(IReadOnlyList<DiskControllerSnapshot> controllers, int slot, int drive)
    {
        foreach (DiskControllerSnapshot controller in controllers)
        {
            if (controller.Slot != slot)
            {
                continue;
            }

            foreach (DiskDriveSnapshot row in controller.Drives)
            {
                if (row.Drive == drive)
                {
                    return row;
                }
            }
        }

        Assert.Fail($"Slot {slot} drive {drive} was not listed.");
        return null!;
    }

    private static (Mock<ISlotCard> Card, Mock<IDiskController> Controller) MakeMockController(int slot, int driveCount)
    {
        // Single mock object that implements both ISlotCard (for GetCard) and IDiskController
        // (for the runtime subcommands) so the cast in DiskRuntimeHelpers.TryGetController
        // succeeds — mirrors the production DiskIIController shape.
        var cardMock = new Mock<ISlotCard>();
        var ctlMock = cardMock.As<IDiskController>();
        cardMock.SetupGet(c => c.Name).Returns("Disk II Controller");
        cardMock.SetupGet(c => c.SlotNumber).Returns(slot);
        ctlMock.SetupGet(c => c.SlotNumber).Returns(slot);
        ctlMock.SetupGet(c => c.DriveCount).Returns(driveCount);
        return (cardMock, ctlMock);
    }

    private static DriveSnapshot EmptySnapshot() => new(
        Selected: false,
        MotorOn: false,
        PhaseLatch: 0,
        QuarterTrack: 0,
        WriteProtect: false,
        HasMedia: false,
        MountedImagePath: null);

    /// <summary>
    /// Writes a blank 35-track DOS 3.3 ordered sector image to a temp file and returns its
    /// path. The file is large enough for <see cref="DiskImageFactory"/> to recognise it
    /// as a 5.25" sector image so the runtime <c>disk insert</c> path can mount it.
    /// </summary>
    private string WriteBlankSectorImage(string ext)
    {
        var path = Path.Join(this.tempRoot, $"img-{Guid.NewGuid():N}{ext}");
        File.WriteAllBytes(path, new byte[35 * 16 * 256]);
        return path;
    }

    private string WriteBlankBlockImage(string ext, int blocks)
    {
        var path = Path.Join(this.tempRoot, $"img-{Guid.NewGuid():N}{ext}");
        File.WriteAllBytes(path, new byte[blocks * 512]);
        return path;
    }

    private string WriteBlankNibbleImage()
    {
        var path = Path.Join(this.tempRoot, $"img-{Guid.NewGuid():N}.nib");
        File.WriteAllBytes(path, new byte[35 * GcrEncoder.StandardTrackLength]);
        return path;
    }

    private (DiskIIController Controller, List<Action> Queued, MutableMachineState State, Scheduler Scheduler) AttachQueuingDiskII()
    {
        var queued = new List<Action>();
        var state = new MutableMachineState { Value = MachineState.Stopped };
        var scheduler = new Scheduler();
        var bus = new Mock<IMemoryBus>();
        bus.Setup(memory => memory.Read8(It.IsAny<BusAccess>())).Returns((byte)0);
        var machineMock = new Mock<IMachine>();
        machineMock.SetupGet(attached => attached.State).Returns(() => state.Value);
        machineMock.SetupGet(attached => attached.IsOnMachineThread).Returns(false);
        machineMock.SetupGet(attached => attached.Scheduler).Returns(scheduler);
        machineMock.SetupGet(attached => attached.Now).Returns(() => scheduler.Now);
        machineMock.SetupGet(attached => attached.Bus).Returns(bus.Object);
        machineMock.SetupGet(machine => machine.Signals).Returns(new Mock<ISignalBus>().Object);
        machineMock.Setup(machine => machine.GetComponent<ISlotManager>()).Returns(this.slotManager.Object);
        machineMock.Setup(machine => machine.Post(It.IsAny<Action>())).Callback<Action>(action =>
        {
            if (state.Value == MachineState.Running)
            {
                queued.Add(action);
                return;
            }

            action();
        });
        scheduler.SetEventContext(machineMock.Object);

        var controller = new DiskIIController(this.logger, motorSettleCycles: 0);
        controller.SlotNumber = 6;
        controller.Initialize(machineMock.Object);
        this.slotManager.Setup(manager => manager.GetCard(6)).Returns(controller);
        this.debugContext.AttachMachine(machineMock.Object);
        return (controller, queued, state, scheduler);
    }

    private void WriteEncodedDirtyTrack(DiskIIController controller, byte[] nibbles)
    {
        var dispatcher = new IOPageDispatcher();
        dispatcher.InstallSlotHandlers(6, controller.IOHandlers!);
        var access = new BusAccess(
            Address: 0xC0E0,
            Value: 0,
            WidthBits: 8,
            Mode: BusAccessMode.Decomposed,
            EmulationFlag: true,
            Intent: AccessIntent.DataRead,
            SourceId: 0,
            Cycle: 0,
            Flags: AccessFlags.None);
        _ = dispatcher.Read(0xEF, in access);
        _ = dispatcher.Read(0xED, in access);
        var write = access with { Intent = AccessIntent.DataWrite };
        foreach (var nibble in nibbles)
        {
            dispatcher.Write(0xED, nibble, in write);
            dispatcher.Write(0xEC, 0, in write);
        }
    }

    private byte[] EncodeFilledTrack(byte fill, byte[]? prefix)
    {
        var sectors = new byte[SectorSkew.SectorsPerTrack * 256];
        sectors.AsSpan().Fill(fill);
        if (prefix is not null)
        {
            prefix.CopyTo(sectors, 0);
        }

        var nibbles = new byte[GcrEncoder.StandardTrackLength];
        GcrEncoder.EncodeTrack(254, 0, sectors, nibbles);
        return nibbles;
    }

    private void DirtyDiskTrack(DiskIIController controller, byte marker, bool motorOn)
    {
        var dispatcher = new IOPageDispatcher();
        dispatcher.InstallSlotHandlers(6, controller.IOHandlers!);
        var access = new BusAccess(
            Address: 0xC0E0,
            Value: 0,
            WidthBits: 8,
            Mode: BusAccessMode.Decomposed,
            EmulationFlag: true,
            Intent: AccessIntent.DataRead,
            SourceId: 0,
            Cycle: 0,
            Flags: AccessFlags.None);
        if (motorOn)
        {
            _ = dispatcher.Read(0xE9, in access);
        }

        _ = dispatcher.Read(0xEF, in access);
        _ = dispatcher.Read(0xED, in access);
        var write = access with { Intent = AccessIntent.DataWrite };
        dispatcher.Write(0xED, marker, in write);
        dispatcher.Write(0xEC, 0xAA, in write);
    }

    private byte[] ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private bool ExclusiveOpenThrows(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            return false;
        }
        catch (IOException)
        {
            return true;
        }
    }

    private string WriteSizedImage(string extension, int blocks)
    {
        string path = Path.Join(this.tempRoot, $"img-{Guid.NewGuid():N}{extension}");
        if (extension.Equals(".dc42", StringComparison.OrdinalIgnoreCase))
        {
            File.WriteAllBytes(path, DiskCopy42Image.Compose(new byte[blocks * 512], "INS"));
            return path;
        }

        File.WriteAllBytes(path, new byte[blocks * 512]);
        return path;
    }

    private (Mock<IMachine> Machine, List<Action> QueuedRequests, MutableMachineState State) AttachMachineWithQueuedPostBehavior()
    {
        var queuedRequests = new List<Action>();
        var state = new MutableMachineState { Value = MachineState.Paused };
        var machineMock = new Mock<IMachine>();
        machineMock.SetupGet(m => m.State).Returns(() => state.Value);
        machineMock.SetupGet(m => m.IsOnMachineThread).Returns(false);
        machineMock.Setup(m => m.GetComponent<ISlotManager>()).Returns(this.slotManager.Object);
        machineMock.Setup(m => m.Post(It.IsAny<Action>())).Callback<Action>(action =>
        {
            if (state.Value == MachineState.Running)
            {
                queuedRequests.Add(action);
                return;
            }

            action();
        });

        this.debugContext.AttachMachine(machineMock.Object);
        return (machineMock, queuedRequests, state);
    }

    /// <summary>
    /// Minimal in-memory <see cref="I525Media"/> used to drive the diagnostic commands
    /// against a single deterministic track buffer without needing the on-disk image
    /// loader. Track 0 reads return the buffer contents; all other tracks read as zeros.
    /// Writes are rejected: the media is declared read-only and any write attempt is
    /// logged as an error via the injected <see cref="ILogger"/>.
    /// </summary>
    /// <summary>
    /// A <see cref="DiskImageFactory"/> that counts calls to <see cref="DiskImageFactory.Open"/>.
    /// </summary>
    /// <summary>
    /// Opens every path except one, which throws a chosen <see cref="IOException"/>.
    /// </summary>
    private sealed class SelectiveOpenFailureFactory : DiskImageFactory
    {
        private readonly string failingPath;
        private readonly string failureMessage;
        private readonly int failureHResult;

        public SelectiveOpenFailureFactory(string failingPath, IOException failure)
        {
            this.failingPath = failingPath;
            this.failureMessage = failure.Message;
            this.failureHResult = failure.HResult;
        }

        /// <inheritdoc />
        public override DiskImageOpenResult Open(string path, bool forceReadOnly = false)
        {
            if (string.Equals(path, this.failingPath, StringComparison.Ordinal))
            {
                throw new IOException(this.failureMessage, this.failureHResult);
            }

            return base.Open(path, forceReadOnly);
        }
    }

    /// <summary>
    /// Block media that accepts the first block write and rejects the first write of block 1.
    /// Later writes, including a restore, succeed. Blocks 0 and 1 start as <c>0xAB</c> and <c>0xCD</c>.
    /// </summary>
    private sealed class FailSecondBlockMedia : IBlockMedia
    {
        private readonly byte[] data;
        private bool rejectedBlock1;

        public FailSecondBlockMedia(int blocks)
        {
            this.data = new byte[blocks * 512];
            this.data.AsSpan(0, 512).Fill(0xAB);
            this.data.AsSpan(512, 512).Fill(0xCD);
        }

        /// <inheritdoc />
        public int BlockSize => 512;

        /// <inheritdoc />
        public int BlockCount => this.data.Length / 512;

        /// <inheritdoc />
        public bool IsReadOnly => false;

        /// <inheritdoc />
        public void ReadBlock(int blockIndex, Span<byte> destination)
            => this.data.AsSpan(blockIndex * 512, 512).CopyTo(destination);

        /// <inheritdoc />
        public void WriteBlock(int blockIndex, ReadOnlySpan<byte> source)
        {
            if (blockIndex == 1 && !this.rejectedBlock1)
            {
                this.rejectedBlock1 = true;
                throw new IOException("simulated block write failure");
            }

            source[..512].CopyTo(this.data.AsSpan(blockIndex * 512, 512));
        }

        /// <inheritdoc />
        public void Flush()
        {
        }
    }

    private sealed class CountingDiskImageFactory : DiskImageFactory
    {
        /// <summary>Gets the number of times <see cref="Open"/> has been called.</summary>
        public int OpenCount { get; private set; }

        /// <inheritdoc />
        public override DiskImageOpenResult Open(string path, bool forceReadOnly = false)
        {
            this.OpenCount++;
            return base.Open(path, forceReadOnly);
        }
    }

    private sealed class InMemoryMedia : I525Media
    {
        private readonly byte[] track0;
        private readonly DiskGeometry geometry;
        private readonly ILogger logger;

        public InMemoryMedia(byte[] track0, DiskGeometry geometry, ILogger logger)
        {
            this.track0 = track0;
            this.geometry = geometry;
            this.logger = logger;
        }

        public DiskGeometry Geometry => this.geometry;

        public int OptimalTrackLength => this.track0.Length;

        public bool IsReadOnly => true;

        public void ReadTrack(int quarterTrack, Span<byte> destination)
        {
            if (destination.Length != this.OptimalTrackLength)
            {
                throw new ArgumentException("destination length mismatch", nameof(destination));
            }

            if (quarterTrack == 0)
            {
                this.track0.AsSpan().CopyTo(destination);
            }
            else
            {
                destination.Clear();
            }
        }

        public void WriteTrack(int quarterTrack, ReadOnlySpan<byte> source)
        {
            this.logger.Error(
                "InMemoryMedia: WriteTrack called on read-only in-memory media (quarter-track {QuarterTrack}); write discarded.",
                quarterTrack);
        }

        public void Flush()
        {
        }
    }

    private sealed class ThrowOnFlushBlockMedia : IBlockMedia
    {
        private readonly byte[] zero = new byte[512];

        public ThrowOnFlushBlockMedia(int blockCount)
        {
            this.BlockCount = blockCount;
        }

        public int BlockSize => 512;

        public int BlockCount { get; }

        public bool IsReadOnly => false;

        public void ReadBlock(int blockIndex, Span<byte> destination)
        {
            this.zero.CopyTo(destination);
        }

        public void WriteBlock(int blockIndex, ReadOnlySpan<byte> source)
        {
        }

        public void Flush()
        {
            throw new IOException("flush failed");
        }
    }

    private sealed class ThrowOnUnauthorizedFlushBlockMedia : IBlockMedia
    {
        private readonly byte[] zero = new byte[512];

        public ThrowOnUnauthorizedFlushBlockMedia(int blockCount)
        {
            this.BlockCount = blockCount;
        }

        public int BlockSize => 512;

        public int BlockCount { get; }

        public bool IsReadOnly => false;

        public void ReadBlock(int blockIndex, Span<byte> destination)
        {
            this.zero.CopyTo(destination);
        }

        public void WriteBlock(int blockIndex, ReadOnlySpan<byte> source)
        {
        }

        public void Flush()
        {
            throw new UnauthorizedAccessException("flush unauthorized");
        }
    }

    private sealed class MutableMachineState
    {
        public MachineState Value { get; set; }
    }
}