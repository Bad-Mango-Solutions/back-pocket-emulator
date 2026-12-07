// <copyright file="BootScanTrapControllerTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Tests;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Cpu;
using BadMango.Emulator.Core.Interfaces.Cpu;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Emulation.Cpu;
using BadMango.Emulator.Storage;
using BadMango.Emulator.Storage.Gcr;
using BadMango.Emulator.Storage.Media;

using Serilog;

/// <summary>
/// Coverage for scan-initiated boot policy at the monitor SLOOP trap.
/// </summary>
[TestFixture]
public sealed class BootScanTrapControllerTests
{
    private const byte MarkerSlot5 = 0x51;
    private const byte MarkerSlot6 = 0x61;
    private const byte MarkerSlot7 = 0x71;
    private const ushort MarkerAddress = 0x0240;
    private const ushort TraceCountAddress = 0x0241;
    private const ushort TraceBase = 0x0300;
    private const ushort MsLotAddress = 0x07F8;
    private const ushort BootBlockAddress = 0x0800;
    private const ushort BootBlockStopPc = 0x0807;
    private const ushort ProdosUnitAddress = 0x0043;
    private const byte Slot5Unit1Byte = 0x50;

    private enum ScanBootProbe
    {
        SecondRead,
        Slot2Drive1,
        SmartPortUnit,
    }

    /// <summary>
    /// Default policy is slot order with empty drives skipped: hard disk in slot 7 beats an empty Disk II in slot 6.
    /// </summary>
    [Test]
    public void ScanBoot_DefaultSlotOrder_EmptyDiskIIAndHardDiskInSlot7_BootsSlot7()
    {
        string romPath = CreateRomImage();
        try
        {
            using IMachine machine = BuildMachine(
                romPath,
                skipEmptyDrives: true,
                removableMediaPrecedence: false,
                bootOrder: null,
                (6, "disk-ii-compatible", new DiskBootCard(6, hasMedia: false, loop: true, MarkerSlot6)),
                (7, "scsi", new BlockBootCard(hasMedia: true, VolumeKind.HardDisk, MarkerSlot7)));

            StepUntilStop(machine, 256);

            Assert.Multiple(() =>
            {
                Assert.That(machine.Cpu.Peek8(MarkerAddress), Is.EqualTo(MarkerSlot7));
                Assert.That(machine.Cpu.Peek8(MsLotAddress), Is.EqualTo(7));
                Assert.That(machine.Cpu.GetPC(), Is.EqualTo(StoppedPc(7)));
            });
        }
        finally
        {
            File.Delete(romPath);
        }
    }

    /// <summary>
    /// Default policy skips an empty Disk II and boots a lower hard disk without hanging.
    /// </summary>
    [Test]
    public void ScanBoot_DefaultSlotOrder_HardDiskInSlot5AndEmptyDiskII_BootsSlot5()
    {
        string romPath = CreateRomImage();
        try
        {
            using IMachine machine = BuildMachine(
                romPath,
                skipEmptyDrives: true,
                removableMediaPrecedence: false,
                bootOrder: null,
                (6, "disk-ii-compatible", new DiskBootCard(6, hasMedia: false, loop: true, MarkerSlot6)),
                (5, "smartport", new BlockBootCard(hasMedia: true, VolumeKind.HardDisk, MarkerSlot5)));

            StepUntilStop(machine, 256);

            Assert.Multiple(() =>
            {
                Assert.That(machine.Cpu.Peek8(MarkerAddress), Is.EqualTo(MarkerSlot5));
                Assert.That(machine.Cpu.Peek8(MsLotAddress), Is.EqualTo(5));
                Assert.That(machine.Cpu.GetPC(), Is.EqualTo(StoppedPc(5)));
            });
        }
        finally
        {
            File.Delete(romPath);
        }
    }

    /// <summary>
    /// With precedence off, a higher hard disk boots before a lower floppy that has media.
    /// </summary>
    [Test]
    public void ScanBoot_DefaultSlotOrder_HigherHardDiskBeatsLowerFloppy()
    {
        string romPath = CreateRomImage();
        try
        {
            using IMachine machine = BuildMachine(
                romPath,
                skipEmptyDrives: true,
                removableMediaPrecedence: false,
                bootOrder: null,
                (6, "disk-ii-compatible", new DiskBootCard(6, hasMedia: true, loop: false, MarkerSlot6)),
                (7, "scsi", new BlockBootCard(hasMedia: true, VolumeKind.HardDisk, MarkerSlot7)));

            StepUntilStop(machine, 256);

            Assert.Multiple(() =>
            {
                Assert.That(machine.Cpu.Peek8(MarkerAddress), Is.EqualTo(MarkerSlot7));
                Assert.That(machine.Cpu.GetPC(), Is.EqualTo(StoppedPc(7)));
            });
        }
        finally
        {
            File.Delete(romPath);
        }
    }

    /// <summary>
    /// Removable-media precedence lets a floppy in slot 6 boot before a hard disk in slot 7.
    /// </summary>
    [Test]
    public void ScanBoot_RemovablePrecedence_FloppyInSlot6BeatsHardDiskInSlot7()
    {
        string romPath = CreateRomImage();
        try
        {
            using IMachine machine = BuildMachine(
                romPath,
                skipEmptyDrives: true,
                removableMediaPrecedence: true,
                bootOrder: null,
                (6, "disk-ii-compatible", new DiskBootCard(6, hasMedia: true, loop: false, MarkerSlot6)),
                (7, "scsi", new BlockBootCard(hasMedia: true, VolumeKind.HardDisk, MarkerSlot7)));

            StepUntilStop(machine, 256);

            Assert.Multiple(() =>
            {
                Assert.That(machine.Cpu.Peek8(MarkerAddress), Is.EqualTo(MarkerSlot6));
                Assert.That(machine.Cpu.Peek8(MsLotAddress), Is.EqualTo(6));
                Assert.That(machine.Cpu.GetPC(), Is.EqualTo(StoppedPc(6)));
            });
        }
        finally
        {
            File.Delete(romPath);
        }
    }

    /// <summary>
    /// Removable-media precedence tries 5.25", then 3.5", then a fixed disk.
    /// </summary>
    [Test]
    public void ScanBoot_RemovablePrecedence_Prefers525Then35ThenFixed()
    {
        string romPath = CreateRomImage();
        try
        {
            using IMachine machine = BuildMachine(
                romPath,
                skipEmptyDrives: true,
                removableMediaPrecedence: true,
                bootOrder: null,
                (6, "disk-ii-compatible", new DiskBootCard(6, hasMedia: true, loop: false, MarkerSlot6, giveUp: true)),
                (5, "smartport", new BlockBootCard(hasMedia: true, VolumeKind.Floppy35, MarkerSlot5, giveUp: true)),
                (7, "scsi", new BlockBootCard(hasMedia: true, VolumeKind.HardDisk, MarkerSlot7)));

            StepUntilStop(machine, 256);

            Assert.Multiple(() =>
            {
                Assert.That(machine.Cpu.Peek8(TraceCountAddress), Is.EqualTo(3));
                Assert.That(machine.Cpu.Peek8(TraceBase), Is.EqualTo(MarkerSlot6));
                Assert.That(machine.Cpu.Peek8(TraceBase + 1), Is.EqualTo(MarkerSlot5));
                Assert.That(machine.Cpu.Peek8(MarkerAddress), Is.EqualTo(MarkerSlot7));
                Assert.That(machine.Cpu.GetPC(), Is.EqualTo(StoppedPc(7)));
            });
        }
        finally
        {
            File.Delete(romPath);
        }
    }

    /// <summary>
    /// Turning skip-empty off leaves the monitor scan in place, so the highest empty Disk II hangs at <c>$C600</c>.
    /// </summary>
    [Test]
    public void ScanBoot_SkipEmptyOff_EmptyDiskIIHangsInSlotRomWhenHighest()
    {
        string romPath = CreateRomImage();
        try
        {
            using IMachine machine = BuildMachine(
                romPath,
                skipEmptyDrives: false,
                removableMediaPrecedence: false,
                bootOrder: null,
                (6, "disk-ii-compatible", new DiskBootCard(6, hasMedia: false, loop: true, MarkerSlot6)),
                (5, "smartport", new BlockBootCard(hasMedia: true, VolumeKind.HardDisk, MarkerSlot5)));

            Step(machine, 64);

            Assert.Multiple(() =>
            {
                Assert.That(machine.Cpu.GetPC(), Is.EqualTo(0xC600));
                Assert.That(machine.Cpu.Halted, Is.False);
                Assert.That(machine.Cpu.Peek8(MarkerAddress), Is.Not.EqualTo(MarkerSlot5));
            });
        }
        finally
        {
            File.Delete(romPath);
        }
    }

    /// <summary>
    /// A custom order boots slot 5 before slot 6.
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
                removableMediaPrecedence: false,
                bootOrder: ["5:1", "6"],
                (6, "disk-ii-compatible", new DiskBootCard(6, hasMedia: true, loop: true, MarkerSlot6)),
                (5, "smartport", new BlockBootCard(hasMedia: true, VolumeKind.HardDisk, MarkerSlot5)));

            StepUntilStop(machine, 256);

            Assert.Multiple(() =>
            {
                Assert.That(machine.Cpu.Peek8(MarkerAddress), Is.EqualTo(MarkerSlot5));
                Assert.That(machine.Cpu.Peek8(MsLotAddress), Is.EqualTo(5));
                Assert.That(machine.Cpu.GetPC(), Is.EqualTo(StoppedPc(5)));
            });
        }
        finally
        {
            File.Delete(romPath);
        }
    }

    /// <summary>
    /// <c>bootOrder</c> replaces removable-media precedence.
    /// </summary>
    [Test]
    public void ScanBoot_BootOrder_OverridesRemovablePrecedence()
    {
        string romPath = CreateRomImage();
        try
        {
            using IMachine machine = BuildMachine(
                romPath,
                skipEmptyDrives: true,
                removableMediaPrecedence: true,
                bootOrder: ["7"],
                (6, "disk-ii-compatible", new DiskBootCard(6, hasMedia: true, loop: false, MarkerSlot6)),
                (7, "scsi", new BlockBootCard(hasMedia: true, VolumeKind.HardDisk, MarkerSlot7)));

            StepUntilStop(machine, 256);

            Assert.Multiple(() =>
            {
                Assert.That(machine.Cpu.Peek8(MarkerAddress), Is.EqualTo(MarkerSlot7));
                Assert.That(machine.Cpu.Peek8(MsLotAddress), Is.EqualTo(7));
                Assert.That(machine.Cpu.GetPC(), Is.EqualTo(StoppedPc(7)));
            });
        }
        finally
        {
            File.Delete(romPath);
        }
    }

    /// <summary>
    /// With skip-empty on, an empty <c>bootOrder</c> entry is not entered.
    /// </summary>
    [Test]
    public void ScanBoot_BootOrder_SkipEmpty_SkipsEmptyListedEntry()
    {
        string romPath = CreateRomImage();
        try
        {
            using IMachine machine = BuildMachine(
                romPath,
                skipEmptyDrives: true,
                removableMediaPrecedence: false,
                bootOrder: ["6", "7"],
                (6, "disk-ii-compatible", new DiskBootCard(6, hasMedia: false, loop: true, MarkerSlot6)),
                (7, "scsi", new BlockBootCard(hasMedia: true, VolumeKind.HardDisk, MarkerSlot7)));

            StepUntilStop(machine, 256);

            Assert.Multiple(() =>
            {
                Assert.That(machine.Cpu.Peek8(MarkerAddress), Is.EqualTo(MarkerSlot7));
                Assert.That(machine.Cpu.GetPC(), Is.EqualTo(StoppedPc(7)));
            });
        }
        finally
        {
            File.Delete(romPath);
        }
    }

    /// <summary>
    /// With skip-empty off, <c>bootOrder</c> enters an empty Disk II instead of skipping it.
    /// </summary>
    [Test]
    public void ScanBoot_BootOrder_SkipEmptyOff_EntersEmptyListedEntry()
    {
        string romPath = CreateRomImage();
        try
        {
            using IMachine machine = BuildMachine(
                romPath,
                skipEmptyDrives: false,
                removableMediaPrecedence: false,
                bootOrder: ["6", "7"],
                (6, "disk-ii-compatible", new DiskBootCard(6, hasMedia: false, loop: true, MarkerSlot6)),
                (7, "scsi", new BlockBootCard(hasMedia: true, VolumeKind.HardDisk, MarkerSlot7)));

            Step(machine, 64);

            Assert.Multiple(() =>
            {
                Assert.That(machine.Cpu.GetPC(), Is.EqualTo(0xC600));
                Assert.That(machine.Cpu.Halted, Is.False);
                Assert.That(machine.Cpu.Peek8(MarkerAddress), Is.Not.EqualTo(MarkerSlot7));
            });
        }
        finally
        {
            File.Delete(romPath);
        }
    }

    /// <summary>
    /// After <c>bootOrder</c> is exhausted, remaining slots are scanned in slot order.
    /// </summary>
    [Test]
    public void ScanBoot_BootOrder_AfterExhausted_FallsBackToSlotOrder()
    {
        string romPath = CreateRomImage();
        try
        {
            using IMachine machine = BuildMachine(
                romPath,
                skipEmptyDrives: true,
                removableMediaPrecedence: false,
                bootOrder: ["5"],
                (5, "smartport", new BlockBootCard(hasMedia: true, VolumeKind.HardDisk, MarkerSlot5, giveUp: true)),
                (6, "disk-ii-compatible", new DiskBootCard(6, hasMedia: true, loop: false, MarkerSlot6)),
                (7, "scsi", new BlockBootCard(hasMedia: true, VolumeKind.HardDisk, MarkerSlot7)));

            StepUntilStop(machine, 256);

            Assert.Multiple(() =>
            {
                Assert.That(machine.Cpu.Peek8(TraceCountAddress), Is.EqualTo(1));
                Assert.That(machine.Cpu.Peek8(TraceBase), Is.EqualTo(MarkerSlot5));
                Assert.That(machine.Cpu.Peek8(MarkerAddress), Is.EqualTo(MarkerSlot7));
                Assert.That(machine.Cpu.GetPC(), Is.EqualTo(StoppedPc(7)));
            });
        }
        finally
        {
            File.Delete(romPath);
        }
    }

    /// <summary>
    /// After <c>bootOrder</c> is exhausted, removable-media precedence still orders the remaining slots.
    /// </summary>
    [Test]
    public void ScanBoot_BootOrder_AfterExhausted_FallsBackToRemovablePrecedence()
    {
        string romPath = CreateRomImage();
        try
        {
            using IMachine machine = BuildMachine(
                romPath,
                skipEmptyDrives: true,
                removableMediaPrecedence: true,
                bootOrder: ["5"],
                (5, "smartport", new BlockBootCard(hasMedia: true, VolumeKind.HardDisk, MarkerSlot5, giveUp: true)),
                (6, "disk-ii-compatible", new DiskBootCard(6, hasMedia: true, loop: false, MarkerSlot6)),
                (7, "scsi", new BlockBootCard(hasMedia: true, VolumeKind.HardDisk, MarkerSlot7)));

            StepUntilStop(machine, 256);

            Assert.Multiple(() =>
            {
                Assert.That(machine.Cpu.Peek8(TraceCountAddress), Is.EqualTo(1));
                Assert.That(machine.Cpu.Peek8(TraceBase), Is.EqualTo(MarkerSlot5));
                Assert.That(machine.Cpu.Peek8(MarkerAddress), Is.EqualTo(MarkerSlot6));
                Assert.That(machine.Cpu.GetPC(), Is.EqualTo(StoppedPc(6)));
            });
        }
        finally
        {
            File.Delete(romPath);
        }
    }

    /// <summary>
    /// A unit-specific attempt consumes the slot, so the slot-level target is not entered again.
    /// </summary>
    [Test]
    public void ScanBoot_UnitSpecificAttempt_DoesNotReenterSlotLevelTarget()
    {
        string romPath = CreateRomImage();
        try
        {
            using IMachine machine = BuildMachine(
                romPath,
                skipEmptyDrives: true,
                removableMediaPrecedence: false,
                bootOrder: ["5:2"],
                (5, "smartport", new BlockBootCard(hasMedia: true, VolumeKind.HardDisk, MarkerSlot5, giveUp: true)),
                (7, "scsi", new BlockBootCard(hasMedia: true, VolumeKind.HardDisk, MarkerSlot7)));

            StepUntilStop(machine, 256);

            Assert.Multiple(() =>
            {
                Assert.That(machine.Cpu.Peek8(TraceCountAddress), Is.EqualTo(1), "Slot 5 must be entered once.");
                Assert.That(machine.Cpu.Peek8(TraceBase), Is.EqualTo(MarkerSlot5));
                Assert.That(machine.Cpu.Peek8(MarkerAddress), Is.EqualTo(MarkerSlot7));
                Assert.That(machine.Cpu.GetPC(), Is.EqualTo(StoppedPc(7)));
            });
        }
        finally
        {
            File.Delete(romPath);
        }
    }

    /// <summary>
    /// A <c>bootOrder</c> of <c>5:3</c> drives the scan, sets the pending unit, and reads that unit's block 0.
    /// </summary>
    [Test]
    public void BootOrder_BlockUnit3_IsAcceptedAndPending()
    {
        string romPath = CreateRomImage();
        try
        {
            BlockBootCard card = CreateBlockReadCard(
                Units((1, false, VolumeKind.Floppy35), (2, false, VolumeKind.Floppy35), (3, true, VolumeKind.HardDisk)),
                Signatures((1, 0x11), (3, 0x33)));
            using IMachine machine = BuildMachine(
                romPath,
                skipEmptyDrives: true,
                removableMediaPrecedence: false,
                bootOrder: ["5:3"],
                (5, "smartport", card));

            BootScanTrapController controller = RequireBootScan(machine);
            Assert.That(controller.ConfiguredBootOrder, Does.Contain("5:3"));
            StepUntilStop(machine, 512);

            AssertPendingBlock(machine, card, unit: 3, signature: 0x33);
            Assert.That(card.PendingUnits, Is.EqualTo(new[] { 3 }));
        }
        finally
        {
            File.Delete(romPath);
        }
    }

    /// <summary>
    /// A scan-initiated boot of unit 3 reads block 2 from that volume when floppy units 1 and 2 are empty.
    /// </summary>
    [Test]
    public void ScanBoot_RealSmartPort_Unit3SecondRead_UsesBootedVolume()
    {
        RunRealSmartPortScan(bootUnit: 3, bootOrder: "5:3", ScanBootProbe.SecondRead);
    }

    /// <summary>
    /// A scan-initiated boot of unit 5 reads block 2 from that volume when floppy units 1 and 2 are empty.
    /// </summary>
    [Test]
    public void ScanBoot_RealSmartPort_Unit5SecondRead_UsesBootedVolume()
    {
        RunRealSmartPortScan(bootUnit: 5, bootOrder: "5:5", ScanBootProbe.SecondRead);
    }

    /// <summary>
    /// Booting unit 3 leaves the real unit 1 floppy at S2D1 (<c>$20</c>).
    /// </summary>
    [Test]
    public void ScanBoot_RealSmartPort_Unit3_FloppyReachableAtSlot2Drive1()
    {
        RunRealSmartPortScan(bootUnit: 3, bootOrder: "5:3", ScanBootProbe.Slot2Drive1);
    }

    /// <summary>
    /// Booting unit 5 leaves the real unit 1 floppy at SmartPort unit 5.
    /// </summary>
    [Test]
    public void ScanBoot_RealSmartPort_Unit5_FloppyReachableAtSmartPortUnit()
    {
        RunRealSmartPortScan(bootUnit: 5, bootOrder: "5:5", ScanBootProbe.SmartPortUnit);
    }

    /// <summary>
    /// Entering <c>$Cn14</c> with no pending unit clears stale block-unit override state.
    /// </summary>
    [Test]
    public void BlockUnitTrap_NoPendingUnit_ClearsOverrideState()
    {
        string romPath = CreateRomImage();
        try
        {
            var card = new BlockBootCard(hasMedia: true, VolumeKind.HardDisk, MarkerSlot5);
            card.SetPendingBootUnit(3);
            using IMachine machine = BuildMachine(
                romPath,
                skipEmptyDrives: true,
                removableMediaPrecedence: false,
                bootOrder: null,
                (5, "smartport", card));

            machine.Cpu.SetPC(0xC514);
            machine.Step();

            Assert.Multiple(() =>
            {
                Assert.That(card.PendingUnit, Is.EqualTo(0));
                Assert.That(card.ClearPendingBootUnitCount, Is.GreaterThanOrEqualTo(1));
            });
        }
        finally
        {
            File.Delete(romPath);
        }
    }

    /// <summary>
    /// Starting a new scan clears stale block-unit overrides before target selection.
    /// </summary>
    [Test]
    public void ScanBegin_ClearsOverrideStateForBlockCards()
    {
        string romPath = CreateRomImage();
        try
        {
            var card = new BlockBootCard(hasMedia: true, VolumeKind.HardDisk, MarkerSlot5);
            card.SetPendingBootUnit(3);
            using IMachine machine = BuildMachine(
                romPath,
                skipEmptyDrives: true,
                removableMediaPrecedence: false,
                bootOrder: ["6"],
                (5, "smartport", card),
                (6, "disk-ii-compatible", new DiskBootCard(6, hasMedia: true, loop: true, MarkerSlot6)));

            machine.Cpu.SetPC(0xFABA);
            machine.Step();

            Assert.Multiple(() =>
            {
                Assert.That(card.PendingUnit, Is.EqualTo(0));
                Assert.That(card.ClearPendingBootUnitCount, Is.GreaterThanOrEqualTo(1));
            });
        }
        finally
        {
            File.Delete(romPath);
        }
    }

    /// <summary>
    /// A warm reset drops a scan-selected unit that <c>$Cn14</c> has not applied, so a later plain entry does not revive it.
    /// </summary>
    [Test]
    public void WarmReset_DropsUnappliedScanUnit()
    {
        string romPath = CreateRomImage();
        try
        {
            BlockBootCard card = CreateBlockReadCard(
                Units((1, false, VolumeKind.Floppy35), (2, false, VolumeKind.Floppy35), (3, true, VolumeKind.HardDisk)),
                Signatures((3, 0x33)));
            using IMachine machine = BuildMachine(
                romPath,
                skipEmptyDrives: true,
                removableMediaPrecedence: false,
                bootOrder: ["5:3"],
                (5, "smartport", card));

            machine.Cpu.SetPC(0xFABA);
            machine.Step();
            Assert.Multiple(() =>
            {
                Assert.That(machine.Cpu.GetPC(), Is.EqualTo(0xC500));
                Assert.That(card.PendingUnits, Is.Empty);
            });

            machine.Reset();
            int clearsBeforeEntry = card.ClearPendingBootUnitCount;
            machine.Cpu.SetPC(0xC514);
            machine.Step();

            Assert.Multiple(() =>
            {
                Assert.That(card.PendingUnit, Is.EqualTo(0));
                Assert.That(card.PendingUnits, Is.Empty);
                Assert.That(card.ClearPendingBootUnitCount, Is.GreaterThan(clearsBeforeEntry));
            });
        }
        finally
        {
            File.Delete(romPath);
        }
    }

    /// <summary>
    /// A one-shot override of <c>5:3</c> selects that unit's block 0 ahead of a higher Disk II.
    /// </summary>
    [Test]
    public void ScanBoot_OneShotOverride_BlockUnit3_ReadsThatBlock()
    {
        string romPath = CreateRomImage();
        try
        {
            BlockBootCard card = CreateBlockReadCard(
                Units((1, true, VolumeKind.Floppy35), (3, true, VolumeKind.HardDisk)),
                Signatures((1, 0x11), (3, 0x33)));
            using IMachine machine = BuildMachine(
                romPath,
                skipEmptyDrives: true,
                removableMediaPrecedence: false,
                bootOrder: ["6"],
                (5, "smartport", card),
                (6, "disk-ii-compatible", new DiskBootCard(6, hasMedia: true, loop: false, MarkerSlot6)));

            BootScanTrapController controller = RequireBootScan(machine);
            bool accepted = controller.TrySetOneShotOverride(["5:3"], out string? error);

            Assert.Multiple(() =>
            {
                Assert.That(accepted, Is.True);
                Assert.That(error, Is.Null);
            });
            StepUntilStop(machine, 512);

            AssertPendingBlock(machine, card, unit: 3, signature: 0x33);
            Assert.That(machine.Cpu.Peek8(MarkerAddress), Is.EqualTo(0x33));
        }
        finally
        {
            File.Delete(romPath);
        }
    }

    /// <summary>
    /// Skip-empty boots the hard disk on unit 3 when units 1 and 2 are empty 3.5" drives.
    /// </summary>
    [Test]
    public void ScanBoot_SkipEmpty_EmptyFloppy35Units_BootsHardDiskUnit3()
    {
        string romPath = CreateRomImage();
        try
        {
            BlockBootCard card = CreateBlockReadCard(
                Units((1, false, VolumeKind.Floppy35), (2, false, VolumeKind.Floppy35), (3, true, VolumeKind.HardDisk)),
                Signatures((1, 0x11), (3, 0x33)));
            using IMachine machine = BuildMachine(
                romPath,
                skipEmptyDrives: true,
                removableMediaPrecedence: false,
                bootOrder: null,
                (5, "smartport", card));

            BootScanTrapController controller = RequireBootScan(machine);
            Assert.That(controller.EffectiveOrderPreview, Is.EqualTo(new[] { "5:3" }));
            StepUntilStop(machine, 512);

            AssertPendingBlock(machine, card, unit: 3, signature: 0x33);
            Assert.That(card.PendingUnits, Is.EqualTo(new[] { 3 }));
        }
        finally
        {
            File.Delete(romPath);
        }
    }

    /// <summary>
    /// Precedence tries a 5.25" with media, then a 3.5" with media, then the first hard disk.
    /// A failed unit does not hide later units on the same card.
    /// </summary>
    [Test]
    public void ScanBoot_Precedence_525Then35ThenFirstHardDisk_DoesNotHideLaterUnits()
    {
        string romPath = CreateRomImage();
        try
        {
            BlockBootCard card = CreateBlockReadCard(
                Units(
                    (1, true, VolumeKind.Floppy35),
                    (2, false, VolumeKind.Floppy35),
                    (3, true, VolumeKind.HardDisk),
                    (4, true, VolumeKind.HardDisk),
                    (5, true, VolumeKind.HardDisk),
                    (6, true, VolumeKind.HardDisk)),
                Signatures((1, 0x35), (3, 0x33), (4, 0x44)),
                failingUnits: new HashSet<int> { 1 });
            using IMachine machine = BuildMachine(
                romPath,
                skipEmptyDrives: true,
                removableMediaPrecedence: true,
                bootOrder: null,
                (5, "smartport", card),
                (6, "disk-ii-compatible", new DiskBootCard(6, hasMedia: true, loop: false, MarkerSlot6, giveUp: true)));

            StepUntilStop(machine, 512);

            Assert.Multiple(() =>
            {
                Assert.That(machine.Cpu.Peek8(TraceCountAddress), Is.EqualTo(1));
                Assert.That(machine.Cpu.Peek8(TraceBase), Is.EqualTo(MarkerSlot6));
                Assert.That(card.PendingUnits, Is.EqualTo(new[] { 1, 3 }));
            });
            AssertPendingBlock(machine, card, unit: 3, signature: 0x33);
        }
        finally
        {
            File.Delete(romPath);
        }
    }

    /// <summary>
    /// A sparse card boots the configured unit by number and does not treat holes as unit 1.
    /// </summary>
    [Test]
    public void ScanBoot_SparseLayout_BootsConfiguredUnit6()
    {
        string romPath = CreateRomImage();
        try
        {
            BlockBootCard card = CreateBlockReadCard(
                Units((1, false, VolumeKind.Floppy35), (6, true, VolumeKind.HardDisk)),
                Signatures((1, 0x11), (6, 0x66)));
            using IMachine machine = BuildMachine(
                romPath,
                skipEmptyDrives: true,
                removableMediaPrecedence: false,
                bootOrder: null,
                (5, "smartport", card));

            BootScanTrapController controller = RequireBootScan(machine);
            Assert.Multiple(() =>
            {
                Assert.That(card.TryGetBootUnit(2, out _), Is.False);
                Assert.That(card.TryGetBootUnit(6, out BlockBootUnit unit6), Is.True);
                Assert.That(unit6.HasMedia, Is.True);
                Assert.That(controller.EffectiveOrderPreview, Is.EqualTo(new[] { "5:6" }));
            });
            StepUntilStop(machine, 512);

            AssertPendingBlock(machine, card, unit: 6, signature: 0x66);
        }
        finally
        {
            File.Delete(romPath);
        }
    }

    /// <summary>
    /// DrivePort fallback order uses profile-unit precedence: 5.25", then 3.5", then fixed media.
    /// </summary>
    [Test]
    public void ScanBoot_DrivePortFallback_UsesDefaultProfileUnitPrecedence()
    {
        string romPath = CreateRomImage();
        using var logger = new LoggerConfiguration().CreateLogger();
        try
        {
            var card = new DrivePortCard(logger);
            card.AddUnit(CreateDeclaration(4, VolumeKind.HardDisk, removable: false), new RamVolumeMedia(4, writeProtected: false, saveImagePath: null), imagePath: null);
            card.AddUnit(CreateDeclaration(1, VolumeKind.Floppy525, removable: true), blockMedia: null, trackMedia: new ConstantTrackMedia(), imagePath: null);
            card.AddUnit(CreateDeclaration(6, VolumeKind.Floppy35, removable: true), new RamVolumeMedia(800, writeProtected: false, saveImagePath: null), imagePath: null);
            card.AddUnit(CreateDeclaration(3, VolumeKind.Floppy525, removable: true), blockMedia: null, trackMedia: new ConstantTrackMedia(), imagePath: null);

            using IMachine machine = BuildMachine(
                romPath,
                skipEmptyDrives: true,
                removableMediaPrecedence: false,
                bootOrder: null,
                (5, "driveport", card));
            BootScanTrapController controller = RequireBootScan(machine);

            Assert.That(controller.EffectiveOrderPreview, Is.EqualTo(new[] { "5:1", "5:3", "5:6", "5:4" }));
        }
        finally
        {
            File.Delete(romPath);
        }
    }

    /// <summary>
    /// One-shot validation accepts configured DrivePort profile units.
    /// </summary>
    [Test]
    public void OneShotOverride_DrivePortProfileUnit_IsAccepted()
    {
        string romPath = CreateRomImage();
        using var logger = new LoggerConfiguration().CreateLogger();
        try
        {
            var card = new DrivePortCard(logger);
            card.AddUnit(CreateDeclaration(1, VolumeKind.Floppy525, removable: true), blockMedia: null, trackMedia: new ConstantTrackMedia(), imagePath: null);
            card.AddUnit(CreateDeclaration(4, VolumeKind.HardDisk, removable: false), new RamVolumeMedia(4, writeProtected: false, saveImagePath: null), imagePath: null);
            using IMachine machine = BuildMachine(
                romPath,
                skipEmptyDrives: true,
                removableMediaPrecedence: false,
                bootOrder: null,
                (5, "driveport", card));
            BootScanTrapController controller = RequireBootScan(machine);

            bool accepted = controller.TrySetOneShotOverride(["5:1"], out string? error);
            bool rejected = controller.TrySetOneShotOverride(["5:3"], out string? rejectedError);

            Assert.Multiple(() =>
            {
                Assert.That(accepted, Is.True, error);
                Assert.That(rejected, Is.False);
                Assert.That(rejectedError, Is.EqualTo("Slot 5 unit 3 is not configured."));
            });
        }
        finally
        {
            File.Delete(romPath);
        }
    }

    /// <summary>
    /// SCSI and workstation profile types accept a configured block unit above 2.
    /// </summary>
    /// <param name="cardType">The block-card profile type.</param>
    [TestCase("scsi")]
    [TestCase("workstation")]
    public void BootOrder_ScsiAndWorkstationUnit3_BootThatUnit(string cardType)
    {
        string romPath = CreateRomImage();
        try
        {
            BlockBootCard card = CreateBlockReadCard(
                Units((3, true, VolumeKind.HardDisk)),
                Signatures((3, 0x33)));
            using IMachine machine = BuildMachine(
                romPath,
                skipEmptyDrives: true,
                removableMediaPrecedence: false,
                bootOrder: ["5:3"],
                (5, cardType, card));

            StepUntilStop(machine, 512);
            AssertPendingBlock(machine, card, unit: 3, signature: 0x33);
        }
        finally
        {
            File.Delete(romPath);
        }
    }

    /// <summary>
    /// Block scan boot rejects a unit above the card cap of 8.
    /// </summary>
    [Test]
    public void BootOrder_BlockUnit9_IsRejected()
    {
        string romPath = CreateRomImage();
        try
        {
            InvalidOperationException? error = Assert.Throws<InvalidOperationException>(() =>
                BuildMachine(
                    romPath,
                    skipEmptyDrives: true,
                    removableMediaPrecedence: false,
                    bootOrder: ["5:9"],
                    (5, "smartport", new BlockBootCard(hasMedia: true, VolumeKind.HardDisk, MarkerSlot5))));

            Assert.That(error!.Message, Does.Contain("1 through 8"));
        }
        finally
        {
            File.Delete(romPath);
        }
    }

    /// <summary>
    /// Disk II scan boot rejects drive 2.
    /// </summary>
    [Test]
    public void BootOrder_DiskIIDrive2_IsRejected()
    {
        string romPath = CreateRomImage();
        try
        {
            InvalidOperationException? error = Assert.Throws<InvalidOperationException>(() =>
                BuildMachine(
                    romPath,
                    skipEmptyDrives: true,
                    removableMediaPrecedence: false,
                    bootOrder: ["6:2"],
                    (6, "disk-ii-compatible", new DiskBootCard(6, hasMedia: false, loop: true, MarkerSlot6))));

            Assert.That(error!.Message, Does.Contain("drive 1"));
        }
        finally
        {
            File.Delete(romPath);
        }
    }

    /// <summary>
    /// Direct slot entry bypasses scan policy and stays in the empty Disk II ROM.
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
                removableMediaPrecedence: false,
                bootOrder: null,
                (6, "disk-ii-compatible", new DiskBootCard(6, hasMedia: false, loop: true, MarkerSlot6)),
                (5, "smartport", new BlockBootCard(hasMedia: true, VolumeKind.HardDisk, MarkerSlot5)));

            machine.Cpu.SetPC(0xC600);
            Step(machine, 8);

            Assert.Multiple(() =>
            {
                Assert.That(machine.Cpu.GetPC(), Is.EqualTo(0xC600));
                Assert.That(machine.Cpu.Peek8(MarkerAddress), Is.Not.EqualTo(MarkerSlot5));
            });
        }
        finally
        {
            File.Delete(romPath);
        }
    }

    /// <summary>
    /// PC after the slot ROM's STP. Implied mode has already fetched the opcode.
    /// </summary>
    private static ushort StoppedPc(int slot) => (ushort)(0xC000 | (slot << 8) | 0x06);

    private static IMachine BuildMachine(
        string romPath,
        bool skipEmptyDrives,
        bool removableMediaPrecedence,
        IReadOnlyList<string>? bootOrder,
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
                RemovableMediaPrecedence = removableMediaPrecedence,
                BootOrder = bootOrder?.ToList(),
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
        machine.PowerOnMemoryPattern = new PowerOnMemoryPattern(PowerOnMemoryPatternKind.Zero, 0);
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

    private static void WriteStop(byte[] rom, byte marker)
    {
        rom[0x00] = 0xA9;
        rom[0x01] = marker;
        rom[0x02] = 0x8D;
        rom[0x03] = 0x40;
        rom[0x04] = 0x02;
        rom[0x05] = 0xDB;
    }

    private static void WriteGiveUp(byte[] rom, byte marker)
    {
        // LDA #marker / LDX $0241 / STA $0300,X / INC $0241 / JMP $FABA
        rom[0x00] = 0xA9;
        rom[0x01] = marker;
        rom[0x02] = 0xAE;
        rom[0x03] = 0x41;
        rom[0x04] = 0x02;
        rom[0x05] = 0x9D;
        rom[0x06] = 0x00;
        rom[0x07] = 0x03;
        rom[0x08] = 0xEE;
        rom[0x09] = 0x41;
        rom[0x0A] = 0x02;
        rom[0x0B] = 0x4C;
        rom[0x0C] = 0xBA;
        rom[0x0D] = 0xFA;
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

    private static BootScanTrapController RequireBootScan(IMachine machine)
    {
        BootScanTrapController? controller = machine.GetComponent<BootScanTrapController>();
        Assert.That(controller, Is.Not.Null);
        return controller ?? throw new InvalidOperationException("Boot scan controller was not installed.");
    }

    private static void AssertPendingBlock(IMachine machine, BlockBootCard card, int unit, byte signature)
    {
        Assert.Multiple(() =>
        {
            Assert.That(card.PendingUnit, Is.EqualTo(unit));
            Assert.That(machine.Cpu.GetPC(), Is.EqualTo(BootBlockStopPc));
            Assert.That(machine.Cpu.Peek8(BootBlockAddress), Is.EqualTo(signature));
            Assert.That(machine.Cpu.Peek8(MarkerAddress), Is.EqualTo(signature));
            Assert.That(machine.Cpu.Peek8(ProdosUnitAddress), Is.EqualTo(Slot5Unit1Byte));
            Assert.That(machine.Cpu.Halted, Is.True);
        });
    }

    private static void RunRealSmartPortScan(int bootUnit, string bootOrder, ScanBootProbe probe)
    {
        string romPath = CreateRomImage();
        using var logger = new LoggerConfiguration().CreateLogger();
        try
        {
            const int slot = 5;
            const byte bootMarker = 0xB3;
            const byte floppyMarker = 0xF1;
            using SmartPortCard card = CreateSmartPortScanCard(logger, bootUnit, bootMarker, floppyMarker, probe);
            using IMachine machine = BuildMachine(
                romPath,
                skipEmptyDrives: true,
                removableMediaPrecedence: false,
                bootOrder: [bootOrder],
                (slot, "smartport", card));

            StepUntilStop(machine, 2048);

            Assert.Multiple(() =>
            {
                Assert.That(machine.Cpu.Halted, Is.True);
                Assert.That(machine.Cpu.Peek8(MarkerAddress), Is.EqualTo(bootMarker));
                if (probe != ScanBootProbe.SecondRead)
                {
                    Assert.That(machine.Cpu.Peek8(TraceCountAddress), Is.EqualTo(floppyMarker));
                }
            });
        }
        finally
        {
            File.Delete(romPath);
        }
    }

    private static SmartPortCard CreateSmartPortScanCard(ILogger logger, int bootUnit, byte bootMarker, byte floppyMarker, ScanBootProbe probe)
    {
        var card = new SmartPortCard(logger) { SlotNumber = 5 };
        RamVolumeMedia? unitOne = probe == ScanBootProbe.SecondRead
            ? null
            : CreateBootMedia(blockCount: 800, blockTwoMarker: floppyMarker);
        RamVolumeMedia bootMedia = CreateBootMedia(blockCount: 8, blockZero: CreateScanBootBlock(probe, bootUnit), blockTwoMarker: bootMarker);

        card.AddUnit(CreateDeclaration(1, VolumeKind.Floppy35, removable: true), unitOne, imagePath: null);
        card.AddUnit(CreateDeclaration(2, VolumeKind.Floppy35, removable: true), media: null, imagePath: null);
        card.AddUnit(CreateDeclaration(bootUnit, VolumeKind.HardDisk, removable: false), bootMedia, imagePath: null);
        return card;
    }

    private static RamVolumeMedia CreateBootMedia(int blockCount, byte[]? blockZero = null, byte? blockTwoMarker = null)
    {
        var media = new RamVolumeMedia(blockCount, writeProtected: false, saveImagePath: null);
        if (blockZero is not null)
        {
            media.WriteBlock(0, blockZero);
        }

        if (blockTwoMarker.HasValue)
        {
            byte[] markerBlock = new byte[512];
            markerBlock[0] = blockTwoMarker.Value;
            media.WriteBlock(2, markerBlock);
        }

        return media;
    }

    private static DriveDeclaration CreateDeclaration(int unit, VolumeKind kind, bool removable)
        => new(
            Unit: unit,
            Kind: kind,
            Backing: VolumeBacking.Image,
            Image: null,
            SaveImage: null,
            Blocks: null,
            Removable: removable,
            WriteProtect: false,
            Mode: kind == VolumeKind.Floppy525 ? Floppy525Mode.Nibble : Floppy525Mode.Auto);

    private static byte[] CreateScanBootBlock(ScanBootProbe probe, int bootUnit)
    {
        byte[] block = new byte[512];
        block[0x01] = 0x86; // STX $43
        block[0x02] = 0x43;
        block[0x03] = 0xA9; // LDA #$01
        block[0x04] = 0x01;
        block[0x05] = 0x85; // STA $42
        block[0x06] = 0x42;
        block[0x07] = 0xA9; // LDA #$00
        block[0x08] = 0x00;
        block[0x09] = 0x85; // STA $44
        block[0x0A] = 0x44;
        block[0x0B] = 0xA9; // LDA #$09
        block[0x0C] = 0x09;
        block[0x0D] = 0x85; // STA $45
        block[0x0E] = 0x45;
        block[0x0F] = 0xA9; // LDA #$02
        block[0x10] = 0x02;
        block[0x11] = 0x85; // STA $46
        block[0x12] = 0x46;
        block[0x13] = 0xA9; // LDA #$00
        block[0x14] = 0x00;
        block[0x15] = 0x85; // STA $47
        block[0x16] = 0x47;
        block[0x17] = 0x20; // JSR $C580
        block[0x18] = 0x80;
        block[0x19] = 0xC5;
        block[0x1A] = 0xB0; // BCS fail
        block[0x1C] = 0xAD; // LDA $0900
        block[0x1D] = 0x00;
        block[0x1E] = 0x09;
        block[0x1F] = 0x8D; // STA $0240
        block[0x20] = 0x40;
        block[0x21] = 0x02;
        if (probe == ScanBootProbe.SecondRead)
        {
            block[0x1B] = 0x07; // to $23
            block[0x22] = 0xDB; // STP
            block[0x23] = 0xA9; // LDA #$EE
            block[0x24] = 0xEE;
            block[0x25] = 0x8D; // STA $0240
            block[0x26] = 0x40;
            block[0x27] = 0x02;
            block[0x28] = 0xDB; // STP
            return block;
        }

        if (probe == ScanBootProbe.Slot2Drive1)
        {
            block[0x1B] = 0x16; // to $32
            block[0x22] = 0xA9; // LDA #$20
            block[0x23] = 0x20;
            block[0x24] = 0x85; // STA $43
            block[0x25] = 0x43;
            block[0x26] = 0x20; // JSR $C580
            block[0x27] = 0x80;
            block[0x28] = 0xC5;
            block[0x29] = 0xB0; // BCS $32
            block[0x2A] = 0x07;
            block[0x2B] = 0xAD; // LDA $0900
            block[0x2C] = 0x00;
            block[0x2D] = 0x09;
            block[0x2E] = 0x8D; // STA $0241
            block[0x2F] = 0x41;
            block[0x30] = 0x02;
            block[0x31] = 0xDB; // STP
            block[0x32] = 0xA9; // LDA #$EE
            block[0x33] = 0xEE;
            block[0x34] = 0x8D; // STA $0240
            block[0x35] = 0x40;
            block[0x36] = 0x02;
            block[0x37] = 0xDB; // STP
            return block;
        }

        block[0x1B] = 0x15; // to $31
        block[0x22] = 0x20; // JSR $C583
        block[0x23] = 0x83;
        block[0x24] = 0xC5;
        block[0x25] = SmartPortCommand.Read;
        block[0x26] = 0x40; // parameter list at $0840
        block[0x27] = 0x08;
        block[0x28] = 0xB0; // BCS $31
        block[0x29] = 0x07;
        block[0x2A] = 0xAD; // LDA $0900
        block[0x2B] = 0x00;
        block[0x2C] = 0x09;
        block[0x2D] = 0x8D; // STA $0241
        block[0x2E] = 0x41;
        block[0x2F] = 0x02;
        block[0x30] = 0xDB; // STP
        block[0x31] = 0xA9; // LDA #$EE
        block[0x32] = 0xEE;
        block[0x33] = 0x8D; // STA $0240
        block[0x34] = 0x40;
        block[0x35] = 0x02;
        block[0x36] = 0xDB; // STP
        block[0x40] = 0x03;
        block[0x41] = (byte)bootUnit;
        block[0x42] = 0x00; // buffer $0900
        block[0x43] = 0x09;
        block[0x44] = 0x02; // block 2
        block[0x45] = 0x00;
        block[0x46] = 0x00;
        return block;
    }

    private static BlockBootCard CreateBlockReadCard(
        IReadOnlyDictionary<int, (bool HasMedia, VolumeKind Kind)> units,
        IReadOnlyDictionary<int, byte> signatures,
        IReadOnlySet<int>? failingUnits = null)
        => new(false, VolumeKind.HardDisk, marker: 0, readBlockZero: true, units: units, blockSignatures: signatures, failingUnits: failingUnits);

    private static Dictionary<int, (bool HasMedia, VolumeKind Kind)> Units(
        params (int Unit, bool HasMedia, VolumeKind Kind)[] entries)
    {
        var units = new Dictionary<int, (bool HasMedia, VolumeKind Kind)>(entries.Length);
        foreach ((int unit, bool hasMedia, VolumeKind kind) in entries)
        {
            units[unit] = (hasMedia, kind);
        }

        return units;
    }

    private static Dictionary<int, byte> Signatures(params (int Unit, byte Signature)[] entries)
    {
        var signatures = new Dictionary<int, byte>(entries.Length);
        foreach ((int unit, byte signature) in entries)
        {
            signatures[unit] = signature;
        }

        return signatures;
    }

    private sealed class DiskBootCard : ISlotCard, IDiskController
    {
        private readonly bool hasMedia;
        private readonly bool loop;
        private readonly byte marker;
        private readonly bool giveUp;
        private readonly byte[] rom = new byte[256];

        public DiskBootCard(int slot, bool hasMedia, bool loop, byte marker, bool giveUp = false)
        {
            this.hasMedia = hasMedia;
            this.loop = loop;
            this.marker = marker;
            this.giveUp = giveUp;
            this.SlotNumber = slot;
            this.WriteRom();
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
            this.WriteRom();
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

        // No cached track, so the interface's flush-before-drop has nothing to preserve.
        public void InvalidateTrackCache(int driveIndex)
        {
            _ = driveIndex;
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

        private void WriteRom()
        {
            byte page = (byte)(0xC0 | this.SlotNumber);
            Array.Fill(this.rom, (byte)0xEA);
            this.rom[0x01] = 0x20;
            this.rom[0x03] = 0x00;
            this.rom[0x05] = 0x03;
            this.rom[0x07] = 0x3C;
            if (this.giveUp)
            {
                WriteGiveUp(this.rom, this.marker);
                return;
            }

            if (this.loop)
            {
                this.rom[0x00] = 0x4C;
                this.rom[0x01] = 0x00;
                this.rom[0x02] = page;
                return;
            }

            WriteStop(this.rom, this.marker);
        }
    }

    private sealed class BlockBootCard : ISlotCard, IBlockBootSurface
    {
        private readonly bool hasMedia;
        private readonly VolumeKind kind;
        private readonly bool readBlockZero;
        private readonly byte[] rom = new byte[256];
        private readonly IReadOnlyDictionary<int, (bool HasMedia, VolumeKind Kind)>? units;
        private readonly Dictionary<int, byte[]> blockImages = [];
        private readonly IReadOnlySet<int> failingUnits;
        private readonly List<int> pendingUnits = [];
        private IEventContext? eventContext;
        private int slotNumber;
        private bool bootReadRegistered;

        public BlockBootCard(
            bool hasMedia,
            VolumeKind kind,
            byte marker,
            bool giveUp = false,
            IReadOnlyDictionary<int, (bool HasMedia, VolumeKind Kind)>? units = null,
            bool readBlockZero = false,
            IReadOnlyDictionary<int, byte>? blockSignatures = null,
            IReadOnlySet<int>? failingUnits = null)
        {
            this.hasMedia = hasMedia;
            this.kind = kind;
            this.units = units;
            this.readBlockZero = readBlockZero;
            this.failingUnits = failingUnits ?? new HashSet<int>();
            this.PendingUnit = 0;
            if (blockSignatures is not null)
            {
                foreach ((int unit, byte signature) in blockSignatures)
                {
                    this.blockImages[unit] = CreateBootBlock(signature);
                }
            }

            Array.Fill(this.rom, (byte)0xEA);
            if (readBlockZero)
            {
                return;
            }

            if (giveUp)
            {
                WriteGiveUp(this.rom, marker);
            }
            else
            {
                WriteStop(this.rom, marker);
            }
        }

        public string Name => "Block Card";

        public string DeviceType => "smartport";

        public PeripheralKind Kind => PeripheralKind.SlotCard;

        public int SlotNumber
        {
            get => this.slotNumber;
            set
            {
                this.slotNumber = value;
                this.InstallBootFirmware();
                this.RegisterBootReadTrap();
            }
        }

        public SlotIOHandlers? IOHandlers => null;

        public IBusTarget? ROMRegion => new MaskedSlotRom(this.rom);

        public IBusTarget? ExpansionROMRegion => null;

        public int UnitCount => this.units?.Count ?? 2;

        public int HighestConfiguredUnit => this.units is null ? 2 : this.units.Keys.Max();

        public int PendingUnit { get; private set; }

        public int ClearPendingBootUnitCount { get; private set; }

        public IReadOnlyList<int> PendingUnits => this.pendingUnits;

        public BlockBootUnit GetBootUnit(int unitIndex)
        {
            int unit = unitIndex + 1;
            if (this.units is not null)
            {
                return this.units.TryGetValue(unit, out (bool HasMedia, VolumeKind Kind) unitData)
                    ? new BlockBootUnit(unitData.HasMedia, unitData.Kind)
                    : default;
            }

            return unitIndex is >= 0 and < 2
                ? new BlockBootUnit(this.hasMedia, this.kind)
                : default;
        }

        public bool TryGetBootUnit(int unit, out BlockBootUnit bootUnit)
        {
            if (this.units is not null)
            {
                if (this.units.TryGetValue(unit, out (bool HasMedia, VolumeKind Kind) unitData))
                {
                    bootUnit = new BlockBootUnit(unitData.HasMedia, unitData.Kind);
                    return true;
                }

                bootUnit = default;
                return false;
            }

            if (unit is < 1 or > 2)
            {
                bootUnit = default;
                return false;
            }

            bootUnit = new BlockBootUnit(this.hasMedia, this.kind);
            return true;
        }

        public void SetPendingBootUnit(int unit)
        {
            this.PendingUnit = unit;
            this.pendingUnits.Add(unit);
        }

        public void ClearPendingBootUnit()
        {
            this.PendingUnit = 0;
            this.ClearPendingBootUnitCount++;
        }

        public void Initialize(IEventContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            this.eventContext = context;
            this.RegisterBootReadTrap();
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

        private static byte[] CreateBootBlock(byte signature)
        {
            var block = new byte[8];
            block[0] = signature;
            block[1] = 0xA9;
            block[2] = signature;
            block[3] = 0x8D;
            block[4] = 0x40;
            block[5] = 0x02;
            block[6] = 0xDB;
            return block;
        }

        private void InstallBootFirmware()
        {
            if (!this.readBlockZero || this.slotNumber is < 1 or > 7)
            {
                return;
            }

            BlockFirmwareImage.Create(this.slotNumber, Math.Max(1, this.HighestConfiguredUnit), anyRemovable: false)
                .CopyTo(this.rom, 0);
        }

        private void RegisterBootReadTrap()
        {
            if (!this.readBlockZero || this.bootReadRegistered || this.slotNumber is < 1 or > 7 || this.eventContext is null)
            {
                return;
            }

            if (this.eventContext.GetComponent<ITrapRegistry>() is not ITrapRegistry registry)
            {
                return;
            }

            registry.RegisterSlotDependent(
                (Addr)(0xC000 | (this.slotNumber << 8) | 0x80),
                this.slotNumber,
                "TEST_BOOT_READ",
                TrapCategory.SlotFirmware,
                this.ReadPendingBlockZero,
                "Read block zero of the pending boot unit.");
            this.bootReadRegistered = true;
        }

        private TrapResult ReadPendingBlockZero(ICpu cpu, IMemoryBus bus, IEventContext context)
        {
            _ = bus;
            _ = context;
            int unit = this.PendingUnit;
            if (this.failingUnits.Contains(unit) || !this.blockImages.TryGetValue(unit, out byte[]? image))
            {
                cpu.Registers.A.SetByte(SmartPortError.NoDevice);
                cpu.Registers.P.SetCarry(true);
                return TrapResult.Success(new Cycle(2));
            }

            ushort buffer = (ushort)(cpu.Peek8(0x0044) | (cpu.Peek8(0x0045) << 8));
            for (int index = 0; index < image.Length; index++)
            {
                cpu.Poke8((ushort)(buffer + index), image[index]);
            }

            cpu.Registers.A.SetByte(SmartPortError.Ok);
            cpu.Registers.P.SetCarry(false);
            return TrapResult.Success(new Cycle(2));
        }
    }

    private sealed class ConstantTrackMedia : I525Media
    {
        private readonly byte[] track = Enumerable.Repeat((byte)0xFF, GcrEncoder.StandardTrackLength).ToArray();

        public DiskGeometry Geometry => DiskGeometry.Standard525Dos;

        public int OptimalTrackLength => GcrEncoder.StandardTrackLength;

        public bool IsReadOnly => false;

        public void ReadTrack(int quarterTrack, Span<byte> destination)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(quarterTrack);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(quarterTrack, this.Geometry.QuarterTrackCount);
            if (destination.Length != this.track.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(destination), $"Destination must be exactly {this.track.Length} bytes.");
            }

            this.track.CopyTo(destination);
        }

        public void WriteTrack(int quarterTrack, ReadOnlySpan<byte> source)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(quarterTrack);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(quarterTrack, this.Geometry.QuarterTrackCount);
            if (source.Length != this.track.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(source), $"Source must be exactly {this.track.Length} bytes.");
            }

            source.CopyTo(this.track);
        }

        public void Flush()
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