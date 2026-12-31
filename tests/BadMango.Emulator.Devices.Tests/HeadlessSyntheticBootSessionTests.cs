// <copyright file="HeadlessSyntheticBootSessionTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Text.Json;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Cpu;
using BadMango.Emulator.Debug.Abstractions;
using BadMango.Emulator.Debug.Infrastructure;
using BadMango.Emulator.Debug.Infrastructure.Commands;
using BadMango.Emulator.Emulation.Cpu;
using BadMango.Emulator.Storage;
using BadMango.Emulator.Storage.Formats;
using BadMango.Emulator.Storage.Gcr;
using BadMango.Emulator.Storage.Media;

using Serilog;
using Serilog.Core;

/// <summary>
/// Headless regression coverage for synthetic disk boots driven through the debug session contracts.
/// </summary>
[TestFixture]
public sealed class HeadlessSyntheticBootSessionTests
{
    private const int GuestNibbleCount = 512;

    /// <summary>An address in the interrupt-vector page that the guest nibble reader never executes.</summary>
    private const uint NeverReachedAddress = 0xFFFF;

    /// <summary>Length of a 5.25" GCR address field, prologue through epilogue.</summary>
    private const int AddressFieldLength = 14;

    /// <summary>Bytes compared from the start of a data field: the prologue plus encoded data.</summary>
    private const int DataFieldSampleLength = 16;

    private static readonly byte[] AddressFieldPrologue =
        [GcrEncoder.AddressPrologue1, GcrEncoder.AddressPrologue2, GcrEncoder.AddressPrologue3];

    private static readonly byte[] DataFieldPrologue =
        [GcrEncoder.AddressPrologue1, GcrEncoder.AddressPrologue2, GcrEncoder.DataPrologue3];

    private static readonly byte[] AddressFieldEpilogue =
        [GcrEncoder.EpiloguePrologue1, GcrEncoder.EpiloguePrologue2, GcrEncoder.EpiloguePrologue3];

    private static readonly byte[] DiskIIReaderProgram =
    [
        0xA2, 0x60,       // LDX #$60
        0xBD, 0x89, 0xC0, // LDA $C089,X (slot-6 motor on)
        0xA0, 0x00,       // LDY #$00
        0xBD, 0x8C, 0xC0, // LDA $C08C,X; wait for byte-ready
        0x10, 0xFB,       // BPL $0307
        0x91, 0x20,       // STA ($20),Y
        0xC8,             // INY
        0xD0, 0xF6,       // BNE $0307
        0xE6, 0x21,       // INC $21
        0xA5, 0x21,       // LDA $21
        0xC9, 0x06,       // CMP #$06
        0xD0, 0xEE,       // BNE $0307
        0xDB,             // STP
    ];

    /// <summary>Boots a profile-mounted SmartPort hard disk through a headless session.</summary>
    [Test]
    public void SmartPortHardDisk_ProfileMount_BootsThroughSession()
    {
        AssertBlockBoot(
            cardType: "smartport",
            slot: 7,
            driveJson: """{ "unit": 1, "kind": "harddisk", "image": "boot.hdv" }""",
            imageName: "boot.hdv",
            blockCount: 2,
            kind: "hardDisk",
            marker: 0x47);
    }

    /// <summary>Boots a profile-mounted SCSI hard disk through a headless session.</summary>
    [Test]
    public void ScsiHardDisk_ProfileMount_BootsThroughSession()
    {
        AssertBlockBoot(
            cardType: "scsi",
            slot: 5,
            driveJson: """{ "unit": 1, "kind": "harddisk", "image": "boot.hdv" }""",
            imageName: "boot.hdv",
            blockCount: 2,
            kind: "hardDisk",
            marker: 0x58);
    }

    /// <summary>Boots a host-backed RAM volume on each block controller through a headless session.</summary>
    /// <param name="cardType">The block-controller profile type.</param>
    [TestCase("smartport")]
    [TestCase("scsi")]
    public void RamVolume_ProfileMount_BootsThroughSession(string cardType)
    {
        AssertBlockBoot(
            cardType,
            slot: 6,
            driveJson: """{ "unit": 1, "kind": "ram", "backing": "ram", "image": "boot.po" }""",
            imageName: "boot.po",
            blockCount: 2,
            kind: "ram",
            marker: 0x69);
    }

    /// <summary>Mounts and boots every supported Floppy35 size through the session API.</summary>
    /// <param name="blockCount">A supported Floppy35 block count.</param>
    [TestCaseSource(nameof(Floppy35BlockCounts))]
    public void Floppy35_SessionMount_BootsThroughSession(int blockCount)
    {
        string root = CreateTempRoot();
        try
        {
            const byte marker = 0x7A;
            const int slot = 5;
            string imagePath = SyntheticBootSupport.WriteSyntheticBootBlockImage(root, "boot.hdv", blockCount, marker);
            using Logger logger = new LoggerConfiguration().CreateLogger();
            using DebugContext context = CreateDiskSession();
            using IMachine machine = Build(
                root,
                Card(
                    slot,
                    "smartport",
                    """{ "drives": [ { "unit": 1, "kind": "floppy35" } ] }"""));
            context.AttachMachine(machine);
            var session = new MachineDebugSession(context, logger);
            session.MountDisk(slot, drive: 1, imagePath);
            Power(machine);

            AssertMounted(session, slot, "floppy35", blockCount);
            SyntheticBootSupport.AssertSyntheticBoot(machine, session, slot, marker);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>Boots every supported block-mode Floppy525 size through a headless session.</summary>
    /// <param name="blockCount">A supported block-mode Floppy525 block count.</param>
    [TestCaseSource(nameof(Floppy525BlockCounts))]
    public void Floppy525Block_ProfileMount_BootsThroughSession(int blockCount)
    {
        AssertBlockBoot(
            cardType: "smartport",
            slot: 4,
            driveJson: """{ "unit": 1, "kind": "floppy525", "image": "boot.po" }""",
            imageName: "boot.po",
            blockCount,
            kind: "floppy525",
            marker: 0x8B);
    }

    /// <summary>Boots a profile-mounted DrivePort hard disk through a headless session.</summary>
    [Test]
    public void DrivePortHardDisk_ProfileMount_BootsThroughSession()
    {
        AssertBlockBoot(
            cardType: "driveport",
            slot: 5,
            driveJson: """{ "unit": 1, "kind": "harddisk", "image": "boot.hdv" }""",
            imageName: "boot.hdv",
            blockCount: 2,
            kind: "hardDisk",
            marker: 0x5C);
    }

    /// <summary>Mounts and boots every supported Floppy35 size on DrivePort through the session API.</summary>
    /// <param name="blockCount">A supported Floppy35 block count.</param>
    [TestCaseSource(nameof(Floppy35BlockCounts))]
    public void DrivePortFloppy35_SessionMount_BootsThroughSession(int blockCount)
    {
        string root = CreateTempRoot();
        try
        {
            const byte marker = 0x6D;
            const int slot = 5;
            string imagePath = SyntheticBootSupport.WriteSyntheticBootBlockImage(root, "boot.po", blockCount, marker);
            using Logger logger = new LoggerConfiguration().CreateLogger();
            using DebugContext context = CreateDiskSession();
            using IMachine machine = Build(
                root,
                Card(
                    slot,
                    "driveport",
                    """{ "drives": [ { "unit": 1, "kind": "floppy35" } ] }"""));
            context.AttachMachine(machine);
            var session = new MachineDebugSession(context, logger);
            session.MountDisk(slot, drive: 1, imagePath);
            Power(machine);

            AssertMounted(session, slot, "floppy35", blockCount);
            SyntheticBootSupport.AssertSyntheticBoot(machine, session, slot, marker);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>Boots a 5.25" nibble disk on DrivePort through a headless session.</summary>
    [Test]
    public void DrivePortFloppy525Nibble_ProfileMount_BootsThroughSession()
    {
        string root = CreateTempRoot();
        try
        {
            const int slot = 5;
            const byte marker0 = 0x33;
            const byte marker1 = 0x77;
            SyntheticBootSupport.WriteSyntheticBootDsk(Path.Join(root, "boot.dsk"), marker0, marker1, slotPage: (byte)(0xC0 | slot));
            using Logger logger = new LoggerConfiguration().CreateLogger();
            using DebugContext context = CreateDiskSession();
            using IMachine machine = Build(
                root,
                Card(
                    slot,
                    "driveport",
                    """{ "drives": [ { "unit": 1, "kind": "floppy525", "mode": "nibble", "image": "boot.dsk" } ] }"""));
            context.AttachMachine(machine);
            var session = new MachineDebugSession(context, logger);
            Power(machine);

            DiskDriveSnapshot mounted = FindDrive(session.ListDisks(), slot, drive: 1);
            machine.Cpu.SetPC(0xC500);
            RunResult toEntry = session.RunUntil(
                new RunCondition(RunConditionKind.ProgramCounter, Address: SyntheticBootSupport.BootEntry),
                new RunBudget(MaxCycles: 1_000_000));
            RegisterSnapshot atEntry = session.GetRegisters();
            RunResult halted = session.RunUntil(
                new RunCondition(RunConditionKind.ProgramCounter, Address: NeverReachedAddress),
                new RunBudget(MaxCycles: 1_000_000));
            IReadOnlyList<byte> markers = session.ReadMemory(0x0240, 2).Data;

            Assert.Multiple(() =>
            {
                Assert.That(mounted.Kind, Is.EqualTo("floppy525"));
                Assert.That(mounted.HasMedia, Is.True);
                Assert.That(mounted.ActiveMode, Is.EqualTo(Floppy525Mode.Nibble));
                Assert.That(toEntry.StopReason, Is.EqualTo(StopReason.Breakpoint), "Nibble boot did not reach $0801.");
                Assert.That(atEntry.ProgramCounter, Is.EqualTo((ulong)SyntheticBootSupport.BootEntry));
                Assert.That(atEntry.XRegister, Is.EqualTo((ulong)(slot << 4)));
                Assert.That(halted.StopReason, Is.EqualTo(StopReason.Halted), "Nibble boot program did not stop the CPU.");
                Assert.That(halted.Message, Does.Contain(nameof(HaltState.Stp)), "Nibble boot program did not stop on STP.");
                Assert.That(markers[0], Is.EqualTo(marker0));
                Assert.That(markers[1], Is.EqualTo(marker1));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Mounts a synthetic 35-track Disk II image, then verifies a guest nibble-read loop sees
    /// the address field and encoded sector data.
    /// </summary>
    [Test]
    public void DiskII_SessionMount_GuestSeesAddressAndDataBytes()
    {
        string root = CreateTempRoot();
        try
        {
            const int slot = 6;
            const byte dataByte = 0xA5;
            string imagePath = Write35TrackImage(root, "boot.dsk", dataByte);
            using Logger logger = new LoggerConfiguration().CreateLogger();
            using DebugContext context = CreateDiskSession();
            using IMachine machine = Build(
                root,
                Card(slot, "disk-ii-compatible", null));
            context.AttachMachine(machine);
            var session = new MachineDebugSession(context, logger);
            session.MountDisk(slot, drive: 1, imagePath);
            Power(machine);

            DiskDriveSnapshot mounted = FindDrive(session.ListDisks(), slot, drive: 1);
            Assert.Multiple(() =>
            {
                Assert.That(mounted.Kind, Is.EqualTo("floppy525"));
                Assert.That(mounted.HasMedia, Is.True);
                Assert.That(mounted.BlockSize, Is.Null);
                Assert.That(mounted.BlockCount, Is.Null);
            });

            session.WriteMemory(0x0020, [0x00, 0x04]);
            session.WriteMemory(0x0300, DiskIIReaderProgram);
            machine.Cpu.SetPC(0x0300);
            RunResult reader = session.RunUntil(
                new RunCondition(RunConditionKind.ProgramCounter, Address: NeverReachedAddress),
                new RunBudget(MaxCycles: 2_000_000));

            IReadOnlyList<byte> guestNibbles = session.ReadMemory(0x0400, GuestNibbleCount).Data;
            Assert.Multiple(() =>
            {
                Assert.That(reader.StopReason, Is.EqualTo(StopReason.Halted), "Guest nibble reader did not finish.");
                Assert.That(reader.Message, Does.Contain(nameof(HaltState.Stp)), "Guest nibble reader did not stop on STP.");
            });

            // Search by prologue rather than by fixed track offsets, so the check does not depend
            // on where the disk head starts or on the gap layout. Every sector holds the same fill,
            // so every data field carries the same encoded bytes after its prologue.
            byte[] expectedTrack = EncodeTrack(dataByte);
            int expectedData = IndexOfCompleteSequence(expectedTrack, DataFieldPrologue, DataFieldSampleLength);
            int guestAddress = IndexOfCompleteSequence(guestNibbles, AddressFieldPrologue, AddressFieldLength);
            int guestData = IndexOfCompleteSequence(guestNibbles, DataFieldPrologue, DataFieldSampleLength);
            Assert.Multiple(() =>
            {
                Assert.That(guestAddress, Is.GreaterThanOrEqualTo(0), "Guest did not see an address-field prologue (D5 AA 96).");
                Assert.That(guestData, Is.GreaterThanOrEqualTo(0), "Guest did not see a data-field prologue (D5 AA AD).");
            });

            if (guestAddress < 0 || guestData < 0)
            {
                return;
            }

            // The address field's sector number depends on which sector the head reaches first, so
            // check its prologue and epilogue rather than the whole field.
            Assert.Multiple(() =>
            {
                Assert.That(
                    Slice(guestNibbles, guestAddress + AddressFieldLength - AddressFieldEpilogue.Length, AddressFieldEpilogue.Length),
                    Is.EqualTo(AddressFieldEpilogue),
                    "Guest did not see a complete address field (missing DE AA EB epilogue).");
                Assert.That(
                    Slice(guestNibbles, guestData, DataFieldSampleLength),
                    Is.EqualTo(expectedTrack[expectedData..(expectedData + DataFieldSampleLength)]),
                    "Guest did not see the encoded data bytes after the data-field prologue.");
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static int[] Floppy35BlockCounts() => BlockDriveMediaSizes.Floppy35.ToArray();

    private static int[] Floppy525BlockCounts() => BlockDriveMediaSizes.Floppy525.ToArray();

    private static void AssertBlockBoot(
        string cardType,
        int slot,
        string driveJson,
        string imageName,
        int blockCount,
        string kind,
        byte marker)
    {
        string root = CreateTempRoot();
        try
        {
            SyntheticBootSupport.WriteSyntheticBootBlockImage(root, imageName, blockCount, marker);
            using Logger logger = new LoggerConfiguration().CreateLogger();
            using DebugContext context = CreateDiskSession();
            string config = $$"""{ "drives": [ {{driveJson}} ] }""";
            using IMachine machine = Build(root, Card(slot, cardType, config));
            context.AttachMachine(machine);
            var session = new MachineDebugSession(context, logger);
            Power(machine);

            AssertMounted(session, slot, kind, blockCount);
            SyntheticBootSupport.AssertSyntheticBoot(machine, session, slot, marker);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static void AssertMounted(MachineDebugSession session, int slot, string kind, int blockCount)
    {
        DiskDriveSnapshot mounted = FindDrive(session.ListDisks(), slot, drive: 1);
        Assert.Multiple(() =>
        {
            Assert.That(mounted.Kind, Is.EqualTo(kind));
            Assert.That(mounted.HasMedia, Is.True);
            Assert.That(mounted.BlockSize, Is.EqualTo(BlockDriveMediaSizes.BlockSize));
            Assert.That(mounted.BlockCount, Is.EqualTo(blockCount));
        });
    }

    private static DiskDriveSnapshot FindDrive(
        IReadOnlyList<DiskControllerSnapshot> controllers,
        int slot,
        int drive)
        => controllers.Single(controller => controller.Slot == slot).Drives.Single(row => row.Drive == drive);

    private static IMachine Build(string directory, SlotCardProfile card)
        => new MachineBuilder()
            .WithCpuFactory(context => new Cpu65C02(context))
            .RegisterCompositeIOHandler()
            .RegisterStandardDeviceFactories(new DeviceFactoryRegistry())
            .FromProfile(Profile(card), new ProfilePathResolver(null, Path.Join(directory, "profile.json")))
            .Build();

    private static MachineProfile Profile(SlotCardProfile card)
        => new()
        {
            Name = "synthetic-session",
            DisplayName = "Synthetic session",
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
                Slots = new SlotSystemProfile { Enabled = true, Cards = [card] },
            },
        };

    private static SlotCardProfile Card(int slot, string type, string? configJson)
    {
        JsonElement? config = null;
        if (configJson is not null)
        {
            using JsonDocument document = JsonDocument.Parse(configJson);
            config = document.RootElement.Clone();
        }

        return new SlotCardProfile
        {
            Slot = slot,
            Type = type,
            Config = config,
        };
    }

    private static DebugContext CreateDiskSession()
    {
        var context = new DebugContext(new CommandDispatcher(), TextWriter.Null, TextWriter.Null);
        context.AttachDiskImageFactory(new DiskImageFactory());
        context.AttachPathResolver(new DebugPathResolver());
        return context;
    }

    private static string Write35TrackImage(string root, string name, byte fill)
    {
        string path = Path.Join(root, name);
        byte[] image = new byte[DiskGeometry.Standard525Dos.TotalBytes];
        Array.Fill(image, fill);
        File.WriteAllBytes(path, image);
        return path;
    }

    private static byte[] EncodeTrack(byte fill)
    {
        byte[] sectors = new byte[16 * GcrEncoder.BytesPerSector];
        Array.Fill(sectors, fill);
        byte[] nibbles = new byte[GcrEncoder.StandardTrackLength];
        GcrEncoder.EncodeTrack(volume: 254, track: 0, sectors, nibbles);
        return nibbles;
    }

    private static int IndexOfCompleteSequence(IReadOnlyList<byte> source, ReadOnlySpan<byte> sequence, int requiredLength)
    {
        for (int start = 0; start + requiredLength <= source.Count; start++)
        {
            bool matches = true;
            for (int offset = 0; offset < sequence.Length; offset++)
            {
                if (source[start + offset] != sequence[offset])
                {
                    matches = false;
                    break;
                }
            }

            if (matches)
            {
                return start;
            }
        }

        return -1;
    }

    private static byte[] Slice(IReadOnlyList<byte> source, int start, int length) =>
        [.. source.Skip(start).Take(length)];

    private static void Power(IMachine machine)
    {
        if (machine.State == MachineState.Off)
        {
            machine.PowerOnAsync().GetAwaiter().GetResult();
        }
    }

    private static string CreateTempRoot()
    {
        string root = Path.Join(Path.GetTempPath(), "bms-session-boot-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }
}