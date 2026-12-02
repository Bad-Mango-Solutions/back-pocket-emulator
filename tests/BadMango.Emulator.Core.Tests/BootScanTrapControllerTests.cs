// <copyright file="BootScanTrapControllerTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Tests;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Emulation.Cpu;
using BadMango.Emulator.Storage.Media;

/// <summary>
/// Coverage for scan-initiated boot policy at the monitor SLOOP trap.
/// </summary>
[TestFixture]
public sealed class BootScanTrapControllerTests
{
    private const byte MarkerSlot5 = 0x51;
    private const byte MarkerSlot6 = 0x61;
    private const byte MarkerSlot7 = 0x71;

    /// <summary>
    /// Default scan policy skips an empty Disk II slot and boots a block card.
    /// </summary>
    [Test]
    public void ScanBoot_DefaultSkipEmpty_BootsBlockCard()
    {
        string romPath = CreateRomImage();
        try
        {
            using IMachine machine = BuildMachine(
                romPath,
                skipEmptyDrives: true,
                order: null,
                (6, "disk-ii-compatible", new DiskBootCard(hasMedia: false, loop: true, MarkerSlot6)),
                (5, "smartport", new BlockBootCard(hasMedia: true, VolumeKind.HardDisk, MarkerSlot5)));

            StepUntilStop(machine, 256);

            Assert.Multiple(() =>
            {
                Assert.That(machine.Cpu.Peek8(0x0240), Is.EqualTo(MarkerSlot5));
                Assert.That(machine.Cpu.GetPC(), Is.EqualTo(0xC506u));
            });
        }
        finally
        {
            File.Delete(romPath);
        }
    }

    /// <summary>
    /// Turning skip-empty off leaves authentic behavior: scan does not advance to the block card.
    /// </summary>
    [Test]
    public void ScanBoot_SkipEmptyOff_StaysInDiskRom()
    {
        string romPath = CreateRomImage();
        try
        {
            using IMachine machine = BuildMachine(
                romPath,
                skipEmptyDrives: false,
                order: null,
                (6, "disk-ii-compatible", new DiskBootCard(hasMedia: false, loop: true, MarkerSlot6)),
                (5, "smartport", new BlockBootCard(hasMedia: true, VolumeKind.HardDisk, MarkerSlot5)));

            Step(machine, 32);

            Assert.Multiple(() =>
            {
                Assert.That(machine.Cpu.Peek8(0x0240), Is.Not.EqualTo(MarkerSlot5));
                Assert.That(machine.Cpu.Halted, Is.False);
            });
        }
        finally
        {
            File.Delete(romPath);
        }
    }

    /// <summary>
    /// A custom order can boot slot 5 before slot 6.
    /// </summary>
    [Test]
    public void ScanBoot_CustomOrder_BootsConfiguredSlotFirst()
    {
        string romPath = CreateRomImage();
        try
        {
            using IMachine machine = BuildMachine(
                romPath,
                skipEmptyDrives: true,
                order: ["5:1", "6"],
                (6, "disk-ii-compatible", new DiskBootCard(hasMedia: true, loop: true, MarkerSlot6)),
                (5, "smartport", new BlockBootCard(hasMedia: true, VolumeKind.HardDisk, MarkerSlot5)));

            StepUntilStop(machine, 256);

            Assert.Multiple(() =>
            {
                Assert.That(machine.Cpu.Peek8(0x0240), Is.EqualTo(MarkerSlot5));
                Assert.That(machine.Cpu.GetPC(), Is.EqualTo(0xC506u));
            });
        }
        finally
        {
            File.Delete(romPath);
        }
    }

    /// <summary>
    /// Direct slot entry bypasses scan policy and does not invoke scan redirection.
    /// </summary>
    [Test]
    public void DirectSlotEntry_StillEntersDiskRom()
    {
        string romPath = CreateRomImage();
        try
        {
            using IMachine machine = BuildMachine(
                romPath,
                skipEmptyDrives: true,
                order: null,
                (6, "disk-ii-compatible", new DiskBootCard(hasMedia: false, loop: true, MarkerSlot6)),
                (5, "smartport", new BlockBootCard(hasMedia: true, VolumeKind.HardDisk, MarkerSlot5)));

            machine.Cpu.SetPC(0xC600);
            Step(machine, 8);

            Assert.That(machine.Cpu.Peek8(0x0240), Is.Not.EqualTo(MarkerSlot5));
        }
        finally
        {
            File.Delete(romPath);
        }
    }

    /// <summary>
    /// Default precedence is 5.25 then 3.5 then fixed units.
    /// </summary>
    [Test]
    public void ScanBoot_DefaultPrecedence_PrefersFloppy525ThenFloppy35ThenFixed()
    {
        string romPath = CreateRomImage();
        try
        {
            using IMachine machine = BuildMachine(
                romPath,
                skipEmptyDrives: true,
                order: null,
                (6, "disk-ii-compatible", new DiskBootCard(hasMedia: true, loop: false, MarkerSlot6)),
                (5, "smartport", new BlockBootCard(hasMedia: true, VolumeKind.Floppy35, MarkerSlot5)),
                (7, "scsi", new BlockBootCard(hasMedia: true, VolumeKind.HardDisk, MarkerSlot7)));

            StepUntilStop(machine, 256);

            Assert.Multiple(() =>
            {
                Assert.That(machine.Cpu.Peek8(0x0240), Is.EqualTo(MarkerSlot6));
                Assert.That(machine.Cpu.GetPC(), Is.EqualTo(0xC606u));
            });
        }
        finally
        {
            File.Delete(romPath);
        }
    }

    private static IMachine BuildMachine(
        string romPath,
        bool skipEmptyDrives,
        IReadOnlyList<string>? order,
        params (int Slot, string Type, ISlotCard Card)[] cards)
    {
        var profile = new MachineProfile
        {
            Name = "boot-scan-test",
            Cpu = new CpuProfileSection { Type = "65C02", ClockSpeed = 1_000_000 },
            AddressSpace = 16,
            Memory = new MemoryProfileSection
            {
                RomImages =
                [
                    new RomImageProfile
                    {
                        Name = "sloop-rom",
                        Source = romPath,
                        Size = "0x1000",
                        Required = true,
                    },
                ],
                Physical =
                [
                    new PhysicalMemoryProfile { Name = "main-ram", Size = "0xC000", Fill = "0x00" },
                    new PhysicalMemoryProfile { Name = "high-ram", Size = "0x2000", Fill = "0x00" },
                    new PhysicalMemoryProfile
                    {
                        Name = "sloop-rom",
                        Size = "0x1000",
                        Sources =
                        [
                            new()
                            {
                                Type = "rom-image",
                                Name = "sloop-rom",
                                RomImage = "sloop-rom",
                                Offset = "0x0000",
                            },
                        ],
                    },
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
                        Name = "io-page",
                        Type = "composite",
                        Start = "0xC000",
                        Size = "0x1000",
                        Permissions = "rw",
                        Handler = "composite-io",
                    },
                    new MemoryRegionProfile
                    {
                        Name = "high-ram",
                        Type = "ram",
                        Start = "0xD000",
                        Size = "0x2000",
                        Permissions = "rwx",
                        Source = "high-ram",
                        SourceOffset = "0x0000",
                    },
                    new MemoryRegionProfile
                    {
                        Name = "sloop-rom",
                        Type = "rom",
                        Start = "0xF000",
                        Size = "0x1000",
                        Permissions = "rx",
                        Source = "sloop-rom",
                        SourceOffset = "0x0000",
                    },
                ],
            },
            Devices = new DevicesProfile
            {
                Slots = new SlotSystemProfile
                {
                    Enabled = true,
                    Cards = cards.Select(static card => new SlotCardProfile
                    {
                        Slot = card.Slot,
                        Type = card.Type,
                    }).ToList(),
                },
            },
            Boot = new BootProfile
            {
                SkipEmptyDrives = skipEmptyDrives,
                Order = order?.ToList(),
            },
        };

        var builder = new MachineBuilder()
            .RegisterCompositeIOHandler()
            .WithCpuFactory(static context => new Cpu65C02(context));

        foreach ((_, string type, ISlotCard card) in cards)
        {
            ISlotCard registeredCard = card;
            builder.RegisterSlotCardFactory(type, (_, _) => registeredCard);
        }

        builder.FromProfile(profile);

        IMachine machine = builder.Build();
        machine.PowerOnAsync().GetAwaiter().GetResult();
        machine.Reset();
        return machine;
    }

    private static string CreateRomImage()
    {
        var rom = new byte[0x1000];
        Write(rom, 0x0000, 0xA9, 0x00, 0x85, 0x00, 0xA9, 0xC8, 0x85, 0x01, 0x4C, 0xBA, 0xFA);
        Write(rom, 0x0ABA, 0xA0, 0x05, 0xC6, 0x01, 0xA5, 0x01, 0xC9, 0xC0, 0xF0, 0x08, 0xB1, 0x00, 0xC9, 0x03, 0xD0, 0xF0, 0x6C, 0x00, 0x00, 0xDB);
        rom[0x0FFC] = 0x00;
        rom[0x0FFD] = 0xF0;
        string path = Path.Join(Path.GetTempPath(), $"boot-scan-rom-{Guid.NewGuid():N}.bin");
        File.WriteAllBytes(path, rom);
        return path;
    }

    private static void Write(byte[] rom, int offset, params byte[] bytes)
    {
        bytes.CopyTo(rom, offset);
    }

    private static void Step(IMachine machine, int count)
    {
        for (int i = 0; i < count; i++)
        {
            machine.Step();
        }
    }

    private static void StepUntilStop(IMachine machine, int maxSteps)
    {
        for (int i = 0; i < maxSteps; i++)
        {
            machine.Step();
            if (machine.Cpu.Halted)
            {
                return;
            }
        }

        Assert.Fail("Machine did not halt within the step budget.");
    }

    private readonly record struct FakeBlockUnitSnapshot(bool HasMedia, VolumeKind Kind);

    private sealed class DiskBootCard : ISlotCard, IDiskController
    {
        private readonly bool hasMedia;
        private readonly bool loop;
        private readonly byte marker;
        private readonly byte[] rom = new byte[256];

        public DiskBootCard(bool hasMedia, bool loop, byte marker)
        {
            this.hasMedia = hasMedia;
            this.loop = loop;
            this.marker = marker;
        }

        public string Name => "Disk II";

        public string DeviceType => "disk-ii-compatible";

        public PeripheralKind Kind => PeripheralKind.SlotCard;

        public int SlotNumber { get; set; }

        public SlotIOHandlers? IOHandlers => null;

        public IBusTarget? ROMRegion => new MaskedSlotRom(this.rom);

        public IBusTarget? ExpansionROMRegion => null;

        public int DriveCount => 2;

        public void Initialize(IEventContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            byte page = (byte)(0xC0 | this.SlotNumber);
            Array.Fill(this.rom, (byte)0xEA);
            this.rom[0x01] = 0x20;
            this.rom[0x03] = 0x00;
            this.rom[0x05] = 0x03;
            this.rom[0x07] = 0x3C;
            if (this.loop)
            {
                this.rom[0x00] = 0x4C;
                this.rom[0x01] = 0x00;
                this.rom[0x02] = page;
                return;
            }

            this.rom[0x00] = 0xA9;
            this.rom[0x01] = this.marker;
            this.rom[0x02] = 0x8D;
            this.rom[0x03] = 0x40;
            this.rom[0x04] = 0x02;
            this.rom[0x05] = 0xDB;
        }

        public void Reset()
        {
        }

        public void OnExpansionROMSelected()
        {
        }

        public void OnExpansionROMDeselected()
        {
        }

        public void Mount(int driveIndex, I525Media media, string? imagePath = null)
        {
            _ = driveIndex;
            _ = media;
            _ = imagePath;
            throw new NotSupportedException();
        }

        public bool Eject(int driveIndex)
        {
            _ = driveIndex;
            throw new NotSupportedException();
        }

        public void Flush(int driveIndex)
        {
            _ = driveIndex;
            throw new NotSupportedException();
        }

        public DriveSnapshot GetDriveSnapshot(int driveIndex)
        {
            _ = driveIndex;
            return new DriveSnapshot(
                Selected: true,
                MotorOn: true,
                PhaseLatch: 0,
                QuarterTrack: 0,
                WriteProtect: false,
                HasMedia: this.hasMedia,
                MountedImagePath: null);
        }

        public I525Media? GetMedia(int driveIndex)
        {
            _ = driveIndex;
            return null;
        }

        public DiskActivitySnapshot GetActivitySnapshot() => new(
            dataReadCount: 0,
            freshByteCount: 0,
            settleSuppressedReadCount: 0,
            staleByteCount: 0,
            dataWriteCount: 0,
            phasePulseCount: 0,
            phaseNoOpCount: 0,
            trackChangeCount: 0,
            motorOnCount: 0,
            motorOffCount: 0,
            driveSelectCount: 0,
            cacheLoadCount: 0,
            cacheFlushCount: 0,
            motorOffPending: false,
            drives: []);
    }

    private sealed class BlockBootCard : ISlotCard
    {
        private readonly bool hasMedia;
        private readonly VolumeKind kind;
        private readonly byte marker;
        private readonly byte[] rom;

        public BlockBootCard(bool hasMedia, VolumeKind kind, byte marker)
        {
            this.hasMedia = hasMedia;
            this.kind = kind;
            this.marker = marker;
            this.rom = new byte[256];
            Array.Fill(this.rom, (byte)0xEA);
            this.rom[0x00] = 0xA9;
            this.rom[0x01] = marker;
            this.rom[0x02] = 0x8D;
            this.rom[0x03] = 0x40;
            this.rom[0x04] = 0x02;
            this.rom[0x05] = 0xDB;
        }

        public string Name => "Block Card";

        public string DeviceType => "smartport";

        public PeripheralKind Kind => PeripheralKind.SlotCard;

        public int SlotNumber { get; set; }

        public SlotIOHandlers? IOHandlers => null;

        public IBusTarget? ROMRegion => new MaskedSlotRom(this.rom);

        public IBusTarget? ExpansionROMRegion => null;

        public int UnitCount => 2;

        public FakeBlockUnitSnapshot GetUnit(int unitIndex)
        {
            _ = unitIndex;
            return new FakeBlockUnitSnapshot(this.hasMedia, this.kind);
        }

        public void Initialize(IEventContext context) => ArgumentNullException.ThrowIfNull(context);

        public void Reset()
        {
        }

        public void OnExpansionROMSelected()
        {
        }

        public void OnExpansionROMDeselected()
        {
        }
    }

    private sealed class MaskedSlotRom : IBusTarget
    {
        private readonly byte[] bytes;

        public MaskedSlotRom(byte[] bytes) => this.bytes = bytes;

        public TargetCaps Capabilities => TargetCaps.SupportsPeek;

        public byte Read8(Addr offset, in BusAccess access)
        {
            _ = access;
            return this.bytes[offset & 0xFF];
        }

        public void Write8(Addr offset, byte value, in BusAccess access)
        {
            _ = offset;
            _ = value;
            _ = access;
        }
    }
}