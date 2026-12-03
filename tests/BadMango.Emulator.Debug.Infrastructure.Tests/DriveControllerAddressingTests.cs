// <copyright file="DriveControllerAddressingTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Tests;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Drives;
using BadMango.Emulator.Debug.Abstractions;
using BadMango.Emulator.Debug.Infrastructure;
using BadMango.Emulator.Debug.Infrastructure.Commands;
using BadMango.Emulator.Debug.Infrastructure.Commands.DeviceCommands;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Emulation.Cpu;
using BadMango.Emulator.Storage;
using BadMango.Emulator.Storage.Formats;
using BadMango.Emulator.Storage.Media;

using Moq;

using Serilog;
using Serilog.Core;

/// <summary>
/// Registry migration of the existing cards, mount tracking by address, and session listing.
/// </summary>
[TestFixture]
public sealed class DriveControllerAddressingTests
{
    private string tempRoot = null!;
    private Logger logger = null!;

    /// <summary>Creates a temp directory and a logger for the fixture.</summary>
    [SetUp]
    public void SetUp()
    {
        this.tempRoot = Path.Join(Path.GetTempPath(), "bms-drive-addr-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(this.tempRoot);
        this.logger = new LoggerConfiguration().CreateLogger();
    }

    /// <summary>Disposes the logger and deletes synthetic media.</summary>
    [TearDown]
    public void TearDown()
    {
        this.logger.Dispose();
        try
        {
            if (Directory.Exists(this.tempRoot))
            {
                Directory.Delete(this.tempRoot, recursive: true);
            }
        }
        catch (IOException)
        {
            // A failed release may still hold the image. The assertion above reports that.
        }
    }

    /// <summary>
    /// Track, get, path lookup, and release follow the controller address, and one open result
    /// is shared by a logical slot and an alias.
    /// </summary>
    [Test]
    public void MountedDiskRegistry_AddressKey_TracksGetsAndReleases()
    {
        string path = this.WriteBlankSectorImage();
        using var registry = new MountedDiskRegistry();
        DiskImageOpenResult open = new DiskImageFactory().Open(path, forceReadOnly: true);
        var slot = new LogicalSlotAddress(6);
        var alias = new ProfileAliasAddress("driveport");
        registry.Track([slot, alias], 0, open);
        Assert.Multiple(() =>
        {
            Assert.That(registry.Count, Is.EqualTo(1));
            Assert.That(registry.TryGet(6, 0, out DiskImageOpenResult? bySlot), Is.True);
            Assert.That(bySlot, Is.SameAs(open));
            Assert.That(registry.TryGet(alias, 0, out DiskImageOpenResult? byAlias), Is.True);
            Assert.That(byAlias, Is.SameAs(open));
            Assert.That(registry.TryGetByPath(path, out int foundSlot, out int driveIndex, out _), Is.True);
            Assert.That(foundSlot, Is.EqualTo(6));
            Assert.That(driveIndex, Is.EqualTo(0));
            Assert.That(registry.TryGetByPath(path, out ControllerAddress? foundAddress, out _, out _), Is.True);
            Assert.That(foundAddress, Is.EqualTo(slot));
        });

        Assert.That(registry.Release(alias, 0), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(registry.Count, Is.Zero);
            Assert.That(registry.TryGet(slot, 0, out _), Is.False);
            Assert.That(registry.Release(6, 0), Is.False);
        });
    }

    /// <summary>
    /// Disk II, SmartPort, and SCSI (including a RAM unit) answer at the logical slot they occupy.
    /// </summary>
    [Test]
    public void SlotCards_RegisterAtTheirLogicalSlot()
    {
        using IMachine machine = new MachineBuilder()
            .WithAddressSpace(16)
            .WithLogger(this.logger)
            .WithCpuFactory(static context => new Cpu65C02(context))
            .AddComponent(new SlotManager(new IOPageDispatcher()))
            .Build();
        var disk = new DiskIIController(this.logger) { ProfileId = "driveport" };
        using var smartPort = new SmartPortCard(this.logger);
        using var ram = new RamVolumeMedia(4, writeProtected: false, saveImagePath: null);
        using var scsi = new ScsiCard(this.logger);
        scsi.AddUnit(
            new DriveDeclaration(1, VolumeKind.Ram, VolumeBacking.Ram, null, null, 4, false, false),
            ram,
            imagePath: null);
        machine.InsertSlotCard(6, disk);
        machine.InsertSlotCard(4, smartPort);
        machine.InsertSlotCard(5, scsi);
        IDriveControllerRegistry registry = machine.GetComponent<IDriveControllerRegistry>()!;

        Assert.Multiple(() =>
        {
            Assert.That(registry.TryResolve(new LogicalSlotAddress(6), out DriveControllerBinding? diskBinding), Is.True);
            Assert.That(diskBinding!.Controller, Is.SameAs(disk));
            Assert.That(registry.TryResolve(new ProfileAliasAddress("driveport"), out DriveControllerBinding? aliasBinding), Is.True);
            Assert.That(aliasBinding!.Controller, Is.SameAs(disk));
            Assert.That(registry.TryResolve(new LogicalSlotAddress(4), out DriveControllerBinding? smartBinding), Is.True);
            Assert.That(smartBinding!.Controller, Is.SameAs(smartPort));
            Assert.That(registry.TryResolve(new LogicalSlotAddress(5), out DriveControllerBinding? scsiBinding), Is.True);
            Assert.That(scsiBinding!.Controller, Is.SameAs(scsi));
            Assert.That(scsi.GetUnit(0).Kind, Is.EqualTo(VolumeKind.Ram));
            Assert.That(scsi.GetUnit(0).HasMedia, Is.True);
        });

        machine.RemoveSlotCard(6);
        Assert.That(registry.TryResolve(new LogicalSlotAddress(6), out _), Is.False);
        Assert.That(registry.TryResolve(new ProfileAliasAddress("driveport"), out _), Is.False);
    }

    /// <summary>
    /// <see cref="IMachineIoSession.ListDisks"/> includes a slot card and a motherboard-hosted controller.
    /// An alias-only controller is not a logical slot. Slots 5 and 6 are different drive sets.
    /// </summary>
    [Test]
    public void ListDisks_IncludesSlotAndMotherboardControllers()
    {
        var registry = new DriveControllerRegistry();
        var host = new MotherboardHost();
        var slotCard = MockDisk(driveCount: 2, image: null);
        var aliasOnly = MockDisk(driveCount: 1, image: "alias.dsk");
        var slot5 = MockDisk(driveCount: 1, image: "five.dsk");
        var slot6 = MockDisk(driveCount: 1, image: "six.dsk");
        registry.Replace(slotCard.Object, slotCard.Object, "Disk II", [2], alias: null);
        registry.Replace(aliasOnly.Object, host, "Alias only", [], "onlyalias");
        registry.Replace(slot5.Object, host, "Chain", [5], alias: null);
        registry.Replace(slot6.Object, host, "Drives", [6], alias: null);

        var machine = new Mock<IMachine>();
        machine.Setup(candidate => candidate.GetComponent<IDriveControllerRegistry>()).Returns(registry);
        machine.Setup(candidate => candidate.GetComponent<ISlotManager>()).Returns((ISlotManager?)null);
        var context = new DebugContext(new CommandDispatcher(), TextWriter.Null, TextWriter.Null);
        context.AttachMachine(machine.Object);
        var session = new MachineDebugSession(context, this.logger);

        IReadOnlyList<DiskControllerSnapshot> listed = session.ListDisks();
        DiskControllerSnapshot alias = listed.Single(row => row.Alias == "onlyalias");
        DiskControllerSnapshot five = listed.Single(row => row.Slot == 5);
        DiskControllerSnapshot six = listed.Single(row => row.Name == "Drives");

        Assert.Multiple(() =>
        {
            Assert.That(listed.Select(row => row.Name), Is.EquivalentTo(new[] { "Disk II", "Alias only", "Chain", "Drives" }));
            Assert.That(alias.Slot, Is.Zero);
            Assert.That(alias.Drives[0].MountedImagePath, Is.EqualTo("alias.dsk"));
            Assert.That(registry.TryResolve(new LogicalSlotAddress(1), out _), Is.False);
            Assert.That(five.Drives[0].MountedImagePath, Is.EqualTo("five.dsk"));
            Assert.That(six.Slot, Is.EqualTo(6));
            Assert.That(six.Drives[0].MountedImagePath, Is.EqualTo("six.dsk"));
            Assert.That(five.Drives[0].MountedImagePath, Is.Not.EqualTo(six.Drives[0].MountedImagePath));
        });

        var missing = Assert.Throws<InvalidOperationException>(() => session.MountDisk(new ProfileAliasAddress("missing"), 1, this.WriteBlankSectorImage()));
        var range = Assert.Throws<ArgumentOutOfRangeException>(() => session.MountDisk(new ProfileAliasAddress("onlyalias"), 9, this.WriteBlankSectorImage()));
        Assert.Multiple(() =>
        {
            Assert.That(missing!.Message, Does.Contain("Unknown disk controller 'missing'"));
            Assert.That(range!.Message, Does.Contain("1..1").And.Contain("onlyalias"));
        });
        context.Dispose();
    }

    /// <summary><c>disk insert driveport:1</c> mounts the aliased controller.</summary>
    [Test]
    public void DiskInsert_Alias_MountsTheRegisteredController()
    {
        string path = this.WriteBlankSectorImage();
        var registry = new DriveControllerRegistry();
        var controller = MockDisk(driveCount: 2, image: null);
        registry.Replace(controller.Object, new MotherboardHost(), "DrivePort", [6], "driveport");
        var machine = new Mock<IMachine>();
        machine.Setup(candidate => candidate.GetComponent<IDriveControllerRegistry>()).Returns(registry);
        machine.Setup(candidate => candidate.GetComponent<ISlotManager>()).Returns((ISlotManager?)null);
        var output = new StringWriter();
        var context = new DebugContext(new CommandDispatcher(), output, TextWriter.Null);
        context.AttachMachine(machine.Object);
        context.AttachDiskImageFactory(new DiskImageFactory());

        CommandResult result = new DiskInsertCommand().Execute(context, ["driveport:1", path]);

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(output.ToString(), Does.Contain("driveport").And.Contain(path));
            controller.Verify(disk => disk.Mount(0, It.IsAny<I525Media>(), path), Times.Once);
            Assert.That(context.MountedDisks.TryGet(new ProfileAliasAddress("driveport"), 0, out _), Is.True);
            Assert.That(context.MountedDisks.TryGet(6, 0, out _), Is.True);
            Assert.That(context.MountedDisks.Count, Is.EqualTo(1));
        });
        context.Dispose();
    }

    /// <summary>
    /// A machine with neither a registry nor a slot manager reports both in the error.
    /// </summary>
    [Test]
    public void DiskDrives_WithoutRegistryOrSlotManager_NamesBoth()
    {
        var machine = new Mock<IMachine>();
        machine.Setup(candidate => candidate.GetComponent<IDriveControllerRegistry>()).Returns((IDriveControllerRegistry?)null);
        machine.Setup(candidate => candidate.GetComponent<ISlotManager>()).Returns((ISlotManager?)null);
        var context = new DebugContext(new CommandDispatcher(), TextWriter.Null, TextWriter.Null);
        context.AttachMachine(machine.Object);

        CommandResult result = new DiskDrivesCommand().Execute(context, []);

        Assert.That(result.Success, Is.False);
        Assert.That(result.Message, Does.Contain("disk controller registry").And.Contain("slot manager"));
        context.Dispose();
    }

    private static Mock<IDiskController> MockDisk(int driveCount, string? image)
    {
        var controller = new Mock<IDiskController>();
        controller.SetupGet(disk => disk.DriveCount).Returns(driveCount);
        controller.Setup(disk => disk.GetDriveSnapshot(It.IsAny<int>())).Returns(new DriveSnapshot(
            Selected: false,
            MotorOn: false,
            PhaseLatch: 0,
            QuarterTrack: 0,
            WriteProtect: false,
            HasMedia: image is not null,
            MountedImagePath: image));
        controller.Setup(disk => disk.Mount(It.IsAny<int>(), It.IsAny<I525Media>(), It.IsAny<string?>()));
        return controller;
    }

    private string WriteBlankSectorImage()
    {
        string path = Path.Join(this.tempRoot, "blank-" + Guid.NewGuid().ToString("N") + ".do");
        File.WriteAllBytes(path, new byte[35 * 16 * 256]);
        return path;
    }

    private sealed class MotherboardHost : IMotherboardDevice
    {
        public string Name => "Test motherboard storage";

        public string DeviceType => "test-motherboard-storage";

        public PeripheralKind Kind => PeripheralKind.Motherboard;

        public void Initialize(IEventContext context)
        {
        }

        public void Reset()
        {
        }

        public void RegisterHandlers(IOPageDispatcher dispatcher)
        {
        }
    }
}