// <copyright file="DrivePortCardTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Text.Json;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Cpu;
using BadMango.Emulator.Core.Interfaces.Cpu;
using BadMango.Emulator.Emulation.Cpu;

using Serilog;

/// <summary>
/// Machine-level tests for <see cref="DrivePortCard"/>.
/// </summary>
[TestFixture]
public sealed class DrivePortCardTests
{
    private const ushort Program = 0x0300;
    private const ushort BlockBuffer = 0x2000;
    private const ushort ParameterList = 0x0400;

    /// <summary>
    /// Verifies the default DrivePort ROM publishes the clean-room block-device entries and metadata.
    /// </summary>
    [Test]
    public void FirmwareRom_DefaultLayout_PublishesEntriesIdsAndTrapSentinels()
    {
        using IMachine machine = Build(
            null,
            Card(7, """{ "drives": [ { "unit": 1, "kind": "floppy525" } ] }"""));
        DrivePortCard card = CardIn(machine, 7);
        ICpu cpu = machine.Cpu;

        Assert.Multiple(() =>
        {
            Assert.That(card.ROMRegion, Is.Not.Null);
            Assert.That(cpu.Read8(0xC701), Is.EqualTo(0x20));
            Assert.That(cpu.Read8(0xC703), Is.EqualTo(0x00));
            Assert.That(cpu.Read8(0xC705), Is.EqualTo(0x03));
            Assert.That(cpu.Read8(0xC707), Is.EqualTo(0x00));
            Assert.That(cpu.Read8(0xC708), Is.EqualTo(0x4C));
            Assert.That(cpu.Read8(0xC709), Is.EqualTo(0x10));
            Assert.That(cpu.Read8(0xC70A), Is.EqualTo(0xC7));
            Assert.That(cpu.Read8(0xC780), Is.EqualTo(0xDB));
            Assert.That(cpu.Read8(0xC783), Is.EqualTo(0xDB));
            Assert.That(cpu.Read8(0xC7FB), Is.EqualTo(0x80));
            Assert.That(cpu.Read8(0xC7FE), Is.EqualTo(0x0F));
            Assert.That(cpu.Read8(0xC7FF), Is.EqualTo(0x80));
        });
    }

    /// <summary>
    /// Verifies entering the empty card from <c>$Cn00</c> reaches the clean-room stub and halts.
    /// </summary>
    [Test]
    public void FirmwareEntry_EmptyCard_HaltsWithoutBootingForever()
    {
        using IMachine machine = Build(
            null,
            Card(7, """{ "drives": [ { "unit": 1, "kind": "floppy525" } ] }"""));
        Power(machine);
        ICpu cpu = machine.Cpu;

        cpu.SetPC(0xC700);
        RunUntilHalt(machine);

        Assert.Multiple(() =>
        {
            Assert.That(cpu.Halted, Is.True);
            Assert.That(cpu.HaltReason, Is.EqualTo(HaltState.Stp));
            Assert.That(cpu.GetPC(), Is.EqualTo(0xC73Fu));
            Assert.That(cpu.Read8(0xC73E), Is.EqualTo(0xDB));
        });
    }

    /// <summary>
    /// Verifies a profile-supplied P5A image replaces the whole clean-room slot page. The host
    /// traps stay registered, but guest software no longer sees ProDOS / SmartPort entries.
    /// </summary>
    [Test]
    public void FromProfile_ConfigRom_ReplacesSlotPageWithP5AImage()
    {
        string root = CreateTempRoot();
        try
        {
            WriteHdv(root, "disk.hdv", fill: 0x59, blocks: 2);
            var romBytes = new byte[DiskIIBootRom.RomSize];
            romBytes[0x00] = 0x4C;
            romBytes[0x01] = 0xA5;
            romBytes[0x80] = 0xEA;
            romBytes[0x83] = 0xEA;
            string romPath = Path.Join(root, "synthetic-p5a.rom");
            File.WriteAllBytes(romPath, romBytes);
            SlotCardProfile card = Card(
                7,
                """{ "rom": "driveport-p5a", "drives": [ { "unit": 1, "image": "disk.hdv" } ] }""");
            using IMachine machine = BuildWithRom(root, card, romPath);
            Power(machine);
            ICpu cpu = machine.Cpu;
            ITrapRegistry traps = machine.GetComponent<ITrapRegistry>()!;

            Assert.Multiple(() =>
            {
                Assert.That(cpu.Read8(0xC700), Is.EqualTo(romBytes[0x00]));
                Assert.That(cpu.Read8(0xC701), Is.EqualTo(romBytes[0x01]));
                Assert.That(cpu.Read8(0xC780), Is.EqualTo(romBytes[0x80]));
                Assert.That(cpu.Read8(0xC783), Is.EqualTo(romBytes[0x83]));
                Assert.That(traps.HasTrap(0xC780), Is.True);
                Assert.That(traps.HasTrap(0xC783), Is.True);
            });

            // A synthetic direct JSR $C780 still hits the registered host trap. Real guest
            // software would not make this call, because the P5A page publishes no ProDOS entry.
            PlantProdosRead(cpu, slot: 7, buffer: BlockBuffer, block: 0);
            RunPlantedCall(machine);
            Assert.Multiple(() =>
            {
                Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.Ok));
                Assert.That(cpu.Read8(BlockBuffer), Is.EqualTo(0x59));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies the optional real P5A provisioning path when the user explicitly supplies one.
    /// </summary>
    [Test]
    [Explicit("Requires a user-supplied 256-byte Disk II P5A image.")]
    public void FromProfile_ConfigRom_UserSuppliedP5A_IsInstalled()
    {
        string romPath = Environment.GetEnvironmentVariable("DRIVEPORT_P5A_ROM") ?? string.Empty;
        Assume.That(romPath, Is.Not.Empty, "Set DRIVEPORT_P5A_ROM to a user-supplied 256-byte P5A image.");
        Assume.That(File.Exists(romPath), Is.True, "DRIVEPORT_P5A_ROM does not name an existing file.");
        Assert.That(new FileInfo(romPath).Length, Is.EqualTo(DiskIIBootRom.RomSize));

        string root = CreateTempRoot();
        try
        {
            using IMachine machine = BuildWithRom(
                root,
                Card(7, """{ "rom": "driveport-p5a" }"""),
                Path.GetFullPath(romPath));
            byte[] expected = File.ReadAllBytes(romPath);

            Assert.Multiple(() =>
            {
                Assert.That(machine.Cpu.Read8(0xC700), Is.EqualTo(expected[0x00]));
                Assert.That(machine.Cpu.Read8(0xC780), Is.EqualTo(expected[0x80]));
                Assert.That(machine.Cpu.Read8(0xC783), Is.EqualTo(expected[0x83]));
                Assert.That(machine.Cpu.Read8(0xC7FF), Is.EqualTo(expected[0xFF]));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies direct boot-ROM loading preserves its 256-byte contract.
    /// </summary>
    [Test]
    public void LoadBootRom_RejectsNullAndWrongSize()
    {
        using IMachine machine = Build(null, Card(7, """{}"""));
        DrivePortCard card = CardIn(machine, 7);

        Assert.Multiple(() =>
        {
            Assert.Throws<ArgumentNullException>(() => card.LoadBootRom(null!));
            Assert.Throws<ArgumentException>(() => card.LoadBootRom(new byte[DiskIIBootRom.RomSize - 1]));
            Assert.Throws<ArgumentException>(() => card.LoadBootRom(new byte[DiskIIBootRom.RomSize + 1]));
        });
    }

    /// <summary>
    /// Verifies SmartPort STATUS and DIB route only non-floppy525 units in profile order.
    /// </summary>
    /// <param name="config">The driveport card configuration JSON.</param>
    /// <param name="expectedProfileUnits">Expected profile unit ids mapped to SmartPort units 1..N.</param>
    /// <param name="expectedDeviceTypes">Expected DIB device type bytes for SmartPort units 1..N.</param>
    [TestCase(
        """
        {
          "drives": [
            { "unit": 1, "kind": "floppy525" },
            { "unit": 4, "image": "disk.hdv" },
            { "unit": 6, "kind": "ram", "backing": "ram", "blocks": 2 }
          ]
        }
        """,
        new[] { 4, 6 },
        new[] { 0x02, 0x00 })]
    [TestCase(
        """
        {
          "drives": [
            { "unit": 1, "image": "disk.hdv" },
            { "unit": 2, "kind": "floppy525" },
            { "unit": 3, "kind": "floppy35" }
          ]
        }
        """,
        new[] { 1, 3 },
        new[] { 0x02, 0x01 })]
    [TestCase(
        """
        {
          "drives": [
            { "unit": 1, "kind": "ram", "backing": "ram", "blocks": 2 },
            { "unit": 2, "image": "disk.hdv" },
            { "unit": 8, "kind": "floppy525" }
          ]
        }
        """,
        new[] { 1, 2 },
        new[] { 0x00, 0x02 })]
    [TestCase(
        """
        {
          "drives": [
            { "unit": 2, "image": "disk.hdv" },
            { "unit": 5, "kind": "floppy35" }
          ]
        }
        """,
        new[] { 2, 5 },
        new[] { 0x02, 0x01 })]
    public void SmartPortStatusAndDib_OmitFloppy525Units(string config, int[] expectedProfileUnits, int[] expectedDeviceTypes)
    {
        string root = CreateTempRoot();
        try
        {
            WriteHdv(root, "disk.hdv", fill: 0x41, blocks: 2);
            using IMachine machine = Build(root, Card(7, config));
            Power(machine);
            ICpu cpu = machine.Cpu;
            DrivePortCard card = CardIn(machine, 7);

            PlantStandardStatus(cpu, unit: 0, buffer: BlockBuffer, statusCode: 0x00);
            RunPlantedCall(machine);
            Assert.That(cpu.Read8(BlockBuffer), Is.EqualTo(expectedProfileUnits.Length));

            for (int index = 0; index < expectedProfileUnits.Length; index++)
            {
                byte smartPortUnit = (byte)(index + 1);
                PlantStandardStatus(cpu, unit: smartPortUnit, buffer: BlockBuffer, statusCode: 0x03);
                RunPlantedCall(machine);
                Assert.Multiple(() =>
                {
                    Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.Ok));
                    Assert.That(cpu.Read8((ushort)(BlockBuffer + 21)), Is.EqualTo(expectedDeviceTypes[index]));
                    Assert.That(card.TryGetProfileUnitForSmartPortUnit(smartPortUnit, out int profileUnit), Is.True);
                    Assert.That(profileUnit, Is.EqualTo(expectedProfileUnits[index]));
                });
            }

            PlantStandardStatus(cpu, unit: (byte)(expectedProfileUnits.Length + 1), buffer: BlockBuffer, statusCode: 0x00);
            RunPlantedCall(machine);
            Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.NoDevice));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies DrivePort unit-0 STATUS returns the full host status list and transferred-byte count.
    /// </summary>
    [Test]
    public void SmartPortStatus_UnitZero_ReturnsHostStatusListAndByteCount()
    {
        string root = CreateTempRoot();
        try
        {
            WriteHdv(root, "disk.hdv", fill: 0x41, blocks: 2);
            using IMachine machine = Build(
                root,
                Card(7, """
                {
                  "drives": [
                    { "unit": 1, "image": "disk.hdv" },
                    { "unit": 3, "kind": "floppy35" }
                  ]
                }
                """));
            Power(machine);
            ICpu cpu = machine.Cpu;
            FillGuest(cpu, BlockBuffer, 10, 0xA5);

            PlantStandardStatus(cpu, unit: 0, buffer: BlockBuffer, statusCode: 0x00);
            RunPlantedCall(machine);

            Assert.Multiple(() =>
            {
                Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.Ok));
                Assert.That(cpu.Registers.X.GetByte(), Is.EqualTo(8));
                Assert.That(cpu.Registers.Y.GetByte(), Is.EqualTo(0));
                Assert.That(ReadGuest(cpu, BlockBuffer, 8), Is.EqualTo(new byte[] { 2, 0x40, 0x00, 0x00, 0x00, 0x10, 0x00, 0x00 }));
                Assert.That(ReadGuest(cpu, (ushort)(BlockBuffer + 8), 2), Is.EqualTo(new byte[] { 0xA5, 0xA5 }));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies hard disks reject guest soft-eject and out-of-range SmartPort units fail.
    /// </summary>
    [Test]
    public void SmartPortRouting_HardDiskEjectRejected_AndFloppyProfileIdFails()
    {
        string root = CreateTempRoot();
        try
        {
            WriteHdv(root, "disk.hdv", fill: 0x57, blocks: 2);
            using IMachine machine = Build(
                root,
                Card(7, """
                {
                  "drives": [
                    { "unit": 2, "kind": "floppy525" },
                    { "unit": 7, "image": "disk.hdv" }
                  ]
                }
                """));
            Power(machine);
            ICpu cpu = machine.Cpu;
            DrivePortCard card = CardIn(machine, 7);

            PlantExtendedInline(cpu, SmartPortCommand.ExtendedControl);
            WriteExtendedControlList(cpu, unit: 1, controlCode: 0x04);
            RunPlantedCall(machine);
            Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.BadCommand));
            Assert.That(card.GetUnit(0).HasMedia, Is.True);

            PlantStandardStatus(cpu, unit: 2, buffer: BlockBuffer, statusCode: 0x00);
            RunPlantedCall(machine);
            Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.NoDevice));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies $C0nX IWM access selects only floppy525 drives and block media remains on SmartPort units.
    /// </summary>
    [Test]
    public void IwmIo_UsesOnlyFloppy525Drives()
    {
        string root = CreateTempRoot();
        try
        {
            WriteHdv(root, "disk.hdv", fill: 0x6C, blocks: 2);
            using IMachine machine = Build(
                root,
                Card(7, """
                {
                  "drives": [
                    { "unit": 1, "kind": "floppy525" },
                    { "unit": 3, "image": "disk.hdv" },
                    { "unit": 4, "kind": "floppy525" }
                  ]
                }
                """));
            Power(machine);
            ICpu cpu = machine.Cpu;
            DrivePortCard card = CardIn(machine, 7);

            Assert.Multiple(() =>
            {
                Assert.That(card.FloppyDriveCount, Is.EqualTo(2));
                Assert.That(card.GetFloppyMedia(0), Is.Null);
                Assert.That(card.GetFloppyMedia(1), Is.Null);
                Assert.That(card.GetMedia(0), Is.Not.Null);
                Assert.That(card.TryGetSmartPortUnitForProfileUnit(1, out _), Is.False);
                Assert.That(card.TryGetSmartPortUnitForProfileUnit(3, out int smartPortUnit), Is.True);
                Assert.That(smartPortUnit, Is.EqualTo(1));
            });

            cpu.Write8(0xC0F9, 0x00);
            cpu.Write8(0xC0FB, 0x00);
            Assert.That(card.SelectedFloppyDriveIndex, Is.EqualTo(1));

            cpu.Write8(0xC0FA, 0x00);
            Assert.That(card.SelectedFloppyDriveIndex, Is.EqualTo(0));

            PlantProdosRead(cpu, slot: 7, buffer: BlockBuffer, block: 0);
            RunPlantedCall(machine);
            Assert.Multiple(() =>
            {
                Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.Ok));
                Assert.That(cpu.Read8(BlockBuffer), Is.EqualTo(0x6C));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static DrivePortCard CardIn(IMachine machine, int slot)
        => (DrivePortCard)machine.GetComponent<ISlotManager>()!.GetCard(slot)!;

    private static void RunPlantedCall(IMachine machine)
    {
        machine.Cpu.SetPC(Program);
        machine.Step();
        machine.Step();
    }

    private static void PlantProdosRead(ICpu cpu, int slot, ushort buffer, ushort block)
    {
        cpu.Poke8(0x42, SmartPortCommand.Read);
        cpu.Poke8(0x43, (byte)(slot << 4));
        cpu.Poke8(0x44, (byte)buffer);
        cpu.Poke8(0x45, (byte)(buffer >> 8));
        cpu.Poke8(0x46, (byte)(block & 0xFF));
        cpu.Poke8(0x47, (byte)(block >> 8));
        cpu.Poke8(Program, 0x20);
        cpu.Poke8(Program + 1, 0x80);
        cpu.Poke8(Program + 2, (byte)(0xC0 | slot));
    }

    private static void PlantExtendedInline(ICpu cpu, byte command)
    {
        cpu.Poke8(Program, 0x20);
        cpu.Poke8(Program + 1, 0x83);
        cpu.Poke8(Program + 2, 0xC7);
        cpu.Poke8(Program + 3, command);
        cpu.Poke8(Program + 4, (byte)(ParameterList & 0xFF));
        cpu.Poke8(Program + 5, (byte)(ParameterList >> 8));
        cpu.Poke8(Program + 6, 0);
        cpu.Poke8(Program + 7, 0);
    }

    private static void PlantStandardStatus(ICpu cpu, byte unit, ushort buffer, byte statusCode)
    {
        cpu.Poke8(Program, 0x20);
        cpu.Poke8(Program + 1, 0x83);
        cpu.Poke8(Program + 2, 0xC7);
        cpu.Poke8(Program + 3, SmartPortCommand.Status);
        cpu.Poke8(Program + 4, (byte)(ParameterList & 0xFF));
        cpu.Poke8(Program + 5, (byte)(ParameterList >> 8));
        cpu.Poke8(ParameterList, 3);
        cpu.Poke8(ParameterList + 1, unit);
        cpu.Poke8(ParameterList + 2, (byte)buffer);
        cpu.Poke8(ParameterList + 3, (byte)(buffer >> 8));
        cpu.Poke8(ParameterList + 4, statusCode);
    }

    private static void FillGuest(ICpu cpu, ushort address, int length, byte value)
    {
        for (int index = 0; index < length; index++)
        {
            cpu.Poke8((ushort)(address + index), value);
        }
    }

    private static byte[] ReadGuest(ICpu cpu, ushort address, int length)
    {
        var bytes = new byte[length];
        for (int index = 0; index < length; index++)
        {
            bytes[index] = cpu.Peek8((ushort)(address + index));
        }

        return bytes;
    }

    private static void WriteExtendedControlList(ICpu cpu, byte unit, byte controlCode)
    {
        cpu.Poke8(ParameterList, 3);
        cpu.Poke8(ParameterList + 1, unit);
        cpu.Poke8(ParameterList + 2, 0x00);
        cpu.Poke8(ParameterList + 3, 0x00);
        cpu.Poke8(ParameterList + 4, 0x00);
        cpu.Poke8(ParameterList + 5, 0x00);
        cpu.Poke8(ParameterList + 6, controlCode);
    }

    private static void Power(IMachine machine)
    {
        if (machine.State == MachineState.Off)
        {
            machine.PowerOnAsync().GetAwaiter().GetResult();
        }
    }

    private static IMachine Build(string? directory, params SlotCardProfile[] cards)
        => Build(directory, logger: null, cards);

    private static IMachine Build(string? directory, ILogger? logger, params SlotCardProfile[] cards)
    {
        MachineBuilder builder = new MachineBuilder()
            .WithCpuFactory(context => new Cpu65C02(context))
            .RegisterCompositeIOHandler()
            .RegisterStandardDeviceFactories();

        if (logger is not null)
        {
            builder.RegisterSlotCardFactory(
                "driveport",
                (_, cardConfig) => DrivePortCard.FromProfileConfig(cardConfig, logger));
        }

        return builder.FromProfile(Profile(cards), Resolver(directory)).Build();
    }

    private static IMachine BuildWithRom(string root, SlotCardProfile card, string romPath)
    {
        MachineProfile profile = Profile([card]);
        profile.Memory.RomImages =
        [
            new RomImageProfile
            {
                Name = "driveport-p5a",
                Source = romPath,
                Size = "0x100",
            },
        ];

        return new MachineBuilder()
            .WithCpuFactory(context => new Cpu65C02(context))
            .RegisterCompositeIOHandler()
            .RegisterStandardDeviceFactories()
            .FromProfile(profile, Resolver(root))
            .Build();
    }

    private static MachineProfile Profile(SlotCardProfile[] cards)
        => new()
        {
            Name = "driveport-card",
            DisplayName = "DrivePort card",
            Cpu = new CpuProfileSection { Type = "65C02", ClockSpeed = 1_000_000 },
            AddressSpace = 16,
            Memory = new MemoryProfileSection
            {
                Physical =
                [
                    new PhysicalMemoryProfile { Name = "main-ram", Size = "0xC000", Fill = "0x00" },
                    new PhysicalMemoryProfile { Name = "high-ram", Size = "0x3000", Fill = "0x00" },
                ],
                Regions =
                [
                    new MemoryRegionProfile
                    {
                        Name = "main-ram",
                        Type = "ram",
                        Start = "0x0000",
                        Size = "0xC000",
                        Permissions = "rwx",
                        Source = "main-ram",
                        SourceOffset = "0x0000",
                    },
                    new MemoryRegionProfile
                    {
                        Name = "io",
                        Type = "composite",
                        Start = "0xC000",
                        Size = "0x1000",
                        Permissions = "rwx",
                        Handler = "composite-io",
                    },
                    new MemoryRegionProfile
                    {
                        Name = "high-ram",
                        Type = "ram",
                        Start = "0xD000",
                        Size = "0x3000",
                        Permissions = "rwx",
                        Source = "high-ram",
                        SourceOffset = "0x0000",
                    },
                ],
            },
            Devices = new DevicesProfile
            {
                Slots = new SlotSystemProfile { Enabled = true, Cards = [.. cards] },
            },
        };

    private static ProfilePathResolver? Resolver(string? directory)
        => directory is null ? null : new ProfilePathResolver(null, Path.Join(directory, "profile.json"));

    private static SlotCardProfile Card(int slot, string configJson)
    {
        using JsonDocument document = JsonDocument.Parse(configJson);
        return new SlotCardProfile
        {
            Slot = slot,
            Type = "driveport",
            Config = document.RootElement.Clone(),
        };
    }

    private static string WriteHdv(string root, string name, byte fill, int blocks)
    {
        string path = Path.Join(root, name);
        var data = new byte[blocks * 512];
        for (int index = 0; index < data.Length; index++)
        {
            data[index] = fill;
        }

        File.WriteAllBytes(path, data);
        return path;
    }

    private static string CreateTempRoot()
    {
        string root = Path.Join(Path.GetTempPath(), "bms-driveport-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static void RunUntilHalt(IMachine machine)
    {
        ICpu cpu = machine.Cpu;
        for (int step = 0; step < 4096 && !cpu.Halted; step++)
        {
            machine.Step();
        }

        Assert.That(cpu.Halted, Is.True, "Expected the firmware to halt within 4096 steps.");
    }
}