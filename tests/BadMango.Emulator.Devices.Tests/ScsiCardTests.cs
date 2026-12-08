// <copyright file="ScsiCardTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Linq;
using System.Text.Json;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Cpu;
using BadMango.Emulator.Core.Interfaces.Cpu;
using BadMango.Emulator.Emulation.Cpu;
using BadMango.Emulator.Storage;

using Serilog;
using Serilog.Core;
using Serilog.Events;

/// <summary>
/// Machine-level tests for <see cref="ScsiCard"/>.
/// </summary>
[TestFixture]
public sealed class ScsiCardTests
{
    private const ushort Program = 0x0300;
    private const ushort BlockBuffer = 0x2000;
    private const ushort ParameterList = 0x0400;
    private const ushort BootEntry = 0x0801;
    private const ushort BootMarkerAddress = 0x0240;
    private const byte StpOpcode = 0xDB;

    /// <summary>
    /// Verifies an empty SCSI card reboots from a non-scan boot failure.
    /// </summary>
    [Test]
    public void FirmwareEntry_EmptyCard_NonScan_Reboots()
    {
        using IMachine machine = EmptyScsi();
        Power(machine);
        BlockBootFailureSupport.AssertReboots(machine, slot: 5, validPowerUp: true);
    }

    /// <summary>
    /// Verifies an already-invalid SCSI power-up byte stays invalid after the reboot.
    /// </summary>
    [Test]
    public void FirmwareEntry_EmptyCard_NonScan_RebootsWhenPowerUpAlreadyInvalid()
    {
        using IMachine machine = EmptyScsi();
        Power(machine);
        BlockBootFailureSupport.AssertReboots(machine, slot: 5, validPowerUp: false);
    }

    /// <summary>
    /// Verifies a second SCSI non-scan failure inside the window warm-starts BASIC.
    /// </summary>
    [Test]
    public void FirmwareEntry_EmptyCard_NonScan_SecondFailureWithinWindow_WarmStartsBasic()
    {
        var warnings = new List<string>();
        using IMachine machine = EmptyScsi(BlockBootFailureSupport.CreateLogger(warnings));
        Power(machine);
        BlockBootFailureSupport.AssertSecondFailureWarmStarts(machine, slot: 5, warnings);
    }

    /// <summary>
    /// Verifies a second SCSI non-scan failure after the window reboots again.
    /// </summary>
    [Test]
    public void FirmwareEntry_EmptyCard_NonScan_SecondFailureAfterWindow_Reboots()
    {
        using IMachine machine = EmptyScsi();
        Power(machine);
        BlockBootFailureSupport.AssertSecondFailureAfterWindowReboots(machine, slot: 5);
    }

    /// <summary>
    /// Verifies soft RESET keeps the SCSI reboot window.
    /// </summary>
    [Test]
    public void FirmwareEntry_EmptyCard_NonScan_SoftReset_KeepsGuard()
    {
        using IMachine machine = EmptyScsi();
        Power(machine);
        BlockBootFailureSupport.AssertSoftResetKeepsGuard(machine, slot: 5);
    }

    /// <summary>
    /// Verifies power-off and power-on clear the SCSI reboot window.
    /// </summary>
    [Test]
    public void FirmwareEntry_EmptyCard_NonScan_PowerCycle_ClearsGuard()
    {
        using IMachine machine = EmptyScsi();
        Power(machine);
        BlockBootFailureSupport.AssertPowerCycleClearsGuard(machine, slot: 5);
    }

    /// <summary>
    /// Verifies a scan-initiated SCSI failure still returns to <c>$FABA</c>.
    /// </summary>
    [Test]
    public void FirmwareEntry_EmptyCard_Scan_ReturnsToMonitor()
    {
        using IMachine machine = EmptyScsi();
        Power(machine);
        BlockBootFailureSupport.AssertScanGivesUp(machine, slot: 5);
    }

    /// <summary>
    /// Verifies STATUS code $03 reports SCSI for hard disk units and keeps RAM identity for RAM units.
    /// </summary>
    [Test]
    public void ScsiStatus03_HardDiskIsScsiAndRamStaysRam()
    {
        string root = CreateTempRoot();
        try
        {
            WriteHdv(root, "disk.hdv", fill: 0x2C, blocks: 2);
            using IMachine machine = Build(
                root,
                Card(7, """
                {
                  "drives": [
                    { "unit": 1, "image": "disk.hdv" },
                    { "unit": 2, "kind": "ram", "backing": "ram", "blocks": 2 }
                  ]
                }
                """));
            Power(machine);
            ICpu cpu = machine.Cpu;

            PlantStandardStatus(cpu, unit: 1, buffer: BlockBuffer, statusCode: 0x03);
            RunPlantedCall(machine);
            Assert.Multiple(() =>
            {
                Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.Ok));
                Assert.That(cpu.Read8(BlockBuffer + 4), Is.EqualTo(4));
                Assert.That(cpu.Read8(BlockBuffer + 21), Is.EqualTo(0x07));
                Assert.That(cpu.Read8(BlockBuffer + 22), Is.EqualTo(0xE0));
                Assert.That(ReadAscii(cpu, (ushort)(BlockBuffer + 5), 16), Is.EqualTo("SCSI".PadRight(16)));
            });

            PlantStandardStatus(cpu, unit: 2, buffer: BlockBuffer, statusCode: 0x03);
            RunPlantedCall(machine);
            Assert.Multiple(() =>
            {
                Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.Ok));
                Assert.That(cpu.Read8(BlockBuffer + 4), Is.EqualTo(3));
                Assert.That(cpu.Read8(BlockBuffer + 21), Is.EqualTo(0x00));
                Assert.That(cpu.Read8(BlockBuffer + 22), Is.EqualTo(0xE0));
                Assert.That(ReadAscii(cpu, (ushort)(BlockBuffer + 5), 16), Is.EqualTo("RAM".PadRight(16)));
                Assert.That(cpu.Read8(0xC7FE), Is.EqualTo(0x1F));
                Assert.That(cpu.Read8(0xC7FB), Is.EqualTo(0x80));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies SCSI unit-0 STATUS returns the full host status list and transferred-byte count.
    /// </summary>
    [Test]
    public void ScsiStatus_UnitZero_ReturnsHostStatusListAndByteCount()
    {
        string root = CreateTempRoot();
        try
        {
            WriteHdv(root, "disk.hdv", fill: 0x2C, blocks: 2);
            using IMachine machine = Build(
                root,
                Card(7, """
                {
                  "drives": [
                    { "unit": 1, "image": "disk.hdv" },
                    { "unit": 3, "kind": "ram", "backing": "ram", "blocks": 2 }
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
                Assert.That(ReadGuest(cpu, BlockBuffer, 8), Is.EqualTo(new byte[] { 3, 0x40, 0x00, 0x00, 0x00, 0x10, 0x00, 0x00 }));
                Assert.That(ReadGuest(cpu, (ushort)(BlockBuffer + 8), 2), Is.EqualTo(new byte[] { 0xA5, 0xA5 }));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies ProDOS and SmartPort extended calls move 512-byte blocks through the CPU path.
    /// </summary>
    [Test]
    public void ProdosAndSmartPortExtended_CanReadAndWriteBlock()
    {
        string root = CreateTempRoot();
        try
        {
            WriteHdv(root, "disk.hdv", fill: 0x11, blocks: 4);
            using IMachine machine = Build(root, Card(7, """{ "drives": [ { "unit": 1, "image": "disk.hdv" } ] }"""));
            Power(machine);
            ICpu cpu = machine.Cpu;

            PlantProdosRead(cpu, slot: 7, buffer: BlockBuffer, block: 0);
            RunPlantedCall(machine);
            Assert.That(cpu.Read8(BlockBuffer), Is.EqualTo(0x11));

            byte[] pattern = Enumerable.Range(0, 512).Select(index => (byte)(index ^ 0x5C)).ToArray();
            for (int index = 0; index < pattern.Length; index++)
            {
                cpu.Poke8((ushort)(BlockBuffer + index), pattern[index]);
            }

            PlantExtendedInline(cpu, SmartPortCommand.ExtendedWrite);
            WriteExtendedDataList(cpu, count: 3, unit: 1, buffer: BlockBuffer, block: 1);
            RunPlantedCall(machine);
            Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.Ok));

            FillGuest(cpu, BlockBuffer, 512, 0x00);
            PlantExtendedInline(cpu, SmartPortCommand.ExtendedRead);
            WriteExtendedDataList(cpu, count: 3, unit: 1, buffer: BlockBuffer, block: 1);
            RunPlantedCall(machine);
            Assert.Multiple(() =>
            {
                Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.Ok));
                Assert.That(ReadGuest(cpu, BlockBuffer, 512), Is.EqualTo(pattern));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies ProDOS and extended SmartPort calls copy a 512-byte block into auxiliary memory when aux write is enabled, and leave main memory unchanged.
    /// </summary>
    [Test]
    public void ProdosAndExtendedSmartPort_AuxWriteBuffer_LeavesMainBankUnchanged()
    {
        const ushort auxBuffer = 0x4000;
        const ushort mainBuffer = 0x2000;
        const byte mainSentinel = 0xA5;
        const byte diskFill = 0x3C;
        string root = CreateTempRoot();
        try
        {
            WriteHdv(root, "disk.hdv", fill: diskFill, blocks: 4);
            using IMachine machine = Build(
                root,
                logger: null,
                auxiliaryMemory: true,
                Card(7, """{ "drives": [ { "unit": 1, "image": "disk.hdv" } ] }"""));
            Power(machine);
            ICpu cpu = machine.Cpu;
            Extended80ColumnDevice? auxDevice = machine.GetComponent<Extended80ColumnDevice>();
            IMainMemoryProvider? mainMemory = machine.GetComponent<IMainMemoryProvider>();
            Assert.That(auxDevice, Is.Not.Null);
            Assert.That(mainMemory, Is.Not.Null);
            Extended80ColumnDevice aux = auxDevice!;
            IMainMemoryProvider main = mainMemory!;

            FillGuest(cpu, auxBuffer, 512, mainSentinel);
            byte[] pattern = Enumerable.Range(0, 512).Select(index => (byte)(index ^ 0x5C)).ToArray();
            for (int index = 0; index < pattern.Length; index++)
            {
                cpu.Write8((ushort)(mainBuffer + index), pattern[index]);
            }

            // Plant while RAMWRT is off so the program and parameter list stay in main memory.
            // RAMRD stays off, so instruction fetches keep reading that main copy.
            PlantProdosRead(cpu, slot: 7, buffer: auxBuffer, block: 0);
            cpu.Write8(0xC005, 0x00);
            Assert.That(aux.IsRamWrtEnabled, Is.True);
            RunPlantedCall(machine);
            Assert.Multiple(() =>
            {
                Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.Ok));
                Assert.That(ReadDirect(aux.ReadAuxRam, auxBuffer, 512), Is.All.EqualTo(diskFill));
                Assert.That(ReadDirect(main.ReadMainRam, auxBuffer, 512), Is.All.EqualTo(mainSentinel));
            });

            cpu.Write8(0xC004, 0x00);
            PlantExtendedInline(cpu, SmartPortCommand.ExtendedWrite);
            WriteExtendedDataList(cpu, count: 3, unit: 1, buffer: mainBuffer, block: 1);
            RunPlantedCall(machine);
            Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.Ok));

            for (int index = 0; index < 512; index++)
            {
                aux.WriteAuxRam((ushort)(auxBuffer + index), 0x00);
            }

            PlantExtendedInline(cpu, SmartPortCommand.ExtendedRead);
            WriteExtendedDataList(cpu, count: 3, unit: 1, buffer: auxBuffer, block: 1);
            cpu.Write8(0xC005, 0x00);
            RunPlantedCall(machine);
            Assert.Multiple(() =>
            {
                Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.Ok));
                Assert.That(ReadDirect(aux.ReadAuxRam, auxBuffer, 512), Is.EqualTo(pattern));
                Assert.That(ReadDirect(main.ReadMainRam, auxBuffer, 512), Is.All.EqualTo(mainSentinel));
                Assert.That(ReadDirect(main.ReadMainRam, mainBuffer, 512), Is.EqualTo(pattern));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies one-unit non-removable SCSI firmware status bytes.
    /// </summary>
    [Test]
    public void ScsiFirmware_OneFixedUnit_HasExpectedStatusBytes()
    {
        string root = CreateTempRoot();
        try
        {
            WriteHdv(root, "disk.hdv", fill: 0x55, blocks: 2);
            using IMachine machine = Build(root, Card(7, """{ "drives": [ { "unit": 1, "image": "disk.hdv" } ] }"""));
            Power(machine);
            ICpu cpu = machine.Cpu;

            Assert.Multiple(() =>
            {
                Assert.That(cpu.Read8(0xC7FE), Is.EqualTo(0x0F));
                Assert.That(cpu.Read8(0xC7FB), Is.EqualTo(0x80));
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
    /// Boots a synthetic SCSI hard-disk unit from the clean-room slot firmware.
    /// </summary>
    [Test]
    public void SyntheticBoot_HardDisk_Enters0801WithSlotXAndStops()
    {
        string root = CreateTempRoot();
        try
        {
            const byte marker = 0x5C;
            const int slot = 5;
            WriteSyntheticBootBlockImage(root, "disk.hdv", blockCount: 2, marker);
            using IMachine machine = Build(root, Card(slot, """{ "drives": [ { "unit": 1, "kind": "harddisk", "image": "disk.hdv" } ] }"""));
            Power(machine);

            AssertSyntheticBoot(machine, slot, marker);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Boots a synthetic host-backed RAM unit through the SCSI clean-room slot firmware.
    /// </summary>
    [Test]
    public void SyntheticBoot_RamVolume_Enters0801WithSlotXAndStops()
    {
        string root = CreateTempRoot();
        try
        {
            const byte marker = 0x76;
            const int slot = 6;
            WriteSyntheticBootBlockImage(root, "ram.po", blockCount: 2, marker);
            using IMachine machine = Build(
                root,
                Card(slot, """{ "drives": [ { "unit": 1, "kind": "ram", "backing": "ram", "image": "ram.po" } ] }"""));
            Power(machine);

            AssertSyntheticBoot(machine, slot, marker);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies firmware-only I/O page behavior and one-shot logging.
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
                Assert.That(cpu.Read8(address), Is.EqualTo(0x00));
            }

            for (ushort address = 0xC0F0; address <= 0xC0FF; address++)
            {
                cpu.Write8(address, 0xA5);
                Assert.That(cpu.Read8(address), Is.EqualTo(0x00));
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
    /// Direct entry skips an empty SCSI unit and boots later mounted media.
    /// </summary>
    [Test]
    public void DirectBoot_EmptyFirstUnit_BootsLaterMedia()
    {
        string root = CreateTempRoot();
        try
        {
            const int slot = 5;
            WriteHdv(root, "unit2.hdv", fill: 0x44, blocks: 2);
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

            RunUntilBootEntry(machine, slot);

            Assert.Multiple(() =>
            {
                Assert.That(cpu.Read8(0x0800), Is.EqualTo(0x44));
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
    /// A pending SCSI unit 3 swaps logical unit 1 with unit 3 on ProDOS and SmartPort, leaves unit 2 in place, and reset restores unit 1.
    /// </summary>
    [Test]
    public void PendingUnitSwap_ProdosAndSmartPort_ResetClears()
    {
        string root = CreateTempRoot();
        try
        {
            const int slot = 7;
            WriteHdv(root, "unit1.hdv", fill: 0x11, blocks: 4);
            WriteHdv(root, "unit2.hdv", fill: 0x22, blocks: 6);
            WriteHdv(root, "unit3.hdv", fill: 0x33, blocks: 8);
            using IMachine machine = Build(
                root,
                Card(slot, """
                {
                  "drives": [
                    { "unit": 1, "image": "unit1.hdv" },
                    { "unit": 2, "image": "unit2.hdv" },
                    { "unit": 3, "image": "unit3.hdv" }
                  ]
                }
                """));
            Power(machine);
            ICpu cpu = machine.Cpu;
            ScsiCard card = (ScsiCard)machine.GetComponent<ISlotManager>()!.GetCard(slot)!;
            card.SetPendingBootUnit(3);

            PlantProdosRead(cpu, slot, BlockBuffer, block: 0);
            RunPlantedCall(machine);
            Assert.That(cpu.Read8(BlockBuffer), Is.EqualTo(0x33));

            PlantProdosRead(cpu, slot, BlockBuffer, block: 0);
            cpu.Poke8(0x43, 0xF0);
            RunPlantedCall(machine);
            Assert.That(cpu.Read8(BlockBuffer), Is.EqualTo(0x22));

            PlantProdosRead(cpu, slot, BlockBuffer, block: 0);
            cpu.Poke8(0x43, 0x20);
            RunPlantedCall(machine);
            Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.BadUnit));

            PlantStandardRead(cpu, unit: 3, BlockBuffer, block: 0);
            RunPlantedCall(machine);
            Assert.That(cpu.Read8(BlockBuffer), Is.EqualTo(0x11));

            PlantStandardRead(cpu, unit: 2, BlockBuffer, block: 0);
            RunPlantedCall(machine);
            Assert.That(cpu.Read8(BlockBuffer), Is.EqualTo(0x22));

            PlantStandardStatus(cpu, unit: 0, buffer: BlockBuffer, statusCode: 0x00);
            RunPlantedCall(machine);
            Assert.Multiple(() =>
            {
                Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.Ok));
                Assert.That(cpu.Read8(BlockBuffer), Is.EqualTo(3));
            });

            PlantStandardStatus(cpu, unit: 1, buffer: BlockBuffer, statusCode: 0x00);
            RunPlantedCall(machine);
            Assert.That(cpu.Read8((ushort)(BlockBuffer + 1)), Is.EqualTo(8));

            PlantStandardStatus(cpu, unit: 3, buffer: BlockBuffer, statusCode: 0x00);
            RunPlantedCall(machine);
            Assert.That(cpu.Read8((ushort)(BlockBuffer + 1)), Is.EqualTo(4));

            machine.Reset();
            PlantProdosRead(cpu, slot, BlockBuffer, block: 0);
            RunPlantedCall(machine);
            Assert.That(cpu.Read8(BlockBuffer), Is.EqualTo(0x11));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static void RunPlantedCall(IMachine machine)
    {
        machine.Cpu.SetPC(Program);
        machine.Step();
        machine.Step();
    }

    private static void RunUntilBootEntry(IMachine machine, int slot)
    {
        ICpu cpu = machine.Cpu;
        cpu.SetPC((ushort)(0xC000 | (slot << 8)));
        for (int step = 0; step < 4096 && cpu.GetPC() != 0x0801; step++)
        {
            machine.Step();
        }

        Assert.That(cpu.GetPC(), Is.EqualTo(0x0801u));
    }

    private static void AssertSyntheticBoot(IMachine machine, int slot, byte marker)
    {
        RunUntilBootEntry(machine, slot);
        ICpu cpu = machine.Cpu;
        Assert.That(cpu.Registers.X.GetByte(), Is.EqualTo((byte)(slot << 4)));

        for (int step = 0; step < 4096 && !cpu.Halted; step++)
        {
            machine.Step();
        }

        Assert.Multiple(() =>
        {
            Assert.That(cpu.Halted, Is.True);
            Assert.That(cpu.HaltReason, Is.EqualTo(HaltState.Stp));
            Assert.That(cpu.GetPC(), Is.EqualTo((uint)(BootEntry + 6)));
            Assert.That(cpu.Read8(BootMarkerAddress), Is.EqualTo(marker));
        });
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

    private static void PlantStandardRead(ICpu cpu, byte unit, ushort buffer, ushort block)
    {
        cpu.Poke8(Program, 0x20);
        cpu.Poke8(Program + 1, 0x83);
        cpu.Poke8(Program + 2, 0xC7);
        cpu.Poke8(Program + 3, SmartPortCommand.Read);
        cpu.Poke8(Program + 4, (byte)(ParameterList & 0xFF));
        cpu.Poke8(Program + 5, (byte)(ParameterList >> 8));
        cpu.Poke8(ParameterList, 3);
        cpu.Poke8(ParameterList + 1, unit);
        cpu.Poke8(ParameterList + 2, (byte)buffer);
        cpu.Poke8(ParameterList + 3, (byte)(buffer >> 8));
        cpu.Poke8(ParameterList + 4, (byte)block);
        cpu.Poke8(ParameterList + 5, (byte)(block >> 8));
        cpu.Poke8(ParameterList + 6, 0);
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

    private static void WriteExtendedDataList(ICpu cpu, byte count, byte unit, ushort buffer, uint block)
    {
        cpu.Poke8(ParameterList, count);
        cpu.Poke8(ParameterList + 1, unit);
        cpu.Poke8(ParameterList + 2, (byte)buffer);
        cpu.Poke8(ParameterList + 3, (byte)(buffer >> 8));
        cpu.Poke8(ParameterList + 4, 0x00);
        cpu.Poke8(ParameterList + 5, 0x00);
        cpu.Poke8(ParameterList + 6, (byte)block);
        cpu.Poke8(ParameterList + 7, (byte)(block >> 8));
        cpu.Poke8(ParameterList + 8, (byte)(block >> 16));
        cpu.Poke8(ParameterList + 9, (byte)(block >> 24));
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

    private static byte[] ReadDirect(Func<ushort, byte> read, ushort address, int length)
    {
        var bytes = new byte[length];
        for (int index = 0; index < length; index++)
        {
            bytes[index] = read((ushort)(address + index));
        }

        return bytes;
    }

    private static IMachine EmptyScsi(ILogger? logger = null)
        => Build(null, logger, Card(5, """{ "drives": [ { "unit": 1, "removable": true } ] }"""));

    private static void Power(IMachine machine)
    {
        if (machine.State == MachineState.Off)
        {
            machine.PowerOnAsync().GetAwaiter().GetResult();
        }
    }

    private static IMachine Build(string? directory, params SlotCardProfile[] cards)
        => Build(directory, logger: null, auxiliaryMemory: false, cards);

    private static IMachine Build(string? directory, ILogger? logger, params SlotCardProfile[] cards)
        => Build(directory, logger, auxiliaryMemory: false, cards);

    private static IMachine Build(string? directory, ILogger? logger, bool auxiliaryMemory, params SlotCardProfile[] cards)
    {
        MachineBuilder builder = new MachineBuilder()
            .WithCpuFactory(context => new Cpu65C02(context))
            .RegisterCompositeIOHandler()
            .RegisterStandardDeviceFactories();

        if (logger is not null)
        {
            builder.RegisterSlotCardFactory(
                "scsi",
                (_, cardConfig) => ScsiCard.FromProfileConfig(cardConfig, logger));
        }

        return builder.FromProfile(Profile(cards, auxiliaryMemory), Resolver(directory)).Build();
    }

    private static MachineProfile Profile(SlotCardProfile[] cards, bool auxiliaryMemory = false)
        => new()
        {
            Name = "scsi-card",
            DisplayName = "SCSI card",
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
                Motherboard = auxiliaryMemory
                    ? new List<MotherboardDeviceEntry>
                    {
                        new MotherboardDeviceEntry
                        {
                            Type = "extended80column",
                            Name = "Extended 80-Column Card",
                        },
                    }
                    : null,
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
            Type = "scsi",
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

    private static string WriteSyntheticBootBlockImage(string root, string name, int blockCount, byte marker)
    {
        var image = new byte[blockCount * BlockDriveMediaSizes.BlockSize];
        image[1] = 0xA9;
        image[2] = marker;
        image[3] = 0x8D;
        image[4] = (byte)(BootMarkerAddress & 0xFF);
        image[5] = (byte)(BootMarkerAddress >> 8);
        image[6] = StpOpcode;
        string path = Path.Join(root, name);
        File.WriteAllBytes(path, image);
        return path;
    }

    private static string CreateTempRoot()
    {
        string root = Path.Join(Path.GetTempPath(), "bms-scsi-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private sealed class LogSink : ILogEventSink
    {
        public List<string> Information { get; } = [];

        public void Emit(LogEvent logEvent)
        {
            if (logEvent.Level == LogEventLevel.Information)
            {
                Information.Add(logEvent.RenderMessage());
            }
        }
    }
}