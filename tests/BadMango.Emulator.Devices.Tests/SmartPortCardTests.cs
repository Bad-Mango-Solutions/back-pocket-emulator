// <copyright file="SmartPortCardTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Buffers.Binary;
using System.Linq;
using System.Text;
using System.Text.Json;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Cpu;
using BadMango.Emulator.Core.Drives;
using BadMango.Emulator.Core.Interfaces.Cpu;
using BadMango.Emulator.Core.Interfaces.Signaling;
using BadMango.Emulator.Debug.Abstractions;
using BadMango.Emulator.Debug.Infrastructure;
using BadMango.Emulator.Debug.Infrastructure.Commands;
using BadMango.Emulator.Emulation.Cpu;
using BadMango.Emulator.Storage;
using BadMango.Emulator.Storage.Formats;
using BadMango.Emulator.Storage.Gcr;
using BadMango.Emulator.Storage.Media;
using BadMango.Unit.Components;

using Serilog;
using Serilog.Core;
using Serilog.Events;

/// <summary>
/// Machine-level tests for <see cref="SmartPortCard"/> built from a profile.
/// </summary>
[TestFixture]
public sealed class SmartPortCardTests
{
    private const ushort Program = 0x0300;
    private const ushort BlockBuffer = 0x2000;
    private const ushort ParameterList = 0x0400;

    /// <summary>Motherboard window at <c>$D000-$FFFF</c>.</summary>
    private const int SystemRomLength = 0x3000;

    /// <summary>Byte offset of <c>$D000</c> inside a <c>$C000-$FFFF</c> system ROM image.</summary>
    private const int SystemRomBankOffset = 0x1000;

    /// <summary>Largest single system-ROM file accepted by the opt-in boot (64KB).</summary>
    private const int SystemRomFileLimit = 0x10000;

    /// <summary>Applesoft half of the profile system ROM, <c>$D000-$F7FF</c>.</summary>
    private const int ProfileSystemRomLength = 0x2800;

    /// <summary>Monitor half of the profile system ROM, <c>$F800-$FFFF</c>.</summary>
    private const int ProfileMonitorRomLength = 0x0800;

    private const ushort ProdosDeviceCountAddress = 0xBF31;
    private const ushort ProdosDeviceListAddress = 0xBF32;
    private const ushort ProdosKernelVersionAddress = 0xBFFF;
    private const byte ProdosMinimumKernelVersion = 0x21;
    private const byte ProdosMaximumKernelVersion = 0x24;
    private const ushort ProdosUnreachableProgramCounter = 0xFFFF;
    private const int ProdosDeviceListCapacity = 14;
    private const ushort ProdosDeviceDriverTable = 0xBF10;
    private const byte ProdosSlotDriveMask = 0xF0;
    private const byte ProdosRamDiskSlotDrive = 0xB0;

    private const string ProdosExpansionRomImageName = "expansion-rom";
    private const string ProdosExpansionRomSize = "0xF00";
    private const int ProdosExpansionRomLength = 0xF00;
    private const int ProdosExpansionRomBankOffset = 0x0100;
    private const string ProdosExpansionRomUri = "library://roms/a2-enh-expansion.rom";
    private const int ProdosBootStableSamples = 3;
    private const ulong ProdosBootRunCycles = 1_000_000;
    private const int ProdosBootRunLimit = 20;
    private const int ProdosDrivePortSlot = 5;
    private const int ProdosDrivePortUnitCount = 6;
    private const int ProdosBlockBytes = 512;
    private const int ProdosVolumeHeaderStorageTypeOffset = (2 * ProdosBlockBytes) + 4;
    private const byte ProdosVolumeHeaderStorageType = 0xF0;
    private const ushort ProdosLanguageCardDriverFloor = 0xD000;

    private const string ProfileSystemRomUri = "library://roms/a2-enh-system.rom";
    private const string ProfileMonitorRomUri = "library://roms/a2-enh-monitor.rom";
    private const string SingleSystemRomUri = "library://roms/apple2e.rom";
    private const string ProdosImageUri = "library://disks/prodos-800k.po";
    private const string ProdosHardDiskImageUri = "library://disks/prodos.hdv";
    private static readonly HashSet<string> ProdosTrackImageExtensions = new(StringComparer.OrdinalIgnoreCase) { ".po", ".do", ".dsk" };
    private static readonly int[] Floppy35BootBlockCounts = BlockDriveMediaSizes.Floppy35.ToArray();

    /// <summary>
    /// Verifies a slot-7 profile mount reports hard-disk media, the block count, and the resolved path.
    /// </summary>
    [Test]
    public void FromProfile_Slot7Hdv_GetUnitReportsHardDiskCountAndPath()
    {
        string root = CreateTempRoot();
        try
        {
            string imagePath = WriteHdv(root, "disk.hdv", fill: 0x3C, blocks: 2);
            using IMachine machine = Build(root, Card(7, """{ "drives": [ { "unit": 1, "image": "disk.hdv" } ] }"""));
            SmartPortCard card = CardIn(machine, 7);
            BlockUnitSnapshot unit = card.GetUnit(0);

            Assert.Multiple(() =>
            {
                Assert.That(unit.Kind, Is.EqualTo(VolumeKind.HardDisk));
                Assert.That(unit.BlockCount, Is.EqualTo(2));
                Assert.That(unit.HasMedia, Is.True);
                Assert.That(unit.ImagePath, Is.EqualTo(Path.GetFullPath(imagePath)));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies two SmartPort cards each serve their own ROM, traps, and media.
    /// </summary>
    [Test]
    public void FromProfile_TwoCards_EachServesItsOwnRomAndTraps()
    {
        string root = CreateTempRoot();
        try
        {
            WriteHdv(root, "slot5.hdv", fill: 0x51);
            WriteHdv(root, "slot7.hdv", fill: 0x71);
            using IMachine machine = Build(
                root,
                Card(5, """{ "drives": [ { "unit": 1, "image": "slot5.hdv" } ] }"""),
                Card(7, """{ "drives": [ { "unit": 1, "image": "slot7.hdv" } ] }"""));
            Power(machine);
            ICpu cpu = machine.Cpu;
            ITrapRegistry registry = machine.GetComponent<ITrapRegistry>()!;

            Assert.Multiple(() =>
            {
                Assert.That(cpu.Read8(0xC50A), Is.EqualTo(0xC5));
                Assert.That(cpu.Read8(0xC52B), Is.EqualTo(0xA6));
                Assert.That(cpu.Read8(0xC52C), Is.EqualTo(0x43));
                Assert.That(cpu.Read8(0xC580), Is.EqualTo(SyntheticBootSupport.StpOpcode));
                Assert.That(cpu.Read8(0xC583), Is.EqualTo(SyntheticBootSupport.StpOpcode));
                Assert.That(cpu.Read8(0xC5FB), Is.EqualTo(0x80));
                Assert.That(cpu.Read8(0xC70A), Is.EqualTo(0xC7));
                Assert.That(cpu.Read8(0xC72B), Is.EqualTo(0xA6));
                Assert.That(cpu.Read8(0xC72C), Is.EqualTo(0x43));
                Assert.That(cpu.Read8(0xC780), Is.EqualTo(SyntheticBootSupport.StpOpcode));
                Assert.That(cpu.Read8(0xC783), Is.EqualTo(SyntheticBootSupport.StpOpcode));
                Assert.That(cpu.Read8(0xC7FB), Is.EqualTo(0x80));
                Assert.That(registry.HasTrap(0xC580), Is.True);
                Assert.That(registry.HasTrap(0xC583), Is.True);
                Assert.That(registry.HasTrap(0xC780), Is.True);
                Assert.That(registry.HasTrap(0xC783), Is.True);
            });

            PlantProdosRead(cpu, slot: 5, buffer: BlockBuffer);
            RunPlantedCall(machine);
            Assert.That(cpu.Read8(BlockBuffer), Is.EqualTo(0x51));

            PlantProdosRead(cpu, slot: 7, buffer: BlockBuffer);
            RunPlantedCall(machine);
            Assert.Multiple(() =>
            {
                Assert.That(cpu.GetPC(), Is.EqualTo(0x0303u));
                Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.Ok));
                Assert.That(cpu.Registers.P.IsCarrySet(), Is.False);
                Assert.That(cpu.Read8(BlockBuffer), Is.EqualTo(0x71));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies slot-7 ROM bytes read over the bus for each unit-count and removable combination.
    /// </summary>
    [Test]
    public void Rom_BusRead_MatchesSignatureStatusAndBootStub()
    {
        string root = CreateTempRoot();
        try
        {
            WriteHdv(root, "one.hdv", fill: 0x11);
            WriteHdv(root, "two.hdv", fill: 0x22);
            AssertSlot7Rom(root, """{ "drives": [ { "unit": 1, "image": "one.hdv" } ] }""", 0x0F);
            AssertSlot7Rom(root, """{ "drives": [ { "unit": 1, "kind": "floppy35" } ] }""", 0x8F);
            AssertSlot7Rom(
                root,
                """
                { "drives": [
                    { "unit": 1, "image": "one.hdv" },
                    { "unit": 2, "image": "two.hdv" }
                ] }
                """,
                0x1F);
            AssertSlot7Rom(
                root,
                """
                { "drives": [
                    { "unit": 1, "image": "one.hdv" },
                    { "unit": 2, "removable": true }
                ] }
                """,
                0x9F);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies ProDOS STATUS via <c>JSR $Cn80</c> overwrites preloaded X/Y with each Floppy35 media size.
    /// </summary>
    /// <param name="blockCount">Floppy35 block count from <see cref="BlockDriveMediaSizes.Floppy35"/>.</param>
    [TestCaseSource(nameof(Floppy35BootBlockCounts))]
    public void ProdosStatusJsr_Floppy35_ReturnsBlockCountInXY(int blockCount)
    {
        string root = CreateTempRoot();
        try
        {
            WriteHdv(root, "floppy.hdv", fill: 0x3A, blocks: blockCount);
            using IMachine machine = Build(root, Card(7, """{ "drives": [ { "unit": 1, "kind": "floppy35", "image": "floppy.hdv" } ] }"""));
            Power(machine);
            ICpu cpu = machine.Cpu;
            cpu.Registers.X.SetByte(0xEA);
            cpu.Registers.Y.SetByte(0xEA);
            PlantProdosStatus(cpu, slot: 7, buffer: BlockBuffer);
            RunPlantedCall(machine);

            Assert.Multiple(() =>
            {
                Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.Ok));
                Assert.That(cpu.Registers.P.IsCarrySet(), Is.False);
                Assert.That(cpu.Registers.X.GetByte(), Is.EqualTo(blockCount & 0xFF));
                Assert.That(cpu.Registers.Y.GetByte(), Is.EqualTo((blockCount >> 8) & 0xFF));
                Assert.That(cpu.Read8(0xC7FC), Is.EqualTo(0x00));
                Assert.That(cpu.Read8(0xC7FD), Is.EqualTo(0x00));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies ProDOS STATUS via <c>JSR $Cn80</c> overwrites preloaded X/Y with the hard-disk media size.
    /// </summary>
    [Test]
    public void ProdosStatusJsr_HardDisk_ReturnsBlockCountInXY()
    {
        string root = CreateTempRoot();
        try
        {
            const int blockCount = 65535;
            WriteSparseHdv(root, "hard.hdv", blockCount, (0, 0x4C));
            using IMachine machine = Build(root, Card(7, """{ "drives": [ { "unit": 1, "image": "hard.hdv" } ] }"""));
            Power(machine);
            ICpu cpu = machine.Cpu;
            cpu.Registers.X.SetByte(0xEA);
            cpu.Registers.Y.SetByte(0xEA);
            PlantProdosStatus(cpu, slot: 7, buffer: BlockBuffer);
            RunPlantedCall(machine);

            Assert.Multiple(() =>
            {
                Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.Ok));
                Assert.That(cpu.Registers.P.IsCarrySet(), Is.False);
                Assert.That(cpu.Registers.X.GetByte(), Is.EqualTo(0xFF));
                Assert.That(cpu.Registers.Y.GetByte(), Is.EqualTo(0xFF));
                Assert.That(cpu.Read8(0xC7FC), Is.EqualTo(0x00));
                Assert.That(cpu.Read8(0xC7FD), Is.EqualTo(0x00));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies an empty Floppy35 unit reports STATUS $00 offline bytes and STATUS $03 DIB identity.
    /// </summary>
    [Test]
    public void SmartPortJsr_Floppy35Status03_ReportsUnidiskForEmptyAndMounted()
    {
        string root = CreateTempRoot();
        try
        {
            WriteHdv(root, "floppy.hdv", fill: 0x3A, blocks: 1600);
            using IMachine machine = Build(root, Card(7, """{ "drives": [ { "unit": 1, "kind": "floppy35" } ] }"""));
            Power(machine);
            ICpu cpu = machine.Cpu;

            FillGuest(cpu, BlockBuffer, 8, 0xEE);
            PlantStandardStatus(cpu, unit: 1, buffer: BlockBuffer, statusCode: 0x00);
            RunPlantedCall(machine);
            Assert.Multiple(() =>
            {
                Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.Ok));
                Assert.That(cpu.Read8(BlockBuffer), Is.EqualTo(0xE8));
                Assert.That(cpu.Read8(BlockBuffer + 1), Is.EqualTo(0x00));
                Assert.That(cpu.Read8(BlockBuffer + 2), Is.EqualTo(0x00));
                Assert.That(cpu.Read8(BlockBuffer + 3), Is.EqualTo(0x00));
                Assert.That(ReadGuest(cpu, (ushort)(BlockBuffer + 4), 4), Is.All.EqualTo(0xEE));
            });

            PlantStandardStatus(cpu, unit: 1, buffer: BlockBuffer, statusCode: 0x03);
            RunPlantedCall(machine);
            Assert.Multiple(() =>
            {
                Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.Ok));
                Assert.That(cpu.Read8(BlockBuffer + 21), Is.EqualTo(0x01));
                Assert.That(cpu.Read8(BlockBuffer + 22), Is.EqualTo(0xC0));
                Assert.That(ReadAscii(cpu, BlockBuffer + 5, 7), Is.EqualTo("UNIDISK"));
            });

            CardIn(machine, 7).Mount(0, new RamBlockMedia(blockCount: 1600, fill: 0x3A), Path.Join(root, "floppy.hdv"), removable: true);
            PlantStandardStatus(cpu, unit: 1, buffer: BlockBuffer, statusCode: 0x03);
            RunPlantedCall(machine);
            Assert.Multiple(() =>
            {
                Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.Ok));
                Assert.That(cpu.Read8(BlockBuffer + 1), Is.EqualTo(0x40));
                Assert.That(cpu.Read8(BlockBuffer + 2), Is.EqualTo(0x06));
                Assert.That(cpu.Read8(BlockBuffer + 21), Is.EqualTo(0x01));
                Assert.That(cpu.Read8(BlockBuffer + 22), Is.EqualTo(0xC0));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies guest CONTROL $04 soft-ejects an idle 1600-block Floppy35 unit and STATUS $00 then reports no-media bytes.
    /// </summary>
    [Test]
    public void SmartPortJsrExtended_Floppy35Control04_EjectsAndStatusTurnsOffline()
    {
        string root = CreateTempRoot();
        try
        {
            WriteHdv(root, "floppy.hdv", fill: 0x4C, blocks: 1600);
            using IMachine machine = Build(root, Card(7, """{ "drives": [ { "unit": 1, "kind": "floppy35", "image": "floppy.hdv" } ] }"""));
            Power(machine);
            ICpu cpu = machine.Cpu;

            PlantExtendedInline(cpu, SmartPortCommand.ExtendedControl);
            WriteExtendedControlList(cpu, unit: 1, controlCode: 0x04);
            RunPlantedCall(machine);
            AssertExtendedResult(cpu, SmartPortError.Ok);

            FillGuest(cpu, BlockBuffer, 4, 0xCC);
            PlantStandardStatus(cpu, unit: 1, buffer: BlockBuffer, statusCode: 0x00);
            RunPlantedCall(machine);
            Assert.Multiple(() =>
            {
                Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.Ok));
                Assert.That(cpu.Read8(BlockBuffer), Is.EqualTo(0xE8));
                Assert.That(cpu.Read8(BlockBuffer + 1), Is.EqualTo(0x00));
                Assert.That(cpu.Read8(BlockBuffer + 2), Is.EqualTo(0x00));
                Assert.That(cpu.Read8(BlockBuffer + 3), Is.EqualTo(0x00));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies a real <c>JSR $C780</c> reads a block and returns with A clear and carry clear.
    /// </summary>
    [Test]
    public void ProdosJsr_ReadsBlockAndReturnsAfterCall()
    {
        string root = CreateTempRoot();
        try
        {
            WriteHdv(root, "disk.hdv", fill: 0x44);
            using IMachine machine = Build(root, Card(7, """{ "drives": [ { "unit": 1, "image": "disk.hdv" } ] }"""));
            Power(machine);
            ICpu cpu = machine.Cpu;
            PlantProdosRead(cpu, slot: 7, buffer: BlockBuffer);
            RunPlantedCall(machine);

            Assert.Multiple(() =>
            {
                Assert.That(cpu.GetPC(), Is.EqualTo(0x0303u));
                Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.Ok));
                Assert.That(cpu.Registers.P.IsCarrySet(), Is.False);
                Assert.That(cpu.Read8(BlockBuffer), Is.EqualTo(0x44));
                Assert.That(cpu.Read8(BlockBuffer + 511), Is.EqualTo(0x44));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies a real <c>JSR $C783</c> reads a block and resumes after the inline parameter word.
    /// </summary>
    [Test]
    public void SmartPortJsr_ReadsBlockAndResumesAfterParameterWord()
    {
        string root = CreateTempRoot();
        try
        {
            WriteHdv(root, "disk.hdv", fill: 0x5A);
            using IMachine machine = Build(root, Card(7, """{ "drives": [ { "unit": 1, "image": "disk.hdv" } ] }"""));
            Power(machine);
            ICpu cpu = machine.Cpu;
            PlantSmartPortRead(cpu, buffer: BlockBuffer);
            RunPlantedCall(machine);

            Assert.Multiple(() =>
            {
                Assert.That(cpu.GetPC(), Is.EqualTo(0x0306u));
                Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.Ok));
                Assert.That(cpu.Registers.P.IsCarrySet(), Is.False);
                Assert.That(cpu.Read8(BlockBuffer), Is.EqualTo(0x5A));
                Assert.That(cpu.Read8(BlockBuffer + 511), Is.EqualTo(0x5A));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies a real <c>JSR $C783</c> extended READ reads a block and resumes after the inline long pointer.
    /// </summary>
    [Test]
    public void SmartPortJsrExtended_ReadsBlockAndResumesAfterLongPointer()
    {
        string root = CreateTempRoot();
        try
        {
            string imagePath = WriteHdv(root, "disk.hdv", fill: 0x11, blocks: 3);
            byte[] updatedBlock = Enumerable.Range(0, 512).Select(index => (byte)(0x80 + index)).ToArray();
            using (var stream = new FileStream(imagePath, FileMode.Open, FileAccess.Write, FileShare.None))
            {
                stream.Position = 2L * 512L;
                stream.Write(updatedBlock, 0, updatedBlock.Length);
            }

            using IMachine machine = Build(root, Card(7, """{ "drives": [ { "unit": 1, "image": "disk.hdv" } ] }"""));
            Power(machine);
            ICpu cpu = machine.Cpu;
            PlantSmartPortExtendedRead(cpu, buffer: BlockBuffer, block: 2);
            RunPlantedCall(machine);

            Assert.Multiple(() =>
            {
                Assert.That(cpu.GetPC(), Is.EqualTo(0x0308u));
                Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.Ok));
                Assert.That(cpu.Registers.P.IsCarrySet(), Is.False);
                Assert.That(cpu.Read8(BlockBuffer), Is.EqualTo(updatedBlock[0]));
                Assert.That(cpu.Read8(BlockBuffer + 511), Is.EqualTo(updatedBlock[511]));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies extended WRITE lands in the image and extended READ returns those bytes.
    /// </summary>
    [Test]
    public void SmartPortJsrExtended_WriteRoundTrip_UpdatesImage()
    {
        string root = CreateTempRoot();
        try
        {
            string imagePath = WriteHdv(root, "disk.hdv", fill: 0x11, blocks: 3);
            using IMachine machine = Build(root, Card(7, """{ "drives": [ { "unit": 1, "image": "disk.hdv" } ] }"""));
            Power(machine);
            ICpu cpu = machine.Cpu;
            FillGuest(cpu, BlockBuffer, 512, 0xAB);
            PlantExtendedInline(cpu, SmartPortCommand.ExtendedWrite);
            WriteExtendedDataList(cpu, count: 3, unit: 1, buffer: BlockBuffer, block: 1);
            RunPlantedCall(machine);
            AssertExtendedResult(cpu, SmartPortError.Ok);

            FillGuest(cpu, BlockBuffer, 512, 0x00);
            PlantExtendedInline(cpu, SmartPortCommand.ExtendedRead);
            WriteExtendedDataList(cpu, count: 3, unit: 1, buffer: BlockBuffer, block: 1);
            RunPlantedCall(machine);
            CardIn(machine, 7).Flush(0);

            AssertExtendedResult(cpu, SmartPortError.Ok);
            Assert.Multiple(() =>
            {
                Assert.That(ReadGuest(cpu, BlockBuffer, 512), Is.All.EqualTo(0xAB));
                Assert.That(ReadFileBlock(imagePath, 1), Is.All.EqualTo(0xAB));
                Assert.That(ReadFileBlock(imagePath, 0), Is.All.EqualTo(0x11));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies blocks at and above 65,535 return bad block and are not truncated into the volume.
    /// </summary>
    [Test]
    public void SmartPortJsrExtended_BlockCap_RejectsAtAndAbove65535WithoutTruncation()
    {
        string root = CreateTempRoot();
        try
        {
            WriteSparseHdv(root, "cap.hdv", blocks: 65535, (65534, 0x42), (2, 0x99));
            using IMachine machine = Build(root, Card(7, """{ "drives": [ { "unit": 1, "image": "cap.hdv" } ] }"""));
            Power(machine);
            ICpu cpu = machine.Cpu;
            PlantExtendedInline(cpu, SmartPortCommand.ExtendedRead);
            WriteExtendedDataList(cpu, count: 3, unit: 1, buffer: BlockBuffer, block: 65534);
            RunPlantedCall(machine);

            AssertExtendedResult(cpu, SmartPortError.Ok);
            Assert.That(ReadGuest(cpu, BlockBuffer, 512), Is.All.EqualTo(0x42));

            foreach (uint badBlock in new uint[] { 65535u, 0x00010000u, 0xFFFFFFFFu, 0x00010002u })
            {
                FillGuest(cpu, BlockBuffer, 512, 0xD1);
                PlantExtendedInline(cpu, SmartPortCommand.ExtendedRead);
                WriteExtendedDataList(cpu, count: 3, unit: 1, buffer: BlockBuffer, block: badBlock);
                RunPlantedCall(machine);
                AssertExtendedResult(cpu, SmartPortError.BadBlock);
                Assert.That(ReadGuest(cpu, BlockBuffer, 512), Is.All.EqualTo(0xD1), $"block ${badBlock:X8}");
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies each extended command rejects a wrong count, leaves the buffer alone, and keeps a pending disk-switched latch.
    /// </summary>
    [Test]
    public void SmartPortJsrExtended_BadParameterCount_ReturnsBadParamCountForEachCommand()
    {
        string root = CreateTempRoot();
        try
        {
            WriteHdv(root, "disk.hdv", fill: 0x11, blocks: 2);
            using IMachine machine = Build(root, Card(7, """{ "drives": [ { "unit": 1, "kind": "harddisk", "removable": true, "image": "disk.hdv" } ] }"""));
            Power(machine);
            ICpu cpu = machine.Cpu;
            CardIn(machine, 7).Mount(0, new RamBlockMedia(blockCount: 2, fill: 0x64), Path.Join(root, "next.hdv"), removable: true);
            WriteExtendedDataList(cpu, count: 2, unit: 1, buffer: BlockBuffer, block: 0);

            byte[] commands =
            [
                SmartPortCommand.ExtendedStatus,
                SmartPortCommand.ExtendedRead,
                SmartPortCommand.ExtendedWrite,
                SmartPortCommand.ExtendedFormat,
                SmartPortCommand.ExtendedControl,
                SmartPortCommand.ExtendedInit,
            ];
            foreach (byte command in commands)
            {
                FillGuest(cpu, BlockBuffer, 16, 0xA5);
                PlantExtendedInline(cpu, command);
                RunPlantedCall(machine);
                AssertExtendedResult(cpu, SmartPortError.BadParamCount);
                Assert.That(ReadGuest(cpu, BlockBuffer, 16), Is.All.EqualTo(0xA5), $"command ${command:X2}");
            }

            FillGuest(cpu, BlockBuffer, 512, 0xA5);
            PlantExtendedInline(cpu, SmartPortCommand.ExtendedRead);
            WriteExtendedDataList(cpu, count: 3, unit: 1, buffer: BlockBuffer, block: 0);
            RunPlantedCall(machine);
            AssertExtendedResult(cpu, SmartPortError.DiskSwitched);
            Assert.That(ReadGuest(cpu, BlockBuffer, 512), Is.All.EqualTo(0xA5));

            RunPlantedCall(machine);
            AssertExtendedResult(cpu, SmartPortError.Ok);
            Assert.That(cpu.Read8(BlockBuffer), Is.EqualTo(0x64));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies extended STATUS $00 writes the status byte and a 4-byte block count, and leaves the next byte alone.
    /// </summary>
    [Test]
    public void SmartPortJsrExtended_Status00_WritesFiveBytes()
    {
        string root = CreateTempRoot();
        try
        {
            WriteHdv(root, "disk.hdv", fill: 0x11, blocks: 2);
            using IMachine machine = Build(root, Card(7, """{ "drives": [ { "unit": 1, "image": "disk.hdv" } ] }"""));
            Power(machine);
            ICpu cpu = machine.Cpu;
            FillGuest(cpu, BlockBuffer, 8, 0xEE);
            PlantExtendedInline(cpu, SmartPortCommand.ExtendedStatus);
            WriteExtendedStatusList(cpu, unit: 1, buffer: BlockBuffer, statusCode: 0x00);
            RunPlantedCall(machine);

            AssertExtendedResult(cpu, SmartPortError.Ok);
            Assert.Multiple(() =>
            {
                Assert.That(cpu.Read8(BlockBuffer), Is.EqualTo(0xF8));
                Assert.That(cpu.Read8((ushort)(BlockBuffer + 1)), Is.EqualTo(0x02));
                Assert.That(cpu.Read8((ushort)(BlockBuffer + 2)), Is.EqualTo(0x00));
                Assert.That(cpu.Read8((ushort)(BlockBuffer + 3)), Is.EqualTo(0x00));
                Assert.That(cpu.Read8((ushort)(BlockBuffer + 4)), Is.EqualTo(0x00));
                Assert.That(cpu.Read8((ushort)(BlockBuffer + 5)), Is.EqualTo(0xEE));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies the extended DIB layout and that a removable unit clears subtype bit 5 in both DIB forms.
    /// </summary>
    [Test]
    public void SmartPortJsrExtended_Status03_WritesExtendedDibAndRemovableSubtype()
    {
        string root = CreateTempRoot();
        try
        {
            WriteHdv(root, "disk.hdv", fill: 0x11, blocks: 2);
            using IMachine machine = Build(
                root,
                Card(7, """
                { "drives": [
                    { "unit": 1, "kind": "harddisk", "image": "disk.hdv" },
                    { "unit": 2, "kind": "pocketdrive" }
                ] }
                """));
            Power(machine);
            ICpu cpu = machine.Cpu;
            FillGuest(cpu, BlockBuffer, 32, 0xEE);
            PlantExtendedInline(cpu, SmartPortCommand.ExtendedStatus);
            WriteExtendedStatusList(cpu, unit: 1, buffer: BlockBuffer, statusCode: 0x03);
            RunPlantedCall(machine);

            AssertExtendedResult(cpu, SmartPortError.Ok);
            Assert.Multiple(() =>
            {
                Assert.That(cpu.Read8(BlockBuffer), Is.EqualTo(0xF8));
                Assert.That(cpu.Read8((ushort)(BlockBuffer + 1)), Is.EqualTo(0x02));
                Assert.That(cpu.Read8((ushort)(BlockBuffer + 2)), Is.EqualTo(0x00));
                Assert.That(cpu.Read8((ushort)(BlockBuffer + 3)), Is.EqualTo(0x00));
                Assert.That(cpu.Read8((ushort)(BlockBuffer + 4)), Is.EqualTo(0x00));
                Assert.That(cpu.Read8((ushort)(BlockBuffer + 5)), Is.EqualTo(9));
                Assert.That(ReadAscii(cpu, (ushort)(BlockBuffer + 6), 16), Is.EqualTo("SMARTPORT".PadRight(16)));
                Assert.That(cpu.Read8((ushort)(BlockBuffer + 22)), Is.EqualTo(0x02));
                Assert.That(cpu.Read8((ushort)(BlockBuffer + 23)), Is.EqualTo(0xE0));
                Assert.That(cpu.Read8((ushort)(BlockBuffer + 24)), Is.EqualTo(0x00));
                Assert.That(cpu.Read8((ushort)(BlockBuffer + 25)), Is.EqualTo(0x01));
                Assert.That(cpu.Read8((ushort)(BlockBuffer + 26)), Is.EqualTo(0xEE));
            });

            FillGuest(cpu, BlockBuffer, 32, 0xEE);
            PlantExtendedInline(cpu, SmartPortCommand.ExtendedStatus);
            WriteExtendedStatusList(cpu, unit: 2, buffer: BlockBuffer, statusCode: 0x03);
            RunPlantedCall(machine);
            AssertExtendedResult(cpu, SmartPortError.Ok);
            Assert.Multiple(() =>
            {
                Assert.That(cpu.Read8(BlockBuffer), Is.EqualTo(0xE8));
                Assert.That(cpu.Read8((ushort)(BlockBuffer + 1)), Is.EqualTo(0x00));
                Assert.That(cpu.Read8((ushort)(BlockBuffer + 2)), Is.EqualTo(0x00));
                Assert.That(cpu.Read8((ushort)(BlockBuffer + 3)), Is.EqualTo(0x00));
                Assert.That(cpu.Read8((ushort)(BlockBuffer + 4)), Is.EqualTo(0x00));
                Assert.That(cpu.Read8((ushort)(BlockBuffer + 23)), Is.EqualTo(0xC0));
            });

            PlantStandardStatus(cpu, unit: 2, buffer: BlockBuffer, statusCode: 0x03);
            RunPlantedCall(machine);
            Assert.Multiple(() =>
            {
                Assert.That(cpu.GetPC(), Is.EqualTo(0x0306u));
                Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.Ok));
                Assert.That(cpu.Registers.P.IsCarrySet(), Is.False);
                Assert.That(cpu.Read8((ushort)(BlockBuffer + 4)), Is.EqualTo(9));
                Assert.That(cpu.Read8((ushort)(BlockBuffer + 21)), Is.EqualTo(0x02));
                Assert.That(cpu.Read8((ushort)(BlockBuffer + 22)), Is.EqualTo(0xC0));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies a non-zero bank or top byte returns unsupported address and does not write bank 0.
    /// </summary>
    [Test]
    public void SmartPortJsrExtended_NonZeroBankOrTop_ReturnsUnsupportedAddress()
    {
        string root = CreateTempRoot();
        try
        {
            WriteHdv(root, "disk.hdv", fill: 0x3C, blocks: 2);
            using IMachine machine = Build(root, Card(7, """{ "drives": [ { "unit": 1, "image": "disk.hdv" } ] }"""));
            Power(machine);
            ICpu cpu = machine.Cpu;

            AssertPointerRejected(machine, cpu, SmartPortCommand.ExtendedRead, () => WriteExtendedDataList(cpu, count: 3, unit: 1, buffer: BlockBuffer, block: 0, bank: 0x01));
            AssertPointerRejected(machine, cpu, SmartPortCommand.ExtendedRead, () => WriteExtendedDataList(cpu, count: 3, unit: 1, buffer: BlockBuffer, block: 0, top: 0x01));
            AssertPointerRejected(machine, cpu, SmartPortCommand.ExtendedStatus, () => WriteExtendedStatusList(cpu, unit: 1, buffer: BlockBuffer, statusCode: 0x00, bank: 0x01));
            AssertPointerRejected(machine, cpu, SmartPortCommand.ExtendedStatus, () => WriteExtendedStatusList(cpu, unit: 1, buffer: BlockBuffer, statusCode: 0x00, top: 0x01));
            AssertPointerRejected(machine, cpu, SmartPortCommand.ExtendedControl, () => WriteExtendedControlList(cpu, unit: 1, controlCode: 0x00, bank: 0x01));

            FillGuest(cpu, BlockBuffer, 16, 0xA5);
            WriteExtendedDataList(cpu, count: 3, unit: 1, buffer: BlockBuffer, block: 0);
            PlantExtendedInline(cpu, SmartPortCommand.ExtendedRead, bank: 0x01);
            RunPlantedCall(machine);
            AssertExtendedResult(cpu, SmartPortError.UnsupportedAddress);
            Assert.That(ReadGuest(cpu, BlockBuffer, 16), Is.All.EqualTo(0xA5));

            FillGuest(cpu, BlockBuffer, 16, 0xA5);
            PlantExtendedInline(cpu, SmartPortCommand.ExtendedRead, top: 0x01);
            RunPlantedCall(machine);
            AssertExtendedResult(cpu, SmartPortError.UnsupportedAddress);
            Assert.That(ReadGuest(cpu, BlockBuffer, 16), Is.All.EqualTo(0xA5));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies character-device commands $46–$49 return bad command and resume after five inline bytes.
    /// </summary>
    [Test]
    public void SmartPortJsrExtended_CharacterCommands_ReturnBadCommandAfterFiveBytes()
    {
        string root = CreateTempRoot();
        try
        {
            WriteHdv(root, "disk.hdv", fill: 0x11);
            using IMachine machine = Build(root, Card(7, """{ "drives": [ { "unit": 1, "image": "disk.hdv" } ] }"""));
            Power(machine);
            ICpu cpu = machine.Cpu;
            byte[] commands =
            [
                SmartPortCommand.ExtendedOpen,
                SmartPortCommand.ExtendedClose,
                SmartPortCommand.ExtendedReadCharacter,
                SmartPortCommand.ExtendedWriteCharacter,
            ];
            foreach (byte command in commands)
            {
                PlantExtendedInline(cpu, command);
                WriteExtendedCountedUnit(cpu, count: 1, unit: 1);
                RunPlantedCall(machine);
                AssertExtendedResult(cpu, SmartPortError.BadCommand);
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies extended CONTROL, INIT, and FORMAT follow the standard command behavior.
    /// </summary>
    [Test]
    public void SmartPortJsrExtended_ControlInitAndFormat_FollowStandardBehavior()
    {
        string root = CreateTempRoot();
        try
        {
            string fixedImage = WriteHdv(root, "fixed.hdv", fill: 0x11, blocks: 2);
            WriteHdv(root, "removable.hdv", fill: 0x22, blocks: 2);
            using (IMachine machine = Build(
                root,
                Card(7, """
                { "drives": [
                    { "unit": 1, "image": "fixed.hdv" },
                    { "unit": 2, "kind": "harddisk", "removable": true, "image": "removable.hdv" }
                ] }
                """)))
            {
                Power(machine);
                ICpu cpu = machine.Cpu;
                SmartPortCard card = CardIn(machine, 7);

                PlantExtendedInline(cpu, SmartPortCommand.ExtendedControl);
                WriteExtendedControlList(cpu, unit: 1, controlCode: 0x04);
                RunPlantedCall(machine);
                AssertExtendedResult(cpu, SmartPortError.BadCommand);

                PlantExtendedInline(cpu, SmartPortCommand.ExtendedRead);
                WriteExtendedDataList(cpu, count: 3, unit: 1, buffer: BlockBuffer, block: 0);
                RunPlantedCall(machine);
                AssertExtendedResult(cpu, SmartPortError.Ok);
                Assert.That(cpu.Read8(BlockBuffer), Is.EqualTo(0x11));

                PlantExtendedInline(cpu, SmartPortCommand.ExtendedControl);
                WriteExtendedControlList(cpu, unit: 2, controlCode: 0x04);
                RunPlantedCall(machine);
                AssertExtendedResult(cpu, SmartPortError.Ok);
                Assert.That(card.GetUnit(1).HasMedia, Is.False);

                FillGuest(cpu, BlockBuffer, 8, 0x5A);
                PlantExtendedInline(cpu, SmartPortCommand.ExtendedStatus);
                WriteExtendedStatusList(cpu, unit: 2, buffer: BlockBuffer, statusCode: 0x00);
                RunPlantedCall(machine);
                AssertExtendedResult(cpu, SmartPortError.Ok);
                Assert.Multiple(() =>
                {
                    Assert.That(cpu.Read8(BlockBuffer), Is.EqualTo(0xE8));
                    Assert.That(cpu.Read8(BlockBuffer + 1), Is.EqualTo(0x00));
                    Assert.That(cpu.Read8(BlockBuffer + 2), Is.EqualTo(0x00));
                    Assert.That(cpu.Read8(BlockBuffer + 3), Is.EqualTo(0x00));
                    Assert.That(cpu.Read8(BlockBuffer + 4), Is.EqualTo(0x00));
                    Assert.That(ReadGuest(cpu, (ushort)(BlockBuffer + 5), 3), Is.All.EqualTo(0x5A));
                });

                card.Mount(1, new RamBlockMedia(blockCount: 2, fill: 0x31), Path.Join(root, "mounted.hdv"), removable: true);
                PlantExtendedInline(cpu, SmartPortCommand.ExtendedRead);
                WriteExtendedDataList(cpu, count: 3, unit: 2, buffer: BlockBuffer, block: 0);
                RunPlantedCall(machine);
                AssertExtendedResult(cpu, SmartPortError.Ok);
                Assert.That(cpu.Read8(BlockBuffer), Is.EqualTo(0x31));

                card.Mount(1, new RamBlockMedia(blockCount: 2, fill: 0x32), Path.Join(root, "switched.hdv"), removable: true);
                PlantExtendedInline(cpu, SmartPortCommand.ExtendedControl);
                WriteExtendedControlList(cpu, unit: 2, controlCode: 0x00);
                RunPlantedCall(machine);
                AssertExtendedResult(cpu, SmartPortError.DiskSwitched);
                Assert.That(card.GetUnit(1).DiskSwitched, Is.False);

                PlantExtendedInline(cpu, SmartPortCommand.ExtendedRead);
                WriteExtendedDataList(cpu, count: 3, unit: 2, buffer: BlockBuffer, block: 0);
                RunPlantedCall(machine);
                AssertExtendedResult(cpu, SmartPortError.Ok);
                Assert.That(cpu.Read8(BlockBuffer), Is.EqualTo(0x32));

                card.Mount(1, new RamBlockMedia(blockCount: 2, fill: 0x33), Path.Join(root, "init.hdv"), removable: true);
                PlantExtendedInline(cpu, SmartPortCommand.ExtendedInit);
                WriteExtendedCountedUnit(cpu, count: 1, unit: 2);
                RunPlantedCall(machine);
                AssertExtendedResult(cpu, SmartPortError.DiskSwitched);
                Assert.That(card.GetUnit(1).DiskSwitched, Is.False);

                PlantExtendedInline(cpu, SmartPortCommand.ExtendedRead);
                WriteExtendedDataList(cpu, count: 3, unit: 2, buffer: BlockBuffer, block: 0);
                RunPlantedCall(machine);
                AssertExtendedResult(cpu, SmartPortError.Ok);
                Assert.That(cpu.Read8(BlockBuffer), Is.EqualTo(0x33));

                PlantExtendedInline(cpu, SmartPortCommand.ExtendedFormat);
                WriteExtendedCountedUnit(cpu, count: 1, unit: 1);
                RunPlantedCall(machine);
                AssertExtendedResult(cpu, SmartPortError.Ok);
                card.Flush(0);
                Assert.Multiple(() =>
                {
                    Assert.That(ReadFileBlock(fixedImage, 0), Is.All.EqualTo(0x00));
                    Assert.That(ReadFileBlock(fixedImage, 1), Is.All.EqualTo(0x00));
                });

                PlantExtendedInline(cpu, SmartPortCommand.ExtendedRead);
                WriteExtendedDataList(cpu, count: 3, unit: 1, buffer: BlockBuffer, block: 1);
                RunPlantedCall(machine);
                AssertExtendedResult(cpu, SmartPortError.Ok);
                Assert.That(ReadGuest(cpu, BlockBuffer, 512), Is.All.EqualTo(0x00));
            }

            string lockedImage = WriteHdv(root, "locked.hdv", fill: 0x44, blocks: 2);
            using IMachine protectedMachine = Build(root, Card(7, """{ "drives": [ { "unit": 1, "image": "locked.hdv", "writeProtect": true } ] }"""));
            Power(protectedMachine);
            ICpu protectedCpu = protectedMachine.Cpu;
            PlantExtendedInline(protectedCpu, SmartPortCommand.ExtendedFormat);
            WriteExtendedCountedUnit(protectedCpu, count: 1, unit: 1);
            RunPlantedCall(protectedMachine);
            AssertExtendedResult(protectedCpu, SmartPortError.WriteProtected);
            Assert.That(ReadFileBlock(lockedImage, 0), Is.All.EqualTo(0x44));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies the first extended call after media replacement returns disk-switched and delivers no data.
    /// </summary>
    [Test]
    public void SmartPortJsrExtended_DiskSwitched_FirstCallFailsSecondSucceeds()
    {
        string root = CreateTempRoot();
        try
        {
            WriteHdv(root, "disk.hdv", fill: 0x11, blocks: 2);
            using IMachine machine = Build(root, Card(7, """{ "drives": [ { "unit": 1, "kind": "harddisk", "removable": true, "image": "disk.hdv" } ] }"""));
            Power(machine);
            ICpu cpu = machine.Cpu;
            CardIn(machine, 7).Mount(0, new RamBlockMedia(blockCount: 2, fill: 0x77), Path.Join(root, "replacement.hdv"), removable: true);
            FillGuest(cpu, BlockBuffer, 512, 0xC3);
            PlantExtendedInline(cpu, SmartPortCommand.ExtendedRead);
            WriteExtendedDataList(cpu, count: 3, unit: 1, buffer: BlockBuffer, block: 0);
            RunPlantedCall(machine);

            AssertExtendedResult(cpu, SmartPortError.DiskSwitched);
            Assert.That(ReadGuest(cpu, BlockBuffer, 512), Is.All.EqualTo(0xC3));

            RunPlantedCall(machine);
            AssertExtendedResult(cpu, SmartPortError.Ok);
            Assert.That(ReadGuest(cpu, BlockBuffer, 512), Is.All.EqualTo(0x77));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies extended READ timing matches standard READ and skips the per-block charge on bad block.
    /// </summary>
    [Test]
    public void SmartPortJsrExtended_Timing_MatchesStandardAndSkipsPerBlockOnError()
    {
        string root = CreateTempRoot();
        try
        {
            WriteHdv(root, "instant.hdv", fill: 0x10, blocks: 2);
            WriteHdv(root, "approx.hdv", fill: 0x10, blocks: 2);
            using IMachine instant = Build(root, Card(7, """{ "timing": "instant", "drives": [ { "unit": 1, "image": "instant.hdv" } ] }"""));
            using IMachine approximate = Build(
                root,
                Card(7, """{ "timing": "approximate", "cyclesPerBlock": 7, "drives": [ { "unit": 1, "image": "approx.hdv" } ] }"""));

            ulong instantStandard = MeasureCall(instant, cpu => PlantSmartPortRead(cpu, BlockBuffer), SmartPortError.Ok);
            ulong instantExtended = MeasureExtendedRead(instant, block: 0, SmartPortError.Ok);
            ulong approximateExtended = MeasureExtendedRead(approximate, block: 0, SmartPortError.Ok);
            ulong instantBadBlock = MeasureExtendedRead(instant, block: 2, SmartPortError.BadBlock);
            ulong approximateBadBlock = MeasureExtendedRead(approximate, block: 2, SmartPortError.BadBlock);

            Assert.Multiple(() =>
            {
                Assert.That(instantExtended, Is.EqualTo(instantStandard));
                Assert.That(approximateExtended - instantExtended, Is.EqualTo(7));
                Assert.That(approximateBadBlock, Is.EqualTo(instantBadBlock));
                Assert.That(instantBadBlock, Is.EqualTo(instantExtended));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies a disabled slot-firmware category lets the entry <c>STP</c> halt the CPU.
    /// </summary>
    [Test]
    public void SlotFirmwareDisabled_JsrEntryHaltsWithStp()
    {
        string root = CreateTempRoot();
        try
        {
            WriteHdv(root, "disk.hdv", fill: 0x01);
            using IMachine machine = Build(root, Card(7, """{ "drives": [ { "unit": 1, "image": "disk.hdv" } ] }"""));
            Power(machine);
            ICpu cpu = machine.Cpu;
            machine.GetComponent<ITrapRegistry>()!.SetCategoryEnabled(TrapCategory.SlotFirmware, enabled: false);
            PlantProdosRead(cpu, slot: 7, buffer: BlockBuffer);
            cpu.SetPC(Program);
            machine.Step();

            Assert.That(cpu.GetPC(), Is.EqualTo(0xC780u));
            machine.Step();
            Assert.Multiple(() =>
            {
                Assert.That(cpu.Halted, Is.True);
                Assert.That(cpu.HaltReason, Is.EqualTo(HaltState.Stp));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies approximate timing adds <c>cyclesPerBlock</c> to a ProDOS read.
    /// </summary>
    [Test]
    public void ApproximateTiming_AddsCyclesPerBlockToRead()
    {
        string root = CreateTempRoot();
        try
        {
            WriteHdv(root, "instant.hdv", fill: 0x10);
            WriteHdv(root, "approx.hdv", fill: 0x10);
            using IMachine instant = Build(
                root,
                Card(7, """{ "timing": "instant", "drives": [ { "unit": 1, "image": "instant.hdv" } ] }"""));
            using IMachine approximate = Build(
                root,
                Card(7, """{ "timing": "approximate", "cyclesPerBlock": 7, "drives": [ { "unit": 1, "image": "approx.hdv" } ] }"""));

            ulong instantCycles = ReadCycles(instant);
            ulong approximateCycles = ReadCycles(approximate);
            Assert.That(approximateCycles - instantCycles, Is.EqualTo(7));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies the slot I/O window reads zero, ignores writes, and logs the stub once.
    /// </summary>
    [Test]
    public void IoPage_ReadsZeroIgnoresWritesAndLogsOnce()
    {
        var sink = new LogSink();
        using Logger logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();
        string root = CreateTempRoot();
        try
        {
            using IMachine machine = Build(
                root,
                logger,
                Card(7, """{ "drives": [ { "unit": 1, "removable": true } ] }"""));
            ICpu cpu = machine.Cpu;
            for (ushort address = 0xC0F0; address <= 0xC0FF; address++)
            {
                Assert.That(cpu.Read8(address), Is.EqualTo(0x00), $"${address:X4}");
            }

            for (ushort address = 0xC0F0; address <= 0xC0FF; address++)
            {
                cpu.Write8(address, 0xA5);
                Assert.That(cpu.Read8(address), Is.EqualTo(0x00), $"${address:X4}");
            }

            string[] firmwareLines = sink.Information.Where(line => line.Contains("firmware-only", StringComparison.Ordinal)).ToArray();
            Assert.That(firmwareLines, Has.Length.EqualTo(1));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies a missing image fails the build and names the slot.
    /// </summary>
    [Test]
    public void FromProfile_MissingImage_NamesSlot()
    {
        string root = CreateTempRoot();
        try
        {
            AssertBuildNamesSlot(7, """{ "drives": [ { "unit": 1, "image": "missing.hdv" } ] }""", "not found", root);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies an <c>embedded://</c> image fails the build and names the slot.
    /// </summary>
    [Test]
    public void FromProfile_EmbeddedImage_NamesSlot()
    {
        AssertBuildNamesSlot(
            6,
            """{ "drives": [ { "unit": 1, "image": "embedded://Example/Disks.hdv" } ] }""",
            "embedded://",
            directory: null);
    }

    /// <summary>
    /// Verifies a RAM unit starts zeroed and ProDOS write/read round-trips through the bus copy path.
    /// </summary>
    [Test]
    public void FromProfile_RamUnit_StartsZeroed_ProdosWriteThenRead_RoundTripsThroughBus()
    {
        string root = CreateTempRoot();
        try
        {
            using IMachine machine = Build(root, Card(7, """{ "drives": [ { "unit": 1, "kind": "ram", "backing": "ram", "blocks": 4 } ] }"""));
            Power(machine);
            ICpu cpu = machine.Cpu;
            FillGuest(cpu, BlockBuffer, 512, 0x00);
            PlantProdosRead(cpu, slot: 7, buffer: BlockBuffer, block: 1);
            RunPlantedCall(machine);

            Assert.That(ReadGuest(cpu, BlockBuffer, 512), Is.All.EqualTo(0x00));

            byte[] pattern = Enumerable.Range(0, 512).Select(index => (byte)(index ^ 0x5A)).ToArray();
            for (int index = 0; index < pattern.Length; index++)
            {
                cpu.Poke8((ushort)(BlockBuffer + index), pattern[index]);
            }

            PlantProdosWrite(cpu, slot: 7, buffer: BlockBuffer, block: 1);
            RunPlantedCall(machine);
            Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.Ok));

            FillGuest(cpu, BlockBuffer, 512, 0x00);
            PlantProdosRead(cpu, slot: 7, buffer: BlockBuffer, block: 1);
            RunPlantedCall(machine);
            Assert.That(ReadGuest(cpu, BlockBuffer, 512), Is.EqualTo(pattern));

            FillGuest(cpu, BlockBuffer, 512, 0xFF);
            PlantProdosRead(cpu, slot: 7, buffer: BlockBuffer, block: 2);
            RunPlantedCall(machine);
            Assert.That(ReadGuest(cpu, BlockBuffer, 512), Is.All.EqualTo(0x00));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies RAM DIB identity reports type $00, subtype $E0, and ID "RAM".
    /// </summary>
    [Test]
    public void FromProfile_RamUnit_SmartPortStatus03_ReturnsType00SubtypeE0IdRam()
    {
        string root = CreateTempRoot();
        try
        {
            using IMachine machine = Build(root, Card(7, """{ "drives": [ { "unit": 1, "kind": "ram", "backing": "ram", "blocks": 4 } ] }"""));
            Power(machine);
            ICpu cpu = machine.Cpu;
            FillGuest(cpu, BlockBuffer, 32, 0xCC);
            PlantStandardStatus(cpu, unit: 1, buffer: BlockBuffer, statusCode: 0x03);
            RunPlantedCall(machine);

            Assert.Multiple(() =>
            {
                Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.Ok));
                Assert.That(cpu.Read8((ushort)(BlockBuffer + 21)), Is.EqualTo(0x00));
                Assert.That(cpu.Read8((ushort)(BlockBuffer + 22)), Is.EqualTo(0xE0));
                Assert.That(cpu.Read8((ushort)(BlockBuffer + 4)), Is.EqualTo(0x03));
                Assert.That(ReadAscii(cpu, (ushort)(BlockBuffer + 5), 3), Is.EqualTo("RAM"));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies RAM image-backed media loads bytes but guest writes do not mutate the source file.
    /// </summary>
    [Test]
    public void FromProfile_RamImage_FillsBufferAndDoesNotMutateSourceOnGuestWrite()
    {
        string root = CreateTempRoot();
        try
        {
            string imagePath = Path.Join(root, "ram.po");
            byte[] original = new byte[1024];
            Array.Fill(original, (byte)0x11, 0, 512);
            Array.Fill(original, (byte)0x22, 512, 512);
            File.WriteAllBytes(imagePath, original);

            using IMachine machine = Build(root, Card(7, """{ "drives": [ { "unit": 1, "kind": "ram", "backing": "ram", "image": "ram.po" } ] }"""));
            Power(machine);
            ICpu cpu = machine.Cpu;
            FillGuest(cpu, BlockBuffer, 512, 0x00);
            PlantProdosRead(cpu, slot: 7, buffer: BlockBuffer, block: 1);
            RunPlantedCall(machine);
            Assert.That(ReadGuest(cpu, BlockBuffer, 512), Is.All.EqualTo(0x22));

            FillGuest(cpu, BlockBuffer, 512, 0x7B);
            PlantProdosWrite(cpu, slot: 7, buffer: BlockBuffer, block: 1);
            RunPlantedCall(machine);
            Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.Ok));
            Assert.That(File.ReadAllBytes(imagePath), Is.EqualTo(original));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies a RAM image whose block count mismatches blocks fails build and names slot and unit.
    /// </summary>
    [Test]
    public void FromProfile_RamImage_BlocksMismatch_FailsBuildAndNamesSlot()
    {
        string root = CreateTempRoot();
        try
        {
            File.WriteAllBytes(Path.Join(root, "ram.po"), new byte[1024]);
            AssertBuildNamesSlot(
                7,
                """{ "drives": [ { "unit": 1, "kind": "ram", "backing": "ram", "blocks": 3, "image": "ram.po" } ] }""",
                "block count",
                root);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies RAM units without both blocks and image fail build and name slot/unit.
    /// </summary>
    [Test]
    public void FromProfile_RamUnit_MissingBlocksAndImage_FailsBuildAndNamesSlot()
    {
        AssertBuildNamesSlot(
            5,
            """{ "drives": [ { "unit": 1, "backing": "ram", "kind": "ram" } ] }""",
            "require blocks",
            directory: null);
    }

    /// <summary>
    /// Verifies out-of-range RAM blocks fail build and name slot/unit.
    /// </summary>
    [Test]
    public void FromProfile_RamUnit_BlocksOutOfRange_FailsBuildAndNamesSlot()
    {
        Assert.Multiple(() =>
        {
            AssertBuildNamesSlot(
                7,
                """{ "drives": [ { "unit": 1, "kind": "ram", "backing": "ram", "blocks": 0 } ] }""",
                "out of range",
                directory: null);
            AssertBuildNamesSlot(
                7,
                """{ "drives": [ { "unit": 1, "kind": "ram", "backing": "ram", "blocks": 65536 } ] }""",
                "out of range",
                directory: null);
        });
    }

    /// <summary>
    /// Verifies removable RAM declarations fail build and name slot/unit.
    /// </summary>
    [Test]
    public void FromProfile_RamUnit_Removable_FailsBuildAndNamesSlot()
    {
        AssertBuildNamesSlot(
            7,
            """{ "drives": [ { "unit": 1, "kind": "ram", "backing": "ram", "blocks": 4, "removable": true } ] }""",
            "cannot be removable",
            directory: null);
    }

    /// <summary>
    /// Verifies kind=ram with omitted backing infers RAM backing and mounts.
    /// </summary>
    [Test]
    public void FromProfile_KindRamOmitsBacking_MountsRamUnit()
    {
        string root = CreateTempRoot();
        try
        {
            using IMachine machine = Build(root, Card(7, """{ "drives": [ { "unit": 1, "kind": "ram", "blocks": 2048, "saveImage": "ram.po" } ] }"""));
            BlockUnitSnapshot unit = CardIn(machine, 7).GetUnit(0);
            Assert.Multiple(() =>
            {
                Assert.That(unit.HasMedia, Is.True);
                Assert.That(unit.Kind, Is.EqualTo(VolumeKind.Ram));
                Assert.That(unit.BlockCount, Is.EqualTo(2048));
                Assert.That(unit.ImagePath, Is.Null);
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies RAM load images reject non-block containers and accept a headerless 140K .po.
    /// </summary>
    [Test]
    public void FromProfile_RamImage_RejectsNonBlockContainers()
    {
        string root = CreateTempRoot();
        try
        {
            string nib = Path.Join(root, "ram.nib");
            File.WriteAllBytes(nib, new byte[455 * 512]);
            AssertBuildNamesSlot(
                7,
                """{ "drives": [ { "unit": 1, "kind": "ram", "backing": "ram", "image": "ram.nib" } ] }""",
                "format-1 2IMG",
                root);

            byte[] woz = new byte[512];
            "WOZ1"u8.CopyTo(woz);
            File.WriteAllBytes(Path.Join(root, "woz.po"), woz);
            AssertBuildNamesSlot(
                7,
                """{ "drives": [ { "unit": 1, "kind": "ram", "backing": "ram", "image": "woz.po" } ] }""",
                "format-1 2IMG",
                root);

            string po = Path.Join(root, "ram.po");
            File.WriteAllBytes(po, new byte[280 * 512]);
            using IMachine machine = Build(root, Card(7, """{ "drives": [ { "unit": 1, "kind": "ram", "backing": "ram", "image": "ram.po" } ] }"""));
            Assert.That(CardIn(machine, 7).GetUnit(0).BlockCount, Is.EqualTo(280));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies a format-1 2IMG mounts by magic and a ProDOS read returns its blocks.
    /// </summary>
    [Test]
    public void FromProfile_RamImage_TwoImgFormat1_LoadsBlocks()
    {
        string root = CreateTempRoot();
        try
        {
            byte[] payload = new byte[1024];
            Array.Fill<byte>(payload, 0x41, 0, 512);
            Array.Fill<byte>(payload, 0x42, 512, 512);
            byte[] image = BuildTwoImg(payload, format: 1, blockCount: 2, dataOffset: 64, dataLength: 1024);
            foreach (string name in new[] { "ram.2mg", "ram.2img", "ram.vol" })
            {
                File.WriteAllBytes(Path.Join(root, name), image);
                string config = $$"""{ "drives": [ { "unit": 1, "kind": "ram", "backing": "ram", "image": "{{name}}" } ] }""";
                using IMachine machine = Build(root, Card(7, config));
                Assert.That(CardIn(machine, 7).GetUnit(0).BlockCount, Is.EqualTo(2));
                Power(machine);
                ICpu cpu = machine.Cpu;
                FillGuest(cpu, BlockBuffer, 512, 0x00);
                PlantProdosRead(cpu, slot: 7, buffer: BlockBuffer, block: 0);
                RunPlantedCall(machine);
                Assert.That(ReadGuest(cpu, BlockBuffer, 512), Is.All.EqualTo(0x41));
                FillGuest(cpu, BlockBuffer, 512, 0x00);
                PlantProdosRead(cpu, slot: 7, buffer: BlockBuffer, block: 1);
                RunPlantedCall(machine);
                Assert.That(ReadGuest(cpu, BlockBuffer, 512), Is.All.EqualTo(0x42));
                var media = (RamVolumeMedia)CardIn(machine, 7).GetMedia(0)!;
                Assert.That(media.Creator, Is.EqualTo("Zing"));
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies a locked 2IMG and a profile write-protect both reject guest writes, and flush still saves.
    /// </summary>
    [Test]
    public void FromProfile_RamImage_TwoImgLockedFlag_WriteProtectsUnit()
    {
        string root = CreateTempRoot();
        try
        {
            byte[] payload = Enumerable.Repeat((byte)0x3C, 512).ToArray();
            AssertWriteProtectedTwoImgStillFlushes(root, payload, flags: 0x80000000, writeProtect: false, "locked.2mg", "locked-save.po");
            AssertWriteProtectedTwoImgStillFlushes(root, payload, flags: 0, writeProtect: true, "open.2mg", "profile-save.po");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies a guest write flushed to a .2mg save keeps the 2IMG header and both optional chunks.
    /// </summary>
    [Test]
    public void Flush_TwoImg_PreservesCommentAndCreatorChunksByteForByte()
    {
        string root = CreateTempRoot();
        try
        {
            byte[] payload = new byte[1024];
            Array.Fill<byte>(payload, 0x11, 0, 512);
            Array.Fill<byte>(payload, 0x22, 512, 512);
            byte[] comment = "Hello RAM"u8.ToArray();
            byte[] creatorData = [0xDE, 0xAD, 0xBE, 0xEF, 0x01];
            byte[] reserved = [0x10, 0x32, 0x54, 0x76, 0x98, 0xBA, 0xDC, 0xFE, 0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88];
            const uint flags = 0x0000015A;
            byte[] image = BuildTwoImg(
                payload,
                format: 1,
                blockCount: 2,
                dataOffset: 64,
                dataLength: 1024,
                flags: flags,
                comment: comment,
                creatorData: creatorData,
                reserved: reserved,
                gapAfterData: 4);
            image.AsSpan(1088, 4).Fill(0xA5);
            File.WriteAllBytes(Path.Join(root, "source.2mg"), image);

            using IMachine machine = Build(
                root,
                Card(7, """{ "drives": [ { "unit": 1, "kind": "ram", "backing": "ram", "image": "source.2mg", "saveImage": "saved.2mg" } ] }"""));
            Power(machine);
            var media = (RamVolumeMedia)CardIn(machine, 7).GetMedia(0)!;
            Assert.Multiple(() =>
            {
                Assert.That(media.Creator, Is.EqualTo("Zing"));
                Assert.That(media.Comment, Is.EqualTo("Hello RAM"));
                Assert.That(media.CreatorData.ToArray(), Is.EqualTo(creatorData));
            });

            ICpu cpu = machine.Cpu;
            FillGuest(cpu, BlockBuffer, 512, 0x5A);
            PlantProdosWrite(cpu, slot: 7, buffer: BlockBuffer, block: 1);
            RunPlantedCall(machine);
            Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.Ok));
            CardIn(machine, 7).Flush(0);

            byte[] saved = File.ReadAllBytes(Path.Join(root, "saved.2mg"));
            byte[] expected = (byte[])image.Clone();
            expected.AsSpan(64 + 512, 512).Fill(0x5A);
            TwoImgHeader header = TwoImgHeader.Parse(saved.AsSpan(0, 64));
            Assert.Multiple(() =>
            {
                Assert.That(saved, Is.EqualTo(expected));
                Assert.That(header.Creator, Is.EqualTo("Zing"));
                Assert.That(header.Version, Is.EqualTo(1));
                Assert.That(header.Flags, Is.EqualTo(flags));
                Assert.That(saved.AsSpan(0x30, 16).ToArray(), Is.EqualTo(reserved));
                Assert.That(header.CommentOffset, Is.EqualTo(1092));
                Assert.That(header.CommentLength, Is.EqualTo(comment.Length));
                Assert.That(saved.AsSpan(header.CommentOffset, header.CommentLength).ToArray(), Is.EqualTo(comment));
                Assert.That(header.CreatorDataLength, Is.EqualTo(creatorData.Length));
                Assert.That(saved.AsSpan(header.CreatorDataOffset, header.CreatorDataLength).ToArray(), Is.EqualTo(creatorData));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies bad 2IMG magic, format, and geometry fail the build and name the slot and unit.
    /// </summary>
    [Test]
    public void FromProfile_RamImage_TwoImg_RejectsBadMagicFormatAndInconsistentGeometry()
    {
        string root = CreateTempRoot();
        try
        {
            byte[] payload = new byte[512];
            AssertRamBuildFails(root, "format0.2mg", BuildTwoImg(payload, format: 0, blockCount: 1, dataOffset: 64, dataLength: 512), "format 0");
            AssertRamBuildFails(root, "format2.2mg", BuildTwoImg(payload, format: 2, blockCount: 1, dataOffset: 64, dataLength: 512), "format 2");
            AssertRamBuildFails(root, "badmagic.2mg", new byte[1024], "magic");
            AssertRamBuildFails(
                root,
                "length.2mg",
                BuildTwoImg(payload, format: 1, blockCount: 2, dataOffset: 64, dataLength: 512),
                "data length");
            AssertRamBuildFails(
                root,
                "pastend.2mg",
                BuildTwoImg(payload, format: 1, blockCount: 2, dataOffset: 64, dataLength: 1024),
                "end of the file");
            AssertRamBuildFails(
                root,
                "offset.2mg",
                BuildTwoImg(payload, format: 1, blockCount: 1, dataOffset: 32, dataLength: 512),
                "header length");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies a 5.25-inch nibble image fails the build and names the slot.
    /// </summary>
    [Test]
    public void FromProfile_525OnlyImage_NamesSlot()
    {
        string root = CreateTempRoot();
        try
        {
            File.WriteAllBytes(Path.Join(root, "disk.nib"), new byte[GcrEncoder.StandardTrackLength]);
            AssertBuildNamesSlot(4, """{ "drives": [ { "unit": 1, "image": "disk.nib" } ] }""", "block-media", root);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies <c>config.rom</c> on a SmartPort card fails the build and names the slot.
    /// </summary>
    [Test]
    public void FromProfile_ConfigRom_NamesSlot()
    {
        string root = CreateTempRoot();
        try
        {
            string romPath = Path.Join(root, "boot.rom");
            File.WriteAllBytes(romPath, new byte[256]);
            var profile = Profile(Card(3, """{ "rom": "slot-boot" }"""));
            profile.Memory.RomImages =
            [
                new RomImageProfile
                {
                    Name = "slot-boot",
                    Source = romPath,
                    Size = "0x100",
                },
            ];

            InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => Builder().FromProfile(profile).Build())!;
            Assert.Multiple(() =>
            {
                Assert.That(ex.Message, Does.Contain("Slot 3"));
                Assert.That(ex.Message, Does.Contain("LoadBootRom"));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies removal while off flushes storage, drops the call traps, and accepts a new card.
    /// </summary>
    [Test]
    public void RemoveWhileOff_FlushesClearsTrapsAndAcceptsNewCard()
    {
        string root = CreateTempRoot();
        try
        {
            WriteHdv(root, "disk.hdv", fill: 0x22);
            using IMachine machine = Build(root, Card(7, """{ "drives": [ { "unit": 1, "image": "disk.hdv" } ] }"""));
            SmartPortCard card = CardIn(machine, 7);
            var counting = new RamBlockMedia(blockCount: 4);
            card.Mount(0, counting, Path.Join(root, "disk.hdv"), removable: true);
            ITrapRegistry registry = machine.GetComponent<ITrapRegistry>()!;

            Assert.Multiple(() =>
            {
                Assert.That(card.GetMedia(0), Is.SameAs(counting));
                Assert.That(registry.HasTrap(0xC780), Is.True);
                Assert.That(registry.HasTrap(0xC783), Is.True);
            });

            machine.RemoveSlotCard(7);
            Assert.Multiple(() =>
            {
                Assert.That(counting.FlushCount, Is.EqualTo(1));
                Assert.That(registry.HasTrap(0xC780), Is.False);
                Assert.That(registry.HasTrap(0xC783), Is.False);
                Assert.That(machine.GetComponent<ISlotManager>()!.GetCard(7), Is.Null);
            });

            var replacement = new SmartPortCard(Generator.Log().Object);
            machine.InsertSlotCard(7, replacement);
            Assert.Multiple(() =>
            {
                Assert.That(machine.GetComponent<ISlotManager>()!.GetCard(7), Is.SameAs(replacement));
                Assert.That(registry.HasTrap(0xC780), Is.True);
                Assert.That(registry.HasTrap(0xC783), Is.True);
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies reset clears the busy flag and leaves mounted media and the disk-switched latch.
    /// </summary>
    [Test]
    public void Reset_ClearsBusyAndPreservesMediaAndDiskSwitched()
    {
        string root = CreateTempRoot();
        try
        {
            using IMachine machine = Build(
                root,
                Card(7, """{ "drives": [ { "unit": 1, "kind": "harddisk", "removable": true }, { "unit": 2, "kind": "harddisk", "removable": true } ] }"""));
            Power(machine);
            SmartPortCard card = CardIn(machine, 7);
            var kept = new RamBlockMedia(blockCount: 2);
            card.Mount(1, new RamBlockMedia(blockCount: 2), "/tmp/first.hdv", removable: true);
            card.Mount(1, kept, "/tmp/second.hdv", removable: true);

            bool softBlockedWhileBusy = false;
            bool softSucceededAfterReset = false;
            var reading = new RamBlockMedia(
                blockCount: 2,
                onRead: () =>
                {
                    softBlockedWhileBusy = card.Eject(0, EjectKind.Soft) == false;
                    machine.GetComponent<SlotManager>()!.OnResetAsserted(Cycle.Zero);
                    BlockUnitSnapshot survived = card.GetUnit(1);
                    Assert.Multiple(() =>
                    {
                        Assert.That(survived.HasMedia, Is.True);
                        Assert.That(survived.DiskSwitched, Is.True);
                        Assert.That(card.GetMedia(1), Is.SameAs(kept));
                    });
                    softSucceededAfterReset = card.Eject(0, EjectKind.Soft);
                });
            card.Mount(0, reading, "/tmp/read.hdv", removable: true);
            PlantProdosRead(machine.Cpu, slot: 7, buffer: BlockBuffer);
            RunPlantedCall(machine);

            Assert.Multiple(() =>
            {
                Assert.That(softBlockedWhileBusy, Is.True);
                Assert.That(softSucceededAfterReset, Is.True);
                Assert.That(card.GetUnit(1).HasMedia, Is.True);
                Assert.That(card.GetUnit(1).DiskSwitched, Is.True);
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies replacing a removable unit with a fixed one while off clears status bit 7.
    /// </summary>
    [Test]
    public void ReplaceRemovableWhileOff_ClearsStatusBit7()
    {
        string root = CreateTempRoot();
        try
        {
            using IMachine machine = Build(root, Card(7, """{ "drives": [ { "unit": 1, "kind": "harddisk", "removable": true } ] }"""));
            ICpu cpu = machine.Cpu;
            Assert.That(cpu.Read8(0xC7FE) & 0x80, Is.EqualTo(0x80));

            CardIn(machine, 7).Mount(0, new RamBlockMedia(blockCount: 4), null, removable: false);

            Assert.Multiple(() =>
            {
                Assert.That(cpu.Read8(0xC7FE) & 0x80, Is.EqualTo(0));
                Assert.That(cpu.Read8(0xC7FE), Is.EqualTo(0x0F));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies eject reports success before a deferring dispatcher runs the state change.
    /// </summary>
    [Test]
    public void Eject_DeferredDispatcher_ReturnsTrueBeforeMediaLeaves()
    {
        var card = new SmartPortCard(Generator.Log().Object);
        var dispatcher = new DeferredDispatcher();
        card.Initialize(dispatcher);
        var media = new RamBlockMedia(blockCount: 4);
        card.AddUnit(Declaration(unit: 1, removable: true), media, "/tmp/eject.hdv");

        bool ejected = card.Eject(0, EjectKind.Soft);

        Assert.Multiple(() =>
        {
            Assert.That(ejected, Is.True);
            Assert.That(card.GetMedia(0), Is.SameAs(media));
            Assert.That(dispatcher.PostedCount, Is.EqualTo(1));
        });

        dispatcher.Run();
        Assert.That(card.GetMedia(0), Is.Null);
    }

    /// <summary>
    /// Verifies a force eject flushes and logs once when the dispatcher has not run yet.
    /// </summary>
    [Test]
    public void Eject_ForceFlushFailure_LogsOnceWhenDispatcherDefers()
    {
        var sink = new LogSink();
        using Logger logger = new LoggerConfiguration().MinimumLevel.Debug().WriteTo.Sink(sink).CreateLogger();
        var card = new SmartPortCard(logger);
        var dispatcher = new DeferredDispatcher();
        card.Initialize(dispatcher);
        var media = new RamBlockMedia(blockCount: 4, throwOnFlush: true);
        card.AddUnit(Declaration(unit: 1, removable: true), media, "/tmp/force.hdv");

        bool ejected = card.Eject(0, EjectKind.Force);

        Assert.Multiple(() =>
        {
            Assert.That(ejected, Is.True);
            Assert.That(card.GetMedia(0), Is.SameAs(media));
            Assert.That(media.FlushCount, Is.EqualTo(1));
            Assert.That(sink.Warnings, Is.EqualTo(1));
        });

        dispatcher.Run();
        Assert.Multiple(() =>
        {
            Assert.That(card.GetMedia(0), Is.Null);
            Assert.That(media.FlushCount, Is.EqualTo(1));
            Assert.That(sink.Warnings, Is.EqualTo(1));
        });
    }

    /// <summary>
    /// Verifies mount validation throws <see cref="ArgumentException"/> on the caller thread.
    /// </summary>
    [Test]
    public void Mount_InvalidUnit_ThrowsArgumentExceptionBeforePost()
    {
        var card = new SmartPortCard(Generator.Log().Object);
        var dispatcher = new DeferredDispatcher();
        card.Initialize(dispatcher);

        Assert.That(
            () => card.Mount(0, new RamBlockMedia(blockCount: 4), null, removable: true),
            Throws.TypeOf<ArgumentException>().With.Message.Contains("not configured"));
        Assert.That(dispatcher.PostedCount, Is.EqualTo(0));

        card.AddUnit(Declaration(unit: 1, removable: true), media: null, imagePath: null);
        Assert.Multiple(() =>
        {
            Assert.That(
                () => card.Mount(0, new RamBlockMedia(blockCount: 4, blockSize: 256), null, removable: true),
                Throws.TypeOf<ArgumentException>().With.Message.Contains("block size"));
            Assert.That(
                () => card.Mount(0, new RamBlockMedia(blockCount: 65536), null, removable: true),
                Throws.TypeOf<ArgumentException>().With.Message.Contains("block count"));
            Assert.That(dispatcher.PostedCount, Is.EqualTo(0));
        });
    }

    /// <summary>
    /// Verifies explicit flush writes and replaces the RAM save image.
    /// </summary>
    [Test]
    public void Flush_WritesSaveImageAtomically_ReplacesExistingFile()
    {
        string root = CreateTempRoot();
        try
        {
            string savePath = Path.Join(root, "ram.po");
            File.WriteAllBytes(savePath, Enumerable.Repeat((byte)0x3D, 1024).ToArray());
            using IMachine machine = Build(
                root,
                Card(7, """{ "drives": [ { "unit": 1, "kind": "ram", "backing": "ram", "blocks": 2, "saveImage": "ram.po" } ] }"""));
            Power(machine);
            ICpu cpu = machine.Cpu;
            FillGuest(cpu, BlockBuffer, 512, 0xA7);
            PlantProdosWrite(cpu, slot: 7, buffer: BlockBuffer, block: 1);
            RunPlantedCall(machine);
            CardIn(machine, 7).Flush(0);

            byte[] written = File.ReadAllBytes(savePath);
            Assert.Multiple(() =>
            {
                Assert.That(written.Length, Is.EqualTo(1024));
                Assert.That(written.Take(512), Is.All.EqualTo(0x00));
                Assert.That(written.Skip(512), Is.All.EqualTo(0xA7));
            });

            AssertTwoImgSaveReplaces(root, "ram.2mg");
            AssertTwoImgSaveReplaces(root, "ram.2img");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies explicit flush save failures throw IO/Unauthorized exceptions.
    /// </summary>
    [Test]
    public void Flush_Failure_Throws()
    {
        string root = CreateTempRoot();
        try
        {
            string blocker = Path.Join(root, "blocked");
            File.WriteAllText(blocker, "not-a-directory");
            using IMachine machine = Build(
                root,
                Card(7, """{ "drives": [ { "unit": 1, "kind": "ram", "backing": "ram", "blocks": 2, "saveImage": "blocked/ram.po" } ] }"""));
            SmartPortCard card = CardIn(machine, 7);
            Assert.That(
                () => card.Flush(0),
                Throws.TypeOf<IOException>().Or.TypeOf<UnauthorizedAccessException>());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies power-off propagates save failures from RAM flush.
    /// </summary>
    [Test]
    public void PowerOff_SaveFailure_Throws()
    {
        string root = CreateTempRoot();
        try
        {
            string blocker = Path.Join(root, "blocked");
            File.WriteAllText(blocker, "not-a-directory");
            using IMachine machine = Build(
                root,
                Card(7, """{ "drives": [ { "unit": 1, "kind": "ram", "backing": "ram", "blocks": 2, "saveImage": "blocked/ram.po" } ] }"""));
            Assert.That(
                () => machine.PowerOffAsync().GetAwaiter().GetResult(),
                Throws.TypeOf<IOException>().Or.TypeOf<UnauthorizedAccessException>());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies SmartPort and machine dispose log save failures without throwing.
    /// </summary>
    [Test]
    public void Dispose_SaveFailure_LogsAndDoesNotThrow()
    {
        string root = CreateTempRoot();
        try
        {
            var sink = new LogSink();
            using Logger logger = new LoggerConfiguration().MinimumLevel.Debug().WriteTo.Sink(sink).CreateLogger();
            string blocker = Path.Join(root, "blocked");
            File.WriteAllText(blocker, "not-a-directory");
            string savePath = Path.Join(blocker, "ram.po");

            var card = new SmartPortCard(logger);
            card.AddUnit(
                new DriveDeclaration(1, VolumeKind.Ram, VolumeBacking.Ram, null, savePath, 2, false, false),
                new RamVolumeMedia(2, writeProtected: false, savePath),
                null);
            Assert.DoesNotThrow(card.Dispose);

            using IMachine machine = Build(
                root,
                logger,
                Card(7, """{ "drives": [ { "unit": 1, "kind": "ram", "backing": "ram", "blocks": 2, "saveImage": "blocked/ram.po" } ] }"""));
            Assert.DoesNotThrow(machine.Dispose);
            Assert.That(sink.Warnings, Is.GreaterThanOrEqualTo(1));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies machine dispose persists RAM saves even without power off.
    /// </summary>
    [Test]
    public void MachineDispose_WritesSaveImage()
    {
        string root = CreateTempRoot();
        try
        {
            string savePath = Path.Join(root, "ram.po");
            using IMachine machine = Build(
                root,
                Card(7, """{ "drives": [ { "unit": 1, "kind": "ram", "backing": "ram", "blocks": 2, "saveImage": "ram.po" } ] }"""));
            Power(machine);
            ICpu cpu = machine.Cpu;
            FillGuest(cpu, BlockBuffer, 512, 0x66);
            PlantProdosWrite(cpu, slot: 7, buffer: BlockBuffer, block: 1);
            RunPlantedCall(machine);
            machine.Dispose();

            byte[] written = File.ReadAllBytes(savePath);
            Assert.That(written.Skip(512), Is.All.EqualTo(0x66));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies host eject and guest control $04 are rejected for fixed RAM units.
    /// </summary>
    [Test]
    public void RamUnit_GuestEjectAndControl04_Rejected()
    {
        string root = CreateTempRoot();
        try
        {
            using IMachine machine = Build(
                root,
                Card(7, """{ "drives": [ { "unit": 1, "kind": "ram", "backing": "ram", "blocks": 2 } ] }"""));
            Power(machine);
            SmartPortCard card = CardIn(machine, 7);
            ICpu cpu = machine.Cpu;
            bool ejected = card.Eject(0, EjectKind.Soft);

            PlantExtendedInline(cpu, SmartPortCommand.ExtendedControl);
            WriteExtendedControlList(cpu, unit: 1, controlCode: 0x04);
            RunPlantedCall(machine);

            Assert.Multiple(() =>
            {
                Assert.That(ejected, Is.False);
                AssertExtendedResult(cpu, SmartPortError.BadCommand);
                Assert.That(card.GetUnit(0).HasMedia, Is.True);
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies using the same path for image and saveImage persists guest writes across rebuild.
    /// </summary>
    [Test]
    public void ImageAndSaveImageSamePath_FlushPersistsGuestWrites()
    {
        string root = CreateTempRoot();
        try
        {
            string imagePath = Path.Join(root, "ram.po");
            File.WriteAllBytes(imagePath, new byte[1024]);
            using (IMachine machine = Build(
                root,
                Card(7, """{ "drives": [ { "unit": 1, "kind": "ram", "backing": "ram", "image": "ram.po", "saveImage": "ram.po" } ] }""")))
            {
                Power(machine);
                ICpu cpu = machine.Cpu;
                FillGuest(cpu, BlockBuffer, 512, 0xB4);
                PlantProdosWrite(cpu, slot: 7, buffer: BlockBuffer, block: 1);
                RunPlantedCall(machine);
                CardIn(machine, 7).Flush(0);
            }

            using IMachine reloaded = Build(
                root,
                Card(7, """{ "drives": [ { "unit": 1, "kind": "ram", "backing": "ram", "image": "ram.po", "saveImage": "ram.po" } ] }"""));
            Power(reloaded);
            ICpu readCpu = reloaded.Cpu;
            FillGuest(readCpu, BlockBuffer, 512, 0x00);
            PlantProdosRead(readCpu, slot: 7, buffer: BlockBuffer, block: 1);
            RunPlantedCall(reloaded);
            Assert.That(ReadGuest(readCpu, BlockBuffer, 512), Is.All.EqualTo(0xB4));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies write-protected RAM rejects guest writes and flush still persists the unchanged image.
    /// </summary>
    [Test]
    public void WriteProtect_RejectsGuestWrite_FlushStillWritesSaveImage()
    {
        string root = CreateTempRoot();
        try
        {
            string imagePath = Path.Join(root, "seed.po");
            byte[] original = Enumerable.Repeat((byte)0x39, 1024).ToArray();
            File.WriteAllBytes(imagePath, original);
            using IMachine machine = Build(
                root,
                Card(7, """{ "drives": [ { "unit": 1, "kind": "ram", "backing": "ram", "image": "seed.po", "saveImage": "saved.po", "writeProtect": true } ] }"""));
            Power(machine);
            ICpu cpu = machine.Cpu;
            FillGuest(cpu, BlockBuffer, 512, 0x7E);
            PlantProdosWrite(cpu, slot: 7, buffer: BlockBuffer, block: 1);
            RunPlantedCall(machine);
            Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.WriteProtected));

            CardIn(machine, 7).Flush(0);
            byte[] saved = File.ReadAllBytes(Path.Join(root, "saved.po"));
            Assert.That(saved, Is.EqualTo(original));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>A one-unit Floppy525 card sets <c>$CnFE</c> bit 7, returns STATUS $00 no-media bytes, and returns the FLOPPY525 DIB.</summary>
    [Test]
    public void Floppy525_EmptyBay_ReportsRemovableIdentity()
    {
        string root = CreateTempRoot();
        try
        {
            using IMachine machine = Build(root, Card(7, """{ "drives": [ { "unit": 1, "kind": "floppy525" } ] }"""));
            Power(machine);
            ICpu cpu = machine.Cpu;
            Assert.That(cpu.Read8(0xC7FE), Is.EqualTo(0x8F));

            FillGuest(cpu, BlockBuffer, 8, 0xEE);
            PlantStandardStatus(cpu, unit: 1, buffer: BlockBuffer, statusCode: 0x00);
            RunPlantedCall(machine);
            Assert.Multiple(() =>
            {
                Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.Ok));
                Assert.That(cpu.Read8(BlockBuffer), Is.EqualTo(0xE8));
                Assert.That(cpu.Read8(BlockBuffer + 1), Is.EqualTo(0x00));
                Assert.That(cpu.Read8(BlockBuffer + 2), Is.EqualTo(0x00));
                Assert.That(cpu.Read8(BlockBuffer + 3), Is.EqualTo(0x00));
                Assert.That(ReadGuest(cpu, (ushort)(BlockBuffer + 4), 4), Is.All.EqualTo(0xEE));
            });

            PlantStandardStatus(cpu, unit: 1, buffer: BlockBuffer, statusCode: 0x03);
            RunPlantedCall(machine);
            Assert.Multiple(() =>
            {
                Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.Ok));
                Assert.That(cpu.Read8(BlockBuffer + 21), Is.EqualTo(0x0A));
                Assert.That(cpu.Read8(BlockBuffer + 22), Is.EqualTo(0xC0));
                Assert.That(cpu.Read8(BlockBuffer + 23), Is.EqualTo(0x00));
                Assert.That(cpu.Read8(BlockBuffer + 24), Is.EqualTo(0x01));
                Assert.That(ReadAscii(cpu, BlockBuffer + 5, 9), Is.EqualTo("FLOPPY525"));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>ProDOS and SmartPort reads and writes succeed on an 800K Floppy35 unit.</summary>
    [Test]
    public void Floppy35_800K_ProdosAndSmartPortReadWrite()
    {
        string root = CreateTempRoot();
        try
        {
            WriteHdv(root, "floppy.hdv", fill: 0x21, blocks: 1600);
            using IMachine machine = Build(root, Card(7, """{ "drives": [ { "unit": 1, "kind": "floppy35", "image": "floppy.hdv" } ] }"""));
            Power(machine);
            ICpu cpu = machine.Cpu;
            PlantProdosRead(cpu, slot: 7, buffer: BlockBuffer, block: 4);
            RunPlantedCall(machine);
            Assert.That(cpu.Read8(BlockBuffer), Is.EqualTo(0x21));

            FillGuest(cpu, BlockBuffer, 512, 0x5C);
            PlantProdosWrite(cpu, slot: 7, buffer: BlockBuffer, block: 4);
            RunPlantedCall(machine);
            Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.Ok));

            FillGuest(cpu, BlockBuffer, 512, 0x00);
            PlantSmartPortRead(cpu, BlockBuffer);
            cpu.Poke8(ParameterList + 4, 4);
            RunPlantedCall(machine);
            Assert.Multiple(() =>
            {
                Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.Ok));
                Assert.That(cpu.Read8(BlockBuffer), Is.EqualTo(0x5C));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Boots a synthetic non-removable hard-disk image from the slot-7 clean-room firmware.
    /// </summary>
    [Test]
    public void SyntheticBoot_HardDiskSlot7_Enters0801WithSlotXAndStops()
    {
        string root = CreateTempRoot();
        try
        {
            const byte marker = 0xC7;
            const int slot = 7;
            SyntheticBootSupport.WriteSyntheticBootBlockImage(root, "hard.hdv", blockCount: 2, marker);
            using IMachine machine = Build(root, Card(slot, """{ "drives": [ { "unit": 1, "kind": "harddisk", "image": "hard.hdv" } ] }"""));
            Power(machine);

            SyntheticBootSupport.AssertSyntheticBoot(machine, slot, marker);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Boots a synthetic host-backed RAM volume from the clean-room firmware.
    /// </summary>
    [Test]
    public void SyntheticBoot_RamVolume_Enters0801WithSlotXAndStops()
    {
        string root = CreateTempRoot();
        try
        {
            const byte marker = 0x62;
            const int slot = 6;
            SyntheticBootSupport.WriteSyntheticBootBlockImage(root, "ram.po", blockCount: 2, marker);
            using IMachine machine = Build(
                root,
                Card(slot, """{ "drives": [ { "unit": 1, "kind": "ram", "backing": "ram", "image": "ram.po" } ] }"""));
            Power(machine);

            SyntheticBootSupport.AssertSyntheticBoot(machine, slot, marker);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Boots the block view of a synthetic listed-size Floppy525 image from the clean-room firmware.
    /// </summary>
    [Test]
    public void SyntheticBoot_Floppy525_Enters0801WithSlotXAndStops()
    {
        string root = CreateTempRoot();
        try
        {
            const byte marker = 0x45;
            const int slot = 4;
            int blockCount = BlockDriveMediaSizes.Floppy525[0];
            SyntheticBootSupport.WriteSyntheticBootBlockImage(root, "floppy525.po", blockCount, marker);
            using IMachine machine = Build(
                root,
                Card(slot, """{ "drives": [ { "unit": 1, "kind": "floppy525", "image": "floppy525.po" } ] }"""));
            Power(machine);

            SyntheticBootSupport.AssertSyntheticBoot(machine, slot, marker);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Boots the clean-room slot firmware from <c>$C500</c> on a removable Floppy35 unit whose media is present at build time.
    /// </summary>
    /// <param name="blockCount">Floppy35 block count from <see cref="BlockDriveMediaSizes.Floppy35"/>.</param>
    [TestCaseSource(nameof(Floppy35BootBlockCounts))]
    public void Floppy35SyntheticBoot_MediaAtBuild_Enters0801WithSlotXAndStops(int blockCount)
    {
        string root = CreateTempRoot();
        try
        {
            const byte marker = 0xA6;
            const int slot = 5;
            SyntheticBootSupport.WriteSyntheticBootBlockImage(root, "floppy.hdv", blockCount, marker);
            using IMachine machine = Build(root, Card(slot, """{ "drives": [ { "unit": 1, "kind": "floppy35", "image": "floppy.hdv" } ] }"""));
            Power(machine);
            SyntheticBootSupport.AssertSyntheticBoot(machine, slot, marker);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Boots the clean-room slot firmware from <c>$C500</c> after <see cref="IMachineIoSession.MountDisk(int, int, string, bool)"/> fills an empty Floppy35 unit.
    /// </summary>
    /// <param name="blockCount">Floppy35 block count from <see cref="BlockDriveMediaSizes.Floppy35"/>.</param>
    [TestCaseSource(nameof(Floppy35BootBlockCounts))]
    public void Floppy35SyntheticBoot_InsertThenBoot_Enters0801WithSlotXAndStops(int blockCount)
    {
        string root = CreateTempRoot();
        try
        {
            const byte marker = 0xB4;
            const int slot = 5;
            string imagePath = SyntheticBootSupport.WriteSyntheticBootBlockImage(root, "floppy.hdv", blockCount, marker);

            // The context owns the image handle. Declare it first so the machine disposes while the file is still open.
            using DebugContext context = CreateDiskSession();
            using IMachine machine = Build(root, Card(slot, """{ "drives": [ { "unit": 1, "kind": "floppy35" } ] }"""));
            context.AttachMachine(machine);
            IMachineIoSession session = new MachineDebugSession(context);
            session.MountDisk(slot, drive: 1, imagePath);
            BlockUnitSnapshot mounted = CardIn(machine, slot).GetUnit(0);
            Assert.Multiple(() =>
            {
                Assert.That(mounted.HasMedia, Is.True);
                Assert.That(mounted.BlockCount, Is.EqualTo(blockCount));
                Assert.That(mounted.ImagePath, Is.EqualTo(Path.GetFullPath(imagePath)));
            });

            Power(machine);
            SyntheticBootSupport.AssertSyntheticBoot(machine, slot, marker);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// A pending boot unit swaps logical unit 1 with unit 3 for both ProDOS and SmartPort reads.
    /// </summary>
    [Test]
    public void FirmwareBoot_PendingUnit3_KeepsBootVolumeOnLogicalUnit1AndSwapsUnit3()
    {
        string root = CreateTempRoot();
        try
        {
            const int slot = 5;
            WriteMarkedBootImage(root, "unit1.hdv", 0x11);
            WriteMarkedBootImage(root, "unit3.hdv", 0x33);
            using IMachine machine = Build(
                root,
                Card(slot, """{ "drives": [ { "unit": 1, "image": "unit1.hdv" }, { "unit": 3, "image": "unit3.hdv" } ] }"""));
            Power(machine);
            CardIn(machine, slot).SetPendingBootUnit(3);
            ICpu cpu = machine.Cpu;

            bool reachedBootEntry = SyntheticBootSupport.RunBootToEntry(machine, slot);
            Assert.That(reachedBootEntry, Is.True, "Boot did not reach $0801.");
            Assert.Multiple(() =>
            {
                Assert.That(cpu.Read8(0x0800), Is.EqualTo(0x33));
                Assert.That(cpu.Read8(0x0802), Is.EqualTo(0x33));
                Assert.That(cpu.Read8(0x0043), Is.EqualTo((byte)(slot << 4)));
                Assert.That(cpu.Registers.X.GetByte(), Is.EqualTo((byte)(slot << 4)));
            });

            PlantProdosRead(cpu, slot: 5, buffer: BlockBuffer, block: 0);
            RunPlantedCall(machine);
            Assert.That(ReadGuest(cpu, BlockBuffer, 1)[0], Is.EqualTo(0x33));

            PlantProdosRead(cpu, slot: 5, buffer: BlockBuffer, block: 0);
            cpu.Poke8(0x43, 0x20);
            RunPlantedCall(machine);
            Assert.That(ReadGuest(cpu, BlockBuffer, 1)[0], Is.EqualTo(0x11));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Without a pending unit, the same firmware reads block 0 of unit 1.
    /// </summary>
    [Test]
    public void FirmwareBoot_NoPendingUnit_ReadsUnit1BlockZero()
    {
        string root = CreateTempRoot();
        try
        {
            const int slot = 5;
            WriteMarkedBootImage(root, "unit1.hdv", 0x11);
            WriteMarkedBootImage(root, "unit3.hdv", 0x33);
            using IMachine machine = Build(
                root,
                Card(slot, """{ "drives": [ { "unit": 1, "image": "unit1.hdv" }, { "unit": 3, "image": "unit3.hdv" } ] }"""));
            Power(machine);
            ICpu cpu = machine.Cpu;

            bool reachedBootEntry = SyntheticBootSupport.RunBootToEntry(machine, slot);
            Assert.That(reachedBootEntry, Is.True, "Boot did not reach $0801.");
            Assert.That(cpu.Read8(0x0800), Is.EqualTo(0x11));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Direct entry skips an empty unit and boots the first later mounted unit.
    /// </summary>
    [Test]
    public void DirectBoot_EmptyFirstUnit_BootsLaterMedia()
    {
        string root = CreateTempRoot();
        try
        {
            const int slot = 5;
            WriteMarkedBootImage(root, "unit2.hdv", 0x33);
            using IMachine machine = Build(
                root,
                Card(
                    slot,
                    """
                    {
                      "drives": [
                        { "unit": 1, "kind": "floppy35", "removable": true },
                        { "unit": 2, "kind": "harddisk", "image": "unit2.hdv" }
                      ]
                    }
                    """));
            Power(machine);
            ICpu cpu = machine.Cpu;

            bool reachedBootEntry = SyntheticBootSupport.RunBootToEntry(machine, slot);
            Assert.That(reachedBootEntry, Is.True, "Boot did not reach $0801.");
            Assert.Multiple(() =>
            {
                Assert.That(cpu.Read8(0x0800), Is.EqualTo(0x33));
                Assert.That(cpu.Registers.X.GetByte(), Is.EqualTo((byte)(slot << 4)));
                Assert.That(cpu.Read8(0x002B), Is.EqualTo((byte)(slot << 4)));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Machine reset clears an active pending-unit swap.
    /// </summary>
    [Test]
    public void PendingUnitSwap_Reset_ClearsSwap()
    {
        string root = CreateTempRoot();
        try
        {
            const int slot = 5;
            WriteMarkedBootImage(root, "unit1.hdv", 0x11);
            WriteMarkedBootImage(root, "unit3.hdv", 0x33);
            using IMachine machine = Build(
                root,
                Card(slot, """{ "drives": [ { "unit": 1, "image": "unit1.hdv" }, { "unit": 3, "image": "unit3.hdv" } ] }"""));
            Power(machine);
            SmartPortCard card = CardIn(machine, slot);
            ICpu cpu = machine.Cpu;

            card.SetPendingBootUnit(3);
            Assert.That(SyntheticBootSupport.RunBootToEntry(machine, slot), Is.True, "Boot did not reach $0801.");
            Assert.That(cpu.Read8(0x0800), Is.EqualTo(0x33));

            machine.Reset();
            PlantProdosRead(cpu, slot: 5, buffer: BlockBuffer, block: 0);
            RunPlantedCall(machine);
            Assert.That(ReadGuest(cpu, BlockBuffer, 1)[0], Is.EqualTo(0x11));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies a non-scan failure in a SmartPort firmware image reboots through the reset vector.
    /// </summary>
    [Test]
    public void Floppy35SyntheticBoot_EmptyUnit_NonScan_Reboots()
    {
        using IMachine machine = EmptySmartPort();
        Power(machine);
        BlockBootFailureSupport.AssertReboots(machine, slot: 5, validPowerUp: true);
    }

    /// <summary>
    /// Verifies an already-invalid SmartPort power-up byte stays invalid after the reboot.
    /// </summary>
    [Test]
    public void Floppy35SyntheticBoot_EmptyUnit_NonScan_RebootsWhenPowerUpAlreadyInvalid()
    {
        using IMachine machine = EmptySmartPort();
        Power(machine);
        BlockBootFailureSupport.AssertReboots(machine, slot: 5, validPowerUp: false);
    }

    /// <summary>
    /// Verifies a second SmartPort non-scan failure inside the window warm-starts BASIC.
    /// </summary>
    [Test]
    public void Floppy35SyntheticBoot_EmptyUnit_NonScan_SecondFailureWithinWindow_WarmStartsBasic()
    {
        var warnings = new List<string>();
        using IMachine machine = EmptySmartPort(BlockBootFailureSupport.CreateLogger(warnings));
        Power(machine);
        BlockBootFailureSupport.AssertSecondFailureWarmStarts(machine, slot: 5, warnings);
    }

    /// <summary>
    /// Verifies a second SmartPort non-scan failure after the window reboots again.
    /// </summary>
    [Test]
    public void Floppy35SyntheticBoot_EmptyUnit_NonScan_SecondFailureAfterWindow_Reboots()
    {
        using IMachine machine = EmptySmartPort();
        Power(machine);
        BlockBootFailureSupport.AssertSecondFailureAfterWindowReboots(machine, slot: 5);
    }

    /// <summary>
    /// Verifies soft RESET keeps the SmartPort reboot window.
    /// </summary>
    [Test]
    public void Floppy35SyntheticBoot_EmptyUnit_NonScan_SoftReset_KeepsGuard()
    {
        using IMachine machine = EmptySmartPort();
        Power(machine);
        BlockBootFailureSupport.AssertSoftResetKeepsGuard(machine, slot: 5);
    }

    /// <summary>
    /// Verifies power-off and power-on clear the SmartPort reboot window.
    /// </summary>
    [Test]
    public void Floppy35SyntheticBoot_EmptyUnit_NonScan_PowerCycle_ClearsGuard()
    {
        using IMachine machine = EmptySmartPort();
        Power(machine);
        BlockBootFailureSupport.AssertPowerCycleClearsGuard(machine, slot: 5);
    }

    /// <summary>
    /// Verifies a scan-initiated empty SmartPort unit still returns to $FABA.
    /// </summary>
    [Test]
    public void Floppy35SyntheticBoot_EmptyUnit_Scan_ReturnsToMonitor()
    {
        using IMachine machine = EmptySmartPort();
        Power(machine);
        BlockBootFailureSupport.AssertScanGivesUp(machine, slot: 5);
    }

    /// <summary>
    /// Opt-in boot of a user-supplied ProDOS image on a machine whose <c>$D000</c> window is that user's system ROM.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="ExplicitAttribute"/> keeps this test out of CI. A missing ROM or image is
    /// <see cref="Assume"/> (Inconclusive): the files are preconditions, not a failed boot.
    /// </para>
    /// <para>
    /// Set <c>BMS_APPLE_ROM_PATH</c> to one system ROM (absolute path or <c>library://roms/...</c>).
    /// When that variable is unset, the test loads <c>library://roms/a2-enh-system.rom</c> and
    /// <c>library://roms/a2-enh-monitor.rom</c> from <c>~/.backpocket</c>, the same pair as
    /// <c>pocket2e-a2-enh</c>. If that pair is absent it uses <c>library://roms/apple2e.rom</c>.
    /// A file of 16384 bytes or more is a <c>$C000</c> image; the motherboard window is the
    /// <c>$D000-$FFFF</c> slice. <c>BMS_PRODOS_35_IMAGE_PATH</c> overrides
    /// <c>library://disks/prodos-800k.po</c>. The card is entered at <c>$C500</c>.
    /// </para>
    /// </remarks>
    [Test]
    [Explicit("Requires a user-supplied system ROM and ProDOS image. CI does not run this test.")]
    public void Floppy35SyntheticBoot_OptIn_UserSuppliedProDosImage()
    {
        const int slot = 5;
        byte[] systemRom = LoadUserSystemRom(Environment.GetEnvironmentVariable("BMS_APPLE_ROM_PATH"));
        string imagePath = ResolveUserPath(Environment.GetEnvironmentVariable("BMS_PRODOS_35_IMAGE_PATH"), ProdosImageUri);
        Assume.That(File.Exists(imagePath), $"Missing user-supplied ProDOS image path: {imagePath}");
        byte[] block = ReadFirstBlock(imagePath);

        string root = CreateTempRoot();
        try
        {
            string mountedName = $"prodos{Path.GetExtension(imagePath)}";
            string mountedPath = Path.Join(root, mountedName);
            File.Copy(imagePath, mountedPath);
            string stagedRom = Path.Join(root, "system-rom.bin");
            File.WriteAllBytes(stagedRom, systemRom);
            using IMachine machine = BuildWithSystemRom(
                root,
                stagedRom,
                Card(slot, $$"""{ "drives": [ { "unit": 1, "kind": "floppy35", "image": "{{mountedName}}" } ] }"""));
            Power(machine);
            ICpu cpu = machine.Cpu;
            AssertBusBytes(cpu, 0xD000, systemRom);

            bool reachedBootEntry = SyntheticBootSupport.RunBootToEntry(machine, slot);
            Assert.That(reachedBootEntry, Is.True, "Boot did not reach $0801.");
            Assert.Multiple(() =>
            {
                Assert.That(cpu.GetPC(), Is.EqualTo((uint)SyntheticBootSupport.BootEntry));
                Assert.That(cpu.Registers.X.GetByte(), Is.EqualTo((byte)(slot << 4)));
                AssertBusBytes(cpu, SyntheticBootSupport.BootEntry - 1, block);
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Opt-in boot of a user-supplied ProDOS hard-disk image and system ROM.
    /// </summary>
    [Test]
    [Explicit("Requires a user-supplied system ROM and ProDOS hard-disk image. CI does not run this test.")]
    public void HardDiskSyntheticBoot_OptIn_UserSuppliedProDosImage()
    {
        const int slot = 7;
        byte[] systemRom = LoadUserSystemRom(Environment.GetEnvironmentVariable("BMS_APPLE_ROM_PATH"));
        string imagePath = ResolveUserPath(Environment.GetEnvironmentVariable("BMS_PRODOS_HD_IMAGE_PATH"), ProdosHardDiskImageUri);
        Assume.That(File.Exists(imagePath), $"Missing user-supplied ProDOS hard-disk image path: {imagePath}");
        byte[] block = ReadFirstBlock(imagePath);

        string root = CreateTempRoot();
        try
        {
            string mountedName = $"prodos{Path.GetExtension(imagePath)}";
            string mountedPath = Path.Join(root, mountedName);
            File.Copy(imagePath, mountedPath);
            string stagedRom = Path.Join(root, "system-rom.bin");
            File.WriteAllBytes(stagedRom, systemRom);
            using IMachine machine = BuildWithSystemRom(
                root,
                stagedRom,
                Card(slot, $$"""{ "drives": [ { "unit": 1, "kind": "harddisk", "image": "{{mountedName}}" } ] }"""));
            Power(machine);
            ICpu cpu = machine.Cpu;

            bool reachedBootEntry = SyntheticBootSupport.RunBootToEntry(machine, slot);
            Assert.That(reachedBootEntry, Is.True, "Boot did not reach $0801.");
            Assert.Multiple(() =>
            {
                Assert.That(cpu.Registers.X.GetByte(), Is.EqualTo((byte)(slot << 4)));
                AssertBusBytes(cpu, SyntheticBootSupport.BootEntry - 1, block);
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Opt-in ProDOS 2.x boot check for a six-unit DrivePort without duplicate device mappings.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Set <c>BMS_APPLE_ROM_PATH</c> to the user-supplied Apple IIe system ROM and
    /// <c>BMS_PRODOS_2X_IMAGE_PATH</c> to a bootable ProDOS 8 2.x image (KVERSION
    /// <c>$21</c>-<c>$24</c>, including ProDOS 2.4.x). When the image variable is unset, the test
    /// looks for <c>library://disks/prodos2.po</c> under <c>~/.backpocket</c>. The test is explicit.
    /// It uses assumptions only for missing ROM or image files and for an image that boots a ProDOS
    /// whose KVERSION is outside that range. A boot that stalls (KVERSION <c>$00</c> or DEVCNT
    /// <c>$FF</c>) fails the test.
    /// </para>
    /// <para>
    /// The enhanced IIe needs both halves of its ROM. A single 16K image (<c>$C000-$FFFF</c>)
    /// supplies the system ROM at <c>$D000</c> and the internal ROM at <c>$C100-$CFFF</c>. With
    /// separate files, the test reads <c>library://roms/a2-enh-system.rom</c> plus
    /// <c>library://roms/a2-enh-monitor.rom</c> and <c>library://roms/a2-enh-expansion.rom</c>.
    /// Without the internal ROM the reset path runs through <c>JMP ($03ED)</c> at <c>$C3EF</c> into
    /// empty space and the CPU idles near <c>$C3FA</c> with KVERSION left at 0.
    /// </para>
    /// <para>
    /// Unit 1 is <c>floppy35</c> when the opened image is a 3.5&quot; size of at most 800K
    /// (<see cref="MediaFormats.Apple800K"/>, 1600 blocks), so an 800K <c>.po</c> or <c>.2mg</c>
    /// still mounts as a 3.5&quot; disk. A larger volume is <c>harddisk</c>. That includes a 140K
    /// ProDOS-order <c>.po</c> such as <c>prodos243-master.po</c>, which is staged as <c>.hdv</c> because only
    /// <c>floppy525</c> units take track media. A DOS-order <c>.do</c> or <c>.dsk</c> is skipped, since a hard disk
    /// unit reads it without the sector skew. Units 2-6 are declared as empty <c>floppy35</c> companions
    /// after the boot unit so they never rank ahead of it. Empty removable units answer STATUS code 0
    /// with success and the online bit cleared, which lets ProDOS 2.x include units 3 and up, while
    /// reads and writes on empty bays still return offline.
    /// </para>
    /// <para>
    /// The machine is the enhanced IIe motherboard used by the headless ProDOS boots: enhanced keyboard
    /// and video, game I/O, language card, and extended 80-column card with its expansion ROM.
    /// Power-on resets into the system ROM and the autostart scan boots slot 5.
    /// </para>
    /// <para>
    /// ProDOS 8 Technical Notes #20 and #21: mask <c>DEVLST</c> with <c>$F0</c> before using it.
    /// That nibble is DSSS (drive and slot). The low nibble is not the SmartPort unit number.
    /// ProDOS 2.x keeps units 1 and 2 on the card's own slot, with the firmware entry in
    /// <c>DEVADR</c> (<c>$BF10</c>-<c>$BF2F</c>), and remaps units 3 and up into vacant slots through a
    /// RAM driver in the language card. A real ProDOS 2.4.3 boot of this machine lists
    /// <c>$CB $4B $AB $2B $DB $5B $BF</c> in DEVLST (DEVCNT <c>$06</c>, KVERSION <c>$24</c>). Slot 5
    /// drives 1 and 2 (<c>$5B</c>, <c>$DB</c>) and the slot-2 mirror of units 3 and 4 (<c>$2B</c>,
    /// <c>$AB</c>) all point at the card firmware entry <c>$C580</c>. Units 5 and 6 (<c>$4B</c>,
    /// <c>$CB</c>) use the RAM driver at <c>$FCE6</c>. <c>$BF</c> is <c>/RAM</c>. ProDOS lists at most
    /// 14 devices, so a card with more than 13 units cannot appear completely.
    /// </para>
    /// </remarks>
    [Test]
    [Explicit("Requires user-supplied Apple ROM and ProDOS 2.x image. CI does not run this test.")]
    public void DrivePortProDos2x_OptIn_DevicesAppearExactlyOnce()
    {
        string? romOverride = Environment.GetEnvironmentVariable("BMS_APPLE_ROM_PATH");
        byte[] systemRom = LoadUserSystemRom(romOverride);
        byte[] expansionRom = LoadUserExpansionRom(romOverride);
        string imagePath = ResolveUserPath(
            Environment.GetEnvironmentVariable("BMS_PRODOS_2X_IMAGE_PATH"),
            "library://disks/prodos2.po");
        Assume.That(File.Exists(imagePath), Is.True, $"Missing user-supplied ProDOS 2.x image path: {imagePath}");
        int blockCount = ReadUserImageBlockCount(imagePath);
        string bootKind = ProdosDrivePortBootKind(blockCount);
        Assume.That(
            bootKind != "harddisk" || !ProdosTrackImageExtensions.Contains(Path.GetExtension(imagePath)) || IsProdosOrderImage(imagePath),
            $"A DOS-order track image cannot boot as a hard disk. Supply a ProDOS-order image: {imagePath}");

        string root = CreateTempRoot();
        try
        {
            string mountedName = $"prodos2{ProdosStagedImageExtension(imagePath, bootKind)}";
            File.Copy(imagePath, Path.Join(root, mountedName));
            string stagedRom = Path.Join(root, "system-rom.bin");
            File.WriteAllBytes(stagedRom, systemRom);
            string stagedExpansionRom = Path.Join(root, "expansion-rom.bin");
            File.WriteAllBytes(stagedExpansionRom, expansionRom);
            using JsonDocument config = JsonDocument.Parse(
                $$"""
                {
                  "maxUnits": {{ProdosDrivePortUnitCount}},
                  "drives": [
                    { "unit": 1, "kind": "{{bootKind}}", "image": "{{mountedName}}" },
                    {{StageProdosCompanionUnits(firstUnit: 2, lastUnit: ProdosDrivePortUnitCount)}}
                  ]
                }
                """);
            var card = new SlotCardProfile
            {
                Slot = ProdosDrivePortSlot,
                Type = "driveport",
                Config = config.RootElement.Clone(),
            };
            using IMachine machine = BuildWithSystemRom(root, stagedRom, ProdosBootMotherboard(), stagedExpansionRom, card);
            Power(machine);
            using Logger logger = new LoggerConfiguration().CreateLogger();
            using var output = new StringWriter();
            using var error = new StringWriter();
            using var context = new DebugContext(new CommandDispatcher(), output, error);
            context.AttachMachine(machine);
            var session = new MachineDebugSession(context, logger);
            byte[]? devices = RunUntilProdosDeviceListIsStable(session, out byte kernelVersion, out byte deviceCountMinusOne);
            string bootState = $"KVERSION is ${kernelVersion:X2} and DEVCNT is ${deviceCountMinusOne:X2}.";
            if (kernelVersion == 0 || deviceCountMinusOne == 0xFF)
            {
                Assert.Fail($"ProDOS did not boot. {bootState} CPU: {session.GetRegisters()}");
            }

            Assume.That(
                kernelVersion is >= ProdosMinimumKernelVersion and <= ProdosMaximumKernelVersion,
                $"{bootState} ProDOS 2.x installs KVERSION ${ProdosMinimumKernelVersion:X2}-{ProdosMaximumKernelVersion:X2}.");
            if (devices is null)
            {
                Assert.Fail($"ProDOS 2.x did not produce a stable DEVCNT/DEVLST table within the cycle budget. {bootState}");
                return;
            }

            string listed = string.Join(", ", devices.Select(static entry => $"${entry:X2}"));
            byte[] drivePortEntries = devices
                .Where(static entry => (entry & ProdosSlotDriveMask) != ProdosRamDiskSlotDrive)
                .ToArray();
            ushort[] drivePortDrivers = drivePortEntries.Select(entry => ReadProdosDriverAddress(session, entry)).ToArray();
            byte ownSlotHighByte = (byte)(0xC0 + ProdosDrivePortSlot);
            byte[] ownSlotEntries = drivePortEntries
                .Where((_, index) => (drivePortDrivers[index] >> 8) == ownSlotHighByte)
                .ToArray();
            ushort noDeviceDriver = ReadProdosDriverAddress(session, 0);
            ushort[] remappedDrivers = drivePortDrivers
                .Where(driver => (driver >> 8) != ownSlotHighByte)
                .ToArray();

            Assert.Multiple(() =>
            {
                Assert.That(devices, Has.Length.EqualTo(deviceCountMinusOne + 1), $"DEVLST is {listed}.");
                Assert.That(
                    devices.Select(static entry => (byte)(entry & ProdosSlotDriveMask)).ToArray(),
                    Is.Unique,
                    $"DEVLST DSSS values are not unique: {listed}.");
                Assert.That(
                    drivePortEntries,
                    Has.Length.EqualTo(ProdosDrivePortUnitCount),
                    $"Expected every DrivePort unit once. DEVLST is {listed}.");
                Assert.That(
                    ownSlotEntries.Select(static entry => (byte)(entry & ProdosSlotDriveMask)),
                    Does.Contain((byte)(ProdosDrivePortSlot << 4)).And.Contain((byte)(0x80 | (ProdosDrivePortSlot << 4))),
                    $"Units 1 and 2 must stay on slot {ProdosDrivePortSlot} drives 1 and 2 with the firmware entry. DEVLST is {listed}.");
                Assert.That(
                    remappedDrivers,
                    Is.All.EqualTo(remappedDrivers.FirstOrDefault()),
                    $"Remapped units must share one RAM driver. DEVLST is {listed}.");
                Assert.That(
                    remappedDrivers,
                    Is.All.GreaterThanOrEqualTo(ProdosLanguageCardDriverFloor).And.Not.EqualTo(noDeviceDriver),
                    $"Remapped units must use a language-card driver, not the no-device handler. DEVLST is {listed}.");
                foreach (byte entry in devices)
                {
                    Assert.That(
                        ReadProdosDriverAddress(session, entry),
                        Is.Not.EqualTo((ushort)0),
                        $"DEVADR for DEVLST ${entry:X2} is zero.");
                }
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Opt-in ProDOS 2.x boot check for a 140K ProDOS-order image mounted as DrivePort Floppy525 unit 1.
    /// </summary>
    /// <param name="mode">The DrivePort floppy525 mode under test.</param>
    /// <remarks>
    /// Set <c>BMS_APPLE_ROM_PATH</c> to the user-supplied Apple IIe system ROM and
    /// <c>BMS_PRODOS_2X_IMAGE_PATH</c> to a bootable 140K ProDOS-order <c>.po</c>. Missing
    /// files are assumptions; a stalled boot or missing device table fails the test.
    /// <c>auto</c> and <c>block</c> reach the unit through the firmware block driver.
    /// <c>nibble</c> and <c>sector</c> publish a 16-sector Disk II (<c>$CnFF = $00</c>,
    /// <c>$Cn07 = $3C</c>) so ProDOS uses its built-in Disk II driver over the nibble path.
    /// </remarks>
    [TestCase("auto")]
    [TestCase("block")]
    [TestCase("nibble")]
    [TestCase("sector")]
    [Explicit("Requires a user-supplied Apple ROM and 140K ProDOS-order image. CI does not run this test.")]
    public void DrivePortFloppy525ProDos2x_OptIn_Boots(string mode)
    {
        string? romOverride = Environment.GetEnvironmentVariable("BMS_APPLE_ROM_PATH");
        byte[] systemRom = LoadUserSystemRom(romOverride);
        byte[] expansionRom = LoadUserExpansionRom(romOverride);
        string imagePath = ResolveUserPath(
            Environment.GetEnvironmentVariable("BMS_PRODOS_2X_IMAGE_PATH"),
            "library://disks/prodos2.po");
        Assume.That(File.Exists(imagePath), Is.True, $"Missing user-supplied ProDOS 2.x image path: {imagePath}");
        Assume.That(
            Path.GetExtension(imagePath).Equals(".po", StringComparison.OrdinalIgnoreCase),
            $"Expected a ProDOS-order .po image: {imagePath}");
        Assume.That(
            new FileInfo(imagePath).Length,
            Is.EqualTo(MediaFormats.Apple140K.TotalBytes),
            $"Expected a 140K ProDOS-order image: {imagePath}");

        string root = CreateTempRoot();
        try
        {
            File.Copy(imagePath, Path.Join(root, "prodos2.po"));
            string stagedRom = Path.Join(root, "system-rom.bin");
            File.WriteAllBytes(stagedRom, systemRom);
            string stagedExpansionRom = Path.Join(root, "expansion-rom.bin");
            File.WriteAllBytes(stagedExpansionRom, expansionRom);
            using JsonDocument config = JsonDocument.Parse(
                $$"""
                {
                  "drives": [
                    { "unit": 1, "kind": "floppy525", "mode": "{{mode}}", "image": "prodos2.po" }
                  ]
                }
                """);
            var card = new SlotCardProfile
            {
                Slot = ProdosDrivePortSlot,
                Type = "driveport",
                Config = config.RootElement.Clone(),
            };
            using IMachine machine = BuildWithSystemRom(root, stagedRom, ProdosBootMotherboard(), stagedExpansionRom, card);
            Power(machine);
            using Logger logger = new LoggerConfiguration().CreateLogger();
            using var output = new StringWriter();
            using var error = new StringWriter();
            using var context = new DebugContext(new CommandDispatcher(), output, error);
            context.AttachMachine(machine);
            var session = new MachineDebugSession(context, logger);
            byte[]? devices = RunUntilProdosDeviceListIsStable(session, out byte kernelVersion, out byte deviceCountMinusOne);
            string bootState = $"KVERSION is ${kernelVersion:X2} and DEVCNT is ${deviceCountMinusOne:X2}.";
            if (kernelVersion == 0 || deviceCountMinusOne == 0xFF)
            {
                Assert.Fail($"ProDOS did not boot in mode '{mode}'. {bootState} CPU: {session.GetRegisters()}");
            }

            Assume.That(
                kernelVersion is >= ProdosMinimumKernelVersion and <= ProdosMaximumKernelVersion,
                $"{bootState} Expected ProDOS 2.x KVERSION ${ProdosMinimumKernelVersion:X2}-{ProdosMaximumKernelVersion:X2}.");
            Assert.That(
                devices,
                Is.Not.Null.And.Not.Empty,
                $"ProDOS 2.x did not produce a stable DEVCNT/DEVLST table in mode '{mode}'. {bootState}");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies unit 1 stays a 3.5&quot; disk through 800K and becomes a hard disk above that, including 140K.
    /// </summary>
    [Test]
    public void ProdosDrivePortBootKind_SelectsFloppy35OnlyThrough800K()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ProdosDrivePortBootKind(MediaFormats.Apple140K.BlockCount), Is.EqualTo("harddisk"));
            Assert.That(ProdosDrivePortBootKind(MediaFormats.Apple400K.BlockCount), Is.EqualTo("floppy35"));
            Assert.That(ProdosDrivePortBootKind(MediaFormats.Pc720K.BlockCount), Is.EqualTo("floppy35"));
            Assert.That(ProdosDrivePortBootKind(MediaFormats.Apple800K.BlockCount), Is.EqualTo("floppy35"));
            Assert.That(ProdosDrivePortBootKind(MediaFormats.Apple800K.BlockCount + 1), Is.EqualTo("harddisk"));
            Assert.That(ProdosDrivePortBootKind(MediaFormats.Pc1440K.BlockCount), Is.EqualTo("harddisk"));
        });
    }

    /// <summary>
    /// Verifies the ProDOS 2.x opt-in machine builds the motherboard that boot needs.
    /// </summary>
    [Test]
    public void ProdosBootMotherboard_BuildsLanguageCardAndAuxMemory()
    {
        string root = CreateTempRoot();
        try
        {
            string stagedRom = Path.Join(root, "system-rom.bin");
            File.WriteAllBytes(stagedRom, new byte[SystemRomLength]);
            string stagedExpansionRom = Path.Join(root, "expansion-rom.bin");
            File.WriteAllBytes(stagedExpansionRom, new byte[ProdosExpansionRomLength]);
            using JsonDocument config = JsonDocument.Parse("""{ "drives": [ { "unit": 1, "kind": "floppy35" } ] }""");
            var card = new SlotCardProfile
            {
                Slot = 5,
                Type = "driveport",
                Config = config.RootElement.Clone(),
            };
            using IMachine machine = BuildWithSystemRom(root, stagedRom, ProdosBootMotherboard(), stagedExpansionRom, card);
            Power(machine);

            Assert.Multiple(() =>
            {
                Assert.That(machine.GetComponent<LanguageCardDevice>(), Is.Not.Null);
                Assert.That(machine.GetComponent<Extended80ColumnDevice>(), Is.Not.Null);
                Assert.That(machine.GetComponent<AppleIIeKeyboard>(), Is.Not.Null);
                Assert.That(machine.GetComponent<VideoDevice>(), Is.Not.Null);
                Assert.That(machine.GetComponent<GameIOController>(), Is.Not.Null);
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>A DOS-order 140K image mounted on Floppy525 is read and written through the skewed block view.</summary>
    [Test]
    public void Floppy525_DosOrder140K_ReadWriteUsesSectorSkew()
    {
        string root = CreateTempRoot();
        try
        {
            var image = new byte[35 * 16 * 256];
            for (int sector = 0; sector < 16; sector++)
            {
                image[sector * 256] = (byte)(0xA0 + sector);
            }

            File.WriteAllBytes(Path.Join(root, "dos.do"), image);
            using IMachine machine = Build(root, Card(7, """{ "drives": [ { "unit": 1, "kind": "floppy525", "image": "dos.do" } ] }"""));
            Power(machine);
            ICpu cpu = machine.Cpu;
            PlantProdosRead(cpu, slot: 7, buffer: BlockBuffer);
            RunPlantedCall(machine);

            int upperPhysical = SectorSkew.LogicalToPhysical(SectorOrder.ProDos, 1);
            int upperFile = SectorSkew.PhysicalToLogical(SectorOrder.Dos33, upperPhysical);
            Assert.Multiple(() =>
            {
                Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.Ok));
                Assert.That(upperFile, Is.Not.EqualTo(1));
                Assert.That(cpu.Read8(BlockBuffer + 256), Is.EqualTo((byte)(0xA0 + upperFile)));
                Assert.That(cpu.Read8(BlockBuffer + 256), Is.Not.EqualTo(image[256]));
            });

            FillGuest(cpu, BlockBuffer, 512, 0x77);
            PlantProdosWrite(cpu, slot: 7, buffer: BlockBuffer, block: 1);
            RunPlantedCall(machine);
            Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.Ok));
            FillGuest(cpu, BlockBuffer, 512, 0x00);
            PlantProdosRead(cpu, slot: 7, buffer: BlockBuffer, block: 1);
            RunPlantedCall(machine);
            Assert.That(cpu.Read8(BlockBuffer), Is.EqualTo(0x77));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>Guest CONTROL <c>$04</c> soft-ejects an idle Floppy525 unit and STATUS $00 reports no-media bytes.</summary>
    [Test]
    public void Floppy525_Control04_SoftEjects()
    {
        string root = CreateTempRoot();
        try
        {
            File.WriteAllBytes(Path.Join(root, "dos.do"), new byte[35 * 16 * 256]);
            using IMachine machine = Build(root, Card(7, """{ "drives": [ { "unit": 1, "kind": "floppy525", "image": "dos.do" } ] }"""));
            Power(machine);
            ICpu cpu = machine.Cpu;
            PlantExtendedInline(cpu, SmartPortCommand.ExtendedControl);
            WriteExtendedControlList(cpu, unit: 1, controlCode: 0x04);
            RunPlantedCall(machine);
            AssertExtendedResult(cpu, SmartPortError.Ok);
            PlantStandardStatus(cpu, unit: 1, buffer: BlockBuffer, statusCode: 0x00);
            RunPlantedCall(machine);
            Assert.Multiple(() =>
            {
                Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.Ok));
                Assert.That(cpu.Read8(BlockBuffer), Is.EqualTo(0xE8));
                Assert.That(cpu.Read8(BlockBuffer + 1), Is.EqualTo(0x00));
                Assert.That(cpu.Read8(BlockBuffer + 2), Is.EqualTo(0x00));
                Assert.That(cpu.Read8(BlockBuffer + 3), Is.EqualTo(0x00));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static void AssertSlot7Rom(string root, string config, byte status)
    {
        using IMachine machine = Build(root, Card(7, config));
        ICpu cpu = machine.Cpu;
        Assert.Multiple(() =>
        {
            Assert.That(cpu.Read8(0xC701), Is.EqualTo(0x20));
            Assert.That(cpu.Read8(0xC703), Is.EqualTo(0x00));
            Assert.That(cpu.Read8(0xC705), Is.EqualTo(0x03));
            Assert.That(cpu.Read8(0xC707), Is.EqualTo(0x00));
            Assert.That(cpu.Read8(0xC7FB), Is.EqualTo(0x80));
            Assert.That(cpu.Read8(0xC7FC), Is.EqualTo(0x00));
            Assert.That(cpu.Read8(0xC7FD), Is.EqualTo(0x00));
            Assert.That(cpu.Read8(0xC7FF), Is.EqualTo(0x80));
            Assert.That(cpu.Read8(0xC7FE), Is.EqualTo(status));
            Assert.That(cpu.Read8(0xC780), Is.EqualTo(SyntheticBootSupport.StpOpcode));
            Assert.That(cpu.Read8(0xC783), Is.EqualTo(SyntheticBootSupport.StpOpcode));
            Assert.That(cpu.Read8(0xC72B), Is.EqualTo(0xA6));
            Assert.That(cpu.Read8(0xC72C), Is.EqualTo(0x43));
            Assert.That(cpu.Read8(0xC72D), Is.EqualTo(0x4C));
            Assert.That(cpu.Read8(0xC72E), Is.EqualTo(0x01));
            Assert.That(cpu.Read8(0xC72F), Is.EqualTo(0x08));
        });
    }

    private static void AssertBuildNamesSlot(int slot, string config, string excerpt, string? directory)
    {
        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() =>
            Builder().FromProfile(Profile(Card(slot, config)), Resolver(directory)).Build())!;
        Assert.Multiple(() =>
        {
            Assert.That(ex.Message, Does.Contain($"Slot {slot}"));
            Assert.That(ex.Message, Does.Contain(excerpt).IgnoreCase);
        });
    }

    private static ulong ReadCycles(IMachine machine)
    {
        Power(machine);
        ICpu cpu = machine.Cpu;
        PlantProdosRead(cpu, slot: 7, buffer: BlockBuffer);
        CpuStepResult trapped = RunPlantedCall(machine);
        Assert.Multiple(() =>
        {
            Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.Ok));
            Assert.That(cpu.Registers.P.IsCarrySet(), Is.False);
            Assert.That(cpu.Read8(BlockBuffer), Is.EqualTo(0x10));
        });
        return trapped.CyclesConsumed.Value;
    }

    private static CpuStepResult RunPlantedCall(IMachine machine)
    {
        machine.Cpu.SetPC(Program);
        machine.Step();
        return machine.Step();
    }

    private static IMachine EmptySmartPort(ILogger? logger = null)
        => Build(null, logger, Card(5, """{ "drives": [ { "unit": 1, "kind": "floppy35" } ] }"""));

    private static void PlantProdosRead(ICpu cpu, int slot, ushort buffer, ushort block = 0)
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

    private static void PlantProdosWrite(ICpu cpu, int slot, ushort buffer, ushort block = 0)
    {
        cpu.Poke8(0x42, SmartPortCommand.Write);
        cpu.Poke8(0x43, (byte)(slot << 4));
        cpu.Poke8(0x44, (byte)buffer);
        cpu.Poke8(0x45, (byte)(buffer >> 8));
        cpu.Poke8(0x46, (byte)(block & 0xFF));
        cpu.Poke8(0x47, (byte)(block >> 8));
        cpu.Poke8(Program, 0x20);
        cpu.Poke8(Program + 1, 0x80);
        cpu.Poke8(Program + 2, (byte)(0xC0 | slot));
    }

    private static void PlantProdosStatus(ICpu cpu, int slot, ushort buffer)
    {
        cpu.Poke8(0x42, SmartPortCommand.Status);
        cpu.Poke8(0x43, (byte)(slot << 4));
        cpu.Poke8(0x44, (byte)buffer);
        cpu.Poke8(0x45, (byte)(buffer >> 8));
        cpu.Poke8(0x46, 0);
        cpu.Poke8(0x47, 0);
        cpu.Poke8(Program, 0x20);
        cpu.Poke8(Program + 1, 0x80);
        cpu.Poke8(Program + 2, (byte)(0xC0 | slot));
    }

    private static void PlantSmartPortRead(ICpu cpu, ushort buffer)
    {
        cpu.Poke8(Program, 0x20);
        cpu.Poke8(Program + 1, 0x83);
        cpu.Poke8(Program + 2, 0xC7);
        cpu.Poke8(Program + 3, SmartPortCommand.Read);
        cpu.Poke8(Program + 4, (byte)(ParameterList & 0xFF));
        cpu.Poke8(Program + 5, (byte)(ParameterList >> 8));
        cpu.Poke8(ParameterList, 3);
        cpu.Poke8(ParameterList + 1, 1);
        cpu.Poke8(ParameterList + 2, (byte)buffer);
        cpu.Poke8(ParameterList + 3, (byte)(buffer >> 8));
        cpu.Poke8(ParameterList + 4, 0);
        cpu.Poke8(ParameterList + 5, 0);
        cpu.Poke8(ParameterList + 6, 0);
    }

    private static void PlantSmartPortExtendedRead(ICpu cpu, ushort buffer, uint block)
    {
        PlantExtendedInline(cpu, SmartPortCommand.ExtendedRead);
        WriteExtendedDataList(cpu, count: 3, unit: 1, buffer: buffer, block: block);
    }

    private static void PlantExtendedInline(ICpu cpu, byte command, byte bank = 0, byte top = 0)
    {
        cpu.Poke8(Program, 0x20);
        cpu.Poke8(Program + 1, 0x83);
        cpu.Poke8(Program + 2, 0xC7);
        cpu.Poke8(Program + 3, command);
        cpu.Poke8(Program + 4, (byte)(ParameterList & 0xFF));
        cpu.Poke8(Program + 5, (byte)(ParameterList >> 8));
        cpu.Poke8(Program + 6, bank);
        cpu.Poke8(Program + 7, top);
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

    private static void WriteExtendedDataList(ICpu cpu, byte count, byte unit, ushort buffer, uint block, byte bank = 0, byte top = 0)
    {
        cpu.Poke8(ParameterList, count);
        cpu.Poke8(ParameterList + 1, unit);
        cpu.Poke8(ParameterList + 2, (byte)buffer);
        cpu.Poke8(ParameterList + 3, (byte)(buffer >> 8));
        cpu.Poke8(ParameterList + 4, bank);
        cpu.Poke8(ParameterList + 5, top);
        cpu.Poke8(ParameterList + 6, (byte)block);
        cpu.Poke8(ParameterList + 7, (byte)(block >> 8));
        cpu.Poke8(ParameterList + 8, (byte)(block >> 16));
        cpu.Poke8(ParameterList + 9, (byte)(block >> 24));
    }

    private static void WriteExtendedStatusList(ICpu cpu, byte unit, ushort buffer, byte statusCode, byte bank = 0, byte top = 0)
    {
        cpu.Poke8(ParameterList, 3);
        cpu.Poke8(ParameterList + 1, unit);
        cpu.Poke8(ParameterList + 2, (byte)buffer);
        cpu.Poke8(ParameterList + 3, (byte)(buffer >> 8));
        cpu.Poke8(ParameterList + 4, bank);
        cpu.Poke8(ParameterList + 5, top);
        cpu.Poke8(ParameterList + 6, statusCode);
    }

    private static void WriteExtendedControlList(ICpu cpu, byte unit, byte controlCode, byte bank = 0, byte top = 0)
    {
        cpu.Poke8(ParameterList, 3);
        cpu.Poke8(ParameterList + 1, unit);
        cpu.Poke8(ParameterList + 2, 0x00);
        cpu.Poke8(ParameterList + 3, 0x00);
        cpu.Poke8(ParameterList + 4, bank);
        cpu.Poke8(ParameterList + 5, top);
        cpu.Poke8(ParameterList + 6, controlCode);
    }

    private static void WriteExtendedCountedUnit(ICpu cpu, byte count, byte unit)
    {
        cpu.Poke8(ParameterList, count);
        cpu.Poke8(ParameterList + 1, unit);
    }

    private static void AssertExtendedResult(ICpu cpu, byte error)
    {
        Assert.Multiple(() =>
        {
            Assert.That(cpu.GetPC(), Is.EqualTo(0x0308u));
            Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(error));
            Assert.That(cpu.Registers.P.IsCarrySet(), Is.EqualTo(error != SmartPortError.Ok));
        });
    }

    private static void AssertPointerRejected(IMachine machine, ICpu cpu, byte command, Action plantList)
    {
        FillGuest(cpu, BlockBuffer, 16, 0xA5);
        PlantExtendedInline(cpu, command);
        plantList();
        RunPlantedCall(machine);
        AssertExtendedResult(cpu, SmartPortError.UnsupportedAddress);
        Assert.That(ReadGuest(cpu, BlockBuffer, 16), Is.All.EqualTo(0xA5));
    }

    private static ulong MeasureCall(IMachine machine, Action<ICpu> plant, byte expected)
    {
        Power(machine);
        ICpu cpu = machine.Cpu;
        plant(cpu);
        CpuStepResult trapped = RunPlantedCall(machine);
        Assert.Multiple(() =>
        {
            Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(expected));
            Assert.That(cpu.Registers.P.IsCarrySet(), Is.EqualTo(expected != SmartPortError.Ok));
        });
        return trapped.CyclesConsumed.Value;
    }

    private static ulong MeasureExtendedRead(IMachine machine, uint block, byte expected)
        => MeasureCall(
            machine,
            cpu =>
            {
                PlantExtendedInline(cpu, SmartPortCommand.ExtendedRead);
                WriteExtendedDataList(cpu, count: 3, unit: 1, buffer: BlockBuffer, block: block);
            },
            expected);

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
            bytes[index] = cpu.Read8((ushort)(address + index));
        }

        return bytes;
    }

    private static string ReadAscii(ICpu cpu, ushort address, int length)
    {
        var chars = new char[length];
        for (int index = 0; index < length; index++)
        {
            chars[index] = (char)cpu.Read8((ushort)(address + index));
        }

        return new string(chars);
    }

    private static byte[] ReadFileBlock(string path, int block)
    {
        var data = new byte[512];
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        stream.Position = block * 512L;
        int read = stream.Read(data, 0, data.Length);
        Assert.That(read, Is.EqualTo(data.Length));
        return data;
    }

    private static string WriteSparseHdv(string root, string name, int blocks, params (int Block, byte Fill)[] patches)
    {
        string path = Path.Join(root, name);
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        stream.SetLength(blocks * 512L);
        var data = new byte[512];
        foreach ((int block, byte fill) in patches)
        {
            Array.Fill(data, fill);
            stream.Position = block * 512L;
            stream.Write(data, 0, data.Length);
        }

        return path;
    }

    private static void Power(IMachine machine)
    {
        if (machine.State == MachineState.Off)
        {
            machine.PowerOnAsync().GetAwaiter().GetResult();
        }
    }

    private static SmartPortCard CardIn(IMachine machine, int slot)
        => (SmartPortCard)machine.GetComponent<ISlotManager>()!.GetCard(slot)!;

    private static IMachine Build(string? directory, params SlotCardProfile[] cards)
        => Build(directory, logger: null, cards);

    private static IMachine Build(string? directory, ILogger? logger, params SlotCardProfile[] cards)
    {
        MachineBuilder builder = Builder();
        if (logger is not null)
        {
            builder.RegisterSlotCardFactory(
                "smartport",
                (_, cardConfig) => SmartPortCard.FromProfileConfig(cardConfig, logger));
        }

        return builder.FromProfile(Profile(cards), Resolver(directory)).Build();
    }

    private static MachineBuilder Builder()
        => new MachineBuilder()
            .WithCpuFactory(context => new Cpu65C02(context))
            .RegisterCompositeIOHandler()
            .RegisterStandardDeviceFactories(new DeviceFactoryRegistry());

    private static ProfilePathResolver? Resolver(string? directory)
        => directory is null ? null : new ProfilePathResolver(null, Path.Join(directory, "profile.json"));

    private static MachineProfile Profile(params SlotCardProfile[] cards)
        => new()
        {
            Name = "smartport-card",
            DisplayName = "SmartPort card",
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

    private static SlotCardProfile Card(int slot, string configJson)
    {
        using JsonDocument document = JsonDocument.Parse(configJson);
        return new SlotCardProfile
        {
            Slot = slot,
            Type = "smartport",
            Config = document.RootElement.Clone(),
        };
    }

    private static DriveDeclaration Declaration(int unit, bool removable)
        => new(
            Unit: unit,
            Kind: VolumeKind.HardDisk,
            Backing: VolumeBacking.Image,
            Image: null,
            SaveImage: null,
            Blocks: null,
            Removable: removable,
            WriteProtect: false);

    private static void AssertWriteProtectedTwoImgStillFlushes(
        string root,
        byte[] payload,
        uint flags,
        bool writeProtect,
        string imageName,
        string saveName)
    {
        byte[] image = BuildTwoImg(payload, format: 1, blockCount: 1, dataOffset: 64, dataLength: payload.Length, flags: flags);
        File.WriteAllBytes(Path.Join(root, imageName), image);
        string protectField = writeProtect ? ", \"writeProtect\": true" : string.Empty;
        string config = $$"""{ "drives": [ { "unit": 1, "kind": "ram", "backing": "ram", "image": "{{imageName}}", "saveImage": "{{saveName}}"{{protectField}} } ] }""";
        using IMachine machine = Build(root, Card(7, config));
        Power(machine);
        ICpu cpu = machine.Cpu;
        FillGuest(cpu, BlockBuffer, 512, 0x7E);
        PlantProdosWrite(cpu, slot: 7, buffer: BlockBuffer, block: 0);
        RunPlantedCall(machine);
        Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.WriteProtected));

        FillGuest(cpu, BlockBuffer, 512, 0x00);
        PlantProdosRead(cpu, slot: 7, buffer: BlockBuffer, block: 0);
        RunPlantedCall(machine);
        Assert.That(ReadGuest(cpu, BlockBuffer, 512), Is.EqualTo(payload));
        Assert.That(File.ReadAllBytes(Path.Join(root, imageName)), Is.EqualTo(image));

        CardIn(machine, 7).Flush(0);
        Assert.That(File.ReadAllBytes(Path.Join(root, saveName)), Is.EqualTo(payload));
    }

    private static void AssertTwoImgSaveReplaces(string root, string saveName)
    {
        string savePath = Path.Join(root, saveName);
        File.WriteAllBytes(savePath, [0x01, 0x02, 0x03, 0x04]);
        string config = $$"""{ "drives": [ { "unit": 1, "kind": "ram", "backing": "ram", "blocks": 2, "saveImage": "{{saveName}}" } ] }""";
        using IMachine machine = Build(root, Card(7, config));
        Power(machine);
        ICpu cpu = machine.Cpu;
        FillGuest(cpu, BlockBuffer, 512, 0xA7);
        PlantProdosWrite(cpu, slot: 7, buffer: BlockBuffer, block: 1);
        RunPlantedCall(machine);
        CardIn(machine, 7).Flush(0);

        byte[] written = File.ReadAllBytes(savePath);
        TwoImgHeader header = TwoImgHeader.Parse(written.AsSpan(0, 64));
        Assert.Multiple(() =>
        {
            Assert.That(header.Format, Is.EqualTo(1));
            Assert.That(header.Version, Is.EqualTo(1));
            Assert.That(header.Creator, Is.EqualTo("BMSL"));
            Assert.That(header.BlockCount, Is.EqualTo(2));
            Assert.That(header.DataOffset, Is.EqualTo(64));
            Assert.That(header.DataLength, Is.EqualTo(1024));
            Assert.That(header.IsWriteProtected, Is.False);
            Assert.That(written.AsSpan(64, 512).ToArray(), Is.All.EqualTo(0x00));
            Assert.That(written.AsSpan(64 + 512, 512).ToArray(), Is.All.EqualTo(0xA7));
        });
    }

    private static void AssertRamBuildFails(string root, string fileName, byte[] contents, string excerpt)
    {
        File.WriteAllBytes(Path.Join(root, fileName), contents);
        string config = $$"""{ "drives": [ { "unit": 1, "kind": "ram", "backing": "ram", "image": "{{fileName}}" } ] }""";
        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() =>
            Builder().FromProfile(Profile(Card(7, config)), Resolver(root)).Build())!;
        Assert.Multiple(() =>
        {
            Assert.That(ex.Message, Does.Contain("Slot 7"));
            Assert.That(ex.Message, Does.Contain("unit 1"));
            Assert.That(ex.Message, Does.Contain(excerpt).IgnoreCase);
        });
    }

    private static byte[] BuildTwoImg(
        byte[] payload,
        int format,
        uint blockCount,
        int dataOffset,
        int dataLength,
        ushort version = 1,
        int headerLength = 64,
        uint flags = 0,
        string creator = "Zing",
        byte[]? comment = null,
        byte[]? creatorData = null,
        byte[]? reserved = null,
        int gapAfterData = 0)
    {
        comment ??= [];
        creatorData ??= [];
        int payloadEnd = dataOffset + payload.Length;
        int cursor = payloadEnd + Math.Max(gapAfterData, 0);
        int commentOffset = 0;
        int creatorOffset = 0;
        if (comment.Length > 0)
        {
            commentOffset = cursor;
            cursor += comment.Length;
        }

        if (creatorData.Length > 0)
        {
            creatorOffset = cursor;
            cursor += creatorData.Length;
        }

        int size = Math.Max(headerLength, Math.Max(cursor, 64));
        if (dataOffset >= 64 && payloadEnd > size)
        {
            size = payloadEnd;
        }

        var image = new byte[size];
        image[0] = (byte)'2';
        image[1] = (byte)'I';
        image[2] = (byte)'M';
        image[3] = (byte)'G';
        byte[] creatorBytes = Encoding.ASCII.GetBytes(creator);
        creatorBytes.AsSpan(0, Math.Min(4, creatorBytes.Length)).CopyTo(image.AsSpan(4));
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(8), (ushort)headerLength);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(0x0A), version);
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(0x0C), format);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(0x10), flags);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(0x14), blockCount);
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(0x18), dataOffset);
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(0x1C), dataLength);
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(0x20), commentOffset);
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(0x24), comment.Length);
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(0x28), creatorOffset);
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(0x2C), creatorData.Length);
        if (reserved is { Length: > 0 })
        {
            reserved.AsSpan(0, Math.Min(16, reserved.Length)).CopyTo(image.AsSpan(0x30));
        }

        if (payload.Length > 0 && dataOffset >= 64 && dataOffset + payload.Length <= image.Length)
        {
            payload.CopyTo(image.AsSpan(dataOffset));
        }

        if (comment.Length > 0)
        {
            comment.CopyTo(image.AsSpan(commentOffset));
        }

        if (creatorData.Length > 0)
        {
            creatorData.CopyTo(image.AsSpan(creatorOffset));
        }

        return image;
    }

    private static DebugContext CreateDiskSession()
    {
        var context = new DebugContext(new CommandDispatcher(), TextWriter.Null, TextWriter.Null);
        context.AttachDiskImageFactory(new DiskImageFactory());
        context.AttachPathResolver(new DebugPathResolver());
        return context;
    }

    private static string UserLibraryRoot()
        => Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".backpocket");

    private static byte[]? RunUntilProdosDeviceListIsStable(
        MachineDebugSession session,
        out byte kernelVersion,
        out byte deviceCountMinusOne)
    {
        byte[] previous = [];
        int stableSamples = 0;
        kernelVersion = 0;
        deviceCountMinusOne = 0;
        for (int run = 0; run < ProdosBootRunLimit; run++)
        {
            deviceCountMinusOne = session.ReadMemory(ProdosDeviceCountAddress, 1).Data[0];
            IReadOnlyList<byte> deviceList = session.ReadMemory(ProdosDeviceListAddress, ProdosDeviceListCapacity).Data;
            kernelVersion = session.ReadMemory(ProdosKernelVersionAddress, 1).Data[0];
            bool isProDos2X = kernelVersion is >= ProdosMinimumKernelVersion and <= ProdosMaximumKernelVersion;
            bool hasValidCount = deviceCountMinusOne < ProdosDeviceListCapacity;
            int deviceCount = deviceCountMinusOne + 1;
            byte[] current = hasValidCount
                ? [deviceCountMinusOne, .. deviceList.Take(deviceCount)]
                : [deviceCountMinusOne];
            if (isProDos2X && hasValidCount && current.SequenceEqual(previous))
            {
                stableSamples++;
                if (stableSamples >= ProdosBootStableSamples)
                {
                    return current.Skip(1).ToArray();
                }
            }
            else
            {
                stableSamples = 0;
            }

            previous = current;
            RunResult result = session.RunUntil(
                new RunCondition(RunConditionKind.ProgramCounter, Address: ProdosUnreachableProgramCounter),
                new RunBudget(ProdosBootRunCycles, TimeSpan.FromSeconds(5)));
            Assert.That(result.StopReason, Is.Not.EqualTo(StopReason.Fault), result.Message);
            Assert.That(result.StopReason, Is.Not.EqualTo(StopReason.Halted), result.Message);
            Assert.That(result.StopReason, Is.Not.EqualTo(StopReason.Error), result.Message);
        }

        return null;
    }

    private static string StageProdosCompanionUnits(int firstUnit, int lastUnit)
    {
        var drives = new List<string>();
        for (int unit = firstUnit; unit <= lastUnit; unit++)
        {
            drives.Add($$"""{ "unit": {{unit}}, "kind": "floppy35" }""");
        }

        return string.Join(",", drives);
    }

    private static ushort ReadProdosDriverAddress(MachineDebugSession session, byte deviceEntry)
    {
        int index = (deviceEntry & ProdosSlotDriveMask) >> 4;
        IReadOnlyList<byte> vector = session.ReadMemory((uint)(ProdosDeviceDriverTable + (index * 2)), 2).Data;
        return (ushort)(vector[0] | (vector[1] << 8));
    }

    private static string ProdosDrivePortBootKind(int blockCount)
        => blockCount <= MediaFormats.Apple800K.BlockCount && BlockDriveMediaSizes.IsAllowed("floppy35", blockCount)
            ? "floppy35"
            : "harddisk";

    private static string ProdosStagedImageExtension(string imagePath, string bootKind)
    {
        string extension = Path.GetExtension(imagePath);
        return bootKind == "harddisk" && ProdosTrackImageExtensions.Contains(extension)
            ? ".hdv"
            : extension;
    }

    private static bool IsProdosOrderImage(string imagePath)
    {
        using FileStream stream = File.OpenRead(imagePath);
        byte[] header = new byte[1];
        stream.Seek(ProdosVolumeHeaderStorageTypeOffset, SeekOrigin.Begin);
        return stream.Read(header, 0, 1) == 1 && (header[0] & ProdosSlotDriveMask) == ProdosVolumeHeaderStorageType;
    }

    private static List<MotherboardDeviceEntry> ProdosBootMotherboard()
        =>
        [
            new() { Type = "keyboard", Name = "Keyboard", Config = ParseConfig("""{ "preset": "enhanced" }""") },
            new() { Type = "video", Name = "Video", Config = ParseConfig("""{ "preset": "enhanced" }""") },
            new() { Type = "gameio", Name = "Game I/O" },
            new() { Type = "languagecard", Name = "Language Card" },
            new()
            {
                Type = "extended80column",
                Name = "Extended 80-Column Card",
                Config = ParseConfig($$"""{ "expansion-rom": "{{ProdosExpansionRomImageName}}" }"""),
            },
        ];

    private static JsonElement ParseConfig(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static byte[] LoadUserExpansionRom(string? systemRomOverridePath)
    {
        if (!string.IsNullOrWhiteSpace(systemRomOverridePath))
        {
            string systemPath = ResolveUserPath(systemRomOverridePath, SingleSystemRomUri);
            var info = new FileInfo(systemPath);
            if (info.Exists && info.Length >= SystemRomBankOffset + SystemRomLength && info.Length <= SystemRomFileLimit)
            {
                return File.ReadAllBytes(systemPath).AsSpan(ProdosExpansionRomBankOffset, ProdosExpansionRomLength).ToArray();
            }
        }

        string expansionPath = ResolveUserPath(null, ProdosExpansionRomUri);
        Assume.That(
            File.Exists(expansionPath),
            $"Missing user-supplied internal ($C100-$CFFF) ROM path: {expansionPath}. Use a $C000-$FFFF BMS_APPLE_ROM_PATH image or provide this file.");
        return ReadBoundedRom(expansionPath, ProdosExpansionRomLength);
    }

    private static int ReadUserImageBlockCount(string path)
    {
        using DiskImageOpenResult opened = new DiskImageFactory().Open(path, forceReadOnly: true);
        IBlockMedia? media = opened switch
        {
            Image525AndBlockResult both => both.BlockMedia,
            ImageBlockResult blocks => blocks.Media,
            _ => null,
        };
        Assume.That(media, Is.Not.Null, $"User-supplied ProDOS image has no block view: {path}");
        return media!.BlockCount;
    }

    private static string ResolveUserPath(string? overridePath, string libraryUri)
    {
        string source = string.IsNullOrWhiteSpace(overridePath) ? libraryUri : overridePath;
        return new ProfilePathResolver(UserLibraryRoot()).Resolve(source);
    }

    private static byte[] LoadUserSystemRom(string? overridePath)
    {
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            string path = ResolveUserPath(overridePath, SingleSystemRomUri);
            return SystemRomWindow(ReadBoundedRom(path, SystemRomLength), path);
        }

        string systemPath = ResolveUserPath(null, ProfileSystemRomUri);
        string monitorPath = ResolveUserPath(null, ProfileMonitorRomUri);
        if (File.Exists(systemPath) && File.Exists(monitorPath))
        {
            return ConcatProfileRoms(systemPath, monitorPath);
        }

        string singlePath = ResolveUserPath(null, SingleSystemRomUri);
        if (File.Exists(singlePath))
        {
            return SystemRomWindow(ReadBoundedRom(singlePath, SystemRomLength), singlePath);
        }

        string missing = MissingRomPaths(systemPath, monitorPath, singlePath);
        Assume.That(File.Exists(singlePath), $"Missing user-supplied ROM path: {missing}");
        return [];
    }

    private static string MissingRomPaths(string systemPath, string monitorPath, string singlePath)
    {
        if (File.Exists(systemPath))
        {
            return $"{monitorPath} (or {singlePath})";
        }

        if (File.Exists(monitorPath))
        {
            return $"{systemPath} (or {singlePath})";
        }

        return $"{systemPath} and {monitorPath} (or {singlePath})";
    }

    private static byte[] ConcatProfileRoms(string systemPath, string monitorPath)
    {
        byte[] system = ReadBoundedRom(systemPath, ProfileSystemRomLength);
        byte[] monitor = ReadBoundedRom(monitorPath, ProfileMonitorRomLength);
        var window = new byte[SystemRomLength];
        system.AsSpan(0, ProfileSystemRomLength).CopyTo(window);
        monitor.AsSpan(0, ProfileMonitorRomLength).CopyTo(window.AsSpan(ProfileSystemRomLength));
        return window;
    }

    private static byte[] ReadBoundedRom(string path, int minimum)
    {
        var info = new FileInfo(path);
        Assume.That(info.Exists, $"Missing user-supplied ROM path: {path}");
        Assume.That(
            info.Length >= minimum && info.Length <= SystemRomFileLimit,
            $"User-supplied ROM '{path}' is {info.Length} bytes; expected {minimum}-{SystemRomFileLimit}.");
        return File.ReadAllBytes(path);
    }

    private static byte[] SystemRomWindow(byte[] rom, string path)
    {
        bool direct = rom.Length == SystemRomLength;
        int bankedMinimum = SystemRomBankOffset + SystemRomLength;
        bool banked = rom.Length >= bankedMinimum && rom.Length <= SystemRomFileLimit;
        Assume.That(
            direct || banked,
            $"User-supplied ROM '{path}' is {rom.Length} bytes; expected {SystemRomLength} ($D000-$FFFF) or {bankedMinimum}-{SystemRomFileLimit} (a $C000 image; the $D000 window is loaded).");
        if (direct)
        {
            return rom;
        }

        var window = new byte[SystemRomLength];
        rom.AsSpan(SystemRomBankOffset, SystemRomLength).CopyTo(window);
        return window;
    }

    private static byte[] ReadFirstBlock(string path)
    {
        using DiskImageOpenResult opened = new DiskImageFactory().Open(path, forceReadOnly: true);
        IBlockMedia? media = opened switch
        {
            Image525AndBlockResult both => both.BlockMedia,
            ImageBlockResult blocks => blocks.Media,
            _ => null,
        };
        Assume.That(media, Is.Not.Null, $"User-supplied ProDOS image has no block view: {path}");
        var block = new byte[BlockDriveMediaSizes.BlockSize];
        media!.ReadBlock(0, block);
        return block;
    }

    private static void AssertBusBytes(ICpu cpu, int address, ReadOnlySpan<byte> expected)
    {
        int mismatch = -1;
        for (int index = 0; index < expected.Length; index++)
        {
            if (cpu.Read8((uint)(address + index)) != expected[index])
            {
                mismatch = index;
                break;
            }
        }

        string message = mismatch < 0
            ? string.Empty
            : $"Bus byte ${address + mismatch:X4} is ${cpu.Read8((uint)(address + mismatch)):X2}; expected ${expected[mismatch]:X2}.";
        Assert.That(mismatch, Is.EqualTo(-1), message);
    }

    private static IMachine BuildWithSystemRom(string directory, string systemRomPath, params SlotCardProfile[] cards)
        => BuildWithSystemRom(directory, systemRomPath, motherboard: null, expansionRomPath: null, cards);

    private static IMachine BuildWithSystemRom(
        string directory,
        string systemRomPath,
        IReadOnlyList<MotherboardDeviceEntry>? motherboard,
        string? expansionRomPath,
        params SlotCardProfile[] cards)
    {
        string romSize = $"0x{SystemRomLength:X}";
        MachineProfile profile = Profile(cards);
        DevicesProfile devices = profile.Devices
            ?? throw new InvalidOperationException("The system-ROM profile has no devices section.");
        if (motherboard is not null)
        {
            devices.Motherboard = [.. motherboard];
        }

        var romImages = new List<RomImageProfile>
        {
            new()
            {
                Name = "system-rom",
                Source = systemRomPath,
                Size = romSize,
                Required = true,
            },
        };
        if (expansionRomPath is not null)
        {
            romImages.Add(new RomImageProfile
            {
                Name = ProdosExpansionRomImageName,
                Source = expansionRomPath,
                Size = ProdosExpansionRomSize,
                Required = true,
            });
        }

        profile.Memory.RomImages = romImages;
        profile.Memory.Physical =
        [
            new PhysicalMemoryProfile { Name = "main-ram", Size = "0xC000", Fill = "0x00" },
            new PhysicalMemoryProfile
            {
                Name = "system-rom-12k",
                Size = romSize,
                Sources =
                [
                    new PhysicalMemorySourceProfile
                    {
                        Type = "rom-image",
                        Name = "motherboard",
                        RomImage = "system-rom",
                        Offset = "0x0000",
                    },
                ],
            },
        ];
        profile.Memory.Regions =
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
                Name = "system-rom",
                Type = "rom",
                Start = "0xD000",
                Size = romSize,
                Permissions = "rx",
                Source = "system-rom-12k",
                SourceOffset = "0x0000",
            },
        ];
        return Builder().FromProfile(profile, Resolver(directory)).Build();
    }

    private static string CreateTempRoot()
    {
        string root = Path.Join(Path.GetTempPath(), Path.GetRandomFileName());
        Directory.CreateDirectory(root);
        return root;
    }

    private static string WriteHdv(string root, string name, byte fill, int blocks = 1)
    {
        var data = new byte[blocks * 512];
        Array.Fill(data, fill);
        string path = Path.Join(root, name);
        File.WriteAllBytes(path, data);
        return path;
    }

    private static string WriteMarkedBootImage(string root, string name, byte marker)
    {
        var image = new byte[1024];
        image[0] = marker;
        image[1] = 0xA9;
        image[2] = marker;
        image[3] = 0x8D;
        image[4] = (byte)(SyntheticBootSupport.BootMarkerAddress & 0xFF);
        image[5] = (byte)(SyntheticBootSupport.BootMarkerAddress >> 8);
        image[6] = SyntheticBootSupport.StpOpcode;
        string path = Path.Join(root, name);
        File.WriteAllBytes(path, image);
        return path;
    }

    private sealed class RamBlockMedia : IBlockMedia
    {
        private readonly byte[] block;
        private readonly Action? onRead;

        public RamBlockMedia(int blockCount, int blockSize = 512, byte fill = 0, bool throwOnFlush = false, Action? onRead = null)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(blockCount, 1);
            ArgumentOutOfRangeException.ThrowIfLessThan(blockSize, 1);
            BlockCount = blockCount;
            BlockSize = blockSize;
            ThrowOnFlush = throwOnFlush;
            this.onRead = onRead;
            block = new byte[blockSize];
            Array.Fill(block, fill);
        }

        public int BlockSize { get; }

        public int BlockCount { get; }

        public bool IsReadOnly => false;

        public int FlushCount { get; private set; }

        public bool ThrowOnFlush { get; }

        public void ReadBlock(int blockIndex, Span<byte> destination)
        {
            if ((uint)blockIndex >= (uint)BlockCount || destination.Length != BlockSize)
            {
                throw new ArgumentOutOfRangeException(nameof(blockIndex));
            }

            onRead?.Invoke();
            block.CopyTo(destination);
        }

        public void WriteBlock(int blockIndex, ReadOnlySpan<byte> source)
        {
            if ((uint)blockIndex >= (uint)BlockCount || source.Length != BlockSize)
            {
                throw new ArgumentOutOfRangeException(nameof(blockIndex));
            }

            source.CopyTo(block);
        }

        public void Flush()
        {
            FlushCount++;
            if (ThrowOnFlush)
            {
                throw new IOException("flush failed");
            }
        }
    }

    private sealed class DeferredDispatcher : IEventContext, IMachineDispatcher
    {
        private readonly List<Action> posted = [];

        public int PostedCount => posted.Count;

        public bool IsOnMachineThread => false;

        public Cycle Now => Cycle.Zero;

        public IScheduler Scheduler => throw new NotSupportedException();

        public ISignalBus Signals => throw new NotSupportedException();

        public IMemoryBus Bus => throw new NotSupportedException();

        public void Post(Action action)
        {
            ArgumentNullException.ThrowIfNull(action);
            posted.Add(action);
        }

        public void Run()
        {
            Action[] pending = [.. posted];
            posted.Clear();
            foreach (Action action in pending)
            {
                action();
            }
        }

        public T? GetComponent<T>()
            where T : class
            => null;

        public IEnumerable<T> GetComponents<T>()
            where T : class
            => [];

        public bool HasComponent<T>()
            where T : class
            => false;

        public void AddComponent<T>(T component)
            where T : class
        {
        }
    }

    private sealed class LogSink : ILogEventSink
    {
        public int Warnings { get; private set; }

        public List<string> Information { get; } = [];

        public void Emit(LogEvent logEvent)
        {
            if (logEvent.Level == LogEventLevel.Warning)
            {
                Warnings++;
            }

            if (logEvent.Level == LogEventLevel.Information)
            {
                Information.Add(logEvent.RenderMessage());
            }
        }
    }
}