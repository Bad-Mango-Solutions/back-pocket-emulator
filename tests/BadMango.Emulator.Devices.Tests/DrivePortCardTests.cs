// <copyright file="DrivePortCardTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Text.Json;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Configuration;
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
}