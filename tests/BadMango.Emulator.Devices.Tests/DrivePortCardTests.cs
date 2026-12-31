// <copyright file="DrivePortCardTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Text.Json;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Cpu;
using BadMango.Emulator.Core.Drives;
using BadMango.Emulator.Core.Interfaces.Cpu;
using BadMango.Emulator.Debug.Infrastructure.Commands;
using BadMango.Emulator.Debug.Infrastructure.Commands.DeviceCommands;
using BadMango.Emulator.Devices.GuestOs;
using BadMango.Emulator.Emulation.Cpu;
using BadMango.Emulator.Storage;
using BadMango.Emulator.Storage.Backends;
using BadMango.Emulator.Storage.FileSystems;
using BadMango.Emulator.Storage.Formats;
using BadMango.Emulator.Storage.Gcr;
using BadMango.Emulator.Storage.Media;
using BadMango.Emulator.Storage.Tests.FileSystems;

using Serilog;
using Serilog.Core;

/// <summary>
/// Machine-level tests for <see cref="DrivePortCard"/>.
/// </summary>
[TestFixture]
public sealed class DrivePortCardTests
{
    private const ushort Program = 0x0300;
    private const ushort BlockBuffer = 0x2000;
    private const ushort ParameterList = 0x0400;
    private const ushort RwtsIob = 0x0500;
    private const ushort RwtsDct = 0x0600;
    private static readonly byte[] RwtsEnterWts =
    [
        0x08, 0x78, 0x20, 0x00, 0xBD, 0xB0, 0x03,
        0x28, 0x18, 0x60, 0x28, 0x38, 0x60,
    ];

    /// <summary>
    /// The DOS 3.3 signature arms the trap at the vector target rather than a fixed address.
    /// </summary>
    [Test]
    public void RwtsRecognition_StockSignature_ArmsAtVectorTarget()
    {
        using IMachine machine = RwtsDrivePort();
        ICpu cpu = machine.Cpu;
        const ushort target = 0xA123;
        PlantRwts(cpu, target);

        ITrapRegistry registry = machine.GetComponent<ITrapRegistry>()!;
        Assert.Multiple(() =>
        {
            Assert.That(registry.GetTrapInfo(target)?.Name, Is.EqualTo("DRIVEPORT_RWTS"));
            Assert.That(registry.GetTrapInfo(target)?.Scope, Is.EqualTo(TrapScope.GuestOsSession));
            Assert.That(registry.HasTrap(0x03D9), Is.False);
            Assert.That(registry.HasTrap(0xB7B5), Is.False);
            Assert.That(CardIn(machine, 7).GetUnitSnapshot(1).RwtsEntryAddress, Is.EqualTo(target));
            Assert.That(CardIn(machine, 7).GetUnitSnapshot(1).ActiveMode, Is.EqualTo(Floppy525Mode.Sector));
        });
    }

    /// <summary>
    /// After the synthetic prologue arms the trap, <c>disk drives</c> prints <c>active=sector</c> and the entry address.
    /// </summary>
    [Test]
    public void DiskDrives_AfterRwtsPrologue_PrintsActiveSectorAndEntryAddress()
    {
        using IMachine machine = Build(
            null,
            Card(7, """{ "drives": [ { "unit": 1, "kind": "floppy525", "mode": "auto" } ] }"""));
        DrivePortCard card = CardIn(machine, 7);
        using RwtsImageFixture image = MountRwtsImage(machine, card, SectorOrder.Dos33);
        const ushort target = 0xA123;
        using var output = new StringWriter();
        using var error = new StringWriter();
        using var context = new DebugContext(new CommandDispatcher(), output, error);
        context.AttachMachine(machine);

        CommandResult before = new DiskDrivesCommand().Execute(context, []);
        string beforeListing = output.ToString();
        output.GetStringBuilder().Clear();
        PlantRwts(machine.Cpu, target);
        CommandResult after = new DiskDrivesCommand().Execute(context, []);
        string afterListing = output.ToString();
        output.GetStringBuilder().Clear();
        CommandResult jsonResult = new DiskDrivesCommand().Execute(context, ["--json"]);
        using JsonDocument json = JsonDocument.Parse(output.ToString());
        JsonElement drive = json.RootElement.GetProperty("payload")[0].GetProperty("drives")[0];

        Assert.Multiple(() =>
        {
            Assert.That(image.Image.Geometry.SectorOrder, Is.EqualTo(SectorOrder.Dos33));
            Assert.That(before.Success, Is.True, before.Message);
            Assert.That(beforeListing, Does.Contain("mode=auto active=nibble rwts=off"));
            Assert.That(machine.GetComponent<ITrapRegistry>()!.GetTrapInfo(target)?.Name, Is.EqualTo("DRIVEPORT_RWTS"));
            Assert.That(after.Success, Is.True, after.Message);
            Assert.That(afterListing, Does.Contain($"mode=auto active=sector rwts=${target:X4}"));
            Assert.That(card.GetUnitSnapshot(1).RwtsEntryAddress, Is.EqualTo(target));
            Assert.That(card.GetUnitSnapshot(1).ActiveMode, Is.EqualTo(Floppy525Mode.Sector));
            Assert.That(jsonResult.Success, Is.True, jsonResult.Message);
            Assert.That(drive.GetProperty("activeMode").GetString(), Is.EqualTo("Sector"));
            Assert.That(drive.TryGetProperty("rwts", out _), Is.False);
            Assert.That(drive.GetProperty("rwtsEntryAddress").GetUInt32(), Is.EqualTo(target));
        });
    }

    /// <summary>
    /// Recognition rejects every variant that is outside the exact stock 48K signature.
    /// </summary>
    /// <param name="changedByte">The signature byte to corrupt.</param>
    [TestCase(0)]
    [TestCase(3)]
    [TestCase(4)]
    public void RwtsRecognition_ChangedPrologue_DoesNotArm(int changedByte)
    {
        using IMachine machine = RwtsDrivePort();
        ICpu cpu = machine.Cpu;
        const ushort target = 0xA123;
        PlantRwts(cpu, target);
        cpu.Poke8((ushort)(target + changedByte), (byte)(RwtsEnterWts[changedByte] ^ 0x01));
        WriteRwtsVector(cpu, target);

        Assert.That(machine.GetComponent<ITrapRegistry>()!.HasTrap(target), Is.False);
    }

    /// <summary>
    /// Recognition requires the page-3 opcode to be an absolute JMP and the target to be below language card ROM.
    /// </summary>
    /// <param name="opcode">The page-3 opcode.</param>
    /// <param name="targetValue">The vector target.</param>
    [TestCase(0x20, 0xA123)]
    [TestCase(0x4C, 0xD000)]
    public void RwtsRecognition_InvalidVector_DoesNotArm(int opcode, int targetValue)
    {
        using IMachine machine = RwtsDrivePort();
        ICpu cpu = machine.Cpu;
        ushort target = (ushort)targetValue;
        PlantBytes(cpu, target, RwtsEnterWts);
        cpu.Write8(0x03D9, (byte)opcode);
        cpu.Write8(0x03DA, (byte)target);
        cpu.Write8(0x03DB, (byte)(target >> 8));

        Assert.That(machine.GetComponent<ITrapRegistry>()!.HasTrap(target), Is.False);
    }

    /// <summary>
    /// A vector written before its code is detected by the first fetch through the page-3 vector.
    /// </summary>
    [Test]
    public void RwtsRecognition_VectorWrittenBeforePrologue_FirstFetchArms()
    {
        using IMachine machine = RwtsDrivePort();
        ICpu cpu = machine.Cpu;
        const ushort target = 0xA123;
        WriteRwtsVector(cpu, target);
        ITrapRegistry registry = machine.GetComponent<ITrapRegistry>()!;
        Assert.That(registry.HasTrap(target), Is.False);

        PlantBytes(cpu, target, RwtsEnterWts);
        TrapResult probe = registry.TryExecute(0x03D9, cpu, machine.Bus, machine);

        Assert.Multiple(() =>
        {
            Assert.That(probe.Handled, Is.False);
            Assert.That(registry.GetTrapInfo(target)?.Name, Is.EqualTo("DRIVEPORT_RWTS"));
            Assert.That(registry.HasTrap(0x03D9), Is.False);
        });
    }

    /// <summary>
    /// Session scope removal and reset remove stale entries while retaining the page-3 re-arm traps.
    /// </summary>
    [Test]
    public void RwtsRecognition_ScopeRemovalAndReset_CanRearmFromVectorWrite()
    {
        using IMachine machine = RwtsDrivePort();
        ICpu cpu = machine.Cpu;
        ITrapRegistry registry = machine.GetComponent<ITrapRegistry>()!;
        const ushort target = 0xA123;
        PlantRwts(cpu, target);
        Assert.That(registry.HasTrap(target), Is.True);

        registry.UnregisterScope(TrapScope.GuestOsSession);
        Assert.That(registry.HasTrap(target), Is.False);
        WriteRwtsVector(cpu, target);
        Assert.That(registry.HasTrap(target), Is.True);

        cpu.Poke8(target, (byte)(RwtsEnterWts[0] ^ 0x01));
        Power(machine);
        machine.Reset();
        Assert.That(registry.HasTrap(target), Is.False);

        PlantRwts(cpu, target);
        Assert.That(registry.HasTrap(target), Is.True);
    }

    /// <summary>
    /// Invalid IOB and DCT fields decline the recognized entry so native RWTS executes.
    /// </summary>
    /// <param name="tableType">The IOB table type.</param>
    /// <param name="deviceType">The DCT device type.</param>
    /// <param name="phases">The DCT phases-per-track value.</param>
    /// <param name="command">The RWTS command.</param>
    [TestCase(0x00, 0x00, 0x01, 0x00)]
    [TestCase(0x01, 0x01, 0x01, 0x03)]
    [TestCase(0x01, 0x02, 0x00, 0x00)]
    public void RwtsRecognition_InvalidCall_ReturnsNotHandled(byte tableType, byte deviceType, byte phases, byte command)
    {
        using IMachine machine = RwtsDrivePort();
        ICpu cpu = machine.Cpu;
        const ushort target = 0xA123;
        PlantRwts(cpu, target);
        PlantRwtsIob(cpu, tableType, deviceType, phases, command);
        cpu.Registers.Y.SetByte(unchecked((byte)RwtsIob));
        cpu.Registers.A.SetByte((byte)(RwtsIob >> 8));

        TrapResult result = machine.GetComponent<ITrapRegistry>()!
            .TryExecute(target, cpu, machine.Bus, machine);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.EqualTo(TrapResult.NotHandled));
            Assert.That(CardIn(machine, 7).LastRwtsCallValid, Is.False);
            Assert.That(machine.GetComponent<ITrapRegistry>()!.HasTrap(target), Is.True);
        });
    }

    /// <summary>
    /// Disarming DrivePort restores a call observer that existed at the recognized address.
    /// </summary>
    [Test]
    public void RwtsRecognition_Disarm_RestoresShadowedTrap()
    {
        using IMachine machine = RwtsDrivePort();
        ICpu cpu = machine.Cpu;
        ITrapRegistry registry = machine.GetComponent<ITrapRegistry>()!;
        const ushort target = 0xA123;
        int observed = 0;
        registry.Register(
            target,
            "DOS_OBSERVER",
            TrapCategory.OperatingSystem,
            (_, _, _) =>
            {
                observed++;
                return TrapResult.NotHandled;
            });
        PlantRwts(cpu, target);

        cpu.Poke8(target, (byte)(RwtsEnterWts[0] ^ 0x01));
        _ = registry.TryExecute(target, cpu, machine.Bus, machine);

        Assert.Multiple(() =>
        {
            Assert.That(observed, Is.EqualTo(1));
            Assert.That(registry.GetTrapInfo(target)?.Name, Is.EqualTo("DOS_OBSERVER"));
        });
    }

    /// <summary>
    /// One DrivePort leaves the shared recognition traps intact while another still offers sector mode.
    /// </summary>
    [Test]
    public void RwtsRecognition_MultipleCards_ShareRecognitionTraps()
    {
        using IMachine machine = Build(
            null,
            Card(6, """{ "drives": [ { "unit": 1, "kind": "floppy525", "mode": "sector" } ] }"""),
            Card(7, """{ "drives": [ { "unit": 1, "kind": "floppy525", "mode": "sector" } ] }"""));
        DrivePortCard first = CardIn(machine, 6);
        DrivePortCard second = CardIn(machine, 7);
        Assert.That(first.SetFloppyProfileUnitMode(1, Floppy525Mode.Nibble), Is.EqualTo(Floppy525Mode.Nibble));

        const ushort target = 0xA123;
        PlantRwts(machine.Cpu, target);
        ITrapRegistry registry = machine.GetComponent<ITrapRegistry>()!;

        Assert.Multiple(() =>
        {
            Assert.That(registry.GetTrapInfo(target)?.Name, Is.EqualTo("DRIVEPORT_RWTS"));
            Assert.That(registry.GetTrapInfo(0x03D9, TrapOperation.Write)?.Name, Is.EqualTo("DRIVEPORT_RWTS_VECTOR"));
        });

        Assert.That(second.SetFloppyProfileUnitMode(1, Floppy525Mode.Nibble), Is.EqualTo(Floppy525Mode.Nibble));
        Assert.Multiple(() =>
        {
            Assert.That(registry.HasTrap(target), Is.False);
            Assert.That(registry.HasTrap(0x03D9, TrapOperation.Write), Is.False);
        });
    }

    /// <summary>
    /// An auto DOS-order mount offers sector and stays on nibble until the prologue arms the entry.
    /// Reset and session-scope removal return that mount to nibble; a later match makes sector active again.
    /// </summary>
    [Test]
    public void RwtsRecognition_AutoDosOrderMount_ArmsFromOfferedSectorAndReturnsToNibble()
    {
        using IMachine machine = Build(
            null,
            Card(7, """{ "drives": [ { "unit": 1, "kind": "floppy525", "mode": "auto" } ] }"""));
        using var backend = new RamStorageBackend(DiskGeometry.Standard525Dos.TotalBytes);
        var image = new SectorImageMedia(backend, DiskGeometry.Standard525Dos);
        DrivePortCard card = CardIn(machine, 7);
        Power(machine);
        card.MountFloppyProfileUnit(
            1,
            image.As525Media(),
            image.AsBlockMedia(),
            MediaFormats.Apple140K,
            "library://disks/dos.do");
        ITrapRegistry registry = machine.GetComponent<ITrapRegistry>()!;
        const ushort target = 0xA123;

        Assert.Multiple(() =>
        {
            Assert.That(card.TryGetFloppyProfileUnitModes(1, out Floppy525Mode offered, out Floppy525Mode before), Is.True);
            Assert.That(offered, Is.EqualTo(Floppy525Mode.Sector));
            Assert.That(before, Is.EqualTo(Floppy525Mode.Nibble));
            Assert.That(registry.GetTrapInfo(0x03D9, TrapOperation.Write)?.Name, Is.EqualTo("DRIVEPORT_RWTS_VECTOR"));
            Assert.That(registry.HasTrap(target), Is.False);
        });

        PlantRwts(machine.Cpu, target);
        Assert.Multiple(() =>
        {
            Assert.That(registry.GetTrapInfo(target)?.Name, Is.EqualTo("DRIVEPORT_RWTS"));
            Assert.That(card.TryGetFloppyProfileUnitModes(1, out _, out Floppy525Mode armed), Is.True);
            Assert.That(armed, Is.EqualTo(Floppy525Mode.Sector));
        });

        machine.Reset();
        Assert.Multiple(() =>
        {
            Assert.That(registry.GetTrapInfo(target)?.Name, Is.EqualTo("DRIVEPORT_RWTS"));
            Assert.That(card.TryGetFloppyProfileUnitModes(1, out _, out Floppy525Mode afterReset), Is.True);
            Assert.That(afterReset, Is.EqualTo(Floppy525Mode.Sector));
        });

        registry.UnregisterScope(TrapScope.GuestOsSession);
        Assert.Multiple(() =>
        {
            Assert.That(registry.HasTrap(target), Is.False);
            Assert.That(card.TryGetFloppyProfileUnitModes(1, out _, out Floppy525Mode disarmed), Is.True);
            Assert.That(disarmed, Is.EqualTo(Floppy525Mode.Nibble));
        });

        PlantRwts(machine.Cpu, target);
        Assert.That(card.TryGetFloppyProfileUnitModes(1, out _, out Floppy525Mode rearmed), Is.True);
        Assert.That(rearmed, Is.EqualTo(Floppy525Mode.Sector));

        machine.Cpu.Poke8(target, (byte)(RwtsEnterWts[0] ^ 0x01));
        machine.Reset();
        Assert.Multiple(() =>
        {
            Assert.That(registry.HasTrap(target), Is.False);
            Assert.That(card.TryGetFloppyProfileUnitModes(1, out _, out Floppy525Mode declined), Is.True);
            Assert.That(declined, Is.EqualTo(Floppy525Mode.Nibble));
        });
    }

    /// <summary>
    /// A declared sector unit stays on the sector path when recognition disarms.
    /// </summary>
    [Test]
    public void RwtsRecognition_ExplicitSector_DisarmKeepsActiveSector()
    {
        using IMachine machine = RwtsDrivePort();
        DrivePortCard card = CardIn(machine, 7);
        const ushort target = 0xA123;
        PlantRwts(machine.Cpu, target);
        machine.Cpu.Poke8(target, (byte)(RwtsEnterWts[0] ^ 0x01));
        _ = machine.GetComponent<ITrapRegistry>()!.TryExecute(target, machine.Cpu, machine.Bus, machine);

        Assert.Multiple(() =>
        {
            Assert.That(card.TryGetFloppyProfileUnitModes(1, out Floppy525Mode offered, out Floppy525Mode active), Is.True);
            Assert.That(offered, Is.EqualTo(Floppy525Mode.Sector));
            Assert.That(active, Is.EqualTo(Floppy525Mode.Sector));
        });
    }

    /// <summary>
    /// The card that owns the entry but not the page-3 traps hands both sets to the card that still offers sector.
    /// </summary>
    [Test]
    public void RwtsRecognition_EntryOwnerHandoff_DisableAndDisposeLeaveOtherCardOwningBothSets()
    {
        using IMachine machine = Build(
            null,
            Card(6, """{ "drives": [ { "unit": 1, "kind": "floppy525", "mode": "sector" } ] }"""),
            Card(7, """{ "drives": [ { "unit": 1, "kind": "floppy525", "mode": "nibble" } ] }"""));
        DrivePortCard vectors = CardIn(machine, 6);
        DrivePortCard entry = CardIn(machine, 7);
        ICpu cpu = machine.Cpu;
        const ushort target = 0xA123;
        WriteRwtsVector(cpu, target);
        PlantBytes(cpu, target, RwtsEnterWts);
        Assert.That(entry.SetFloppyProfileUnitMode(1, Floppy525Mode.Sector), Is.EqualTo(Floppy525Mode.Sector));

        ITrapRegistry registry = machine.GetComponent<ITrapRegistry>()!;
        Assert.That(registry.GetTrapInfo(target)?.Name, Is.EqualTo("DRIVEPORT_RWTS"));
        Assert.That(entry.SetFloppyProfileUnitMode(1, Floppy525Mode.Nibble), Is.EqualTo(Floppy525Mode.Nibble));
        PlantRwtsIob(cpu, 0x01, 0x00, 0x01, 0x01);
        cpu.Poke8(RwtsIob + 0x01, 0x60);
        cpu.Registers.Y.SetByte(unchecked((byte)RwtsIob));
        cpu.Registers.A.SetByte((byte)(RwtsIob >> 8));
        TrapResult handed = registry.TryExecute(target, cpu, machine.Bus, machine);

        Assert.Multiple(() =>
        {
            Assert.That(handed, Is.EqualTo(TrapResult.NotHandled));
            Assert.That(vectors.LastRwtsCallValid, Is.True);
            Assert.That(entry.LastRwtsCallValid, Is.Null);
            Assert.That(registry.GetTrapInfo(0x03D9, TrapOperation.Write)?.Name, Is.EqualTo("DRIVEPORT_RWTS_VECTOR"));
            Assert.That(registry.HasTrap(0x03D9), Is.False);
        });

        entry.Dispose();
        TrapResult afterDispose = registry.TryExecute(target, cpu, machine.Bus, machine);
        Assert.Multiple(() =>
        {
            Assert.That(afterDispose, Is.EqualTo(TrapResult.NotHandled));
            Assert.That(vectors.LastRwtsCallValid, Is.True);
            Assert.That(registry.GetTrapInfo(target)?.Name, Is.EqualTo("DRIVEPORT_RWTS"));
            Assert.That(registry.GetTrapInfo(0x03D9, TrapOperation.Write)?.Name, Is.EqualTo("DRIVEPORT_RWTS_VECTOR"));
        });

        Assert.That(vectors.SetFloppyProfileUnitMode(1, Floppy525Mode.Nibble), Is.EqualTo(Floppy525Mode.Nibble));
        Assert.Multiple(() =>
        {
            Assert.That(registry.HasTrap(target), Is.False);
            Assert.That(registry.HasTrap(0x03D9, TrapOperation.Write), Is.False);
            Assert.That(registry.HasTrap(0x03DA, TrapOperation.Write), Is.False);
            Assert.That(registry.HasTrap(0x03DB, TrapOperation.Write), Is.False);
        });
    }

    /// <summary>
    /// A valid IOB is recorded and still left to native RWTS.
    /// </summary>
    [Test]
    public void RwtsRecognition_ValidCall_RecordsCheckAndReturnsNotHandled()
    {
        using IMachine machine = RwtsDrivePort();
        ICpu cpu = machine.Cpu;
        const ushort target = 0xA123;
        PlantRwts(cpu, target);
        PlantRwtsIob(cpu, 0x01, 0x00, 0x01, 0x01);
        cpu.Registers.Y.SetByte(unchecked((byte)RwtsIob));
        cpu.Registers.A.SetByte((byte)(RwtsIob >> 8));

        TrapResult result = machine.GetComponent<ITrapRegistry>()!
            .TryExecute(target, cpu, machine.Bus, machine);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.EqualTo(TrapResult.NotHandled));
            Assert.That(CardIn(machine, 7).LastRwtsCallValid, Is.True);
            Assert.That(machine.GetComponent<ITrapRegistry>()!.HasTrap(target), Is.True);
        });
    }

    /// <summary>
    /// A JSR through the page-3 JMP reads the same DOS logical sector from DOS- and ProDOS-order images.
    /// </summary>
    /// <param name="order">The backing image sector order.</param>
    [TestCase(SectorOrder.Dos33)]
    [TestCase(SectorOrder.ProDos)]
    public void RwtsService_Read_CopiesFullSectorThroughDosSkew(SectorOrder order)
    {
        using IMachine machine = RwtsDrivePort();
        DrivePortCard card = CardIn(machine, 7);
        const ushort target = 0xA123;
        const int track = 4;
        const int sector = 9;
        const ushort buffer = 0x3000;
        Power(machine);
        using var fixture = MountRwtsImage(machine, card, order);
        byte[] expected = new byte[256];
        for (int index = 0; index < expected.Length; index++)
        {
            expected[index] = (byte)(index ^ 0xA5);
        }

        int physical = SectorSkew.LogicalToPhysical(SectorOrder.Dos33, sector);
        fixture.Image.WriteSectorPhysical(track, physical, expected);
        PlantRwts(cpu: machine.Cpu, target);
        PlantRwtsCall(machine.Cpu, 0x01, track, sector, buffer, expectedVolume: 254, partialByteCount: 0x01);
        PlantJsrCall(machine.Cpu);
        machine.Cpu.Registers.X.SetByte(0x5A);
        DriveSnapshot before = Snapshot(card);
        ulong cycles = machine.Cpu.GetCycles();

        machine.Cpu.SetPC(Program);
        machine.Step();
        machine.Step();
        machine.Step();

        Assert.Multiple(() =>
        {
            Assert.That(ReadGuest(machine.Cpu, buffer, 256), Is.EqualTo(expected));
            Assert.That(machine.Cpu.Peek8(RwtsIob + 0x0D), Is.Zero);
            Assert.That(machine.Cpu.Peek8(RwtsIob + 0x0E), Is.EqualTo(254));
            Assert.That(machine.Cpu.Peek8(RwtsIob + 0x0F), Is.EqualTo(0x70));
            Assert.That(machine.Cpu.Peek8(RwtsIob + 0x10), Is.EqualTo(0x01));
            Assert.That(machine.Cpu.Registers.A.GetByte(), Is.EqualTo((byte)(RwtsIob >> 8)));
            Assert.That(machine.Cpu.Registers.X.GetByte(), Is.EqualTo(0x5A));
            Assert.That(machine.Cpu.Registers.Y.GetByte(), Is.EqualTo(unchecked((byte)RwtsIob)));
            Assert.That(machine.Cpu.Registers.PC.GetWord(), Is.EqualTo(Program + 3));
            Assert.That(card.LastRwtsCallValid, Is.True);
            Assert.That(machine.Cpu.GetCycles() - cycles, Is.EqualTo(6 + 3 + 64 + 6));
            Assert.That(Snapshot(card).MotorOn, Is.EqualTo(before.MotorOn));
            Assert.That(Snapshot(card).QuarterTrack, Is.EqualTo(before.QuarterTrack));
            Assert.That(Snapshot(card).PhaseLatch, Is.EqualTo(before.PhaseLatch));
        });
    }

    /// <summary>
    /// A trapped sector write commits a dirty cache on another whole track or an off-axis
    /// quarter, keeps that cache, and does not move the head. An on-axis flush stores the
    /// edited 0x95 sector in the image. An off-axis flush does not: that quarter is not
    /// decoded into the sector image. The trapped sector write is intact either way.
    /// </summary>
    /// <param name="quarterTrack">The dirty cache's quarter-track.</param>
    [TestCase(1)]
    [TestCase(4)]
    public void RwtsService_Write_FlushesAndKeepsDifferentQuarterTrackCache(int quarterTrack)
    {
        using IMachine machine = RwtsDrivePort();
        DrivePortCard card = CardIn(machine, 7);
        const ushort target = 0xA123;
        const int editedPhysical = 0;
        int writtenPhysical = SectorSkew.LogicalToPhysical(SectorOrder.Dos33, 1);
        int cachedWholeTrack = quarterTrack >> 2;
        bool onAxis = (quarterTrack & 0x03) == 0;
        Power(machine);
        using var fixture = MountRwtsImage(machine, card, SectorOrder.Dos33);
        Drive525 drive = card.GetFloppyDrive(0);
        byte[] editedBefore = new byte[GcrEncoder.BytesPerSector];
        fixture.Image.ReadSectorPhysical(cachedWholeTrack, editedPhysical, editedBefore);
        byte[] nibbleSector = new byte[GcrEncoder.BytesPerSector];
        Array.Fill(nibbleSector, (byte)0x95);
        byte[] encoded = EncodeTrackReplacingSector(fixture.Image, cachedWholeTrack, editedPhysical, nibbleSector);
        byte[] loaded = new byte[encoded.Length];
        Assert.That(drive.TryCopyQuarterTrack(quarterTrack, loaded), Is.True);
        byte[]? cached = drive.CachedTrack;
        WriteCachedNibbles(drive, encoded);
        PlantRwts(machine.Cpu, target);
        PlantRwtsCall(machine.Cpu, 0x02, 0, 1, 0x3000, expectedVolume: 254);
        byte[] writtenExpected = new byte[GcrEncoder.BytesPerSector];
        Array.Fill(writtenExpected, (byte)0xCC);
        PlantBytes(machine.Cpu, 0x3000, writtenExpected);

        TrapResult result = InvokeRwts(machine, target);
        byte[] editedAfter = new byte[GcrEncoder.BytesPerSector];
        fixture.Image.ReadSectorPhysical(cachedWholeTrack, editedPhysical, editedAfter);
        byte[] written = new byte[GcrEncoder.BytesPerSector];
        fixture.Image.ReadSectorPhysical(0, writtenPhysical, written);

        Assert.Multiple(() =>
        {
            Assert.That(result.Handled, Is.True);
            Assert.That(drive.IsTrackDirty, Is.False);
            Assert.That(drive.CachedTrack, Is.SameAs(cached));
            Assert.That(drive.CachedTrack, Is.EqualTo(encoded));
            Assert.That(drive.QuarterTrack, Is.EqualTo(quarterTrack));
            Assert.That(editedBefore, Is.Not.EqualTo(nibbleSector));
            Assert.That(editedAfter, Is.EqualTo(onAxis ? nibbleSector : editedBefore));
            Assert.That(written, Is.EqualTo(writtenExpected));
        });
    }

    /// <summary>
    /// A kept off-axis cache can still hold the written track's pre-write nibbles.
    /// Editing that cache and flushing it does not put those sectors back: an off-axis
    /// quarter does not decode into the sector image.
    /// </summary>
    [Test]
    public void RwtsService_Write_OffAxisFlushDoesNotRestoreSectorWrite()
    {
        using IMachine machine = RwtsDrivePort();
        DrivePortCard card = CardIn(machine, 7);
        const ushort target = 0xA123;
        const int track = 4;
        const int sector = 9;
        const int quarterTrack = (track * 4) + 1;
        int physical = SectorSkew.LogicalToPhysical(SectorOrder.Dos33, sector);
        Power(machine);
        using var fixture = MountRwtsImage(machine, card, SectorOrder.Dos33);
        Drive525 drive = card.GetFloppyDrive(0);
        byte[] preWrite = new byte[GcrEncoder.BytesPerSector];
        Array.Fill(preWrite, (byte)0x36);
        fixture.Image.WriteSectorPhysical(track, physical, preWrite);
        byte[] preWriteNibbles = EncodeTrackReplacingSector(fixture.Image, track, physical, preWrite);
        byte[] loaded = new byte[preWriteNibbles.Length];
        Assert.That(drive.TryCopyQuarterTrack(quarterTrack, loaded), Is.True);
        byte[]? cached = drive.CachedTrack;
        WriteCachedNibbles(drive, preWriteNibbles);
        byte[] expected = new byte[GcrEncoder.BytesPerSector];
        Array.Fill(expected, (byte)0xC9);
        PlantBytes(machine.Cpu, 0x3000, expected);
        PlantRwts(machine.Cpu, target);
        PlantRwtsCall(machine.Cpu, 0x02, track, sector, 0x3000, expectedVolume: 254);

        TrapResult result = InvokeRwts(machine, target);
        drive.SetWriteRequest(true);
        bool unrelatedStored = drive.WriteData(0x95, now: null).Stored;
        drive.SetWriteRequest(false);
        bool dirtyBeforeFlush = drive.IsTrackDirty;
        drive.FlushOrThrow();
        byte[] stored = new byte[GcrEncoder.BytesPerSector];
        fixture.Image.ReadSectorPhysical(track, physical, stored);

        Assert.Multiple(() =>
        {
            Assert.That(result.Handled, Is.True);
            Assert.That(loaded, Is.All.EqualTo(GcrEncoder.GapByte));
            Assert.That(unrelatedStored, Is.True);
            Assert.That(dirtyBeforeFlush, Is.True);
            Assert.That(drive.IsTrackDirty, Is.False);
            Assert.That(drive.QuarterTrack, Is.EqualTo(quarterTrack));
            Assert.That(cached, Is.Not.Null);
            Assert.That(drive.CachedTrack, Is.SameAs(cached));
            Assert.That(cached![0], Is.EqualTo((byte)0x95));
            Assert.That(cached.AsSpan(1).ToArray(), Is.EqualTo(preWriteNibbles.AsSpan(1).ToArray()));
            Assert.That(stored, Is.EqualTo(expected));
        });
    }

    /// <summary>
    /// A trapped read flushes dirty on-axis nibble edits and returns those sector bytes.
    /// </summary>
    [Test]
    public void RwtsService_Read_SeesUnflushedNibbleEdits()
    {
        using IMachine machine = RwtsDrivePort();
        DrivePortCard card = CardIn(machine, 7);
        const ushort target = 0xA123;
        const int track = 4;
        const int sector = 9;
        int physical = SectorSkew.LogicalToPhysical(SectorOrder.Dos33, sector);
        const ushort buffer = 0x3000;
        Power(machine);
        using var fixture = MountRwtsImage(machine, card, SectorOrder.Dos33);
        byte[] expected = new byte[256];
        for (int index = 0; index < expected.Length; index++)
        {
            expected[index] = (byte)(index ^ 0xA5);
        }

        WriteNibbleSector(card.GetFloppyDrive(0), fixture.Image, track, physical, expected);
        PlantRwts(machine.Cpu, target);
        PlantRwtsCall(machine.Cpu, 0x01, track, sector, buffer, expectedVolume: 254);

        TrapResult result = InvokeRwts(machine, target);

        Assert.Multiple(() =>
        {
            Assert.That(result.Handled, Is.True);
            Assert.That(ReadGuest(machine.Cpu, buffer, 256), Is.EqualTo(expected));
        });
    }

    /// <summary>
    /// A trapped read commits a dirty cache on a different track, keeps that cache,
    /// leaves the head where it is, and returns the requested sector.
    /// </summary>
    [Test]
    public void RwtsService_Read_FlushesAndKeepsDifferentTrackCache()
    {
        using IMachine machine = RwtsDrivePort();
        DrivePortCard card = CardIn(machine, 7);
        const ushort target = 0xA123;
        const int cachedTrack = 1;
        const int readTrack = 4;
        const int readSector = 9;
        const int editedPhysical = 0;
        const ushort buffer = 0x3000;
        int readPhysical = SectorSkew.LogicalToPhysical(SectorOrder.Dos33, readSector);
        Power(machine);
        using var fixture = MountRwtsImage(machine, card, SectorOrder.Dos33);
        Drive525 drive = card.GetFloppyDrive(0);
        byte[] readExpected = new byte[GcrEncoder.BytesPerSector];
        Array.Fill(readExpected, (byte)0x5A);
        fixture.Image.WriteSectorPhysical(readTrack, readPhysical, readExpected);
        byte[] nibbleSector = new byte[GcrEncoder.BytesPerSector];
        Array.Fill(nibbleSector, (byte)0x95);
        byte[] encoded = EncodeTrackReplacingSector(fixture.Image, cachedTrack, editedPhysical, nibbleSector);
        byte[] loaded = new byte[encoded.Length];
        Assert.That(drive.TryCopyQuarterTrack(cachedTrack * 4, loaded), Is.True);
        byte[]? cached = drive.CachedTrack;
        WriteCachedNibbles(drive, encoded);
        PlantRwts(machine.Cpu, target);
        PlantRwtsCall(machine.Cpu, 0x01, readTrack, readSector, buffer, expectedVolume: 254);

        TrapResult result = InvokeRwts(machine, target);
        byte[] edited = new byte[GcrEncoder.BytesPerSector];
        fixture.Image.ReadSectorPhysical(cachedTrack, editedPhysical, edited);

        Assert.Multiple(() =>
        {
            Assert.That(result.Handled, Is.True);
            Assert.That(ReadGuest(machine.Cpu, buffer, GcrEncoder.BytesPerSector), Is.EqualTo(readExpected));
            Assert.That(edited, Is.EqualTo(nibbleSector));
            Assert.That(drive.IsTrackDirty, Is.False);
            Assert.That(drive.CachedTrack, Is.SameAs(cached));
            Assert.That(drive.CachedTrack, Is.EqualTo(encoded));
            Assert.That(drive.QuarterTrack, Is.EqualTo(cachedTrack * 4));
        });
    }

    /// <summary>
    /// A trapped sector write commits the matching dirty cache and then drops it, so a
    /// later nibble read and an unrelated flush cannot restore the pre-write track.
    /// </summary>
    [Test]
    public void RwtsService_Write_NextNibbleReadUsesSectorWrite()
    {
        // Arrange
        using IMachine machine = RwtsDrivePort();
        DrivePortCard card = CardIn(machine, 7);
        const ushort target = 0xA123;
        const int track = 4;
        const int sector = 9;
        int physical = SectorSkew.LogicalToPhysical(SectorOrder.Dos33, sector);
        Power(machine);
        using var fixture = MountRwtsImage(machine, card, SectorOrder.Dos33);
        Drive525 drive = card.GetFloppyDrive(0);
        byte[] preWrite = new byte[GcrEncoder.BytesPerSector];
        Array.Fill(preWrite, (byte)0x36);
        WriteNibbleSector(drive, fixture.Image, track, physical, preWrite);
        byte[] expected = new byte[GcrEncoder.BytesPerSector];
        Array.Fill(expected, (byte)0xC9);
        PlantBytes(machine.Cpu, 0x3000, expected);
        PlantRwts(machine.Cpu, target);
        PlantRwtsCall(machine.Cpu, 0x02, track, sector, 0x3000, expectedVolume: 254);

        // Act
        TrapResult result = InvokeRwts(machine, target);
        byte[] nibbles = new byte[fixture.Image.As525Media().OptimalTrackLength];
        bool copied = drive.TryCopyQuarterTrack(track * 4, nibbles);
        byte[] decoded = new byte[SectorSkew.SectorsPerTrack * GcrEncoder.BytesPerSector];
        int decodedMask = GcrEncoder.DecodeTrack(nibbles, decoded);
        drive.SetWriteRequest(true);
        bool unrelatedStored = drive.WriteData(0x95, now: null).Stored;
        drive.SetWriteRequest(false);
        bool dirtyBeforeFlush = drive.IsTrackDirty;
        drive.FlushOrThrow();
        byte[] stored = new byte[GcrEncoder.BytesPerSector];
        fixture.Image.ReadSectorPhysical(track, physical, stored);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(result.Handled, Is.True);
            Assert.That(copied, Is.True);
            Assert.That(unrelatedStored, Is.True);
            Assert.That(dirtyBeforeFlush, Is.True);
            Assert.That(decodedMask & (1 << physical), Is.Not.Zero);
            Assert.That(
                decoded.AsSpan(physical * GcrEncoder.BytesPerSector, GcrEncoder.BytesPerSector).ToArray(),
                Is.EqualTo(expected));
            Assert.That(drive.IsTrackDirty, Is.False);
            Assert.That(stored, Is.EqualTo(expected));
        });
    }

    /// <summary>
    /// Write errors and bad addresses return the DOS RWTS codes without changing the image.
    /// </summary>
    [Test]
    public void RwtsService_WriteProtectedAndBadTrack_ReturnRwtsErrors()
    {
        using IMachine machine = RwtsDrivePort();
        DrivePortCard card = CardIn(machine, 7);
        const ushort target = 0xA123;
        Power(machine);
        using var fixture = MountRwtsImage(machine, card, SectorOrder.Dos33, writeProtected: true);
        byte[] original = new byte[256];
        fixture.Image.ReadSectorPhysical(2, SectorSkew.LogicalToPhysical(SectorOrder.Dos33, 3), original);
        PlantRwts(machine.Cpu, target);
        PlantRwtsCall(machine.Cpu, 0x02, 2, 3, 0x3000, expectedVolume: 254);
        FillGuest(machine.Cpu, 0x3000, 256, 0xCC);

        TrapResult protectedResult = InvokeRwts(machine, target);
        byte protectedCode = machine.Cpu.Peek8(RwtsIob + 0x0D);
        byte[] protectedBytes = new byte[256];
        fixture.Image.ReadSectorPhysical(2, SectorSkew.LogicalToPhysical(SectorOrder.Dos33, 3), protectedBytes);
        PlantRwtsCall(machine.Cpu, 0x01, 35, 0, 0x3000, expectedVolume: 0);
        TrapResult badTrackResult = InvokeRwts(machine, target);

        Assert.Multiple(() =>
        {
            Assert.That(protectedResult.Handled, Is.True);
            Assert.That(protectedCode, Is.EqualTo(0x10));
            Assert.That(machine.Cpu.Registers.P.IsCarrySet(), Is.True);
            Assert.That(protectedBytes, Is.EqualTo(original));
            Assert.That(badTrackResult.Handled, Is.True);
            Assert.That(machine.Cpu.Peek8(RwtsIob + 0x0D), Is.EqualTo(0x40));
        });
    }

    /// <summary>
    /// Expected-volume zero skips the check, while mismatches return the cached VTOC volume.
    /// </summary>
    [Test]
    public void RwtsService_Volume_ZeroMatchesAndMismatchReportsCachedVolume()
    {
        using IMachine machine = RwtsDrivePort();
        DrivePortCard card = CardIn(machine, 7);
        const ushort target = 0xA123;
        Power(machine);
        using var fixture = MountRwtsImage(machine, card, SectorOrder.Dos33);
        PlantRwts(machine.Cpu, target);
        PlantRwtsCall(machine.Cpu, 0x00, 3, 4, 0x3000, expectedVolume: 0);

        _ = InvokeRwts(machine, target);
        byte wildcardVolume = machine.Cpu.Peek8(RwtsIob + 0x0E);
        bool wildcardCarry = machine.Cpu.Registers.P.IsCarrySet();
        PlantRwtsCall(machine.Cpu, 0x00, 3, 4, 0x3000, expectedVolume: 7);
        _ = InvokeRwts(machine, target);

        Assert.Multiple(() =>
        {
            Assert.That(wildcardVolume, Is.EqualTo(254));
            Assert.That(wildcardCarry, Is.False);
            Assert.That(machine.Cpu.Peek8(RwtsIob + 0x0D), Is.EqualTo(0x20));
            Assert.That(machine.Cpu.Peek8(RwtsIob + 0x0E), Is.EqualTo(254));
            Assert.That(machine.Cpu.Registers.P.IsCarrySet(), Is.True);
        });
    }

    /// <summary>
    /// Writing the VTOC refreshes the cached volume, and pending sector writes lock host changes.
    /// </summary>
    [Test]
    public void RwtsService_WriteVtoc_RefreshesVolumeAndCreatesFlushBusyReason()
    {
        using IMachine machine = RwtsDrivePort();
        DrivePortCard card = CardIn(machine, 7);
        const ushort target = 0xA123;
        Power(machine);
        using var fixture = MountRwtsImage(machine, card, SectorOrder.Dos33);
        PlantRwts(machine.Cpu, target);
        byte[] vtoc = new byte[256];
        fixture.Image.ReadSectorPhysical(
            Dos33Layout.VtocTrack,
            SectorSkew.LogicalToPhysical(SectorOrder.Dos33, Dos33Layout.VtocSector),
            vtoc);
        vtoc[Dos33Layout.Vtoc.VolumeOffset] = 12;
        PlantBytes(machine.Cpu, 0x3000, vtoc);
        PlantRwtsCall(
            machine.Cpu,
            0x02,
            Dos33Layout.VtocTrack,
            Dos33Layout.VtocSector,
            0x3000,
            expectedVolume: 254,
            partialByteCount: 0x01);

        TrapResult result = InvokeRwts(machine, target);

        Assert.Multiple(() =>
        {
            Assert.That(result.Handled, Is.True);
            Assert.That(machine.Cpu.Peek8(RwtsIob + 0x0D), Is.Zero);
            Assert.That(machine.Cpu.Peek8(RwtsIob + 0x0E), Is.EqualTo(12));
            Assert.That(card.TryGetFloppyProfileUnitBusyReason(1, out string? reason), Is.True);
            Assert.That(reason, Is.EqualTo("sector writes are unflushed"));
        });
        Assert.That(
            () => card.SetFloppyProfileUnitMode(1, Floppy525Mode.Nibble),
            Throws.TypeOf<InvalidOperationException>()
                .With.Message.Contains("sector writes are unflushed"));
        Assert.That(card.SetFloppyProfileUnitMode(1, Floppy525Mode.Nibble, force: true), Is.EqualTo(Floppy525Mode.Nibble));
        Assert.That(card.TryGetFloppyProfileUnitBusyReason(1, out _), Is.False);
    }

    /// <summary>
    /// A sector command reports an in-flight host lock while it accesses the backing image.
    /// </summary>
    [Test]
    public void RwtsService_Write_ReportsCommandInFlightBusyReason()
    {
        using IMachine machine = RwtsDrivePort();
        DrivePortCard card = CardIn(machine, 7);
        const ushort target = 0xA123;
        Power(machine);
        byte[] bytes = new Dos33ImageBuilder(35, 254).Build().Image.ToArray();
        using var backend = new BusyObservingBackend(bytes);
        var image = new SectorImageMedia(backend, DiskGeometry.Standard525Dos);
        card.MountFloppyProfileUnit(
            1,
            image.As525Media(),
            image.AsBlockMedia(),
            MediaFormats.Apple140K,
            "synthetic://rwts-busy.image");
        backend.OnWrite = () =>
        {
            Assert.That(card.TryGetFloppyProfileUnitBusyReason(1, out string? reason), Is.True);
            Assert.That(reason, Is.EqualTo("a sector command is in flight"));
        };
        PlantRwts(machine.Cpu, target);
        PlantRwtsCall(machine.Cpu, 0x02, 3, 4, 0x3000, expectedVolume: 254);
        FillGuest(machine.Cpu, 0x3000, 256, 0x99);

        TrapResult result = InvokeRwts(machine, target);

        Assert.Multiple(() =>
        {
            Assert.That(result.Handled, Is.True);
            Assert.That(backend.WriteCount, Is.EqualTo(1));
            Assert.That(machine.Cpu.Peek8(RwtsIob + 0x0D), Is.Zero);
        });
    }

    /// <summary>
    /// Host eject drops the sector image, so a later trapped READ is left to guest RWTS.
    /// </summary>
    [Test]
    public void RwtsService_AfterEject_DoesNotReadTheEjectedImage()
    {
        using IMachine machine = RwtsDrivePort();
        DrivePortCard card = CardIn(machine, 7);
        const ushort target = 0xA123;
        const ushort buffer = 0x3000;
        const int track = 4;
        const int sector = 9;
        Power(machine);
        using var fixture = MountRwtsImage(machine, card, SectorOrder.Dos33);
        byte[] imageSector = new byte[256];
        imageSector[0] = 0xA5;
        int physical = SectorSkew.LogicalToPhysical(SectorOrder.Dos33, sector);
        fixture.Image.WriteSectorPhysical(track, physical, imageSector);
        PlantRwts(machine.Cpu, target);
        PlantRwtsCall(machine.Cpu, 0x01, track, sector, buffer, expectedVolume: 254);
        FillGuest(machine.Cpu, buffer, 256, 0x11);
        machine.Cpu.Poke8(RwtsIob + 0x0D, 0xEE);
        byte[] sentinel = new byte[256];
        Array.Fill(sentinel, (byte)0x11);

        StorageEjectReceipt receipt = ((IStorageController)card).Eject(1, new StorageEjectOptions(StorageEjectKind.Soft));
        TrapResult result = InvokeRwts(machine, target);

        Assert.Multiple(() =>
        {
            Assert.That(receipt, Is.EqualTo(StorageEjectReceipt.Completed));
            Assert.That(result, Is.EqualTo(TrapResult.NotHandled));
            Assert.That(card.LastRwtsCallValid, Is.True);
            Assert.That(card.GetFloppyMedia(0), Is.Null);
            Assert.That(machine.Cpu.Peek8(RwtsIob + 0x0D), Is.EqualTo(0xEE));
            Assert.That(ReadGuest(machine.Cpu, buffer, 256), Is.EqualTo(sentinel));
        });
    }

    /// <summary>
    /// A direct re-insert flushes unflushed sector writes before the old image is dropped.
    /// </summary>
    [Test]
    public void RwtsService_Remount_FlushesPendingSectorWritesBeforeSwap()
    {
        using IMachine machine = RwtsDrivePort();
        DrivePortCard card = CardIn(machine, 7);
        const ushort target = 0xA123;
        const int track = 3;
        const int sector = 4;
        byte[] sourceBytes = new Dos33ImageBuilder(35, 254).Build().Image.ToArray();
        using var durable = new RamStorageBackend(sourceBytes);
        using var cache = new RamCachedStorageBackend(durable, StorageCacheMode.WriteBack, blockSize: 256);
        var image = new SectorImageMedia(cache, DiskGeometry.Standard525Dos);
        I525Media mounted = image.As525Media();
        Power(machine);
        card.MountFloppyProfileUnit(1, mounted, image.AsBlockMedia(), MediaFormats.Apple140K, "synthetic://rwts-pending.image");
        PlantRwts(machine.Cpu, target);
        PlantRwtsCall(machine.Cpu, 0x02, track, sector, 0x3000, expectedVolume: 254);
        FillGuest(machine.Cpu, 0x3000, 256, 0x5C);

        TrapResult written = InvokeRwts(machine, target);
        int physical = SectorSkew.LogicalToPhysical(SectorOrder.Dos33, sector);
        byte[] beforeFlush = new byte[256];
        new SectorImageMedia(durable, DiskGeometry.Standard525Dos).ReadSectorPhysical(track, physical, beforeFlush);

        using var replacementBackend = new RamStorageBackend(DiskGeometry.Standard525Dos.TotalBytes);
        var replacement = new SectorImageMedia(replacementBackend, DiskGeometry.Standard525Dos);
        I525Media replacementMedia = replacement.As525Media();
        card.MountFloppyProfileUnit(
            1,
            replacementMedia,
            replacement.AsBlockMedia(),
            MediaFormats.Apple140K,
            "synthetic://rwts-replacement.image");
        byte[] afterFlush = new byte[256];
        new SectorImageMedia(durable, DiskGeometry.Standard525Dos).ReadSectorPhysical(track, physical, afterFlush);

        Assert.Multiple(() =>
        {
            Assert.That(written.Handled, Is.True);
            Assert.That(beforeFlush[0], Is.Not.EqualTo(0x5C));
            Assert.That(afterFlush, Is.All.EqualTo(0x5C));
            Assert.That(card.GetFloppyMedia(0), Is.SameAs(replacementMedia));
            Assert.That(card.TryGetFloppyProfileUnitBusyReason(1, out _), Is.False);
            Assert.That(card.GetUnitSnapshot(1).MountedImagePath, Is.EqualTo("synthetic://rwts-replacement.image"));
        });
    }

    /// <summary>
    /// A failed sector-image flush rejects the re-insert and keeps the unflushed image mounted.
    /// </summary>
    [Test]
    public void RwtsService_Remount_WhenSectorFlushFails_KeepsTheMountedImage()
    {
        using IMachine machine = RwtsDrivePort();
        DrivePortCard card = CardIn(machine, 7);
        const ushort target = 0xA123;
        byte[] sourceBytes = new Dos33ImageBuilder(35, 254).Build().Image.ToArray();
        using var durable = new FailWriteAfterArmBackend(sourceBytes);
        using var cache = new RamCachedStorageBackend(durable, StorageCacheMode.WriteBack, blockSize: 256);
        var image = new SectorImageMedia(cache, DiskGeometry.Standard525Dos);
        I525Media mounted = image.As525Media();
        Power(machine);
        card.MountFloppyProfileUnit(1, mounted, image.AsBlockMedia(), MediaFormats.Apple140K, "synthetic://rwts-keep.image");
        PlantRwts(machine.Cpu, target);
        PlantRwtsCall(machine.Cpu, 0x02, 3, 4, 0x3000, expectedVolume: 254);
        FillGuest(machine.Cpu, 0x3000, 256, 0x5C);
        Assert.That(InvokeRwts(machine, target).Handled, Is.True);
        durable.FailWrites = true;

        using var replacementBackend = new RamStorageBackend(DiskGeometry.Standard525Dos.TotalBytes);
        var replacement = new SectorImageMedia(replacementBackend, DiskGeometry.Standard525Dos);
        Assert.That(
            () => card.MountFloppyProfileUnit(
                1,
                replacement.As525Media(),
                replacement.AsBlockMedia(),
                MediaFormats.Apple140K,
                "synthetic://rwts-rejected.image"),
            Throws.TypeOf<InvalidOperationException>().With.Message.Contains("flush of currently mounted disk failed"));

        Assert.Multiple(() =>
        {
            Assert.That(card.GetFloppyMedia(0), Is.SameAs(mounted));
            Assert.That(card.GetUnitSnapshot(1).MountedImagePath, Is.EqualTo("synthetic://rwts-keep.image"));
            Assert.That(card.TryGetFloppyProfileUnitBusyReason(1, out string? reason), Is.True);
            Assert.That(reason, Is.EqualTo("sector writes are unflushed"));
        });
    }

    /// <summary>
    /// FORMAT remains a native RWTS operation.
    /// </summary>
    [Test]
    public void RwtsService_Format_ReturnsNotHandled()
    {
        using IMachine machine = RwtsDrivePort();
        DrivePortCard card = CardIn(machine, 7);
        const ushort target = 0xA123;
        Power(machine);
        using var fixture = MountRwtsImage(machine, card, SectorOrder.Dos33);
        PlantRwts(machine.Cpu, target);
        PlantRwtsCall(machine.Cpu, 0x04, 3, 0, 0x3000, expectedVolume: 254);

        TrapResult result = InvokeRwts(machine, target);

        Assert.That(result, Is.EqualTo(TrapResult.NotHandled));
    }

    /// <summary>
    /// Approximate sector timing adds one block charge for READ and WRITE but not SEEK.
    /// </summary>
    /// <param name="command">The RWTS command.</param>
    /// <param name="expectedCycles">The expected consumed handler cycles, excluding RTS.</param>
    [TestCase((byte)0x00, 32)]
    [TestCase((byte)0x01, 71)]
    [TestCase((byte)0x02, 71)]
    public void RwtsService_ApproximateTiming_ChargesConfiguredSectorCost(byte command, int expectedCycles)
    {
        using IMachine machine = Build(
            null,
            Card(
                7,
                """{ "timing": "approximate", "cyclesPerBlock": 7, "drives": [ { "unit": 1, "kind": "floppy525", "mode": "sector" } ] }"""));
        DrivePortCard card = CardIn(machine, 7);
        const ushort target = 0xA123;
        Power(machine);
        using var fixture = MountRwtsImage(machine, card, SectorOrder.Dos33);
        PlantRwts(machine.Cpu, target);
        PlantRwtsCall(machine.Cpu, command, 3, 4, 0x3000, expectedVolume: 254);
        FillGuest(machine.Cpu, 0x3000, 256, 0x44);

        TrapResult result = InvokeRwts(machine, target);

        Assert.Multiple(() =>
        {
            Assert.That(result.Handled, Is.True);
            Assert.That(result.CyclesConsumed.Value, Is.EqualTo(expectedCycles));
            Assert.That(machine.Cpu.Peek8(RwtsIob + 0x0D), Is.Zero);
        });
    }

    /// <summary>
    /// DrivePort arms first. The DOS 3.3 session observer chains through the entry, is restored when
    /// the entry disarms, and PrepareForBoot leaves the entry trap after the observer is released.
    /// </summary>
    [Test]
    public void RwtsRecognition_SessionObserver_DrivePortThenMonitor()
    {
        using IMachine machine = RwtsDrivePort();
        using Logger logger = new LoggerConfiguration().CreateLogger();
        ICpu cpu = machine.Cpu;
        const ushort target = Dos33VectorPage.RwtsTarget;
        PlantBytes(cpu, target, RwtsEnterWts);
        WriteRwtsVector(cpu, target);
        PlantDosVectors(cpu);
        BootSequenceMonitor monitor = AttachDosMonitor(machine, logger);
        var log = new OsCallLog(logger);
        log.Attach(machine, OsCallLogMode.Dos, monitor);
        int observed = 0;
        monitor.SessionTrapEntered += (_, _, _) => observed++;
        ITrapRegistry registry = machine.GetComponent<ITrapRegistry>()!;

        Assert.That(registry.GetTrapInfo(target)?.Name, Is.EqualTo("DRIVEPORT_RWTS"));
        _ = registry.TryExecute(target, cpu, machine.Bus, machine);
        Assert.Multiple(() =>
        {
            Assert.That(observed, Is.EqualTo(1));
            Assert.That(log.Entries, Has.Count.EqualTo(1));
            Assert.That(registry.GetTrapInfo(target)?.Name, Is.EqualTo("DRIVEPORT_RWTS"));
        });

        cpu.Poke8(target, (byte)(RwtsEnterWts[0] ^ 0x01));
        _ = registry.TryExecute(target, cpu, machine.Bus, machine);
        Assert.Multiple(() =>
        {
            Assert.That(observed, Is.EqualTo(2));
            Assert.That(registry.GetTrapInfo(target)?.Name, Is.EqualTo("DOS 3.3 RWTS"));
        });

        cpu.Poke8(target, RwtsEnterWts[0]);
        WriteRwtsVector(cpu, target);
        Assert.That(registry.GetTrapInfo(target)?.Name, Is.EqualTo("DRIVEPORT_RWTS"));
        monitor.PrepareForBoot();
        int before = observed;
        _ = registry.TryExecute(target, cpu, machine.Bus, machine);
        Assert.Multiple(() =>
        {
            Assert.That(registry.GetTrapInfo(target)?.Name, Is.EqualTo("DRIVEPORT_RWTS"));
            Assert.That(observed, Is.EqualTo(before));
            Assert.That(log.Entries, Has.Count.EqualTo(2));
        });
    }

    /// <summary>
    /// The DOS 3.3 session trap is installed first. DrivePort displaces it, still chains the observer,
    /// restores it on disarm, and PrepareForBoot does not remove the entry trap.
    /// </summary>
    [Test]
    public void RwtsRecognition_SessionObserver_MonitorThenDrivePort()
    {
        using IMachine machine = RwtsDrivePort();
        using Logger logger = new LoggerConfiguration().CreateLogger();
        ICpu cpu = machine.Cpu;
        const ushort target = Dos33VectorPage.RwtsTarget;
        PlantDosVectors(cpu);
        BootSequenceMonitor monitor = AttachDosMonitor(machine, logger);
        int observed = 0;
        monitor.SessionTrapEntered += (_, _, _) => observed++;
        ITrapRegistry registry = machine.GetComponent<ITrapRegistry>()!;
        Assert.That(registry.GetTrapInfo(target)?.Name, Is.EqualTo("DOS 3.3 RWTS"));

        PlantBytes(cpu, target, RwtsEnterWts);
        WriteRwtsVector(cpu, target);
        Assert.That(registry.GetTrapInfo(target)?.Name, Is.EqualTo("DRIVEPORT_RWTS"));
        _ = registry.TryExecute(target, cpu, machine.Bus, machine);
        Assert.That(observed, Is.EqualTo(1));

        cpu.Poke8(target, (byte)(RwtsEnterWts[0] ^ 0x01));
        _ = registry.TryExecute(target, cpu, machine.Bus, machine);
        Assert.Multiple(() =>
        {
            Assert.That(observed, Is.EqualTo(2));
            Assert.That(registry.GetTrapInfo(target)?.Name, Is.EqualTo("DOS 3.3 RWTS"));
        });

        cpu.Poke8(target, RwtsEnterWts[0]);
        WriteRwtsVector(cpu, target);
        Assert.That(registry.GetTrapInfo(target)?.Name, Is.EqualTo("DRIVEPORT_RWTS"));
        monitor.PrepareForBoot();
        int before = observed;
        _ = registry.TryExecute(target, cpu, machine.Bus, machine);
        Assert.Multiple(() =>
        {
            Assert.That(registry.GetTrapInfo(target)?.Name, Is.EqualTo("DRIVEPORT_RWTS"));
            Assert.That(observed, Is.EqualTo(before));
        });
    }

    /// <summary>
    /// Verifies the default DrivePort ROM publishes the clean-room block-device entries and metadata.
    /// </summary>
    [Test]
    public void FirmwareRom_DefaultLayout_PublishesEntriesIdsAndTrapSentinels()
    {
        using IMachine machine = Build(
            null,
            Card(7, """{ "drives": [ { "unit": 1, "kind": "floppy525", "mode": "nibble" } ] }"""));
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
    /// Verifies nibble and sector 5.25&quot; units publish the Disk II identity ProDOS checks.
    /// </summary>
    /// <param name="mode">The DrivePort floppy525 mode under test.</param>
    [TestCase("nibble")]
    [TestCase("sector")]
    public void FirmwareRom_NibbleAndSector_PublishesDiskIIIdentity(string mode)
    {
        string root = CreateTempRoot();
        try
        {
            File.WriteAllBytes(Path.Join(root, "disk.po"), new byte[MediaFormats.Apple140K.TotalBytes]);
            using IMachine machine = Build(
                root,
                Card(
                    7,
                    $$"""{ "drives": [ { "unit": 1, "kind": "floppy525", "mode": "{{mode}}", "image": "disk.po" } ] }"""));
            ICpu cpu = machine.Cpu;

            Assert.Multiple(() =>
            {
                Assert.That(cpu.Read8(0xC701), Is.EqualTo(0x20));
                Assert.That(cpu.Read8(0xC703), Is.EqualTo(0x00));
                Assert.That(cpu.Read8(0xC705), Is.EqualTo(0x03));
                Assert.That(cpu.Read8(0xC707), Is.EqualTo(DiskIIRelocatedReadWindow.ControlByte));
                Assert.That(cpu.Read8(0xC7FF), Is.EqualTo(0x00));
                Assert.That(cpu.Read8(0xC763), Is.EqualTo(0x49));
                Assert.That(cpu.Read8(0xC764), Is.EqualTo(0xD5));
                Assert.That(cpu.Read8(0xC7EA), Is.EqualTo(0xEE));
                Assert.That(cpu.Read8(0xC75C), Is.EqualTo(0xEA));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies a disk mounted into an empty nibble bay while powered publishes Disk II identity after power-off and power-on.
    /// </summary>
    [Test]
    public void FirmwareRom_MountWhilePowered_DiskIIIdentityAfterPowerCycle()
    {
        string root = CreateTempRoot();
        try
        {
            string imagePath = Path.Join(root, "disk.po");
            File.WriteAllBytes(imagePath, new byte[MediaFormats.Apple140K.TotalBytes]);
            using IMachine machine = Build(
                root,
                Card(7, """{ "drives": [ { "unit": 1, "kind": "floppy525", "mode": "nibble" } ] }"""));
            ICpu cpu = machine.Cpu;
            Assert.That(cpu.Read8(0xC7FF), Is.EqualTo(0x80));

            Power(machine);
            Assert.That(cpu.Read8(0xC7FF), Is.EqualTo(0x80));

            DrivePortCard card = CardIn(machine, 7);
            using (DiskImageOpenResult open = new DiskImageFactory().Open(imagePath, forceReadOnly: true))
            {
                ((IStorageController)card).Mount(1, open, imagePath);
                Assert.That(cpu.Read8(0xC7FF), Is.EqualTo(0x80), "A powered machine keeps the live slot page.");
            }

            PowerOff(machine);
            Assert.That(cpu.Read8(0xC7FF), Is.EqualTo(0x00));
            Power(machine);
            Assert.That(cpu.Read8(0xC7FF), Is.EqualTo(0x00));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies ejecting a nibble disk restores the block page while off, and after a powered eject plus power cycle.
    /// </summary>
    [Test]
    public void FirmwareRom_EjectNibble_RestoresBlockPageWhileOffAndAfterPowerCycle()
    {
        string root = CreateTempRoot();
        try
        {
            File.WriteAllBytes(Path.Join(root, "disk.po"), new byte[MediaFormats.Apple140K.TotalBytes]);
            {
                using IMachine offMachine = Build(
                    root,
                    Card(7, """{ "drives": [ { "unit": 1, "kind": "floppy525", "mode": "nibble", "image": "disk.po" } ] }"""));
                Assert.That(offMachine.Cpu.Read8(0xC7FF), Is.EqualTo(0x00));
                ((IStorageController)CardIn(offMachine, 7)).Eject(1, new StorageEjectOptions(StorageEjectKind.Soft));
                Assert.That(offMachine.Cpu.Read8(0xC7FF), Is.EqualTo(0x80));
            }

            using IMachine powered = Build(
                root,
                Card(7, """{ "drives": [ { "unit": 1, "kind": "floppy525", "mode": "nibble", "image": "disk.po" } ] }"""));
            Power(powered);
            Assert.That(powered.Cpu.Read8(0xC7FF), Is.EqualTo(0x00));
            ((IStorageController)CardIn(powered, 7)).Eject(1, new StorageEjectOptions(StorageEjectKind.Soft));
            Assert.That(powered.Cpu.Read8(0xC7FF), Is.EqualTo(0x00), "A powered eject keeps the live slot page.");
            PowerOff(powered);
            Assert.That(powered.Cpu.Read8(0xC7FF), Is.EqualTo(0x80));
            Power(powered);
            Assert.That(powered.Cpu.Read8(0xC7FF), Is.EqualTo(0x80));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies a loaded user P5A image stays the slot page across eject and a power cycle.
    /// </summary>
    [Test]
    public void FirmwareRom_UserBootRom_SurvivesEjectAndPowerCycle()
    {
        string root = CreateTempRoot();
        try
        {
            File.WriteAllBytes(Path.Join(root, "disk.po"), new byte[MediaFormats.Apple140K.TotalBytes]);
            var romBytes = new byte[DiskIIBootRom.RomSize];
            romBytes[0xFF] = 0x11;
            string romPath = Path.Join(root, "synthetic-p5a.rom");
            File.WriteAllBytes(romPath, romBytes);
            SlotCardProfile card = Card(
                7,
                """{ "rom": "driveport-p5a", "drives": [ { "unit": 1, "kind": "floppy525", "mode": "nibble", "image": "disk.po" } ] }""");
            using IMachine machine = BuildWithRom(root, card, romPath);
            ICpu cpu = machine.Cpu;
            Assert.That(cpu.Read8(0xC7FF), Is.EqualTo(0x11));

            ((IStorageController)CardIn(machine, 7)).Eject(1, new StorageEjectOptions(StorageEjectKind.Soft));
            Assert.That(cpu.Read8(0xC7FF), Is.EqualTo(0x11));

            Power(machine);
            Assert.That(cpu.Read8(0xC7FF), Is.EqualTo(0x11));
            PowerOff(machine);
            Assert.That(cpu.Read8(0xC7FF), Is.EqualTo(0x11));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies a SmartPort unit on the same card keeps the block identity.
    /// </summary>
    [Test]
    public void FirmwareRom_NibbleFloppyBesideHardDisk_StaysBlockDevice()
    {
        using IMachine machine = Build(
            null,
            Card(
                7,
                """
                {
                  "drives": [
                    { "unit": 1, "kind": "floppy35" },
                    { "unit": 2, "kind": "floppy525", "mode": "nibble" }
                  ]
                }
                """));

        Assert.That(machine.Cpu.Read8(0xC7FF), Is.EqualTo(0x80));
    }

    /// <summary>
    /// Verifies a ProDOS-order 140K image in nibble or sector mode serves the boot block's
    /// Disk II read: physical sector 2 through <c>$Cn5C</c>, then a later physical sector
    /// through the relocated nibble loop.
    /// </summary>
    /// <param name="mode">The DrivePort floppy525 mode under test.</param>
    [TestCase("nibble")]
    [TestCase("sector")]
    public void Floppy525ProDosOrder_NibbleAndSector_ReadsBootSectors(string mode)
    {
        const byte slotPage = 0xC5;
        const byte firstSectorMarker = 0xA5;
        const byte laterSectorMarker = 0x5A;
        const int laterPhysicalSector = 4;
        string root = CreateTempRoot();
        try
        {
            byte[] image = new byte[MediaFormats.Apple140K.TotalBytes];
            ProdosNibbleBootSector(slotPage, firstSectorMarker).CopyTo(image, 0);
            int partner = SectorSkew.PhysicalToLogical(SectorOrder.ProDos, 2);
            int later = SectorSkew.PhysicalToLogical(SectorOrder.ProDos, laterPhysicalSector);
            image[partner * GcrEncoder.BytesPerSector] = firstSectorMarker;
            WriteReadPreamble(image, partner * GcrEncoder.BytesPerSector);
            image[later * GcrEncoder.BytesPerSector] = laterSectorMarker;
            File.WriteAllBytes(Path.Join(root, "boot.po"), image);
            using IMachine machine = Build(
                root,
                Card(
                    5,
                    $$"""
                    {
                      "drives": [
                        { "unit": 1, "kind": "floppy525", "mode": "{{mode}}", "image": "boot.po" }
                      ]
                    }
                    """));
            Power(machine);
            ICpu cpu = machine.Cpu;
            cpu.SetPC(0xC500);
            for (int step = 0; step < 2_000_000 && !cpu.Halted; step++)
            {
                machine.Step();
            }

            Assert.Multiple(() =>
            {
                Assert.That(cpu.Halted, Is.True, $"PC ${cpu.GetPC():X4}");
                Assert.That(cpu.Read8(0x0240), Is.EqualTo(firstSectorMarker));
                Assert.That(cpu.Read8(0x0241), Is.EqualTo(laterSectorMarker));
                Assert.That(cpu.Read8(0xC507), Is.EqualTo(DiskIIRelocatedReadWindow.ControlByte));
                Assert.That(cpu.Read8(0xC5FF), Is.EqualTo(0x00));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies a raised DrivePort cap still clamps the firmware's unit-count encoding at four.
    /// </summary>
    [Test]
    public void FirmwareRom_HighUnitCount_AdvertisesPrdCountBits()
    {
        string config = HighUnitDrivePortConfig(unitCount: 127);
        using IMachine machine = Build(null, Card(7, config));

        Assert.Multiple(() =>
        {
            Assert.That(CardIn(machine, 7).UnitCount, Is.EqualTo(127));
            Assert.That(machine.Cpu.Read8(0xC7FE) & 0x30, Is.EqualTo(0x30));
        });
    }

    /// <summary>
    /// Verifies every standard and extended SmartPort command supports high configured units.
    /// </summary>
    [Test]
    public void SmartPortCommands_HighUnits_SupportStandardAndExtendedOperations()
    {
        using IMachine machine = Build(null, Card(7, HighUnitDrivePortConfig(unitCount: 127)));
        Power(machine);
        ICpu cpu = machine.Cpu;

        foreach (byte unit in new byte[] { 9, 127 })
        {
            foreach (bool extended in new[] { false, true })
            {
                InvokeSmartPortCommand(machine, cpu, extended ? SmartPortCommand.ExtendedStatus : SmartPortCommand.Status, unit);
                InvokeSmartPortCommand(machine, cpu, extended ? SmartPortCommand.ExtendedWrite : SmartPortCommand.Write, unit);
                InvokeSmartPortCommand(machine, cpu, extended ? SmartPortCommand.ExtendedRead : SmartPortCommand.Read, unit);
                Assert.That(cpu.Read8(BlockBuffer), Is.EqualTo(unit));
                InvokeSmartPortCommand(machine, cpu, extended ? SmartPortCommand.ExtendedFormat : SmartPortCommand.Format, unit);
                InvokeSmartPortCommand(machine, cpu, extended ? SmartPortCommand.ExtendedControl : SmartPortCommand.Control, unit);
                InvokeSmartPortCommand(machine, cpu, extended ? SmartPortCommand.ExtendedInit : SmartPortCommand.Init, unit);
            }
        }

        PlantStandardStatus(cpu, unit: 0, buffer: BlockBuffer, statusCode: 0x00);
        RunPlantedCall(machine);
        Assert.Multiple(() =>
        {
            Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.Ok));
            Assert.That(cpu.Read8(BlockBuffer), Is.EqualTo(127));
        });
    }

    /// <summary>
    /// Verifies a non-scan boot failure spoils the power-up byte and reboots through the reset vector.
    /// </summary>
    [Test]
    public void FirmwareEntry_EmptyCard_NonScan_Reboots()
    {
        using IMachine machine = EmptyDrivePort();
        Power(machine);
        BlockBootFailureSupport.AssertReboots(machine, slot: 5, validPowerUp: true);
    }

    /// <summary>
    /// Verifies an already-invalid power-up byte stays invalid. <c>INC</c> would have repaired this value.
    /// </summary>
    [Test]
    public void FirmwareEntry_EmptyCard_NonScan_RebootsWhenPowerUpAlreadyInvalid()
    {
        using IMachine machine = EmptyDrivePort();
        Power(machine);
        BlockBootFailureSupport.AssertReboots(machine, slot: 5, validPowerUp: false);
    }

    /// <summary>
    /// Verifies a second non-scan failure inside the window warm-starts BASIC instead of rebooting.
    /// </summary>
    [Test]
    public void FirmwareEntry_EmptyCard_NonScan_SecondFailureWithinWindow_WarmStartsBasic()
    {
        var warnings = new List<string>();
        using IMachine machine = EmptyDrivePort(BlockBootFailureSupport.CreateLogger(warnings));
        Power(machine);
        BlockBootFailureSupport.AssertSecondFailureWarmStarts(machine, slot: 5, warnings);
    }

    /// <summary>
    /// Verifies a second non-scan failure after the window reboots again.
    /// </summary>
    [Test]
    public void FirmwareEntry_EmptyCard_NonScan_SecondFailureAfterWindow_Reboots()
    {
        using IMachine machine = EmptyDrivePort();
        Power(machine);
        BlockBootFailureSupport.AssertSecondFailureAfterWindowReboots(machine, slot: 5);
    }

    /// <summary>
    /// Verifies soft RESET keeps the reboot window.
    /// </summary>
    [Test]
    public void FirmwareEntry_EmptyCard_NonScan_SoftReset_KeepsGuard()
    {
        using IMachine machine = EmptyDrivePort();
        Power(machine);
        BlockBootFailureSupport.AssertSoftResetKeepsGuard(machine, slot: 5);
    }

    /// <summary>
    /// Verifies power-off and power-on clear the reboot window.
    /// </summary>
    [Test]
    public void FirmwareEntry_EmptyCard_NonScan_PowerCycle_ClearsGuard()
    {
        using IMachine machine = EmptyDrivePort();
        Power(machine);
        BlockBootFailureSupport.AssertPowerCycleClearsGuard(machine, slot: 5);
    }

    /// <summary>
    /// Verifies disabled slot-firmware traps still execute the 6502 reboot sequence.
    /// </summary>
    [Test]
    public void FirmwareEntry_EmptyCard_NonScan_SlotFirmwareDisabled_Reboots()
    {
        using IMachine machine = EmptyDrivePort();
        Power(machine);
        BlockBootFailureSupport.AssertDisabledSlotFirmwareStillReboots(machine, slot: 5);
    }

    /// <summary>
    /// Verifies a scan-initiated boot failure still gives control to the monitor scan trap.
    /// </summary>
    [Test]
    public void FirmwareEntry_EmptyCard_Scan_ReturnsToMonitor()
    {
        using IMachine machine = EmptyDrivePort();
        Power(machine);
        BlockBootFailureSupport.AssertScanGivesUp(machine, slot: 5);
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
    /// Verifies the <c>$Cn5C</c> and <c>$Cn83</c> traps are inert when a P5A override is loaded.
    /// </summary>
    [Test]
    public void FromProfile_ConfigRom_P5AOverride_DoesNotHijackCn5COrCn83()
    {
        string root = CreateTempRoot();
        try
        {
            WriteHdv(root, "disk.hdv", fill: 0x59, blocks: 2);
            var romBytes = new byte[DiskIIBootRom.RomSize];
            romBytes[0x5C] = 0xA9;
            romBytes[0x5D] = 0x5C;
            romBytes[0x5E] = 0x8D;
            romBytes[0x5F] = 0x40;
            romBytes[0x60] = 0x02;
            romBytes[0x61] = 0x4C;
            romBytes[0x62] = 0x83;
            romBytes[0x63] = 0xC7;
            romBytes[0x83] = 0xA9;
            romBytes[0x84] = 0x83;
            romBytes[0x85] = 0x8D;
            romBytes[0x86] = 0x41;
            romBytes[0x87] = 0x02;
            romBytes[0x88] = 0xDB;
            string romPath = Path.Join(root, "synthetic-p5a.rom");
            File.WriteAllBytes(romPath, romBytes);
            SlotCardProfile card = Card(
                7,
                """{ "rom": "driveport-p5a", "drives": [ { "unit": 1, "image": "disk.hdv" } ] }""");
            using IMachine machine = BuildWithRom(root, card, romPath);
            Power(machine);
            ICpu cpu = machine.Cpu;

            cpu.SetPC(0xC75C);
            RunUntilHalt(machine);

            Assert.Multiple(() =>
            {
                Assert.That(cpu.Read8(0x0240), Is.EqualTo(0x5C));
                Assert.That(cpu.Read8(0x0241), Is.EqualTo(0x83));
                Assert.That(cpu.Halted, Is.True);
                Assert.That(cpu.GetPC(), Is.EqualTo(0xC789u));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies scan-armed 5.25" boot builds the decode table, loads T0S0, and serves the trapped <c>$Cn5C</c> callback.
    /// </summary>
    [Test]
    public void ScanArmedFloppy525Boot_LoadsSectorAndCn5CCallback()
    {
        string root = CreateTempRoot();
        try
        {
            string diskPath = Path.Join(root, "boot.dsk");
            SyntheticBootSupport.WriteSyntheticBootDsk(diskPath, marker0: 0x33, marker1: 0x77);
            using IMachine machine = Build(
                root,
                Card(7, """{ "drives": [ { "unit": 1, "kind": "floppy525", "mode": "nibble", "image": "boot.dsk" } ] }"""));
            DrivePortCard card = CardIn(machine, 7);
            Power(machine);
            ICpu cpu = machine.Cpu;

            ((IBootableStorageSurface)card).SetPendingBootCandidate(1);
            cpu.SetPC(0xC700);
            RunUntilHalt(machine);

            Assert.Multiple(() =>
            {
                Assert.That(cpu.Peek8(0x0800), Is.EqualTo(0x01));
                Assert.That(cpu.Peek8(0x0240), Is.EqualTo(0x33));
                Assert.That(cpu.Peek8(0x0241), Is.EqualTo(0x77));
                Assert.That(cpu.Registers.X.GetByte(), Is.EqualTo(0x70));
                Assert.That(cpu.Peek8(0x002B), Is.EqualTo(0x70));
                Assert.That(cpu.Peek8(0x036C), Is.EqualTo(0x00));
                Assert.That(cpu.Peek8(0x03D5), Is.EqualTo(0x3F));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies direct slot entry boots nibble 5.25" media in both explicit and automatic modes.
    /// </summary>
    /// <param name="mode">The configured floppy525 routing mode.</param>
    [TestCase("nibble")]
    [TestCase("auto")]
    public void DirectFloppy525Boot_LoadsBootBlockWithSlotToken(string mode)
    {
        string root = CreateTempRoot();
        try
        {
            SyntheticBootSupport.WriteSyntheticBootDsk(Path.Join(root, "boot.dsk"), marker0: 0x33, marker1: 0x77, slotPage: 0xC5);
            using IMachine machine = Build(
                root,
                Card(
                    5,
                    $$"""
                    {
                      "drives": [
                        { "unit": 1, "kind": "floppy525", "mode": "{{mode}}", "image": "boot.dsk" }
                      ]
                    }
                    """));
            Power(machine);
            ICpu cpu = machine.Cpu;
            cpu.Poke8(0x0000, 0x4C);
            cpu.Poke8(0x0001, 0x3C);
            cpu.SetPC(0xC500);

            RunUntilPc(machine, 0x0801);
            Assert.Multiple(() =>
            {
                Assert.That(cpu.Peek8(0x0800), Is.EqualTo(0x01));
                Assert.That(cpu.Registers.X.GetByte(), Is.EqualTo(0x50));
            });
            RunUntilHalt(machine);

            Assert.Multiple(() =>
            {
                Assert.That(cpu.Peek8(0x0240), Is.EqualTo(0x33));
                Assert.That(cpu.Peek8(0x0241), Is.EqualTo(0x77));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies a DrivePort block-routed 5.25" boot retains the ProDOS unit state needed by the boot block's follow-up read.
    /// </summary>
    /// <param name="mode">The configured floppy525 routing mode.</param>
    [TestCase("auto")]
    [TestCase("block")]
    public void DirectFloppy525BlockBoot_FollowUpProdosReadUsesBootUnit(string mode)
    {
        string root = CreateTempRoot();
        try
        {
            const int slot = 5;
            const byte marker = 0xA6;
            byte[] image =
            [
                0x00,
                0xA9, 0x01, 0x85, 0x42,
                0xA9, 0x00, 0x85, 0x44,
                0xA9, 0x09, 0x85, 0x45,
                0xA9, 0x01, 0x85, 0x46,
                0xA9, 0x00, 0x85, 0x47,
                0x20, 0x80, 0xC5,
                0xB0, 0x08,
                0xAD, 0x00, 0x09,
                0x8D, 0x40, 0x02,
                0xDB,
                0xEA, 0xEA, 0xEA, 0xEA, 0xEA, 0xEA, 0xEA, 0xEA,
                0xDB,
            ];
            Array.Resize(ref image, checked((int)MediaFormats.Apple140K.TotalBytes));
            image[MediaFormat.LogicalBlockSize] = marker;
            File.WriteAllBytes(Path.Join(root, "boot.po"), image);
            using IMachine machine = Build(
                root,
                Card(
                    slot,
                    $$"""
                    {
                      "drives": [
                        { "unit": 1, "kind": "floppy525", "mode": "{{mode}}", "image": "boot.po" }
                      ]
                    }
                    """));
            Power(machine);
            ICpu cpu = machine.Cpu;
            cpu.SetPC(0xC500);

            RunUntilPc(machine, 0x0801);
            Assert.That(cpu.Read8(0x0043), Is.EqualTo(0x50));
            RunUntilHalt(machine);

            Assert.Multiple(() =>
            {
                Assert.That(cpu.Halted, Is.True);
                Assert.That(cpu.Read8(SyntheticBootSupport.BootMarkerAddress), Is.EqualTo(marker));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies a scan boot reads the drive cache, including nibbles that have not been flushed.
    /// </summary>
    [Test]
    public void ScanArmedFloppy525Boot_ReadsUnflushedTrackCache()
    {
        string root = CreateTempRoot();
        try
        {
            string diskPath = Path.Join(root, "boot.dsk");
            SyntheticBootSupport.WriteSyntheticBootDsk(diskPath, marker0: 0x33, marker1: 0x77);
            using IMachine machine = Build(
                root,
                Card(7, """{ "drives": [ { "unit": 1, "kind": "floppy525", "mode": "nibble", "image": "boot.dsk" } ] }"""));
            DrivePortCard card = CardIn(machine, 7);
            Power(machine);
            Drive525 drive = card.GetFloppyDrive(0);
            byte[] replacement = EncodeBootTrack(marker0: 0x44, marker1: 0x55);
            drive.SetWriteRequest(true);
            for (int index = 0; index < replacement.Length; index++)
            {
                drive.WriteData(replacement[index], now: null);
            }

            drive.SetWriteRequest(false);
            Assert.That(drive.IsTrackDirty, Is.True);

            ((IBootableStorageSurface)card).SetPendingBootCandidate(1);
            machine.Cpu.SetPC(0xC700);
            RunUntilHalt(machine);

            Assert.Multiple(() =>
            {
                Assert.That(machine.Cpu.Peek8(0x0800), Is.EqualTo(0x01));
                Assert.That(machine.Cpu.Peek8(0x0240), Is.EqualTo(0x44));
                Assert.That(machine.Cpu.Peek8(0x0241), Is.EqualTo(0x55));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies an untargeted scan entry boots 5.25" nibble media ahead of an earlier block unit.
    /// </summary>
    [Test]
    public void ScanArmedBoot_PrefersNibbleFloppyOverEarlierBlockUnit()
    {
        string root = CreateTempRoot();
        try
        {
            WriteHdv(root, "disk.hdv", fill: 0x11, blocks: 2);
            SyntheticBootSupport.WriteSyntheticBootDsk(Path.Join(root, "boot.dsk"), marker0: 0x33, marker1: 0x77);
            using IMachine machine = Build(
                root,
                Card(
                    7,
                    """
                    {
                      "drives": [
                        { "unit": 1, "image": "disk.hdv" },
                        { "unit": 2, "kind": "floppy525", "mode": "nibble", "image": "boot.dsk" }
                      ]
                    }
                    """));
            DrivePortCard card = CardIn(machine, 7);
            Power(machine);
            IReadOnlyList<BootableUnit> candidates = ((IBootableStorageSurface)card).GetBootCandidates();

            Assert.Multiple(() =>
            {
                Assert.That(candidates[0].Unit, Is.EqualTo(1));
                Assert.That(candidates[0].Access, Is.EqualTo(BootAccessPath.Block));
                Assert.That(candidates[1].Unit, Is.EqualTo(2));
                Assert.That(candidates[1].Kind, Is.EqualTo(VolumeKind.Floppy525));
                Assert.That(candidates[1].Access, Is.EqualTo(BootAccessPath.Nibble));
            });

            ((IBootableStorageSurface)card).SetPendingBootCandidate(null);
            machine.Cpu.SetPC(0xC700);
            RunUntilHalt(machine);

            Assert.Multiple(() =>
            {
                Assert.That(machine.Cpu.Peek8(0x0800), Is.EqualTo(0x01));
                Assert.That(machine.Cpu.Peek8(0x0240), Is.EqualTo(0x33));
                Assert.That(machine.Cpu.Peek8(0x0241), Is.EqualTo(0x77));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies boot candidates when unit 1 is <c>floppy525</c> and units 2-6 are <c>floppy35</c>.
    /// </summary>
    /// <param name="blockMode">
    /// <see langword="true"/> mounts a block image on unit 1. <see langword="false"/> leaves an auto unit empty.
    /// </param>
    /// <remarks>
    /// Non-5.25&quot; units take the first SmartPort numbers. A block or auto 5.25&quot; unit is numbered
    /// after them, so unit 1's block index becomes 5 once units 2-6 exist. The runtime slot has to move
    /// with that number. Otherwise <see cref="DrivePortCard.GetBootCandidates"/> asks
    /// <see cref="BlockDeviceRuntime.GetUnit"/> for an index that was never configured.
    /// </remarks>
    [TestCase(false)]
    [TestCase(true)]
    public void GetBootCandidates_MixedFloppy525AndFloppy35_MapsEveryBlockUnit(bool blockMode)
    {
        const int unitCount = 6;
        string root = CreateTempRoot();
        try
        {
            if (blockMode)
            {
                SyntheticBootSupport.WriteSyntheticBootDsk(Path.Join(root, "boot.dsk"), marker0: 0x33, marker1: 0x77);
            }

            using IMachine machine = Build(blockMode ? root : null, Card(7, MixedFloppyConfig(unitCount, blockMode)));
            DrivePortCard card = CardIn(machine, 7);
            IReadOnlyList<BootableUnit> candidates = ((IBootableStorageSurface)card).GetBootCandidates();

            Assert.Multiple(() =>
            {
                Assert.That(candidates, Has.Count.EqualTo(unitCount));
                Assert.That(card.TryGetBlockUnitForProfileUnit(1, out int floppySmartPort, out BlockUnitSnapshot floppy), Is.True);
                Assert.That(floppySmartPort, Is.EqualTo(unitCount));
                Assert.That(candidates[0].Unit, Is.EqualTo(1));
                Assert.That(candidates[0].Kind, Is.EqualTo(VolumeKind.Floppy525));
                Assert.That(candidates[0].HasMedia, Is.EqualTo(blockMode));
                Assert.That(
                    candidates[0].Access,
                    Is.EqualTo(blockMode ? BootAccessPath.Block : BootAccessPath.Nibble));
                Assert.That(floppy.HasMedia, Is.EqualTo(blockMode));
                if (blockMode)
                {
                    Assert.That(floppy.BlockCount, Is.EqualTo(35 * 8));
                    Assert.That(floppy.ImagePath, Does.EndWith("boot.dsk"));
                }

                for (int profileUnit = 2; profileUnit <= unitCount; profileUnit++)
                {
                    Assert.That(card.TryGetBlockUnitForProfileUnit(profileUnit, out int smartPort, out BlockUnitSnapshot snapshot), Is.True);
                    Assert.That(smartPort, Is.EqualTo(profileUnit - 1));
                    Assert.That(snapshot.HasMedia, Is.False);
                    Assert.That(candidates[profileUnit - 1].Unit, Is.EqualTo(profileUnit));
                    Assert.That(candidates[profileUnit - 1].Kind, Is.EqualTo(VolumeKind.Floppy35));
                    Assert.That(candidates[profileUnit - 1].Access, Is.EqualTo(BootAccessPath.Block));
                    Assert.That(candidates[profileUnit - 1].HasMedia, Is.False);
                }
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies direct entry skips an empty leading unit and uses the same card order as scan boot.
    /// </summary>
    [Test]
    public void DirectBoot_SkipsEmptyLeadingUnitAndUsesNibbleFloppy()
    {
        string root = CreateTempRoot();
        try
        {
            SyntheticBootSupport.WriteSyntheticBootDsk(Path.Join(root, "boot.dsk"), marker0: 0x33, marker1: 0x77, slotPage: 0xC5);
            using IMachine machine = Build(
                root,
                Card(
                    5,
                    """
                    {
                      "drives": [
                        { "unit": 1, "kind": "floppy35", "removable": true },
                        { "unit": 2, "kind": "floppy525", "mode": "nibble", "image": "boot.dsk" }
                      ]
                    }
                    """));
            Power(machine);
            ICpu cpu = machine.Cpu;
            cpu.Poke8(0x0000, 0x4C);
            cpu.Poke8(0x0001, 0x3C);
            cpu.SetPC(0xC500);

            RunUntilPc(machine, 0x0801);
            Assert.Multiple(() =>
            {
                Assert.That(cpu.Peek8(0x0800), Is.EqualTo(0x01));
                Assert.That(cpu.Registers.X.GetByte(), Is.EqualTo(0x50));
            });
            RunUntilHalt(machine);

            Assert.Multiple(() =>
            {
                Assert.That(cpu.Peek8(0x0240), Is.EqualTo(0x33));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies direct entry honors a profile unit named by boot order.
    /// </summary>
    [Test]
    public void DirectBoot_ConfiguredUnitOrder_SelectsNamedUnit()
    {
        string root = CreateTempRoot();
        try
        {
            WriteHdv(root, "unit1.hdv", fill: 0x11, blocks: 2);
            SyntheticBootSupport.WriteSyntheticBootDsk(Path.Join(root, "unit2.dsk"), marker0: 0x44, marker1: 0x55, slotPage: 0xC5);
            using IMachine machine = BuildWithBoot(
                root,
                new BootProfile { BootOrder = ["5:2"] },
                Card(
                    5,
                    """
                    {
                      "drives": [
                        { "unit": 1, "image": "unit1.hdv" },
                        { "unit": 2, "kind": "floppy525", "mode": "nibble", "image": "unit2.dsk" }
                      ]
                    }
                    """));
            Power(machine);
            ICpu cpu = machine.Cpu;
            cpu.Poke8(0x0000, 0x4C);
            cpu.Poke8(0x0001, 0x3C);
            cpu.SetPC(0xC500);

            RunUntilPc(machine, 0x0801);
            RunUntilHalt(machine);

            Assert.Multiple(() =>
            {
                Assert.That(cpu.Peek8(0x0800), Is.EqualTo(0x01));
                Assert.That(cpu.Peek8(0x0240), Is.EqualTo(0x44));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies scan-armed and direct DrivePort entry produce the same boot state.
    /// </summary>
    [Test]
    public void ScanAndDirectBoot_ProduceIdenticalBootState()
    {
        string root = CreateTempRoot();
        try
        {
            WriteHdv(root, "unit2.hdv", fill: 0x59, blocks: 2);
            SlotCardProfile cardProfile = Card(
                5,
                """
                {
                  "drives": [
                    { "unit": 1, "kind": "floppy35", "removable": true },
                    { "unit": 2, "kind": "harddisk", "image": "unit2.hdv" }
                  ]
                }
                """);

            using (IMachine scanMachine = Build(root, cardProfile))
            {
                Power(scanMachine);
                ((IBootableStorageSurface)CardIn(scanMachine, 5)).SetPendingBootCandidate(null);
                ArmScanEntry(scanMachine.Cpu, 0xC5);
                scanMachine.Cpu.SetPC(0xC500);
                RunUntilPc(scanMachine, 0x0801);
                byte[] expected = [scanMachine.Cpu.Registers.X.GetByte(), scanMachine.Cpu.Peek8(0x0800)];

                using IMachine directMachine = Build(root, cardProfile);
                Power(directMachine);
                directMachine.Cpu.Poke8(0x0000, 0x4C);
                directMachine.Cpu.Poke8(0x0001, 0x3C);
                directMachine.Cpu.SetPC(0xC500);
                RunUntilPc(directMachine, 0x0801);

                Assert.Multiple(() =>
                {
                    Assert.That(directMachine.Cpu.GetPC(), Is.EqualTo(scanMachine.Cpu.GetPC()));
                    Assert.That(directMachine.Cpu.Registers.X.GetByte(), Is.EqualTo(expected[0]));
                    Assert.That(directMachine.Cpu.Peek8(0x0800), Is.EqualTo(expected[1]));
                });
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies a targeted boot of an empty unit gives up at <c>$FABA</c> and does not boot another unit.
    /// </summary>
    [Test]
    public void TargetedBoot_EmptyUnit_GivesUpWithoutBootingAnotherUnit()
    {
        string root = CreateTempRoot();
        try
        {
            WriteHdv(root, "disk.hdv", fill: 0x59, blocks: 2);
            using IMachine machine = Build(
                root,
                Card(
                    7,
                    """
                    {
                      "drives": [
                        { "unit": 1, "kind": "floppy525", "mode": "nibble" },
                        { "unit": 2, "image": "disk.hdv" }
                      ]
                    }
                    """));
            DrivePortCard card = CardIn(machine, 7);
            Power(machine);
            ArmScanEntry(machine.Cpu, slotPage: 0xC7);
            ((IBootableStorageSurface)card).SetPendingBootCandidate(1);
            machine.Cpu.SetPC(0xC700);
            RunUntilPc(machine, 0xFABA);

            Assert.Multiple(() =>
            {
                Assert.That(machine.Cpu.GetPC(), Is.EqualTo(0xFABAu));
                Assert.That(machine.Cpu.Peek8(0x0800), Is.EqualTo(0xFF));
                Assert.That(machine.Cpu.Peek8(0x09FF), Is.Not.EqualTo(0x59));
                Assert.That(machine.Cpu.Peek8(0x0042), Is.EqualTo(0x00));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies a targeted boot of unreadable 5.25" media gives up instead of falling through.
    /// </summary>
    [Test]
    public void TargetedBoot_UnreadableMedia_GivesUpWithoutBootingAnotherUnit()
    {
        string root = CreateTempRoot();
        try
        {
            WriteHdv(root, "disk.hdv", fill: 0x59, blocks: 2);
            SyntheticBootSupport.WriteSyntheticBootDsk(Path.Join(root, "boot.dsk"), marker0: 0x33, marker1: 0x77);
            using IMachine machine = Build(
                root,
                Card(
                    7,
                    """
                    {
                      "drives": [
                        { "unit": 1, "kind": "floppy525", "mode": "nibble", "image": "boot.dsk" },
                        { "unit": 2, "image": "disk.hdv" }
                      ]
                    }
                    """));
            DrivePortCard card = CardIn(machine, 7);
            Power(machine);
            card.GetFloppyDrive(0).Media = new GapTrackMedia();
            ArmScanEntry(machine.Cpu, slotPage: 0xC7);
            ((IBootableStorageSurface)card).SetPendingBootCandidate(1);
            machine.Cpu.SetPC(0xC700);
            RunUntilPc(machine, 0xFABA);

            Assert.Multiple(() =>
            {
                Assert.That(machine.Cpu.GetPC(), Is.EqualTo(0xFABAu));
                Assert.That(machine.Cpu.Peek8(0x0800), Is.EqualTo(0xFF));
                Assert.That(machine.Cpu.Peek8(0x09FF), Is.Not.EqualTo(0x59));
                Assert.That(machine.Cpu.Peek8(0x0042), Is.EqualTo(0x00));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies an untargeted scan that finds no bootable unit also gives up at <c>$FABA</c>.
    /// </summary>
    [Test]
    public void UntargetedBoot_NoBootableUnit_GivesUpWithoutSlotStub()
    {
        string root = CreateTempRoot();
        try
        {
            using IMachine machine = Build(
                root,
                Card(7, """{ "drives": [ { "unit": 1, "kind": "floppy525", "mode": "nibble" } ] }"""));
            DrivePortCard card = CardIn(machine, 7);
            Power(machine);
            ArmScanEntry(machine.Cpu, slotPage: 0xC7);
            ((IBootableStorageSurface)card).SetPendingBootCandidate(null);
            machine.Cpu.SetPC(0xC700);
            RunUntilPc(machine, 0xFABA);

            Assert.Multiple(() =>
            {
                Assert.That(machine.Cpu.GetPC(), Is.EqualTo(0xFABAu));
                Assert.That(machine.Cpu.Peek8(0x0042), Is.EqualTo(0x00));
                Assert.That(machine.Cpu.Peek8(0x0800), Is.EqualTo(0xFF));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies the boot loop reads the sector count stored in the boot sector at <c>$0800</c>.
    /// </summary>
    /// <param name="sectorCount">The count byte written at the start of physical sector 0.</param>
    [TestCase((byte)1)]
    [TestCase((byte)3)]
    public void ScanArmedFloppy525Boot_SectorCountControlsHowManySectorsLoad(byte sectorCount)
    {
        string root = CreateTempRoot();
        try
        {
            WriteCountedBootDsk(Path.Join(root, "boot.dsk"), sectorCount);
            using IMachine machine = Build(
                root,
                Card(7, """{ "drives": [ { "unit": 1, "kind": "floppy525", "mode": "nibble", "image": "boot.dsk" } ] }"""));
            DrivePortCard card = CardIn(machine, 7);
            Power(machine);
            ((IBootableStorageSurface)card).SetPendingBootCandidate(1);
            machine.Cpu.SetPC(0xC700);
            RunUntilHalt(machine);

            Assert.Multiple(() =>
            {
                Assert.That(machine.Cpu.Peek8(0x0800), Is.EqualTo(sectorCount));
                Assert.That(machine.Cpu.Peek8(0x0801), Is.EqualTo(0xDB));
                Assert.That(machine.Cpu.Peek8(0x0900), Is.EqualTo(sectorCount >= 2 ? 0xB1 : 0xFF));
                Assert.That(machine.Cpu.Peek8(0x0A00), Is.EqualTo(sectorCount >= 3 ? 0xB2 : 0xFF));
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
            { "unit": 1, "kind": "floppy525", "mode": "nibble" },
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
            { "unit": 2, "kind": "floppy525", "mode": "nibble" },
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
            { "unit": 8, "kind": "floppy525", "mode": "nibble" }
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
    [TestCase(
        """
        {
          "drives": [
            { "unit": 2, "kind": "pocketdrive" },
            { "unit": 5, "kind": "floppy35" },
            { "unit": 8, "kind": "floppy525", "mode": "nibble" }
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
    /// Verifies block-mode floppy525 appears on SmartPort as a FLOPPY525 block unit while IWM stays empty.
    /// </summary>
    [Test]
    public void SmartPortStatusAndDib_BlockModeFloppy525_AppearsAsBlockUnit()
    {
        string root = CreateTempRoot();
        try
        {
            SyntheticBootSupport.WriteSyntheticBootDsk(Path.Join(root, "boot.dsk"), marker0: 0x33, marker1: 0x77);
            using IMachine machine = Build(
                root,
                Card(7, """
                {
                  "drives": [
                    { "unit": 1, "kind": "floppy525", "mode": "block", "image": "boot.dsk" }
                  ]
                }
                """));
            Power(machine);
            ICpu cpu = machine.Cpu;
            DrivePortCard card = CardIn(machine, 7);

            PlantStandardStatus(cpu, unit: 1, buffer: BlockBuffer, statusCode: 0x03);
            RunPlantedCall(machine);

            Assert.Multiple(() =>
            {
                Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.Ok));
                Assert.That(cpu.Read8((ushort)(BlockBuffer + 21)), Is.EqualTo(0x0A));
                Assert.That(card.TryGetSmartPortUnitForProfileUnit(1, out int smartPortUnit), Is.True);
                Assert.That(smartPortUnit, Is.EqualTo(1));
                Assert.That(card.GetMedia(0), Is.Not.Null);
                Assert.That(card.GetFloppyMedia(0), Is.Null);
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies auto mode resolves nibble for 140K Apple media and block for 5.25" block media.
    /// </summary>
    [Test]
    public void AutoMode_ResolvesNibbleOrBlock_ByMountedMediaFormat()
    {
        string root = CreateTempRoot();
        try
        {
            SyntheticBootSupport.WriteSyntheticBootDsk(Path.Join(root, "apple.dsk"), marker0: 0x33, marker1: 0x77);
            WriteHdv(root, "pc360.hdv", fill: 0x5A, blocks: 720);

            using IMachine nibbleMachine = Build(
                root,
                Card(7, """{ "drives": [ { "unit": 1, "kind": "floppy525", "mode": "auto", "image": "apple.dsk" } ] }"""));
            using IMachine blockMachine = Build(
                root,
                Card(7, """{ "drives": [ { "unit": 1, "kind": "floppy525", "mode": "auto", "image": "pc360.hdv" } ] }"""));

            DrivePortCard nibble = CardIn(nibbleMachine, 7);
            DrivePortCard block = CardIn(blockMachine, 7);

            Assert.Multiple(() =>
            {
                Assert.That(nibble.GetFloppyMedia(0), Is.Not.Null);
                Assert.That(nibble.GetMedia(0), Is.Null);
                Assert.That(nibble.TryGetSmartPortUnitForProfileUnit(1, out int nibbleSmartPort), Is.True);
                Assert.That(nibbleSmartPort, Is.EqualTo(1));

                Assert.That(block.GetFloppyMedia(0), Is.Null);
                Assert.That(block.GetMedia(0), Is.Not.Null);
                Assert.That(block.TryGetSmartPortUnitForProfileUnit(1, out int blockSmartPort), Is.True);
                Assert.That(blockSmartPort, Is.EqualTo(1));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies Disk II nibble media and a high-unit DrivePort block 5.25" coexist.
    /// </summary>
    [Test]
    public void DiskIiAndHighUnitDrivePort_CoexistOnNibbleAndBlockPaths()
    {
        string root = CreateTempRoot();
        try
        {
            SyntheticBootSupport.WriteSyntheticBootDsk(Path.Join(root, "disk-ii.dsk"), marker0: 0x31, marker1: 0x42);
            WriteHdv(root, "driveport.hdv", fill: 0x53, blocks: 280);
            SlotCardProfile diskIi = StorageCard(
                slot: 6,
                type: "disk-ii-compatible",
                """{ "drives": [ { "unit": 1, "kind": "floppy525", "image": "disk-ii.dsk" } ] }""");

            using IMachine machine = Build(
                root,
                diskIi,
                Card(
                    5,
                    """
                    {
                      "maxUnits": 127,
                      "drives": [
                        { "unit": 127, "kind": "floppy525", "mode": "block", "image": "driveport.hdv" }
                      ]
                    }
                    """));

            DiskIIController disk = (DiskIIController)machine.GetComponent<ISlotManager>()!.GetCard(6)!;
            DrivePortCard drivePort = CardIn(machine, 5);
            Assert.Multiple(() =>
            {
                Assert.That(disk.GetDriveSnapshot(0).HasMedia, Is.True);
                Assert.That(drivePort.GetUnitSnapshot(127).ActiveMode, Is.EqualTo(Floppy525Mode.Block));
                Assert.That(drivePort.GetFloppyMedia(0), Is.Null);
                Assert.That(drivePort.GetMedia(0)?.BlockCount, Is.EqualTo(280));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies floppy525 snapshots publish reserved SmartPort numbers for block/auto profile modes.
    /// </summary>
    [Test]
    public void GetUnitSnapshot_Floppy525_ReportsReservedSmartPortByProfileMode()
    {
        string root = CreateTempRoot();
        try
        {
            SyntheticBootSupport.WriteSyntheticBootDsk(Path.Join(root, "apple.dsk"), marker0: 0x33, marker1: 0x77);
            WriteHdv(root, "pc360.hdv", fill: 0x5A, blocks: 720);

            using IMachine nibbleMachine = Build(
                root,
                Card(7, """{ "drives": [ { "unit": 1, "kind": "floppy525", "mode": "nibble", "image": "apple.dsk" } ] }"""));
            using IMachine autoEmptyMachine = Build(
                root,
                Card(7, """{ "drives": [ { "unit": 1, "kind": "floppy525", "mode": "auto" } ] }"""));
            using IMachine autoNibbleMachine = Build(
                root,
                Card(7, """{ "drives": [ { "unit": 1, "kind": "floppy525", "mode": "auto", "image": "apple.dsk" } ] }"""));
            using IMachine autoBlockMachine = Build(
                root,
                Card(7, """{ "drives": [ { "unit": 1, "kind": "floppy525", "mode": "auto", "image": "pc360.hdv" } ] }"""));
            using IMachine blockMachine = Build(
                root,
                Card(7, """{ "drives": [ { "unit": 1, "kind": "floppy525", "mode": "block", "image": "pc360.hdv" } ] }"""));

            Assert.Multiple(() =>
            {
                Assert.That(CardIn(nibbleMachine, 7).GetUnitSnapshot(1).SmartPortUnit, Is.Null);
                Assert.That(CardIn(autoEmptyMachine, 7).GetUnitSnapshot(1).SmartPortUnit, Is.EqualTo(1));
                Assert.That(CardIn(autoNibbleMachine, 7).GetUnitSnapshot(1).SmartPortUnit, Is.EqualTo(1));
                Assert.That(CardIn(autoBlockMachine, 7).GetUnitSnapshot(1).SmartPortUnit, Is.EqualTo(1));
                Assert.That(CardIn(blockMachine, 7).GetUnitSnapshot(1).SmartPortUnit, Is.EqualTo(1));
            });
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
                    { "unit": 2, "kind": "floppy525", "mode": "nibble" },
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
                    { "unit": 1, "kind": "floppy525", "mode": "nibble" },
                    { "unit": 3, "image": "disk.hdv" },
                    { "unit": 4, "kind": "floppy525", "mode": "nibble" }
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

    private static string HighUnitDrivePortConfig(int unitCount)
    {
        string drives = string.Join(
            ",",
            Enumerable.Range(1, unitCount).Select(
                unit => $$"""{"unit":{{unit}},"kind":"ram","backing":"ram","blocks":2}"""));
        return $$"""{"maxUnits":{{unitCount}},"drives":[{{drives}}]}""";
    }

    private static void InvokeSmartPortCommand(
        IMachine machine,
        ICpu cpu,
        byte command,
        byte unit)
    {
        bool extended = (command & SmartPortCommand.ExtendedBit) != 0;
        PlantSmartPortInline(cpu, command, extended);
        byte baseCommand = (byte)(command & ~SmartPortCommand.ExtendedBit);
        switch (baseCommand)
        {
            case SmartPortCommand.Status:
                cpu.Poke8(ParameterList, 3);
                cpu.Poke8(ParameterList + 1, unit);
                cpu.Poke8(ParameterList + 2, unchecked((byte)BlockBuffer));
                cpu.Poke8(ParameterList + 3, (byte)(BlockBuffer >> 8));
                cpu.Poke8(ParameterList + 4, 0);
                cpu.Poke8(ParameterList + 5, 0);
                cpu.Poke8((ushort)(ParameterList + (extended ? 6 : 4)), 0);
                break;
            case SmartPortCommand.Read:
                WriteSmartPortReadWriteList(cpu, unit, extended, block: 0);
                break;
            case SmartPortCommand.Write:
                FillGuest(cpu, BlockBuffer, 512, unit);
                WriteSmartPortReadWriteList(cpu, unit, extended, block: 0);
                break;
            case SmartPortCommand.Format:
            case SmartPortCommand.Init:
                cpu.Poke8(ParameterList, 1);
                cpu.Poke8(ParameterList + 1, unit);
                break;
            case SmartPortCommand.Control:
                cpu.Poke8(ParameterList, 3);
                cpu.Poke8(ParameterList + 1, unit);
                cpu.Poke8((ushort)(ParameterList + (extended ? 6 : 4)), 0);
                break;
        }

        RunPlantedCall(machine);
        Assert.That(
            cpu.Registers.A.GetByte(),
            Is.EqualTo(SmartPortError.Ok),
            $"SmartPort command ${command:X2} failed for unit {unit}.");
    }

    private static void PlantSmartPortInline(ICpu cpu, byte command, bool extended)
    {
        cpu.Poke8(Program, 0x20);
        cpu.Poke8(Program + 1, 0x83);
        cpu.Poke8(Program + 2, 0xC7);
        cpu.Poke8(Program + 3, command);
        cpu.Poke8(Program + 4, unchecked((byte)ParameterList));
        cpu.Poke8(Program + 5, (byte)(ParameterList >> 8));
        if (extended)
        {
            cpu.Poke8(Program + 6, 0);
            cpu.Poke8(Program + 7, 0);
        }
    }

    private static void WriteSmartPortReadWriteList(ICpu cpu, byte unit, bool extended, uint block)
    {
        cpu.Poke8(ParameterList, 3);
        cpu.Poke8(ParameterList + 1, unit);
        cpu.Poke8(ParameterList + 2, unchecked((byte)BlockBuffer));
        cpu.Poke8(ParameterList + 3, (byte)(BlockBuffer >> 8));
        int blockOffset = extended ? 6 : 4;
        int blockBytes = extended ? 4 : 3;
        cpu.Poke8(ParameterList + 4, 0);
        cpu.Poke8(ParameterList + 5, 0);
        for (int index = 0; index < blockBytes; index++)
        {
            cpu.Poke8((ushort)(ParameterList + blockOffset + index), (byte)(block >> (index * 8)));
        }
    }

    private static void RunUntilHalt(IMachine machine, int maxSteps = 4096)
    {
        for (int step = 0; step < maxSteps; step++)
        {
            machine.Step();
            if (machine.Cpu.Halted)
            {
                return;
            }
        }

        Assert.Fail("Machine did not halt within the step budget.");
    }

    private static void WriteCountedBootDsk(string path, byte sectorCount)
    {
        const int tracks = 35;
        const int sectorsPerTrack = 16;
        const int bytesPerSector = 256;
        byte[] image = new byte[tracks * sectorsPerTrack * bytesPerSector];
        byte[] sector0 = new byte[bytesPerSector];
        sector0[0x00] = sectorCount;
        sector0[0x01] = 0xDB;
        byte[] sector1 = new byte[bytesPerSector];
        sector1[0x00] = 0xB1;
        byte[] sector2 = new byte[bytesPerSector];
        sector2[0x00] = 0xB2;
        SyntheticBootSupport.WritePhysicalSector(image, track: 0, sector: 0, sector0);
        SyntheticBootSupport.WritePhysicalSector(image, track: 0, sector: 1, sector1);
        SyntheticBootSupport.WritePhysicalSector(image, track: 0, sector: 2, sector2);
        File.WriteAllBytes(path, image);
    }

    private static byte[] EncodeBootTrack(byte marker0, byte marker1)
    {
        byte[] sectors = new byte[SectorSkew.SectorsPerTrack * GcrEncoder.BytesPerSector];
        SyntheticBootSupport.FillBootSector(sectors.AsSpan(0, GcrEncoder.BytesPerSector), marker0);
        sectors[GcrEncoder.BytesPerSector] = marker1;
        byte[] nibbles = new byte[GcrEncoder.StandardTrackLength];
        GcrEncoder.EncodeTrack(volume: 254, track: 0, sectors, nibbles);
        return nibbles;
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

    private static BootSequenceMonitor AttachDosMonitor(IMachine machine, ILogger logger)
    {
        var monitor = new BootSequenceMonitor(
            logger,
            BootSequenceMonitor.CreateDetector(machine, logger),
            BootSequenceMonitor.CreateStandardProfiles());
        monitor.Attach(machine);
        GuestOsInfo info = monitor.PublishFromDetector();
        Assert.That(info.Id, Is.EqualTo(GuestOsId.Dos33));
        return monitor;
    }

    private static void PlantDosVectors(ICpu cpu)
    {
        PlantJmp(cpu, Dos33VectorPage.WarmStart, Dos33VectorPage.WarmStartTarget);
        PlantJmp(cpu, Dos33VectorPage.ColdStart, Dos33VectorPage.ColdStartTarget);
        PlantJmp(cpu, Dos33VectorPage.FileManager, Dos33VectorPage.FileManagerTarget);
        PlantJmp(cpu, Dos33VectorPage.Rwts, Dos33VectorPage.RwtsTarget);
        PlantJmp(cpu, Dos33VectorPage.Reconnect, Dos33VectorPage.ReconnectTarget);
    }

    private static void PlantJmp(ICpu cpu, ushort address, ushort target)
    {
        cpu.Poke8(address, 0x4C);
        cpu.Poke8((ushort)(address + 1), (byte)target);
        cpu.Poke8((ushort)(address + 2), (byte)(target >> 8));
    }

    private static IMachine RwtsDrivePort()
        => Build(
            null,
            Card(7, """{ "drives": [ { "unit": 1, "kind": "floppy525", "mode": "sector" } ] }"""));

    private static RwtsImageFixture MountRwtsImage(
        IMachine machine,
        DrivePortCard card,
        SectorOrder order,
        bool writeProtected = false)
    {
        Power(machine);
        byte[] sourceBytes = new Dos33ImageBuilder(35, 254).Build().Image.ToArray();
        RamStorageBackend backend;
        SectorImageMedia image;
        DiskGeometry geometry = order == SectorOrder.Dos33
            ? DiskGeometry.Standard525Dos
            : DiskGeometry.Standard525ProDos;
        if (order == SectorOrder.Dos33)
        {
            backend = new RamStorageBackend(sourceBytes, canWrite: !writeProtected);
            image = new SectorImageMedia(backend, geometry, writeProtected: writeProtected);
        }
        else
        {
            backend = new RamStorageBackend(geometry.TotalBytes, canWrite: !writeProtected);
            image = new SectorImageMedia(backend, geometry, writeProtected: writeProtected);
            using var sourceBackend = new RamStorageBackend(sourceBytes);
            var source = new SectorImageMedia(sourceBackend, DiskGeometry.Standard525Dos);
            byte[] sector = new byte[GcrEncoder.BytesPerSector];
            for (int track = 0; track < geometry.TrackCount; track++)
            {
                for (int logical = 0; logical < geometry.SectorsPerTrack; logical++)
                {
                    int physical = SectorSkew.LogicalToPhysical(SectorOrder.Dos33, logical);
                    source.ReadSectorPhysical(track, physical, sector);
                    image.WriteSectorPhysical(track, physical, sector);
                }
            }
        }

        card.MountFloppyProfileUnit(
            1,
            image.As525Media(),
            image.AsBlockMedia(),
            MediaFormats.Apple140K,
            "synthetic://rwts.image");
        return new RwtsImageFixture(backend, image);
    }

    private static DriveSnapshot Snapshot(DrivePortCard card)
    {
        Assert.That(card.TryGetFloppyDriveSnapshotForProfileUnit(1, out _, out DriveSnapshot snapshot), Is.True);
        return snapshot;
    }

    private static void WriteNibbleSector(
        Drive525 drive,
        SectorImageMedia image,
        int track,
        int physical,
        ReadOnlySpan<byte> sector)
    {
        byte[] updated = EncodeTrackReplacingSector(image, track, physical, sector);
        byte[] initial = new byte[updated.Length];
        Assert.That(drive.TryCopyQuarterTrack(track * 4, initial), Is.True);
        WriteCachedNibbles(drive, updated);
        Assert.That(drive.IsTrackDirty, Is.True);
    }

    private static byte[] EncodeTrackReplacingSector(
        SectorImageMedia image,
        int track,
        int physical,
        ReadOnlySpan<byte> sector)
    {
        int sectorLength = GcrEncoder.BytesPerSector;
        byte[] sectors = new byte[SectorSkew.SectorsPerTrack * sectorLength];
        for (int index = 0; index < SectorSkew.SectorsPerTrack; index++)
        {
            image.ReadSectorPhysical(track, index, sectors.AsSpan(index * sectorLength, sectorLength));
        }

        sector.CopyTo(sectors.AsSpan(physical * sectorLength, sectorLength));
        byte[] encoded = new byte[image.As525Media().OptimalTrackLength];
        GcrEncoder.EncodeTrack(image.Volume, track, sectors, encoded);
        return encoded;
    }

    private static void WriteCachedNibbles(Drive525 drive, ReadOnlySpan<byte> nibbles)
    {
        Assert.That(drive.SpinPosition, Is.Zero);
        drive.SetWriteRequest(true);
        foreach (byte value in nibbles)
        {
            Assert.That(drive.WriteData(value, now: null).Stored, Is.True);
        }

        drive.SetWriteRequest(false);
    }

    private static void PlantRwtsCall(
        ICpu cpu,
        byte command,
        int track,
        int sector,
        ushort buffer,
        byte expectedVolume,
        byte partialByteCount = 0)
    {
        PlantRwtsIob(cpu, 0x01, 0x00, 0x01, command);
        cpu.Poke8(RwtsIob + 0x03, expectedVolume);
        cpu.Poke8(RwtsIob + 0x04, (byte)track);
        cpu.Poke8(RwtsIob + 0x05, (byte)sector);
        cpu.Poke8(RwtsIob + 0x08, (byte)buffer);
        cpu.Poke8(RwtsIob + 0x09, (byte)(buffer >> 8));
        cpu.Poke8(RwtsIob + 0x0B, partialByteCount);
        cpu.Registers.Y.SetByte(unchecked((byte)RwtsIob));
        cpu.Registers.A.SetByte((byte)(RwtsIob >> 8));
    }

    private static void PlantJsrCall(ICpu cpu)
    {
        cpu.Poke8(Program, 0x20);
        cpu.Poke8(Program + 1, 0xD9);
        cpu.Poke8(Program + 2, 0x03);
    }

    private static TrapResult InvokeRwts(IMachine machine, ushort target)
    {
        machine.Cpu.Registers.Y.SetByte(unchecked((byte)RwtsIob));
        machine.Cpu.Registers.A.SetByte((byte)(RwtsIob >> 8));
        return machine.GetComponent<ITrapRegistry>()!.TryExecute(target, machine.Cpu, machine.Bus, machine);
    }

    private static void PlantRwts(ICpu cpu, ushort target)
    {
        PlantBytes(cpu, target, RwtsEnterWts);
        WriteRwtsVector(cpu, target);
    }

    private static void WriteRwtsVector(ICpu cpu, ushort target)
    {
        cpu.Write8(0x03D9, 0x4C);
        cpu.Write8(0x03DA, (byte)target);
        cpu.Write8(0x03DB, (byte)(target >> 8));
    }

    private static void PlantBytes(ICpu cpu, ushort address, ReadOnlySpan<byte> bytes)
    {
        for (int index = 0; index < bytes.Length; index++)
        {
            cpu.Poke8((ushort)(address + index), bytes[index]);
        }
    }

    private static void PlantRwtsIob(ICpu cpu, byte tableType, byte deviceType, byte phases, byte command)
    {
        cpu.Poke8(RwtsIob, tableType);
        cpu.Poke8(RwtsIob + 0x01, 0x70);
        cpu.Poke8(RwtsIob + 0x02, 0x01);
        cpu.Poke8(RwtsIob + 0x06, unchecked((byte)RwtsDct));
        cpu.Poke8(RwtsIob + 0x07, (byte)(RwtsDct >> 8));
        cpu.Poke8(RwtsIob + 0x0C, command);
        cpu.Poke8(RwtsDct, deviceType);
        cpu.Poke8(RwtsDct + 1, phases);
    }

    private static IMachine EmptyDrivePort(ILogger? logger = null)
        => Build(
            null,
            logger,
            Card(5, """{ "drives": [ { "unit": 1, "kind": "floppy525", "mode": "nibble" } ] }"""));

    private static void Power(IMachine machine)
    {
        if (machine.State == MachineState.Off)
        {
            machine.PowerOnAsync().GetAwaiter().GetResult();
        }
    }

    private static void PowerOff(IMachine machine)
    {
        if (machine.State != MachineState.Off)
        {
            machine.PowerOffAsync().GetAwaiter().GetResult();
        }
    }

    private static IMachine Build(string? directory, params SlotCardProfile[] cards)
        => Build(directory, logger: null, cards);

    private static IMachine Build(string? directory, ILogger? logger, params SlotCardProfile[] cards)
    {
        MachineBuilder builder = new MachineBuilder()
            .WithCpuFactory(context => new Cpu65C02(context))
            .RegisterCompositeIOHandler()
            .RegisterStandardDeviceFactories(new DeviceFactoryRegistry());

        if (logger is not null)
        {
            builder.RegisterSlotCardFactory(
                "driveport",
                (_, cardConfig) => DrivePortCard.FromProfileConfig(cardConfig, logger));
        }

        return builder.FromProfile(Profile(cards), Resolver(directory)).Build();
    }

    private static IMachine BuildWithBoot(string? directory, BootProfile boot, params SlotCardProfile[] cards)
    {
        MachineProfile profile = Profile(cards);
        profile.Boot = boot;
        return new MachineBuilder()
            .WithCpuFactory(context => new Cpu65C02(context))
            .RegisterCompositeIOHandler()
            .RegisterStandardDeviceFactories(new DeviceFactoryRegistry())
            .FromProfile(profile, Resolver(directory))
            .Build();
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
            .RegisterStandardDeviceFactories(new DeviceFactoryRegistry())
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

    private static string MixedFloppyConfig(int unitCount, bool blockMode)
    {
        var drives = new string[unitCount];
        drives[0] = blockMode
            ? """{ "unit": 1, "kind": "floppy525", "mode": "block", "image": "boot.dsk" }"""
            : """{ "unit": 1, "kind": "floppy525", "mode": "auto" }""";
        for (int profileUnit = 2; profileUnit <= unitCount; profileUnit++)
        {
            drives[profileUnit - 1] = $$"""{ "unit": {{profileUnit}}, "kind": "floppy35" }""";
        }

        return $$"""{ "maxUnits": {{unitCount}}, "drives": [ {{string.Join(", ", drives)}} ] }""";
    }

    private static SlotCardProfile Card(int slot, string configJson)
        => StorageCard(slot, "driveport", configJson);

    private static SlotCardProfile StorageCard(int slot, string type, string configJson)
    {
        using JsonDocument document = JsonDocument.Parse(configJson);
        return new SlotCardProfile
        {
            Slot = slot,
            Type = type,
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

    /// <summary>
    /// Track-0 sector 0 of a synthetic ProDOS boot. It asks <c>$Cn5C</c> for physical sector 2,
    /// copies the slot read window, applies ProDOS's seven branch patches, and reads physical sector 4.
    /// </summary>
    /// <param name="slotPage">The slot page, <c>$C0</c> plus the slot.</param>
    /// <param name="partnerMarker">The first byte expected from physical sector 2.</param>
    /// <returns>The 256-byte boot sector.</returns>
    private static byte[] ProdosNibbleBootSector(byte slotPage, byte partnerMarker)
    {
        byte[] sector = new byte[GcrEncoder.BytesPerSector];
        byte[] program =
        [
            0x01,
            0xC9, 0x03,
            0xB0, 0x0E,
            0xA9, 0x03,
            0x8D, 0x00, 0x08,
            0xE6, 0x3D,
            0xA9, slotPage,
            0x48,
            0xA9, 0x5B,
            0x48,
            0x60,
            0xAD, 0x00, 0x09,
            0xC9, partnerMarker,
            0xD0, 0x50,
            0xA0, 0x63,
            0xB9, 0x00, slotPage,
            0x99, 0x94, 0x09,
            0xC8,
            0xC0, 0xEB,
            0xD0, 0xF5,
            0xA2, 0x06,
            0xBC, 0x70, 0x08,
            0xBD, 0x77, 0x08,
            0x99, 0xF2, 0x09,
            0xCA,
            0x10, 0xF4,
            0xA2, 0x06,
            0xBD, 0x7E, 0x08,
            0x9D, 0x7F, 0x0A,
            0xCA,
            0x10, 0xF7,
            0xA9, 0x00,
            0x85, 0x26,
            0xA9, 0x10,
            0x85, 0x27,
            0xA9, 0x04,
            0x85, 0x3D,
            0xA9, 0x00,
            0x85, 0x41,
            0x85, 0x40,
            0x85, 0x51,
            0xA9, 0xFF,
            0x85, 0x52,
            0xA6, 0x2B,
            0x20, 0xE8, 0x09,
            0xAD, 0x00, 0x10,
            0x8D, 0x41, 0x02,
            0xAD, 0x00, 0x09,
            0x8D, 0x40, 0x02,
            0xDB,
            0x8D, 0x42, 0x02,
            0xDB,
        ];
        program.CopyTo(sector, 0);

        // ProDOS patch table, indexed from the end: offsets then replacement displacements.
        byte[] patches =
        [
            0x08, 0x1E, 0x24, 0x3F, 0x45, 0x47, 0x76,
            0xF4, 0xD7, 0xD1, 0xB6, 0x4B, 0xB4, 0xAC,
            0xA6, 0x2B, 0x18, 0x60, 0x4C, 0xE8, 0x09,
        ];
        patches.CopyTo(sector, 0x70);
        return sector;
    }

    /// <summary>
    /// Writes the boot-block preamble that the relocated reader branches back to.
    /// </summary>
    /// <param name="image">The ProDOS-order image.</param>
    /// <param name="sectorBase">File offset of physical sector 2.</param>
    private static void WriteReadPreamble(byte[] image, int sectorBase)
    {
        image[sectorBase + 0xBB] = 0x60;
        byte[] preamble =
        [
            0x28,
            0x38,
            0xC6, 0x52,
            0xF0, 0xCE,
            0x18,
            0x08,
            0x88,
            0xF0, 0xF5,
            0xBD, 0x8C, 0xC0,
            0x10, 0xFB,
        ];
        preamble.CopyTo(image, sectorBase + 0xE7);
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

    private static void ArmScanEntry(ICpu cpu, byte slotPage)
    {
        cpu.Poke8(0x0000, 0x00);
        cpu.Poke8(0x0001, slotPage);
    }

    private static void RunUntilPc(IMachine machine, ushort address)
    {
        ICpu cpu = machine.Cpu;
        for (int step = 0; step < 4096 && cpu.GetPC() != address; step++)
        {
            machine.Step();
        }

        Assert.That(cpu.GetPC(), Is.EqualTo(address), $"PC ${cpu.GetPC():X4} did not reach ${address:X4}.");
    }

    private sealed class RwtsImageFixture(RamStorageBackend backend, SectorImageMedia image) : IDisposable
    {
        public SectorImageMedia Image { get; } = image;

        public void Dispose() => backend.Dispose();
    }

    private sealed class FailWriteAfterArmBackend(byte[] bytes) : IStorageBackend
    {
        private readonly RamStorageBackend inner = new(bytes);

        public bool FailWrites { get; set; }

        public long Length => inner.Length;

        public bool CanWrite => inner.CanWrite;

        public void Read(long offset, Span<byte> destination) => inner.Read(offset, destination);

        public void Write(long offset, ReadOnlySpan<byte> source)
        {
            if (FailWrites)
            {
                throw new IOException("synthetic sector write-back failure");
            }

            inner.Write(offset, source);
        }

        public void Flush() => inner.Flush();

        public void Dispose() => inner.Dispose();
    }

    private sealed class BusyObservingBackend(byte[] bytes) : IStorageBackend
    {
        private readonly RamStorageBackend inner = new(bytes);

        public Action? OnWrite { get; set; }

        public int WriteCount { get; private set; }

        public long Length => inner.Length;

        public bool CanWrite => inner.CanWrite;

        public void Read(long offset, Span<byte> destination) => inner.Read(offset, destination);

        public void Write(long offset, ReadOnlySpan<byte> source)
        {
            inner.Write(offset, source);
            WriteCount++;
            OnWrite?.Invoke();
        }

        public void Flush() => inner.Flush();

        public void Dispose() => inner.Dispose();
    }

    private sealed class GapTrackMedia : I525Media
    {
        private readonly byte[] track = new byte[GcrEncoder.StandardTrackLength];

        public GapTrackMedia()
        {
            Array.Fill(track, GcrEncoder.GapByte);
        }

        public DiskGeometry Geometry => DiskGeometry.Standard525Dos;

        public int OptimalTrackLength => track.Length;

        public bool IsReadOnly => false;

        public void ReadTrack(int quarterTrack, Span<byte> destination)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(quarterTrack);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(quarterTrack, Geometry.QuarterTrackCount);
            if (destination.Length != track.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(destination), $"Destination must be exactly {track.Length} bytes.");
            }

            track.CopyTo(destination);
        }

        public void WriteTrack(int quarterTrack, ReadOnlySpan<byte> source)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(quarterTrack);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(quarterTrack, Geometry.QuarterTrackCount);
            if (source.Length != track.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(source), $"Source must be exactly {track.Length} bytes.");
            }

            source.CopyTo(track);
        }

        public void Flush()
        {
        }
    }
}