// <copyright file="BlockDeviceRuntimeTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.IO;
using System.Text;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Cpu;
using BadMango.Emulator.Core.Interfaces;
using BadMango.Emulator.Core.Interfaces.Cpu;
using BadMango.Emulator.Core.Interfaces.Debugging;
using BadMango.Emulator.Core.Interfaces.Signaling;
using BadMango.Emulator.Storage.Media;
using BadMango.Unit.Components;

using Moq;
using Serilog;
using Serilog.Core;
using Serilog.Events;

/// <summary>
/// Tests for <see cref="BlockDeviceRuntime"/>.
/// </summary>
[TestFixture]
public sealed class BlockDeviceRuntimeTests
{
    /// <summary>
    /// Verifies force eject drops media even when the probe flush throws.
    /// </summary>
    [Test]
    public void ForceEject_WhenFlushThrows_DropsMediaAndReturnsTrue()
    {
        var runtime = CreateRuntime();
        runtime.AddUnit(CreateDeclaration(unit: 1, removable: true), new FlushThrowingMedia(blockCount: 4), "/tmp/force.hdv");

        Assert.Multiple(() =>
        {
            Assert.That(runtime.Eject(0, EjectKind.Force), Is.True);
            Assert.That(runtime.GetUnit(0).HasMedia, Is.False);
            Assert.That(runtime.GetUnit(0).ImagePath, Is.Null);
        });
    }

    /// <summary>
    /// Verifies force eject still drops media when flush throws disposed or authorization failures.
    /// </summary>
    /// <param name="kind">The flush-failure mode to exercise.</param>
    [TestCase("disposed")]
    [TestCase("unauthorized")]
    public void ForceEject_WhenFlushThrowsRecoverableExceptions_DropsMediaAndReturnsTrue(string kind)
    {
        IBlockMedia media = kind == "disposed"
            ? new DisposeThrowingMedia(4)
            : new UnauthorizedFlushMedia(4);
        var runtime = CreateRuntime();
        runtime.AddUnit(CreateDeclaration(unit: 1, removable: true), media, "/tmp/force.hdv");

        Assert.Multiple(() =>
        {
            Assert.That(runtime.Eject(0, EjectKind.Force), Is.True);
            Assert.That(runtime.GetUnit(0).HasMedia, Is.False);
            Assert.That(runtime.GetUnit(0).ImagePath, Is.Null);
        });
    }

    /// <summary>
    /// Verifies CONTROL $04 succeeds and leaves the unit busy flag cleared.
    /// </summary>
    [Test]
    public void GuestSoftEject_RemovableClearsBusyAndDropsMedia()
    {
        var runtime = CreateRuntime();
        runtime.AddUnit(CreateDeclaration(unit: 1, removable: true), new FakeBlockMedia(blockCount: 4), "/tmp/guest.hdv");

        bool ejectSucceeded = false;
        var media = new CallbackReadMedia(blockCount: 4, onRead: () => ejectSucceeded = runtime.Eject(0, EjectKind.Soft));
        runtime.Mount(0, media, "/tmp/guest.hdv", removable: true);

        var readCpu = new FakeCpu();
        SetProdosCommand(readCpu, command: SmartPortCommand.Read, unitByte: 0x00, bufferAddress: 0x2000, block: 0);
        runtime.HandleProdos(readCpu, CreateBus(), CreateContext());
        Assert.That(ejectSucceeded, Is.False);

        var controlCpu = new FakeCpu();
        const ushort list = 0x3000;
        PrepareSmartPortCall(controlCpu, SmartPortCommand.Control, list);
        WriteControlParameters(controlCpu, list, unit: 1, controlCode: 0x04);
        runtime.HandleSmartPort(controlCpu, CreateBus(), CreateContext());

        Assert.Multiple(() =>
        {
            Assert.That(runtime.GetUnit(0).HasMedia, Is.False);
            Assert.That(runtime.GetUnit(0).ImagePath, Is.Null);
            Assert.That(controlCpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.Ok));
            Assert.That(controlCpu.Registers.P.IsCarrySet(), Is.False);
        });
    }

    /// <summary>
    /// Verifies non-removable units reject every eject kind and guest soft eject.
    /// </summary>
    [Test]
    public void NonRemovable_EjectKindsAndGuestControl_ReturnFalseOrError()
    {
        var runtime = CreateRuntime();
        runtime.AddUnit(CreateDeclaration(unit: 1, removable: false), new FakeBlockMedia(blockCount: 4), "/tmp/fixed.hdv");

        var cpu = new FakeCpu();
        const ushort list = 0x3000;
        PrepareSmartPortCall(cpu, SmartPortCommand.Control, list);
        WriteControlParameters(cpu, list, unit: 1, controlCode: 0x04);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());

        Assert.Multiple(() =>
        {
            Assert.That(runtime.Eject(0, EjectKind.Soft), Is.False);
            Assert.That(runtime.Eject(0, EjectKind.Unmount), Is.False);
            Assert.That(runtime.Eject(0, EjectKind.Force), Is.False);
            Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.BadCommand));
            Assert.That(cpu.Registers.P.IsCarrySet(), Is.True);
            Assert.That(runtime.GetUnit(0).HasMedia, Is.True);
        });
    }

    /// <summary>
    /// Verifies empty bays participate in unit count and sparse flush is safe.
    /// </summary>
    [Test]
    public void SparseUnits_UnitCountAndFlushCoverConfiguredUnits()
    {
        var runtime = CreateRuntime();
        var unitThree = new FlushCountingMedia(blockCount: 4);
        runtime.AddUnit(CreateDeclaration(unit: 1, removable: true), media: null, imagePath: null);
        runtime.AddUnit(CreateDeclaration(unit: 3, removable: false), unitThree, "/tmp/unit3.hdv");

        Assert.Multiple(() =>
        {
            Assert.That(runtime.UnitCount, Is.EqualTo(2));
            Assert.That(runtime.HighestConfiguredUnit, Is.EqualTo(3));
        });

        Assert.DoesNotThrow(() =>
        {
            runtime.Flush(0);
            runtime.Flush(1);
            runtime.Flush(2);
            runtime.Flush(3);
        });
        Assert.That(unitThree.FlushCount, Is.EqualTo(1));

        var card = new SmartPortCard(Generator.Log().Object);
        card.AddUnit(CreateDeclaration(unit: 1, removable: true), media: null, imagePath: null);
        card.AddUnit(CreateDeclaration(unit: 3, removable: false), new FlushCountingMedia(blockCount: 4), "/tmp/unit3.hdv");
        Assert.That(card.DriveCount, Is.EqualTo(3));
    }

    /// <summary>
    /// Verifies public mount/eject/flush/snapshot APIs and disk-switched latch behavior.
    /// </summary>
    [Test]
    public void UnitManagement_MountAndSnapshot_RoundTripsState()
    {
        var runtime = CreateRuntime();
        runtime.AddUnit(CreateDeclaration(unit: 1, removable: true), media: null, imagePath: null);
        var first = new FakeBlockMedia(blockCount: 4);
        var replacement = new FakeBlockMedia(blockCount: 6);

        runtime.Mount(0, first, "/tmp/first.hdv", removable: true);
        BlockUnitSnapshot afterFirstMount = runtime.GetUnit(0);
        runtime.Mount(0, replacement, "/tmp/second.hdv", removable: true);
        BlockUnitSnapshot afterReplace = runtime.GetUnit(0);
        runtime.Flush(0);

        Assert.Multiple(() =>
        {
            Assert.That(runtime.UnitCount, Is.EqualTo(1));
            Assert.That(afterFirstMount.HasMedia, Is.True);
            Assert.That(afterFirstMount.DiskSwitched, Is.False);
            Assert.That(afterFirstMount.Kind, Is.EqualTo(VolumeKind.HardDisk));
            Assert.That(afterFirstMount.BlockCount, Is.EqualTo(4));
            Assert.That(afterFirstMount.ImagePath, Is.EqualTo("/tmp/first.hdv"));
            Assert.That(afterReplace.DiskSwitched, Is.True);
            Assert.That(afterReplace.BlockCount, Is.EqualTo(6));
            Assert.That(afterReplace.ImagePath, Is.EqualTo("/tmp/second.hdv"));
            Assert.That(runtime.GetMedia(0), Is.SameAs(replacement));
        });
    }

    /// <summary>
    /// Verifies host eject behavior while busy, including force-eject semantics.
    /// </summary>
    [Test]
    public void Eject_WhenBusy_RejectsSoftAndAllowsForce()
    {
        var runtime = CreateRuntime();
        runtime.AddUnit(CreateDeclaration(unit: 1, removable: true), media: null, imagePath: null);
        bool? softResult = null;
        bool? unmountResult = null;
        bool? forceResult = null;
        var media = new CallbackReadMedia(
            blockCount: 4,
            onRead: () =>
            {
                softResult = runtime.Eject(0, EjectKind.Soft);
                unmountResult = runtime.Eject(0, EjectKind.Unmount);
                forceResult = runtime.Eject(0, EjectKind.Force);
            });
        runtime.Mount(0, media, "/tmp/busy.hdv", removable: true);

        var cpu = new FakeCpu();
        SetProdosCommand(cpu, command: SmartPortCommand.Read, unitByte: 0x00, bufferAddress: 0x2000, block: 0);
        runtime.HandleProdos(cpu, CreateBus(), CreateContext());
        BlockUnitSnapshot unit = runtime.GetUnit(0);

        Assert.Multiple(() =>
        {
            Assert.That(softResult, Is.False);
            Assert.That(unmountResult, Is.False);
            Assert.That(forceResult, Is.True);
            Assert.That(unit.HasMedia, Is.False);
        });
    }

    /// <summary>
    /// Verifies CONTROL $04 clears busy and returns I/O error when flush fails.
    /// </summary>
    [Test]
    public void HandleSmartPort_ControlSoftEject_FlushFailureReturnsIoErrorAndKeepsMedia()
    {
        var runtime = CreateRuntime();
        runtime.AddUnit(CreateDeclaration(unit: 1, removable: true), new FlushThrowingMedia(blockCount: 4), "/tmp/removable.hdv");
        var cpu = new FakeCpu();
        const ushort list = 0x3000;
        PrepareSmartPortCall(cpu, SmartPortCommand.Control, list);
        WriteControlParameters(cpu, list, unit: 1, controlCode: 0x04);

        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());

        Assert.Multiple(() =>
        {
            AssertFailure(cpu, SmartPortError.IoError);
            Assert.That(runtime.GetUnit(0).HasMedia, Is.True);
        });
    }

    /// <summary>
    /// Verifies ProDOS slot-bit validation when runtime slot number is assigned.
    /// </summary>
    [Test]
    public void HandleProdos_WithAssignedSlot_RejectsOtherSlotNibble()
    {
        var runtime = CreateRuntime();
        runtime.Slot = 7;
        runtime.AddUnit(CreateDeclaration(unit: 1), new FakeBlockMedia(blockCount: 4), "/tmp/unit1.hdv");
        runtime.AddUnit(CreateDeclaration(unit: 2), new FakeBlockMedia(blockCount: 4), "/tmp/unit2.hdv");
        var cpu = new FakeCpu();

        SetProdosCommand(cpu, command: SmartPortCommand.Status, unitByte: 0x60, bufferAddress: 0x0800, block: 0);
        runtime.HandleProdos(cpu, CreateBus(), CreateContext());
        AssertFailure(cpu, SmartPortError.BadUnit);

        SetProdosCommand(cpu, command: SmartPortCommand.Status, unitByte: 0x20, bufferAddress: 0x0800, block: 0);
        runtime.HandleProdos(cpu, CreateBus(), CreateContext());
        AssertFailure(cpu, SmartPortError.BadUnit);

        SetProdosCommand(cpu, command: SmartPortCommand.Status, unitByte: 0x70, bufferAddress: 0x0800, block: 0);
        runtime.HandleProdos(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);

        SetProdosCommand(cpu, command: SmartPortCommand.Status, unitByte: 0xF0, bufferAddress: 0x0800, block: 0);
        runtime.HandleProdos(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
    }

    /// <summary>
    /// Verifies slot-5 ProDOS $20/$A0 unit bytes map to units 3 and 4.
    /// </summary>
    [Test]
    public void HandleProdos_Slot5MirrorMapsUnits3And4()
    {
        var runtime = CreateRuntime();
        runtime.Slot = 5;
        var unitThree = new FakeBlockMedia(blockCount: 4);
        var unitFour = new FakeBlockMedia(blockCount: 4);
        unitThree.SetBlock(0, CreatePattern(0x33));
        unitFour.SetBlock(0, CreatePattern(0x44));
        runtime.AddUnit(CreateDeclaration(unit: 3), unitThree, "/tmp/unit3.po");
        runtime.AddUnit(CreateDeclaration(unit: 4), unitFour, "/tmp/unit4.po");

        var statusThree = new FakeCpu();
        SetProdosCommand(statusThree, SmartPortCommand.Status, 0x20, 0x0800, 0);
        runtime.HandleProdos(statusThree, CreateBus(), CreateContext());
        AssertSuccess(statusThree);
        Assert.Multiple(() =>
        {
            Assert.That(statusThree.Registers.X.GetByte(), Is.EqualTo(4));
            Assert.That(statusThree.Registers.Y.GetByte(), Is.EqualTo(0));
        });

        var readFour = new FakeCpu();
        SetProdosCommand(readFour, SmartPortCommand.Read, 0xA0, 0x0800, 0);
        runtime.HandleProdos(readFour, CreateBus(), CreateContext());
        AssertSuccess(readFour);
        Assert.That(readFour.GetMainSlice(0x0800, 512), Is.EqualTo(CreatePattern(0x44)));

        byte[] writePattern = CreatePattern(0x55);
        var writeThree = new FakeCpu();
        writeThree.SetMainSlice(0x0800, writePattern);
        SetProdosCommand(writeThree, SmartPortCommand.Write, 0x20, 0x0800, 0);
        runtime.HandleProdos(writeThree, CreateBus(), CreateContext());
        AssertSuccess(writeThree);
        Assert.Multiple(() =>
        {
            Assert.That(unitThree.GetBlock(0), Is.EqualTo(writePattern));
            Assert.That(unitFour.GetBlock(0), Is.EqualTo(CreatePattern(0x44)));
        });
    }

    /// <summary>
    /// Verifies a pending unit 3 swaps logical unit 1 with unit 3 until cleared.
    /// </summary>
    [Test]
    public void HandleProdos_PendingUnit3_SwapsLogicalUnit1AndUnit3UntilCleared()
    {
        var runtime = CreateRuntime();
        runtime.Slot = 5;
        var unitOne = new FakeBlockMedia(blockCount: 6);
        var unitTwo = new FakeBlockMedia(blockCount: 5);
        var unitThree = new FakeBlockMedia(blockCount: 4);
        byte[] unitOneBlock = CreatePattern(0x11);
        byte[] unitTwoBlock = CreatePattern(0x22);
        byte[] unitThreeBlock = CreatePattern(0x73);
        unitOne.SetBlock(0, unitOneBlock);
        unitTwo.SetBlock(0, unitTwoBlock);
        unitThree.SetBlock(0, unitThreeBlock);
        runtime.AddUnit(CreateDeclaration(unit: 1), unitOne, "/tmp/unit1.po");
        runtime.AddUnit(CreateDeclaration(unit: 2), unitTwo, "/tmp/unit2.po");
        runtime.AddUnit(CreateDeclaration(unit: 3), unitThree, "/tmp/unit3.po");
        runtime.SetPendingBootUnit(3);

        var cpu = new FakeCpu();
        SetProdosCommand(cpu, SmartPortCommand.Read, 0x50, 0x0800, 0);
        runtime.HandleProdos(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
        Assert.That(cpu.GetMainSlice(0x0800, 512), Is.EqualTo(unitThreeBlock));

        SetProdosCommand(cpu, SmartPortCommand.Read, 0x50, 0x0800, 0);
        runtime.HandleProdos(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
        Assert.That(cpu.GetMainSlice(0x0800, 512), Is.EqualTo(unitThreeBlock));

        SetProdosCommand(cpu, SmartPortCommand.Read, 0xD0, 0x0800, 0);
        runtime.HandleProdos(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
        Assert.That(cpu.GetMainSlice(0x0800, 512), Is.EqualTo(unitTwoBlock));

        SetProdosCommand(cpu, SmartPortCommand.Read, 0x20, 0x0800, 0);
        runtime.HandleProdos(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
        Assert.That(cpu.GetMainSlice(0x0800, 512), Is.EqualTo(unitOneBlock));

        const ushort list = 0x3000;
        PrepareSmartPortCall(cpu, SmartPortCommand.Read, list);
        WriteReadWriteParameters(cpu, list, unit: 1, buffer: 0x2000, block: 0);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
        Assert.That(cpu.GetMainSlice(0x2000, 512), Is.EqualTo(unitThreeBlock));

        PrepareSmartPortCall(cpu, SmartPortCommand.Read, list);
        WriteReadWriteParameters(cpu, list, unit: 3, buffer: 0x2000, block: 0);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
        Assert.That(cpu.GetMainSlice(0x2000, 512), Is.EqualTo(unitOneBlock));

        PrepareSmartPortCall(cpu, SmartPortCommand.Read, list);
        WriteReadWriteParameters(cpu, list, unit: 2, buffer: 0x2000, block: 0);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
        Assert.That(cpu.GetMainSlice(0x2000, 512), Is.EqualTo(unitTwoBlock));

        PrepareSmartPortStatusCall(cpu, SmartPortCommand.Status, parameterListAddress: list, statusCode: 0x00);
        cpu.Write8((ushort)(list + 1), 0);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        Assert.Multiple(() =>
        {
            AssertSuccess(cpu);
            Assert.That(cpu.Read8(0x4000), Is.EqualTo(3));
        });

        PrepareSmartPortStatusCall(cpu, SmartPortCommand.Status, parameterListAddress: list, statusCode: 0x00);
        cpu.Write8((ushort)(list + 1), 1);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        Assert.Multiple(() =>
        {
            AssertSuccess(cpu);
            Assert.That(cpu.Read8(0x4001), Is.EqualTo(4));
            Assert.That(cpu.Read8(0x4002), Is.EqualTo(0));
        });

        PrepareSmartPortStatusCall(cpu, SmartPortCommand.Status, parameterListAddress: list, statusCode: 0x00);
        cpu.Write8((ushort)(list + 1), 3);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        Assert.Multiple(() =>
        {
            AssertSuccess(cpu);
            Assert.That(cpu.Read8(0x4001), Is.EqualTo(6));
            Assert.That(cpu.Read8(0x4002), Is.EqualTo(0));
        });

        runtime.ClearPendingBootUnit();
        SetProdosCommand(cpu, SmartPortCommand.Read, 0x50, 0x0800, 0);
        runtime.HandleProdos(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
        Assert.That(cpu.GetMainSlice(0x0800, 512), Is.EqualTo(unitOneBlock));
    }

    /// <summary>
    /// Verifies the first ProDOS call under an active unit-3 swap follows the unit byte.
    /// </summary>
    [Test]
    public void HandleProdos_PendingUnit3_FirstMirrorReadUsesSwapInsteadOfPendingUnit()
    {
        var runtime = CreateRuntime();
        runtime.Slot = 5;
        var unitOne = new FakeBlockMedia(blockCount: 6);
        var unitThree = new FakeBlockMedia(blockCount: 4);
        byte[] unitOneBlock = CreatePattern(0x11);
        byte[] unitThreeBlock = CreatePattern(0x73);
        unitOne.SetBlock(0, unitOneBlock);
        unitThree.SetBlock(0, unitThreeBlock);
        runtime.AddUnit(CreateDeclaration(unit: 1), unitOne, "/tmp/unit1.po");
        runtime.AddUnit(CreateDeclaration(unit: 3), unitThree, "/tmp/unit3.po");
        runtime.SetPendingBootUnit(3);

        var cpu = new FakeCpu();
        SetProdosCommand(cpu, SmartPortCommand.Read, 0x20, 0x0800, 0);
        runtime.HandleProdos(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
        Assert.That(cpu.GetMainSlice(0x0800, 512), Is.EqualTo(unitOneBlock));

        SetProdosCommand(cpu, SmartPortCommand.Read, 0x50, 0x0800, 0);
        runtime.HandleProdos(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
        Assert.That(cpu.GetMainSlice(0x0800, 512), Is.EqualTo(unitThreeBlock));
    }

    /// <summary>
    /// Verifies a pending unit 5 swaps SmartPort unit 5 with unit 1 and leaves unit 2 and the slot-2 mirror alone.
    /// </summary>
    [Test]
    public void HandleProdos_PendingUnit5_SwapsSmartPortUnitAndLeavesUnit2AndSlotMirror()
    {
        var runtime = CreateRuntime();
        runtime.Slot = 5;
        var unitOne = new FakeBlockMedia(blockCount: 6);
        var unitTwo = new FakeBlockMedia(blockCount: 5);
        var unitThree = new FakeBlockMedia(blockCount: 4);
        var unitFour = new FakeBlockMedia(blockCount: 3);
        var unitFive = new FakeBlockMedia(blockCount: 8);
        byte[] unitOneBlock = CreatePattern(0x11);
        byte[] unitTwoBlock = CreatePattern(0x22);
        byte[] unitThreeBlock = CreatePattern(0x33);
        byte[] unitFourBlock = CreatePattern(0x44);
        byte[] unitFiveBlock = CreatePattern(0x55);
        unitOne.SetBlock(0, unitOneBlock);
        unitTwo.SetBlock(0, unitTwoBlock);
        unitThree.SetBlock(0, unitThreeBlock);
        unitFour.SetBlock(0, unitFourBlock);
        unitFive.SetBlock(0, unitFiveBlock);
        runtime.AddUnit(CreateDeclaration(unit: 1), unitOne, "/tmp/unit1.po");
        runtime.AddUnit(CreateDeclaration(unit: 2), unitTwo, "/tmp/unit2.po");
        runtime.AddUnit(CreateDeclaration(unit: 3), unitThree, "/tmp/unit3.po");
        runtime.AddUnit(CreateDeclaration(unit: 4), unitFour, "/tmp/unit4.po");
        runtime.AddUnit(CreateDeclaration(unit: 5), unitFive, "/tmp/unit5.po");
        runtime.SetPendingBootUnit(5);

        var cpu = new FakeCpu();
        SetProdosCommand(cpu, SmartPortCommand.Read, 0x20, 0x0800, 0);
        runtime.HandleProdos(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
        Assert.That(cpu.GetMainSlice(0x0800, 512), Is.EqualTo(unitThreeBlock));

        SetProdosCommand(cpu, SmartPortCommand.Read, 0xA0, 0x0800, 0);
        runtime.HandleProdos(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
        Assert.That(cpu.GetMainSlice(0x0800, 512), Is.EqualTo(unitFourBlock));

        SetProdosCommand(cpu, SmartPortCommand.Read, 0x50, 0x0800, 0);
        runtime.HandleProdos(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
        Assert.That(cpu.GetMainSlice(0x0800, 512), Is.EqualTo(unitFiveBlock));

        SetProdosCommand(cpu, SmartPortCommand.Read, 0xD0, 0x0800, 0);
        runtime.HandleProdos(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
        Assert.That(cpu.GetMainSlice(0x0800, 512), Is.EqualTo(unitTwoBlock));

        const ushort list = 0x3000;
        PrepareSmartPortCall(cpu, SmartPortCommand.Read, list);
        WriteReadWriteParameters(cpu, list, unit: 1, buffer: 0x2000, block: 0);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
        Assert.That(cpu.GetMainSlice(0x2000, 512), Is.EqualTo(unitFiveBlock));

        PrepareSmartPortCall(cpu, SmartPortCommand.Read, list);
        WriteReadWriteParameters(cpu, list, unit: 5, buffer: 0x2000, block: 0);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
        Assert.That(cpu.GetMainSlice(0x2000, 512), Is.EqualTo(unitOneBlock));

        PrepareSmartPortCall(cpu, SmartPortCommand.Read, list);
        WriteReadWriteParameters(cpu, list, unit: 2, buffer: 0x2000, block: 0);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
        Assert.That(cpu.GetMainSlice(0x2000, 512), Is.EqualTo(unitTwoBlock));

        PrepareSmartPortCall(cpu, SmartPortCommand.ExtendedRead, list, isExtended: true);
        WriteExtendedReadWriteParameters(cpu, list, unit: 5, buffer: 0x2000, block: 0);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
        Assert.That(cpu.GetMainSlice(0x2000, 512), Is.EqualTo(unitOneBlock));

        PrepareSmartPortStatusCall(cpu, SmartPortCommand.Status, parameterListAddress: list, statusCode: 0x00);
        cpu.Write8((ushort)(list + 1), 0);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        Assert.Multiple(() =>
        {
            AssertSuccess(cpu);
            Assert.That(cpu.Read8(0x4000), Is.EqualTo(5));
        });

        PrepareSmartPortStatusCall(cpu, SmartPortCommand.Status, parameterListAddress: list, statusCode: 0x00);
        cpu.Write8((ushort)(list + 1), 1);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        Assert.Multiple(() =>
        {
            AssertSuccess(cpu);
            Assert.That(cpu.Read8(0x4001), Is.EqualTo(8));
            Assert.That(cpu.Read8(0x4002), Is.EqualTo(0));
        });

        PrepareSmartPortStatusCall(cpu, SmartPortCommand.Status, parameterListAddress: list, statusCode: 0x00);
        cpu.Write8((ushort)(list + 1), 5);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        Assert.Multiple(() =>
        {
            AssertSuccess(cpu);
            Assert.That(cpu.Read8(0x4001), Is.EqualTo(6));
            Assert.That(cpu.Read8(0x4002), Is.EqualTo(0));
        });

        PrepareSmartPortStatusCall(cpu, SmartPortCommand.Status, parameterListAddress: list, statusCode: 0x00);
        cpu.Write8((ushort)(list + 1), 2);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        Assert.Multiple(() =>
        {
            AssertSuccess(cpu);
            Assert.That(cpu.Read8(0x4001), Is.EqualTo(5));
            Assert.That(cpu.Read8(0x4002), Is.EqualTo(0));
        });

        runtime.ClearPendingBootUnit();
        SetProdosCommand(cpu, SmartPortCommand.Read, 0x50, 0x0800, 0);
        runtime.HandleProdos(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
        Assert.That(cpu.GetMainSlice(0x0800, 512), Is.EqualTo(unitOneBlock));

        PrepareSmartPortCall(cpu, SmartPortCommand.Read, list);
        WriteReadWriteParameters(cpu, list, unit: 5, buffer: 0x2000, block: 0);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
        Assert.That(cpu.GetMainSlice(0x2000, 512), Is.EqualTo(unitFiveBlock));
    }

    /// <summary>
    /// Verifies a slot-5 card rejects every unit byte that is not its own slot or the slot-2 mirror.
    /// </summary>
    [Test]
    public void HandleProdos_Slot5_RejectsForeignBytesAndDoesNotMapSlot4ToUnits5And6()
    {
        var runtime = CreateRuntime();
        runtime.Slot = 5;
        var unitFive = new FakeBlockMedia(blockCount: 4);
        byte[] unitFiveBlock = CreatePattern(0x55);
        unitFive.SetBlock(0, unitFiveBlock);
        var unitSix = new FakeBlockMedia(blockCount: 4);
        unitSix.SetBlock(0, CreatePattern(0x66));
        runtime.AddUnit(CreateDeclaration(unit: 5), unitFive, "/tmp/unit5.po");
        runtime.AddUnit(CreateDeclaration(unit: 6), unitSix, "/tmp/unit6.po");

        foreach (byte unitByte in new byte[] { 0x40, 0xC0, 0x10, 0x30, 0x60, 0x70, 0x21 })
        {
            var cpu = new FakeCpu();
            cpu.FillMain(0x0800, 512, 0xEE);
            SetProdosCommand(cpu, SmartPortCommand.Read, unitByte, 0x0800, 0);
            runtime.HandleProdos(cpu, CreateBus(), CreateContext());
            AssertFailure(cpu, SmartPortError.BadUnit);
            Assert.That(cpu.GetMainSlice(0x0800, 512), Is.All.EqualTo(0xEE), $"${unitByte:X2}");
        }

        var smartPort = new FakeCpu();
        const ushort list = 0x3000;
        PrepareSmartPortCall(smartPort, SmartPortCommand.Read, list);
        WriteReadWriteParameters(smartPort, list, unit: 5, buffer: 0x2000, block: 0);
        runtime.HandleSmartPort(smartPort, CreateBus(), CreateContext());
        AssertSuccess(smartPort);
        Assert.That(smartPort.GetMainSlice(0x2000, 512), Is.EqualTo(unitFiveBlock));
    }

    /// <summary>
    /// Verifies slots other than 5 still reject the slot-2 mirror bytes.
    /// </summary>
    /// <param name="slot">The card slot under test.</param>
    [TestCase(1)]
    [TestCase(4)]
    [TestCase(6)]
    [TestCase(7)]
    public void HandleProdos_NonSlot5_RejectsSlot2MirrorBytes(int slot)
    {
        var runtime = CreateRuntime();
        runtime.Slot = slot;
        var unitThree = new FakeBlockMedia(blockCount: 4);
        unitThree.SetBlock(0, CreatePattern(0x33));
        runtime.AddUnit(CreateDeclaration(unit: 1), new FakeBlockMedia(blockCount: 4), "/tmp/unit1.po");
        runtime.AddUnit(CreateDeclaration(unit: 3), unitThree, "/tmp/unit3.po");
        runtime.AddUnit(CreateDeclaration(unit: 4), new FakeBlockMedia(blockCount: 4), "/tmp/unit4.po");

        foreach (byte unitByte in new byte[] { 0x20, 0xA0 })
        {
            var cpu = new FakeCpu();
            cpu.FillMain(0x0800, 512, 0xEE);
            SetProdosCommand(cpu, SmartPortCommand.Read, unitByte, 0x0800, 0);
            runtime.HandleProdos(cpu, CreateBus(), CreateContext());
            AssertFailure(cpu, SmartPortError.BadUnit);
            Assert.That(cpu.GetMainSlice(0x0800, 512), Is.All.EqualTo(0xEE), $"slot {slot} ${unitByte:X2}");
        }
    }

    /// <summary>
    /// Verifies a missing slot-5 mirror unit returns NoDevice rather than BadUnit.
    /// </summary>
    [Test]
    public void HandleProdos_Slot5MirrorMissingUnit3_ReturnsNoDevice()
    {
        var runtime = CreateRuntime();
        runtime.Slot = 5;
        runtime.AddUnit(CreateDeclaration(unit: 1), new FakeBlockMedia(blockCount: 4), "/tmp/unit1.po");
        runtime.AddUnit(CreateDeclaration(unit: 2), new FakeBlockMedia(blockCount: 4), "/tmp/unit2.po");
        runtime.AddUnit(CreateDeclaration(unit: 4), new FakeBlockMedia(blockCount: 4), "/tmp/unit4.po");
        var cpu = new FakeCpu();

        SetProdosCommand(cpu, SmartPortCommand.Status, 0x20, 0x0800, 0);
        runtime.HandleProdos(cpu, CreateBus(), CreateContext());
        AssertFailure(cpu, SmartPortError.NoDevice);
    }

    /// <summary>
    /// Verifies an unconfigured slot-5 mirror unit returns NoDevice.
    /// </summary>
    [Test]
    public void HandleProdos_Slot5MirrorUnconfiguredUnitReturnsNoDevice()
    {
        var runtime = CreateRuntime();
        runtime.Slot = 5;
        runtime.AddUnit(CreateDeclaration(unit: 1), new FakeBlockMedia(blockCount: 4), "/tmp/unit1.po");
        runtime.AddUnit(CreateDeclaration(unit: 2), new FakeBlockMedia(blockCount: 4), "/tmp/unit2.po");
        runtime.AddUnit(CreateDeclaration(unit: 3), new FakeBlockMedia(blockCount: 4), "/tmp/unit3.po");
        var cpu = new FakeCpu();

        SetProdosCommand(cpu, SmartPortCommand.Status, 0xA0, 0x0800, 0);
        runtime.HandleProdos(cpu, CreateBus(), CreateContext());
        AssertFailure(cpu, SmartPortError.NoDevice);
    }

    /// <summary>
    /// Verifies ProDOS status/read/write success and primary error paths.
    /// </summary>
    [Test]
    public void HandleProdos_CommandsAndErrors_BehaveAsExpected()
    {
        var cpu = new FakeCpu();
        var runtime = CreateRuntime();
        var media = new FakeBlockMedia(blockCount: 8);
        byte[] readPattern = CreatePattern(0x10);
        media.SetBlock(2, readPattern);
        runtime.AddUnit(CreateDeclaration(unit: 1), media, "/tmp/unit1.po");
        runtime.AddUnit(CreateDeclaration(unit: 2, removable: true), media: null, imagePath: null);

        SetProdosCommand(cpu, command: 0x00, unitByte: 0x70, bufferAddress: 0x0800, block: 0);
        TrapResult statusResult = runtime.HandleProdos(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu, statusResult);
        Assert.Multiple(() =>
        {
            Assert.That(cpu.Registers.X.GetByte(), Is.EqualTo(8));
            Assert.That(cpu.Registers.Y.GetByte(), Is.EqualTo(0));
        });

        SetProdosCommand(cpu, command: 0x01, unitByte: 0x70, bufferAddress: 0x0800, block: 2);
        TrapResult readResult = runtime.HandleProdos(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu, readResult);
        Assert.That(cpu.GetMainSlice(0x0800, 512), Is.EqualTo(readPattern));

        byte[] writePattern = CreatePattern(0x80);
        cpu.SetMainSlice(0x0800, writePattern);
        SetProdosCommand(cpu, command: 0x02, unitByte: 0x70, bufferAddress: 0x0800, block: 3);
        TrapResult writeResult = runtime.HandleProdos(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu, writeResult);
        Assert.That(media.GetBlock(3), Is.EqualTo(writePattern));

        SetProdosCommand(cpu, command: 0x00, unitByte: 0x71, bufferAddress: 0x0800, block: 0);
        runtime.HandleProdos(cpu, CreateBus(), CreateContext());
        AssertFailure(cpu, SmartPortError.BadUnit);

        SetProdosCommand(cpu, command: 0x01, unitByte: 0xF0, bufferAddress: 0x0800, block: 0);
        runtime.HandleProdos(cpu, CreateBus(), CreateContext());
        AssertFailure(cpu, SmartPortError.Offline);

        SetProdosCommand(cpu, command: 0x01, unitByte: 0x70, bufferAddress: 0x0800, block: 8);
        runtime.HandleProdos(cpu, CreateBus(), CreateContext());
        AssertFailure(cpu, SmartPortError.BadBlock);

        var readOnlyRuntime = CreateRuntime();
        readOnlyRuntime.AddUnit(CreateDeclaration(unit: 1), new FakeBlockMedia(blockCount: 4, isReadOnly: true), "/tmp/readonly.po");
        SetProdosCommand(cpu, command: 0x02, unitByte: 0x70, bufferAddress: 0x0800, block: 0);
        readOnlyRuntime.HandleProdos(cpu, CreateBus(), CreateContext());
        AssertFailure(cpu, SmartPortError.WriteProtected);
    }

    /// <summary>
    /// Verifies ProDOS STATUS does not write the guest buffer and only reports X/Y.
    /// </summary>
    [Test]
    public void HandleProdos_Status_DoesNotWriteGuestBuffer()
    {
        var cpu = new FakeCpu();
        var runtime = CreateRuntime();
        var media = new FakeBlockMedia(blockCount: 6);
        runtime.AddUnit(CreateDeclaration(unit: 1), media, "/tmp/unit1.po");

        byte[] expected = CreatePattern(0x55);
        cpu.SetMainSlice(0x0800, expected);

        SetProdosCommand(cpu, command: SmartPortCommand.Status, unitByte: 0x70, bufferAddress: 0x0800, block: 0);
        runtime.HandleProdos(cpu, CreateBus(), CreateContext());

        AssertSuccess(cpu);
        Assert.Multiple(() =>
        {
            Assert.That(cpu.Registers.X.GetByte(), Is.EqualTo(6));
            Assert.That(cpu.Registers.Y.GetByte(), Is.EqualTo(0));
            Assert.That(cpu.GetMainSlice(0x0800, 512), Is.EqualTo(expected));
        });
    }

    /// <summary>
    /// Verifies reads and writes use the currently selected CPU memory bank for $0800 and $D000 paths.
    /// </summary>
    [Test]
    public void HandleProdos_ReadWrite_UsesCpuBanking()
    {
        var scenarios = new[]
        {
            new BankScenario(0x0800, false, false, false, false),
            new BankScenario(0x0800, true, true, false, false),
            new BankScenario(0xD000, false, false, true, true),
        };

        foreach (BankScenario scenario in scenarios)
        {
            var cpu = new FakeCpu
            {
                AuxiliaryReadEnabled = scenario.AuxRead,
                AuxiliaryWriteEnabled = scenario.AuxWrite,
                LanguageCardReadEnabled = scenario.LanguageRead,
                LanguageCardWriteEnabled = scenario.LanguageWrite,
            };
            var runtime = CreateRuntime();
            var media = new FakeBlockMedia(blockCount: 4);
            runtime.AddUnit(CreateDeclaration(unit: 1), media, "/tmp/bank.po");

            byte[] readPattern = CreatePattern(0x22);
            media.SetBlock(0, readPattern);
            cpu.FillMain(scenario.Address, 512, 0x11);
            cpu.FillAux(scenario.Address, 512, 0x33);
            cpu.FillLanguage(scenario.Address, 512, 0x55);

            SetProdosCommand(cpu, 0x01, 0x70, scenario.Address, 0);
            runtime.HandleProdos(cpu, CreateBus(), CreateContext());
            AssertSuccess(cpu);
            AssertBankedWrite(cpu, scenario, readPattern, 0x11, 0x33, 0x55);

            byte[] writePattern = CreatePattern(0x99);
            cpu.FillMain(scenario.Address, 512, 0x12);
            cpu.FillAux(scenario.Address, 512, 0x34);
            cpu.FillLanguage(scenario.Address, 512, 0x56);
            cpu.SetActiveBankSlice(scenario.Address, writePattern);

            SetProdosCommand(cpu, 0x02, 0x70, scenario.Address, 1);
            runtime.HandleProdos(cpu, CreateBus(), CreateContext());
            AssertSuccess(cpu);
            Assert.That(media.GetBlock(1), Is.EqualTo(writePattern));
            AssertBankUnchanged(cpu, scenario, 0x12, 0x34, 0x56);
        }
    }

    /// <summary>
    /// Verifies replacing mounted media triggers a one-shot disk-switched error.
    /// </summary>
    [Test]
    public void HandleProdos_DiskSwitched_FirstCallFailsSecondSucceeds()
    {
        var cpu = new FakeCpu();
        var runtime = CreateRuntime();
        var firstMedia = new FakeBlockMedia(blockCount: 4);
        var replacementMedia = new FakeBlockMedia(blockCount: 4);
        byte[] replacementData = CreatePattern(0x7A);
        replacementMedia.SetBlock(0, replacementData);

        runtime.AddUnit(CreateDeclaration(unit: 1), firstMedia, "/tmp/first.po");
        runtime.AddUnit(CreateDeclaration(unit: 1), replacementMedia, "/tmp/second.po");

        cpu.FillMain(0x0800, 512, 0xC3);
        SetProdosCommand(cpu, 0x01, 0x70, 0x0800, 0);

        runtime.HandleProdos(cpu, CreateBus(), CreateContext());
        AssertFailure(cpu, SmartPortError.DiskSwitched);
        Assert.That(cpu.GetMainSlice(0x0800, 512), Is.All.EqualTo(0xC3));

        runtime.HandleProdos(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
        Assert.That(cpu.GetMainSlice(0x0800, 512), Is.EqualTo(replacementData));
    }

    /// <summary>
    /// Verifies SmartPort inline command parsing rewrites stacked return addresses for standard and extended forms.
    /// </summary>
    [Test]
    public void HandleSmartPort_InlineCall_RewritesStackedReturnAddress()
    {
        var standardCpu = new FakeCpu();
        var standardRuntime = CreateRuntime();
        standardRuntime.AddUnit(CreateDeclaration(unit: 1), new FakeBlockMedia(blockCount: 4), "/tmp/smartport-standard.po");
        PrepareSmartPortStatusCall(standardCpu, command: SmartPortCommand.Status, parameterListAddress: 0x3000, statusCode: 0x00);

        TrapResult standardResult = standardRuntime.HandleSmartPort(standardCpu, CreateBus(), CreateContext());
        AssertSuccess(standardCpu, standardResult);
        Assert.Multiple(() =>
        {
            Assert.That(standardCpu.Read8(0x01FE), Is.EqualTo(0x05));
            Assert.That(standardCpu.Read8(0x01FF), Is.EqualTo(0x20));
            Assert.That(standardCpu.Read8(0x4000), Is.Not.EqualTo(0x00));
        });

        var extendedCpu = new FakeCpu();
        var extendedRuntime = CreateRuntime();
        extendedRuntime.AddUnit(CreateDeclaration(unit: 1), new FakeBlockMedia(blockCount: 4), "/tmp/smartport-extended.po");
        PrepareSmartPortCall(extendedCpu, command: SmartPortCommand.ExtendedStatus, parameterListAddress: 0x3000, isExtended: true);
        WriteExtendedStatusParameters(extendedCpu, list: 0x3000, unit: 1, buffer: 0x4000, statusCode: 0x00);

        TrapResult extendedResult = extendedRuntime.HandleSmartPort(extendedCpu, CreateBus(), CreateContext());
        AssertSuccess(extendedCpu, extendedResult);
        Assert.Multiple(() =>
        {
            Assert.That(extendedResult.Handled, Is.True);
            Assert.That(extendedResult.ReturnMethod, Is.EqualTo(TrapReturnMethod.Rts));
            Assert.That(extendedCpu.Read8(0x01FE), Is.EqualTo(0x07));
            Assert.That(extendedCpu.Read8(0x01FF), Is.EqualTo(0x20));
            Assert.That(extendedCpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.Ok));
        });

        var characterCpu = new FakeCpu();
        var characterRuntime = CreateRuntime();
        characterRuntime.AddUnit(CreateDeclaration(unit: 1), new FakeBlockMedia(blockCount: 4), "/tmp/smartport-character.po");
        PrepareSmartPortCall(characterCpu, command: SmartPortCommand.ExtendedOpen, parameterListAddress: 0x3000, isExtended: true);

        TrapResult characterResult = characterRuntime.HandleSmartPort(characterCpu, CreateBus(), CreateContext());
        Assert.Multiple(() =>
        {
            Assert.That(characterResult.Handled, Is.True);
            Assert.That(characterResult.ReturnMethod, Is.EqualTo(TrapReturnMethod.Rts));
            Assert.That(characterCpu.Registers.A.GetByte(), Is.EqualTo(SmartPortError.BadCommand));
            Assert.That(characterCpu.Registers.P.IsCarrySet(), Is.True);
            Assert.That(characterCpu.Read8(0x01FE), Is.EqualTo(0x07));
            Assert.That(characterCpu.Read8(0x01FF), Is.EqualTo(0x20));
        });
    }

    /// <summary>
    /// Verifies timing is deterministic for instant and approximate modes and observed cycles include RTS.
    /// </summary>
    [Test]
    public void HandleSmartPort_Timing_DeterministicWithRtsOverhead()
    {
        var instant = new BlockTimingOptions(
            mode: BlockTimingMode.Instant,
            statusCycles: 11,
            readCycles: 21,
            writeCycles: 31,
            formatCycles: 41,
            controlCycles: 51,
            initCycles: 61,
            cyclesPerBlock: 7);
        var approximate = new BlockTimingOptions(
            mode: BlockTimingMode.Approximate,
            statusCycles: 11,
            readCycles: 21,
            writeCycles: 31,
            formatCycles: 41,
            controlCycles: 51,
            initCycles: 61,
            cyclesPerBlock: 7);

        ulong instantFirst = RunSmartPortReadAndGetObservedCycles(instant);
        ulong instantSecond = RunSmartPortReadAndGetObservedCycles(instant);
        ulong approximateFirst = RunSmartPortReadAndGetObservedCycles(approximate);
        ulong approximateSecond = RunSmartPortReadAndGetObservedCycles(approximate);

        Assert.Multiple(() =>
        {
            Assert.That(instantFirst, Is.EqualTo(27));
            Assert.That(instantSecond, Is.EqualTo(instantFirst));
            Assert.That(approximateFirst, Is.EqualTo(34));
            Assert.That(approximateSecond, Is.EqualTo(approximateFirst));
        });
    }

    /// <summary>
    /// Verifies approximate FORMAT timing charges one per-command block increment.
    /// </summary>
    [Test]
    public void HandleSmartPort_FormatTiming_ApproximateChargesOncePerCommand()
    {
        var timing = new BlockTimingOptions(mode: BlockTimingMode.Approximate, formatCycles: 41, cyclesPerBlock: 7);
        var cpu = new FakeCpu();
        var runtime = CreateRuntime(timing);
        runtime.AddUnit(CreateDeclaration(unit: 1), new FakeBlockMedia(blockCount: 12), "/tmp/format-timing.po");

        PrepareSmartPortCall(cpu, command: SmartPortCommand.Format, parameterListAddress: 0x3000);
        cpu.Write8(0x3000, 1);
        cpu.Write8(0x3001, 1);

        TrapResult result = runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu, result);
        Assert.That(result.CyclesConsumed.Value + 6, Is.EqualTo(54));
    }

    /// <summary>
    /// Verifies STATUS code $03 returns hard-disk DIB values for this runtime slice.
    /// </summary>
    [Test]
    public void HandleSmartPort_StatusCode03_ReturnsHardDiskDib()
    {
        var cpu = new FakeCpu();
        var runtime = CreateRuntime();
        runtime.AddUnit(CreateDeclaration(unit: 1, kind: VolumeKind.HardDisk), new FakeBlockMedia(blockCount: 32), "/tmp/hd.po");

        PrepareSmartPortCall(cpu, command: 0x00, parameterListAddress: 0x3000);
        cpu.Write8(0x3000, 3);
        cpu.Write8(0x3001, 1);
        cpu.Write8(0x3002, 0x00);
        cpu.Write8(0x3003, 0x40);
        cpu.Write8(0x3004, 0x03);

        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());

        AssertSuccess(cpu);
        Assert.Multiple(() =>
        {
            Assert.That(cpu.Read8(0x4015), Is.EqualTo(0x02));
            Assert.That(cpu.Read8(0x4016), Is.EqualTo(0xE0));
            Assert.That(cpu.Read8(0x4004), Is.EqualTo(9));
            Assert.That(ReadAscii(cpu, 0x4005, 9), Is.EqualTo("SMARTPORT"));
        });
    }

    /// <summary>
    /// Verifies hard-disk fallback DIB identity can be supplied by the hosting card.
    /// </summary>
    [Test]
    public void HandleSmartPort_StatusCode03_CustomHardDiskIdentity_ReturnsCustomDib()
    {
        var cpu = new FakeCpu();
        var runtime = new BlockDeviceRuntime(
            new BlockTimingOptions(),
            new HardDiskDibIdentity(0x07, "SCSI"),
            Generator.Log().Object);
        runtime.AddUnit(CreateDeclaration(unit: 1, kind: VolumeKind.HardDisk), new FakeBlockMedia(blockCount: 32), "/tmp/scsi.po");

        PrepareSmartPortCall(cpu, command: 0x00, parameterListAddress: 0x3000);
        cpu.Write8(0x3000, 3);
        cpu.Write8(0x3001, 1);
        cpu.Write8(0x3002, 0x00);
        cpu.Write8(0x3003, 0x40);
        cpu.Write8(0x3004, 0x03);

        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());

        AssertSuccess(cpu);
        Assert.Multiple(() =>
        {
            Assert.That(cpu.Read8(0x4015), Is.EqualTo(0x07));
            Assert.That(cpu.Read8(0x4016), Is.EqualTo(0xE0));
            Assert.That(cpu.Read8(0x4004), Is.EqualTo(4));
            Assert.That(ReadAscii(cpu, 0x4005, 4), Is.EqualTo("SCSI"));
        });
    }

    /// <summary>
    /// Verifies a hard-disk DIB identity longer than the 16-byte field is rejected.
    /// </summary>
    [Test]
    public void Constructor_HardDiskIdentityLongerThanDibField_ThrowsArgumentException()
    {
        var ex = Assert.Throws<ArgumentException>(() =>
            new BlockDeviceRuntime(
                new BlockTimingOptions(),
                new HardDiskDibIdentity(0x07, new string('A', 17)),
                Generator.Log().Object));

        Assert.That(ex!.ParamName, Is.EqualTo("hardDiskIdentity"));
        Assert.That(ex.Message, Does.Contain("16"));
    }

    /// <summary>
    /// Verifies a hard-disk DIB identity that is not printable ASCII is rejected.
    /// </summary>
    /// <param name="id">The rejected identity string.</param>
    [TestCase("SCSI\u00A9")]
    [TestCase("SCSI\n")]
    [TestCase("\u007FSCSI")]
    public void Constructor_HardDiskIdentityNotPrintableAscii_ThrowsArgumentException(string id)
    {
        var ex = Assert.Throws<ArgumentException>(() =>
            new BlockDeviceRuntime(
                new BlockTimingOptions(),
                new HardDiskDibIdentity(0x07, id),
                Generator.Log().Object));

        Assert.That(ex!.ParamName, Is.EqualTo("hardDiskIdentity"));
        Assert.That(ex.Message, Does.Contain("ASCII"));
    }

    /// <summary>
    /// Verifies STATUS $03 writes SCSI and SmartPort DIB bytes whose length matches the ID field.
    /// </summary>
    [Test]
    public void HandleSmartPort_StatusCode03_ScsiAndSmartPortIdentities_WriteMatchingDibBytes()
    {
        AssertStatus03Dib(identity: null, expectedType: 0x02, expectedId: "SMARTPORT");
        AssertStatus03Dib(new HardDiskDibIdentity(0x07, "SCSI"), expectedType: 0x07, expectedId: "SCSI");
        AssertStatus03Dib(new HardDiskDibIdentity(0x07, "0123456789ABCDEF"), expectedType: 0x07, expectedId: "0123456789ABCDEF");
    }

    /// <summary>
    /// Verifies STATUS code $03 returns DIB data for an empty removable unit.
    /// </summary>
    [Test]
    public void HandleSmartPort_StatusCode03_EmptyRemovableUnit_ReturnsDib()
    {
        var cpu = new FakeCpu();
        var runtime = CreateRuntime();
        runtime.AddUnit(CreateDeclaration(unit: 1, kind: VolumeKind.Floppy35, removable: true), media: null, imagePath: null);

        PrepareSmartPortStatusCall(cpu, command: SmartPortCommand.Status, parameterListAddress: 0x3000, statusCode: 0x03);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());

        AssertSuccess(cpu);
        Assert.Multiple(() =>
        {
            Assert.That(cpu.Read8(0x4000), Is.EqualTo(0xE8));
            Assert.That(cpu.Read8(0x4001), Is.EqualTo(0x00));
            Assert.That(cpu.Read8(0x4002), Is.EqualTo(0x00));
            Assert.That(cpu.Read8(0x4003), Is.EqualTo(0x00));
            Assert.That(cpu.Read8(0x4015), Is.EqualTo(0x01));
            Assert.That(cpu.Read8(0x4016), Is.EqualTo(0xC0));
            Assert.That(ReadAscii(cpu, 0x4005, 7), Is.EqualTo("UNIDISK"));
        });
    }

    /// <summary>
    /// Verifies unsupported extended character-device commands return bad command.
    /// </summary>
    /// <param name="command">The extended command byte to test.</param>
    [TestCase(SmartPortCommand.ExtendedOpen)]
    [TestCase(SmartPortCommand.ExtendedClose)]
    [TestCase(SmartPortCommand.ExtendedReadCharacter)]
    [TestCase(SmartPortCommand.ExtendedWriteCharacter)]
    public void HandleSmartPort_ExtendedCommands_ReturnBadCommand(byte command)
    {
        var cpu = new FakeCpu();
        var runtime = CreateRuntime();
        runtime.AddUnit(CreateDeclaration(unit: 1), new FakeBlockMedia(blockCount: 4), "/tmp/extended.po");

        PrepareSmartPortCall(cpu, command, parameterListAddress: 0x3000, isExtended: true);

        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());

        Assert.Multiple(() =>
        {
            AssertFailure(cpu, SmartPortError.BadCommand);
            Assert.That(ReadStackedReturn(cpu, 0xFD), Is.EqualTo(0x2007));
        });
    }

    /// <summary>
    /// Verifies unsupported extended/unknown commands charge status cycles.
    /// </summary>
    [Test]
    public void HandleSmartPort_UnsupportedCommands_ChargeStatusCycles()
    {
        var timing = new BlockTimingOptions(mode: BlockTimingMode.Instant, statusCycles: 11, readCycles: 21);
        var cpu = new FakeCpu();
        var runtime = CreateRuntime(timing);
        runtime.AddUnit(CreateDeclaration(unit: 1), new FakeBlockMedia(blockCount: 4), "/tmp/status-cycles.po");

        PrepareSmartPortCall(cpu, command: SmartPortCommand.ExtendedOpen, parameterListAddress: 0x3000, isExtended: true);
        TrapResult result = runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());

        AssertFailure(cpu, SmartPortError.BadCommand);
        Assert.That(result.CyclesConsumed.Value + 6, Is.EqualTo(17));
    }

    /// <summary>
    /// Verifies extended READ and WRITE decode the long pointer and 32-bit block fields.
    /// </summary>
    [Test]
    public void HandleSmartPort_ExtendedReadWrite_DecodeExtendedOffsets()
    {
        const ushort list = 0x3000;
        const ushort buffer = 0x5000;
        var cpu = new FakeCpu();
        var runtime = CreateRuntime();
        var media = new FakeBlockMedia(blockCount: 6);
        byte[] readPattern = CreatePattern(0x27);
        media.SetBlock(2, readPattern);
        runtime.AddUnit(CreateDeclaration(unit: 1), media, "/tmp/extended-offsets.po");

        PrepareSmartPortCall(cpu, SmartPortCommand.ExtendedRead, list, isExtended: true);
        WriteExtendedReadWriteParameters(cpu, list, unit: 1, buffer, block: 2);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
        Assert.That(cpu.GetMainSlice(buffer, 512), Is.EqualTo(readPattern));

        byte[] writePattern = CreatePattern(0x90);
        cpu.SetMainSlice(buffer, writePattern);
        PrepareSmartPortCall(cpu, SmartPortCommand.ExtendedWrite, list, isExtended: true);
        WriteExtendedReadWriteParameters(cpu, list, unit: 1, buffer, block: 1);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
        Assert.That(media.GetBlock(1), Is.EqualTo(writePattern));
    }

    /// <summary>
    /// Verifies byte-for-byte extended parameter vectors for commands $40-$45 decode expected offsets.
    /// </summary>
    [Test]
    public void HandleSmartPort_ExtendedParameterVectors_DecodeExpectedOffsets()
    {
        const ushort list = 0x3000;
        var cpu = new FakeCpu();
        var runtime = CreateRuntime();
        var media = new FakeBlockMedia(blockCount: 6);
        media.SetBlock(3, CreatePattern(0x33));
        runtime.AddUnit(CreateDeclaration(unit: 1, removable: true), media, "/tmp/extended-vectors.po");

        PrepareSmartPortCall(cpu, SmartPortCommand.ExtendedStatus, list, isExtended: true);
        WriteExtendedStatusParameters(cpu, list, unit: 1, buffer: 0x4400, statusCode: 0x03);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
        Assert.That(cpu.Read8(0x4405), Is.EqualTo(9));

        PrepareSmartPortCall(cpu, SmartPortCommand.ExtendedRead, list, isExtended: true);
        WriteExtendedReadWriteParameters(cpu, list, unit: 1, buffer: 0x4500, block: 3);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
        Assert.That(cpu.Read8(0x4500), Is.EqualTo(0x33));

        cpu.SetMainSlice(0x4600, CreatePattern(0x88));
        PrepareSmartPortCall(cpu, SmartPortCommand.ExtendedWrite, list, isExtended: true);
        WriteExtendedReadWriteParameters(cpu, list, unit: 1, buffer: 0x4600, block: 4);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
        Assert.That(media.GetBlock(4), Is.EqualTo(CreatePattern(0x88)));

        PrepareSmartPortCall(cpu, SmartPortCommand.ExtendedFormat, list, isExtended: true);
        WriteCountedUnit(cpu, list, count: 1, unit: 1);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
        Assert.That(media.GetBlock(3), Is.All.EqualTo(0x00));

        PrepareSmartPortCall(cpu, SmartPortCommand.ExtendedControl, list, isExtended: true);
        WriteExtendedControlParameters(cpu, list, unit: 1, controlCode: 0x01);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertFailure(cpu, SmartPortError.BadCommand);

        PrepareSmartPortCall(cpu, SmartPortCommand.ExtendedInit, list, isExtended: true);
        WriteCountedUnit(cpu, list, count: 1, unit: 1);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
    }

    /// <summary>
    /// Verifies extended block numbers are 32-bit and requests at or above 65,535 return bad block without truncation.
    /// </summary>
    [Test]
    public void HandleSmartPort_ExtendedRead_BlockCapAndNoTruncation()
    {
        const ushort list = 0x3000;
        const ushort buffer = 0x5000;
        var cpu = new FakeCpu();
        var runtime = CreateRuntime();
        var media = new SparsePatternMedia(blockCount: 65535);
        byte[] lastBlockPattern = CreatePattern(0x42);
        media.SetBlock(65534, lastBlockPattern);
        runtime.AddUnit(CreateDeclaration(unit: 1), media, "/tmp/extended-cap.po");

        PrepareSmartPortCall(cpu, SmartPortCommand.ExtendedRead, list, isExtended: true);
        WriteExtendedReadWriteParameters(cpu, list, unit: 1, buffer, block: 65534u);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
        Assert.That(cpu.GetMainSlice(buffer, 512), Is.EqualTo(lastBlockPattern));

        foreach (uint badBlock in new uint[] { 65535u, 0x00010000u, 0xFFFFFFFFu, 0x00010002u })
        {
            byte[] sentinel = CreatePattern(0xD1);
            cpu.SetMainSlice(buffer, sentinel);
            PrepareSmartPortCall(cpu, SmartPortCommand.ExtendedRead, list, isExtended: true);
            WriteExtendedReadWriteParameters(cpu, list, unit: 1, buffer, badBlock);
            runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
            AssertFailure(cpu, SmartPortError.BadBlock);
            Assert.That(cpu.GetMainSlice(buffer, 512), Is.EqualTo(sentinel));
        }
    }

    /// <summary>
    /// Verifies non-zero extended pointer bank/top bytes return unsupported address.
    /// </summary>
    [Test]
    public void HandleSmartPort_ExtendedPointersOutsideBankZero_ReturnUnsupportedAddress()
    {
        const ushort list = 0x3000;
        const ushort buffer = 0x5000;
        var cpu = new FakeCpu();
        var runtime = CreateRuntime();
        runtime.AddUnit(CreateDeclaration(unit: 1), new FakeBlockMedia(blockCount: 8), "/tmp/extended-pointers.po");

        cpu.FillMain(buffer, 8, 0xA7);
        PrepareSmartPortCall(cpu, SmartPortCommand.ExtendedRead, list, isExtended: true);
        WriteExtendedReadWriteParameters(cpu, list, unit: 1, buffer, block: 0);
        cpu.Write8((ushort)(list + 4), 0x01);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertFailure(cpu, SmartPortError.UnsupportedAddress);
        Assert.That(cpu.GetMainSlice(buffer, 8), Is.All.EqualTo(0xA7));

        cpu.FillMain(buffer, 8, 0xB8);
        PrepareSmartPortCall(cpu, SmartPortCommand.ExtendedRead, list, isExtended: true);
        WriteExtendedReadWriteParameters(cpu, list, unit: 1, buffer, block: 0);
        cpu.Write8((ushort)(list + 5), 0x01);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertFailure(cpu, SmartPortError.UnsupportedAddress);
        Assert.That(cpu.GetMainSlice(buffer, 8), Is.All.EqualTo(0xB8));

        cpu.FillMain(buffer, 8, 0xC9);
        PrepareSmartPortCall(cpu, SmartPortCommand.ExtendedStatus, list, isExtended: true);
        WriteExtendedStatusParameters(cpu, list, unit: 1, buffer, statusCode: 0x00);
        cpu.Write8((ushort)(list + 4), 0x01);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertFailure(cpu, SmartPortError.UnsupportedAddress);
        Assert.That(cpu.GetMainSlice(buffer, 8), Is.All.EqualTo(0xC9));

        PrepareSmartPortCall(cpu, SmartPortCommand.ExtendedStatus, list, isExtended: true);
        cpu.Write8(0x2003, SmartPortCommand.ExtendedStatus);
        cpu.Write8(0x2004, (byte)(list & 0xFF));
        cpu.Write8(0x2005, (byte)(list >> 8));
        cpu.Write8(0x2006, 0x01);
        cpu.Write8(0x2007, 0x00);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        Assert.Multiple(() =>
        {
            AssertFailure(cpu, SmartPortError.UnsupportedAddress);
            Assert.That(ReadStackedReturn(cpu, 0xFD), Is.EqualTo(0x2007));
        });
    }

    /// <summary>
    /// Verifies extended STATUS code $00 and $03 write the IIgs extended layouts.
    /// </summary>
    [Test]
    public void HandleSmartPort_ExtendedStatus_WritesExtendedLayouts()
    {
        const ushort list = 0x3000;
        const ushort buffer = 0x5000;
        var cpu = new FakeCpu();
        var runtime = CreateRuntime();
        runtime.AddUnit(CreateDeclaration(unit: 1, kind: VolumeKind.HardDisk), new FakeBlockMedia(blockCount: 0x0210), "/tmp/extended-status.po");
        runtime.AddUnit(CreateDeclaration(unit: 2, kind: VolumeKind.HardDisk, removable: true), media: null, imagePath: null);

        cpu.FillMain(buffer, 8, 0xEE);
        PrepareSmartPortCall(cpu, SmartPortCommand.ExtendedStatus, list, isExtended: true);
        WriteExtendedStatusParameters(cpu, list, unit: 1, buffer, statusCode: 0x00);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
        Assert.Multiple(() =>
        {
            Assert.That(cpu.Read8(buffer), Is.EqualTo(0xF8));
            Assert.That(cpu.Read8((ushort)(buffer + 1)), Is.EqualTo(0x10));
            Assert.That(cpu.Read8((ushort)(buffer + 2)), Is.EqualTo(0x02));
            Assert.That(cpu.Read8((ushort)(buffer + 3)), Is.EqualTo(0x00));
            Assert.That(cpu.Read8((ushort)(buffer + 4)), Is.EqualTo(0x00));
            Assert.That(cpu.Read8((ushort)(buffer + 5)), Is.EqualTo(0xEE));
        });

        PrepareSmartPortCall(cpu, SmartPortCommand.ExtendedStatus, list, isExtended: true);
        WriteExtendedStatusParameters(cpu, list, unit: 2, buffer, statusCode: 0x03);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
        Assert.Multiple(() =>
        {
            Assert.That(cpu.Read8((ushort)(buffer + 5)), Is.EqualTo(9));
            Assert.That(ReadAscii(cpu, (ushort)(buffer + 6), 9), Is.EqualTo("SMARTPORT"));
            Assert.That(cpu.Read8((ushort)(buffer + 22)), Is.EqualTo(0x02));
            Assert.That(cpu.Read8((ushort)(buffer + 23)), Is.EqualTo(0xC0));
            Assert.That(cpu.Read8((ushort)(buffer + 24)), Is.EqualTo(0x00));
            Assert.That(cpu.Read8((ushort)(buffer + 25)), Is.EqualTo(0x01));
        });

        PrepareSmartPortStatusCall(cpu, SmartPortCommand.Status, parameterListAddress: list, statusCode: 0x03);
        cpu.Write8((ushort)(list + 1), 2);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
        Assert.That(cpu.Read8(0x4016), Is.EqualTo(0xC0));
    }

    /// <summary>
    /// Verifies extended count mismatches return bad parameter count.
    /// </summary>
    /// <param name="command">The extended command.</param>
    /// <param name="count">The incorrect parameter count to write.</param>
    [TestCase(SmartPortCommand.ExtendedStatus, 2)]
    [TestCase(SmartPortCommand.ExtendedRead, 2)]
    [TestCase(SmartPortCommand.ExtendedWrite, 2)]
    [TestCase(SmartPortCommand.ExtendedFormat, 2)]
    [TestCase(SmartPortCommand.ExtendedControl, 2)]
    [TestCase(SmartPortCommand.ExtendedInit, 2)]
    public void HandleSmartPort_ExtendedBadParamCount_ReturnsBadParamCount(byte command, byte count)
    {
        const ushort list = 0x3000;
        var cpu = new FakeCpu();
        var runtime = CreateRuntime();
        runtime.AddUnit(CreateDeclaration(unit: 1, removable: true), new FakeBlockMedia(blockCount: 4), "/tmp/extended-badpcnt.po");

        PrepareSmartPortCall(cpu, command, list, isExtended: true);
        cpu.Write8(list, count);
        cpu.Write8((ushort)(list + 1), 1);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());

        Assert.Multiple(() =>
        {
            AssertFailure(cpu, SmartPortError.BadParamCount);
            Assert.That(ReadStackedReturn(cpu, 0xFD), Is.EqualTo(0x2007));
        });
    }

    /// <summary>
    /// Verifies extended READ debug logging includes a 32-bit block and emits nothing when debug is disabled.
    /// </summary>
    [Test]
    public void HandleSmartPort_ExtendedRead_DebugLoggingUses32BitBlock()
    {
        const ushort list = 0x3000;
        var enabledSink = new LogCaptureSink();
        using Logger enabledLogger = new LoggerConfiguration().MinimumLevel.Debug().WriteTo.Sink(enabledSink).CreateLogger();
        var enabledRuntime = new BlockDeviceRuntime(new BlockTimingOptions(), enabledLogger);
        var enabledCpu = new FakeCpu();
        enabledRuntime.AddUnit(CreateDeclaration(unit: 1), new FakeBlockMedia(blockCount: 4), "/tmp/log-enabled.po");
        PrepareSmartPortCall(enabledCpu, SmartPortCommand.ExtendedRead, list, isExtended: true);
        WriteExtendedReadWriteParameters(enabledCpu, list, unit: 1, buffer: 0x5000, block: 0x01020304);
        enabledRuntime.HandleSmartPort(enabledCpu, CreateBus(), CreateContext());

        var disabledSink = new LogCaptureSink();
        using Logger disabledLogger = new LoggerConfiguration().MinimumLevel.Information().WriteTo.Sink(disabledSink).CreateLogger();
        var disabledRuntime = new BlockDeviceRuntime(new BlockTimingOptions(), disabledLogger);
        var disabledCpu = new FakeCpu();
        disabledRuntime.AddUnit(CreateDeclaration(unit: 1), new FakeBlockMedia(blockCount: 4), "/tmp/log-disabled.po");
        PrepareSmartPortCall(disabledCpu, SmartPortCommand.ExtendedRead, list, isExtended: true);
        WriteExtendedReadWriteParameters(disabledCpu, list, unit: 1, buffer: 0x5000, block: 0x01020304);
        disabledRuntime.HandleSmartPort(disabledCpu, CreateBus(), CreateContext());

        Assert.Multiple(() =>
        {
            Assert.That(enabledSink.DebugMessages.Any(message => message.Contains("block 16909060", StringComparison.Ordinal)), Is.True);
            Assert.That(disabledSink.DebugMessages, Is.Empty);
        });
    }

    /// <summary>
    /// Verifies a rejected extended parameter-list pointer is logged without reading the list or zero page.
    /// </summary>
    [Test]
    public void HandleSmartPort_RejectedExtendedPointer_DoesNotReadGuestParameterList()
    {
        const ushort list = 0x3000;
        const ushort inlineBase = 0x2003;
        var sink = new LogCaptureSink();
        using Logger logger = new LoggerConfiguration().MinimumLevel.Debug().WriteTo.Sink(sink).CreateLogger();
        var runtime = new BlockDeviceRuntime(new BlockTimingOptions(), logger);
        var cpu = new FakeCpu();
        runtime.AddUnit(CreateDeclaration(unit: 1), new FakeBlockMedia(blockCount: 4), "/tmp/rejected-pointer.po");
        cpu.FillMain(0x0000, 16, 0xEE);
        cpu.FillMain(list, 16, 0xAB);

        AssertRejectedPointerReadsNothing(cpu, runtime, sink, list, inlineBase, bank: 0x01, top: 0x00);
        AssertRejectedPointerReadsNothing(cpu, runtime, sink, list, inlineBase, bank: 0x00, top: 0x5A);

        Assert.That(
            sink.DebugMessages.Any(message => message.Contains("rejected an extended parameter-list pointer", StringComparison.Ordinal)),
            Is.True);
    }

    /// <summary>
    /// Block-mode Floppy525 is removable, accepts a listed size, and rejects a size that is not on the list.
    /// </summary>
    [Test]
    public void AddUnit_Floppy525_UsesTheCompatibilityList()
    {
        var runtime = CreateRuntime();
        Assert.DoesNotThrow(() => runtime.AddUnit(
            CreateDeclaration(unit: 1, kind: VolumeKind.Floppy525, removable: true),
            new FakeBlockMedia(blockCount: 280),
            "/tmp/floppy525.do"));
        Assert.That(
            () => runtime.AddUnit(
                CreateDeclaration(unit: 2, kind: VolumeKind.Floppy525, removable: true),
                new FakeBlockMedia(blockCount: 1600),
                "/tmp/too-big.po"),
            Throws.TypeOf<ArgumentException>().With.Message.Contains("floppy525").And.Message.Contains("1600").And.Message.Contains("280"));
        Assert.That(
            () => runtime.AddUnit(CreateDeclaration(unit: 3, kind: VolumeKind.Floppy525), media: null, imagePath: null),
            Throws.TypeOf<ArgumentException>().With.Message.Contains("must be removable"));
    }

    /// <summary>
    /// Verifies read path does not map InvalidOperationException to write-protected.
    /// </summary>
    [Test]
    public void HandleProdos_ReadBlockInvalidOperation_Propagates()
    {
        var cpu = new FakeCpu();
        var runtime = CreateRuntime();
        runtime.AddUnit(CreateDeclaration(unit: 1), new ThrowingReadMedia(blockCount: 4, exception: new InvalidOperationException("read fault")), "/tmp/throwing-read.po");

        SetProdosCommand(cpu, command: SmartPortCommand.Read, unitByte: 0x70, bufferAddress: 0x0800, block: 0);
        Assert.That(
            () => runtime.HandleProdos(cpu, CreateBus(), CreateContext()),
            Throws.TypeOf<InvalidOperationException>());
    }

    /// <summary>
    /// Verifies bus faults from copy-out are not remapped to media errors.
    /// </summary>
    [Test]
    public void HandleProdos_Read_BusCopyFault_Propagates()
    {
        var cpu = new FakeCpu { ThrowOnWriteAddress = 0x0800 };
        var runtime = CreateRuntime();
        runtime.AddUnit(CreateDeclaration(unit: 1), new FakeBlockMedia(blockCount: 4), "/tmp/read-bus-fault.po");

        SetProdosCommand(cpu, command: SmartPortCommand.Read, unitByte: 0x70, bufferAddress: 0x0800, block: 0);
        Assert.That(
            () => runtime.HandleProdos(cpu, CreateBus(), CreateContext()),
            Throws.TypeOf<InvalidOperationException>());
    }

    /// <summary>
    /// Verifies bus faults from copy-in are not remapped to write-protected.
    /// </summary>
    [Test]
    public void HandleProdos_Write_BusCopyFault_Propagates()
    {
        var cpu = new FakeCpu { ThrowOnReadAddress = 0x0800 };
        var runtime = CreateRuntime();
        runtime.AddUnit(CreateDeclaration(unit: 1), new FakeBlockMedia(blockCount: 4), "/tmp/write-bus-fault.po");

        SetProdosCommand(cpu, command: SmartPortCommand.Write, unitByte: 0x70, bufferAddress: 0x0800, block: 0);
        Assert.That(
            () => runtime.HandleProdos(cpu, CreateBus(), CreateContext()),
            Throws.TypeOf<InvalidOperationException>());
    }

    /// <summary>
    /// Verifies SmartPort WRITE copies a block and that read-only media returns write-protected.
    /// </summary>
    [Test]
    public void HandleSmartPort_Write_SucceedsAndHonorsWriteProtect()
    {
        const ushort list = 0x3000;
        const ushort buffer = 0x0800;
        var cpu = new FakeCpu();
        var runtime = CreateRuntime();
        var media = new FakeBlockMedia(blockCount: 8);
        byte[] pattern = CreatePattern(0x77);
        cpu.SetMainSlice(buffer, pattern);
        runtime.AddUnit(CreateDeclaration(unit: 1), media, "/tmp/smartport-write.po");

        PrepareSmartPortCall(cpu, SmartPortCommand.Write, list);
        WriteReadWriteParameters(cpu, list, unit: 1, buffer, block: 5);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());

        AssertSuccess(cpu);
        Assert.That(media.GetBlock(5), Is.EqualTo(pattern));

        var protectedCpu = new FakeCpu();
        var protectedRuntime = CreateRuntime();
        var protectedMedia = new FakeBlockMedia(blockCount: 4, isReadOnly: true);
        byte[] before = CreatePattern(0x19);
        protectedMedia.SetBlock(0, before);
        protectedCpu.SetMainSlice(buffer, CreatePattern(0x88));
        protectedRuntime.AddUnit(CreateDeclaration(unit: 1), protectedMedia, "/tmp/smartport-write-protect.po");

        PrepareSmartPortCall(protectedCpu, SmartPortCommand.Write, list);
        WriteReadWriteParameters(protectedCpu, list, unit: 1, buffer, block: 0);
        protectedRuntime.HandleSmartPort(protectedCpu, CreateBus(), CreateContext());

        AssertFailure(protectedCpu, SmartPortError.WriteProtected);
        Assert.That(protectedMedia.GetBlock(0), Is.EqualTo(before));
    }

    /// <summary>
    /// Verifies SmartPort FORMAT writes a zero block over the whole unit.
    /// </summary>
    [Test]
    public void HandleSmartPort_Format_WritesZeroes()
    {
        const ushort list = 0x3000;
        var cpu = new FakeCpu();
        var runtime = CreateRuntime();
        var media = new FakeBlockMedia(blockCount: 3);
        for (int block = 0; block < media.BlockCount; block++)
        {
            media.SetBlock(block, CreatePattern((byte)(0x30 + block)));
        }

        runtime.AddUnit(CreateDeclaration(unit: 1), media, "/tmp/smartport-format.po");
        PrepareSmartPortCall(cpu, SmartPortCommand.Format, list);
        WriteCountedUnit(cpu, list, count: 1, unit: 1);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());

        AssertSuccess(cpu);
        byte[] zeroes = new byte[512];
        Assert.Multiple(() =>
        {
            Assert.That(media.GetBlock(0), Is.EqualTo(zeroes));
            Assert.That(media.GetBlock(1), Is.EqualTo(zeroes));
            Assert.That(media.GetBlock(2), Is.EqualTo(zeroes));
        });
    }

    /// <summary>
    /// Verifies CONTROL $00, CONTROL $04, an unsupported control code, and INIT.
    /// </summary>
    [Test]
    public void HandleSmartPort_ControlAndInit_FollowStandardCommands()
    {
        const ushort list = 0x3000;
        const ushort buffer = 0x0800;
        var cpu = new FakeCpu();
        var runtime = CreateRuntime();
        var fixedMedia = new FakeBlockMedia(blockCount: 4);
        var removableMedia = new FakeBlockMedia(blockCount: 4);
        byte[] fixedPattern = CreatePattern(0x21);
        byte[] removablePattern = CreatePattern(0x43);
        fixedMedia.SetBlock(0, fixedPattern);
        removableMedia.SetBlock(0, removablePattern);
        runtime.AddUnit(CreateDeclaration(unit: 1), fixedMedia, "/tmp/control-fixed.po");
        runtime.AddUnit(CreateDeclaration(unit: 2, kind: VolumeKind.HardDisk, removable: true), removableMedia, "/tmp/control-removable.hdv");

        PrepareSmartPortCall(cpu, SmartPortCommand.Control, list);
        WriteControlParameters(cpu, list, unit: 1, controlCode: 0x00);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);

        PrepareSmartPortCall(cpu, SmartPortCommand.Control, list);
        WriteControlParameters(cpu, list, unit: 2, controlCode: 0x00);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);

        PrepareSmartPortCall(cpu, SmartPortCommand.Read, list);
        WriteReadWriteParameters(cpu, list, unit: 2, buffer, block: 0);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
        Assert.That(cpu.GetMainSlice(buffer, 512), Is.EqualTo(removablePattern));

        PrepareSmartPortCall(cpu, SmartPortCommand.Control, list);
        WriteControlParameters(cpu, list, unit: 1, controlCode: 0x04);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertFailure(cpu, SmartPortError.BadCommand);

        PrepareSmartPortCall(cpu, SmartPortCommand.Read, list);
        WriteReadWriteParameters(cpu, list, unit: 1, buffer, block: 0);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
        Assert.That(cpu.GetMainSlice(buffer, 512), Is.EqualTo(fixedPattern));

        PrepareSmartPortCall(cpu, SmartPortCommand.Control, list);
        WriteControlParameters(cpu, list, unit: 2, controlCode: 0x04);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);

        const ushort statusBuffer = 0x4000;
        cpu.FillMain(statusBuffer, 4, 0x5A);
        PrepareSmartPortCall(cpu, SmartPortCommand.Status, list);
        WriteStatusParameters(cpu, list, unit: 2, buffer: statusBuffer, statusCode: 0x00);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
        Assert.Multiple(() =>
        {
            Assert.That(cpu.Read8(statusBuffer), Is.EqualTo(0xE8));
            Assert.That(cpu.Read8((ushort)(statusBuffer + 1)), Is.EqualTo(0x00));
            Assert.That(cpu.Read8((ushort)(statusBuffer + 2)), Is.EqualTo(0x00));
            Assert.That(cpu.Read8((ushort)(statusBuffer + 3)), Is.EqualTo(0x00));
        });

        PrepareSmartPortCall(cpu, SmartPortCommand.Control, list);
        WriteControlParameters(cpu, list, unit: 1, controlCode: 0x01);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertFailure(cpu, SmartPortError.BadCommand);

        PrepareSmartPortCall(cpu, SmartPortCommand.Init, list);
        WriteCountedUnit(cpu, list, count: 1, unit: 1);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);

        PrepareSmartPortCall(cpu, SmartPortCommand.Read, list);
        WriteReadWriteParameters(cpu, list, unit: 1, buffer, block: 0);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
        Assert.That(cpu.GetMainSlice(buffer, 512), Is.EqualTo(fixedPattern));
    }

    /// <summary>
    /// Verifies STATUS unit 0, the code $00 layout, codes $01 and $02, and an empty removable bay.
    /// </summary>
    [Test]
    public void HandleSmartPort_Status_ReportsCountLayoutAndUnsupportedCodes()
    {
        const ushort list = 0x3000;
        const ushort buffer = 0x4000;
        var cpu = new FakeCpu();
        var runtime = CreateRuntime();
        runtime.AddUnit(CreateDeclaration(unit: 1), new FakeBlockMedia(blockCount: 0x0210), "/tmp/status-layout.po");
        runtime.AddUnit(CreateDeclaration(unit: 2, removable: true), media: null, imagePath: null);

        cpu.FillMain(buffer, 8, 0xFF);
        PrepareSmartPortCall(cpu, SmartPortCommand.Status, list);
        WriteStatusParameters(cpu, list, unit: 0, buffer, statusCode: 0x00);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
        Assert.Multiple(() =>
        {
            Assert.That(cpu.Read8(buffer), Is.EqualTo(2));
            Assert.That(cpu.Read8((ushort)(buffer + 1)), Is.EqualTo(0x40));
            Assert.That(cpu.Read8((ushort)(buffer + 2)), Is.EqualTo(0x00));
            Assert.That(cpu.Read8((ushort)(buffer + 3)), Is.EqualTo(0x00));
            Assert.That(cpu.Read8((ushort)(buffer + 4)), Is.EqualTo(0x00));
            Assert.That(cpu.Read8((ushort)(buffer + 5)), Is.EqualTo(0x10));
            Assert.That(cpu.Read8((ushort)(buffer + 6)), Is.EqualTo(0x00));
            Assert.That(cpu.Read8((ushort)(buffer + 7)), Is.EqualTo(0x00));
        });

        PrepareSmartPortCall(cpu, SmartPortCommand.Status, list);
        WriteStatusParameters(cpu, list, unit: 1, buffer, statusCode: 0x00);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
        Assert.Multiple(() =>
        {
            Assert.That(cpu.Read8(buffer), Is.EqualTo(0xF8));
            Assert.That(cpu.Read8((ushort)(buffer + 1)), Is.EqualTo(0x10));
            Assert.That(cpu.Read8((ushort)(buffer + 2)), Is.EqualTo(0x02));
            Assert.That(cpu.Read8((ushort)(buffer + 3)), Is.EqualTo(0x00));
        });

        foreach (byte statusCode in new byte[] { 0x01, 0x02 })
        {
            cpu.FillMain(buffer, 4, 0x5A);
            PrepareSmartPortCall(cpu, SmartPortCommand.Status, list);
            WriteStatusParameters(cpu, list, unit: 1, buffer, statusCode);
            runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
            AssertFailure(cpu, SmartPortError.BadCommand);
            Assert.That(cpu.GetMainSlice(buffer, 4), Is.All.EqualTo(0x5A));
        }

        cpu.FillMain(buffer, 4, 0x5A);
        PrepareSmartPortCall(cpu, SmartPortCommand.Status, list);
        WriteStatusParameters(cpu, list, unit: 2, buffer, statusCode: 0x00);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
        Assert.Multiple(() =>
        {
            Assert.That(cpu.Read8(buffer), Is.EqualTo(0xE8));
            Assert.That(cpu.Read8((ushort)(buffer + 1)), Is.EqualTo(0x00));
            Assert.That(cpu.Read8((ushort)(buffer + 2)), Is.EqualTo(0x00));
            Assert.That(cpu.Read8((ushort)(buffer + 3)), Is.EqualTo(0x00));
        });
    }

    /// <summary>
    /// Verifies an empty removable unit returns STATUS $00 offline bytes and still rejects READ with offline.
    /// </summary>
    [Test]
    public void HandleSmartPort_EmptyRemovableUnit_Status00SucceedsAndReadReturnsOffline()
    {
        const ushort list = 0x3000;
        const ushort statusBuffer = 0x4200;
        var cpu = new FakeCpu();
        var runtime = CreateRuntime();
        runtime.AddUnit(CreateDeclaration(unit: 1, kind: VolumeKind.Floppy35, removable: true), media: null, imagePath: null);

        PrepareSmartPortCall(cpu, SmartPortCommand.Status, list);
        WriteStatusParameters(cpu, list, unit: 1, buffer: statusBuffer, statusCode: 0x00);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
        Assert.Multiple(() =>
        {
            Assert.That(cpu.Read8(statusBuffer), Is.EqualTo(0xE8));
            Assert.That(cpu.Read8((ushort)(statusBuffer + 1)), Is.EqualTo(0x00));
            Assert.That(cpu.Read8((ushort)(statusBuffer + 2)), Is.EqualTo(0x00));
            Assert.That(cpu.Read8((ushort)(statusBuffer + 3)), Is.EqualTo(0x00));
        });

        PrepareSmartPortCall(cpu, SmartPortCommand.Read, list);
        WriteReadWriteParameters(cpu, list, unit: 1, buffer: 0x0800, block: 0);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertFailure(cpu, SmartPortError.Offline);
    }

    /// <summary>
    /// Verifies unit-0 STATUS returns the full host status list in standard and extended forms.
    /// </summary>
    [Test]
    public void HandleSmartPort_StatusUnitZero_ReturnsHostStatusListForStandardAndExtended()
    {
        const ushort list = 0x3000;
        const ushort buffer = 0x4200;
        var standardCpu = new FakeCpu();
        var standardRuntime = CreateRuntime();
        standardRuntime.AddUnit(CreateDeclaration(unit: 1), new FakeBlockMedia(blockCount: 2), "/tmp/unit-zero-standard.po");
        standardRuntime.AddUnit(CreateDeclaration(unit: 8, removable: true), media: null, imagePath: null);
        standardCpu.FillMain(buffer, 10, 0xA7);
        PrepareSmartPortCall(standardCpu, SmartPortCommand.Status, list);
        WriteStatusParameters(standardCpu, list, unit: 0, buffer, statusCode: 0x00);
        standardRuntime.HandleSmartPort(standardCpu, CreateBus(), CreateContext());
        AssertSuccess(standardCpu);
        Assert.Multiple(() =>
        {
            Assert.That(standardCpu.GetMainSlice(buffer, 8), Is.EqualTo(new byte[] { 8, 0x40, 0x00, 0x00, 0x00, 0x10, 0x00, 0x00 }));
            Assert.That(standardCpu.Read8((ushort)(buffer + 8)), Is.EqualTo(0xA7));
            Assert.That(standardCpu.Read8((ushort)(buffer + 9)), Is.EqualTo(0xA7));
            Assert.That(standardCpu.Registers.X.GetByte(), Is.EqualTo(8));
            Assert.That(standardCpu.Registers.Y.GetByte(), Is.EqualTo(0));
        });

        var extendedCpu = new FakeCpu();
        var extendedRuntime = CreateRuntime();
        extendedRuntime.AddUnit(CreateDeclaration(unit: 1), new FakeBlockMedia(blockCount: 2), "/tmp/unit-zero-extended.po");
        extendedRuntime.AddUnit(CreateDeclaration(unit: 8, removable: true), media: null, imagePath: null);
        extendedCpu.FillMain(buffer, 10, 0x5A);
        PrepareSmartPortCall(extendedCpu, SmartPortCommand.ExtendedStatus, list, isExtended: true);
        WriteExtendedStatusParameters(extendedCpu, list, unit: 0, buffer, statusCode: 0x00);
        extendedRuntime.HandleSmartPort(extendedCpu, CreateBus(), CreateContext());
        AssertSuccess(extendedCpu);
        Assert.Multiple(() =>
        {
            Assert.That(extendedCpu.GetMainSlice(buffer, 8), Is.EqualTo(new byte[] { 8, 0x40, 0x00, 0x00, 0x00, 0x10, 0x00, 0x00 }));
            Assert.That(extendedCpu.Read8((ushort)(buffer + 8)), Is.EqualTo(0x5A));
            Assert.That(extendedCpu.Read8((ushort)(buffer + 9)), Is.EqualTo(0x5A));
            Assert.That(extendedCpu.Registers.X.GetByte(), Is.EqualTo(8));
            Assert.That(extendedCpu.Registers.Y.GetByte(), Is.EqualTo(0));
        });
    }

    /// <summary>
    /// Verifies unit-0 STATUS rejects nonzero status codes and leaves the buffer untouched.
    /// </summary>
    [Test]
    public void HandleSmartPort_StatusUnitZero_NonZeroStatusCodeReturnsBadCommandAndLeavesBufferUntouched()
    {
        const ushort list = 0x3000;
        const ushort buffer = 0x4300;
        var cpu = new FakeCpu();
        var runtime = CreateRuntime();
        runtime.AddUnit(CreateDeclaration(unit: 1), new FakeBlockMedia(blockCount: 4), "/tmp/unit-zero-badcmd.po");
        cpu.FillMain(buffer, 8, 0xCC);

        PrepareSmartPortCall(cpu, SmartPortCommand.Status, list);
        WriteStatusParameters(cpu, list, unit: 0, buffer, statusCode: 0x03);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());

        Assert.Multiple(() =>
        {
            AssertFailure(cpu, SmartPortError.BadCommand);
            Assert.That(cpu.GetMainSlice(buffer, 8), Is.All.EqualTo(0xCC));
            Assert.That(cpu.Registers.X.GetByte(), Is.EqualTo(0));
            Assert.That(cpu.Registers.Y.GetByte(), Is.EqualTo(0));
        });
    }

    /// <summary>
    /// Verifies SmartPort STATUS and READ report transferred-byte counts in X/Y and clear them on errors.
    /// </summary>
    [Test]
    public void HandleSmartPort_StatusAndRead_ReturnTransferredByteCountInXY()
    {
        const ushort list = 0x3000;
        const ushort buffer = 0x4400;
        var cpu = new FakeCpu();
        var runtime = CreateRuntime();
        var media = new FakeBlockMedia(blockCount: 4);
        media.SetBlock(0, CreatePattern(0x21));
        runtime.AddUnit(CreateDeclaration(unit: 1), media, "/tmp/xy-counts.po");

        PrepareSmartPortCall(cpu, SmartPortCommand.Status, list);
        WriteStatusParameters(cpu, list, unit: 0, buffer, statusCode: 0x00);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        Assert.Multiple(() =>
        {
            AssertSuccess(cpu);
            Assert.That(cpu.Registers.X.GetByte(), Is.EqualTo(8));
            Assert.That(cpu.Registers.Y.GetByte(), Is.EqualTo(0));
        });

        PrepareSmartPortCall(cpu, SmartPortCommand.Status, list);
        WriteStatusParameters(cpu, list, unit: 1, buffer, statusCode: 0x00);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        Assert.Multiple(() =>
        {
            AssertSuccess(cpu);
            Assert.That(cpu.Registers.X.GetByte(), Is.EqualTo(4));
            Assert.That(cpu.Registers.Y.GetByte(), Is.EqualTo(0));
        });

        PrepareSmartPortCall(cpu, SmartPortCommand.ExtendedStatus, list, isExtended: true);
        WriteExtendedStatusParameters(cpu, list, unit: 1, buffer, statusCode: 0x00);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        Assert.Multiple(() =>
        {
            AssertSuccess(cpu);
            Assert.That(cpu.Registers.X.GetByte(), Is.EqualTo(5));
            Assert.That(cpu.Registers.Y.GetByte(), Is.EqualTo(0));
        });

        PrepareSmartPortCall(cpu, SmartPortCommand.Status, list);
        WriteStatusParameters(cpu, list, unit: 1, buffer, statusCode: 0x03);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        Assert.Multiple(() =>
        {
            AssertSuccess(cpu);
            Assert.That(cpu.Registers.X.GetByte(), Is.EqualTo(25));
            Assert.That(cpu.Registers.Y.GetByte(), Is.EqualTo(0));
        });

        PrepareSmartPortCall(cpu, SmartPortCommand.ExtendedStatus, list, isExtended: true);
        WriteExtendedStatusParameters(cpu, list, unit: 1, buffer, statusCode: 0x03);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        Assert.Multiple(() =>
        {
            AssertSuccess(cpu);
            Assert.That(cpu.Registers.X.GetByte(), Is.EqualTo(26));
            Assert.That(cpu.Registers.Y.GetByte(), Is.EqualTo(0));
        });

        PrepareSmartPortCall(cpu, SmartPortCommand.Read, list);
        WriteReadWriteParameters(cpu, list, unit: 1, buffer, block: 0);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        Assert.Multiple(() =>
        {
            AssertSuccess(cpu);
            Assert.That(cpu.Registers.X.GetByte(), Is.EqualTo(0x00));
            Assert.That(cpu.Registers.Y.GetByte(), Is.EqualTo(0x02));
        });

        PrepareSmartPortCall(cpu, SmartPortCommand.Status, list);
        WriteStatusParameters(cpu, list, unit: 1, buffer, statusCode: 0x01);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        Assert.Multiple(() =>
        {
            AssertFailure(cpu, SmartPortError.BadCommand);
            Assert.That(cpu.Registers.X.GetByte(), Is.EqualTo(0));
            Assert.That(cpu.Registers.Y.GetByte(), Is.EqualTo(0));
        });

        PrepareSmartPortCall(cpu, SmartPortCommand.Read, list);
        WriteReadWriteParameters(cpu, list, unit: 1, buffer, block: 9);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        Assert.Multiple(() =>
        {
            AssertFailure(cpu, SmartPortError.BadBlock);
            Assert.That(cpu.Registers.X.GetByte(), Is.EqualTo(0));
            Assert.That(cpu.Registers.Y.GetByte(), Is.EqualTo(0));
        });
    }

    /// <summary>
    /// Verifies DIB identity for RAM, network, and a 3.5" unit that has media.
    /// </summary>
    [Test]
    public void HandleSmartPort_StatusCode03_ReturnsDibForRamNetworkAndFloppy()
    {
        (VolumeKind Kind, bool Removable, int BlockCount, byte Type, byte Subtype, string Id)[] cases =
        [
            (VolumeKind.Ram, false, 32, 0x00, 0xE0, "RAM"),
            (VolumeKind.Network, false, 32, 0x02, 0xE0, "WORKSTATION"),
            (VolumeKind.PocketDrive, true, 2048, 0x02, 0xC0, "SMARTPORT"),
            (VolumeKind.Floppy35, true, 1600, 0x01, 0xC0, "UNIDISK"),
            (VolumeKind.Floppy525, true, 280, 0x0A, 0xC0, "FLOPPY525"),
        ];

        foreach ((VolumeKind kind, bool removable, int blockCount, byte type, byte subtype, string id) in cases)
        {
            var cpu = new FakeCpu();
            var runtime = CreateRuntime();
            runtime.AddUnit(
                CreateDeclaration(unit: 1, kind: kind, removable: removable),
                new FakeBlockMedia(blockCount: blockCount),
                "/tmp/dib.po");
            PrepareSmartPortStatusCall(cpu, SmartPortCommand.Status, parameterListAddress: 0x3000, statusCode: 0x03);
            runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());

            AssertSuccess(cpu);
            Assert.Multiple(() =>
            {
                Assert.That(cpu.Read8(0x4000), Is.EqualTo(0xF8), id);
                Assert.That(cpu.Read8(0x4001), Is.EqualTo((byte)(blockCount & 0xFF)), id);
                Assert.That(cpu.Read8(0x4002), Is.EqualTo((byte)((blockCount >> 8) & 0xFF)), id);
                Assert.That(cpu.Read8(0x4003), Is.EqualTo(0), id);
                Assert.That(cpu.Read8(0x4004), Is.EqualTo((byte)id.Length), id);
                Assert.That(ReadAscii(cpu, 0x4005, id.Length), Is.EqualTo(id));
                Assert.That(cpu.Read8((ushort)(0x4005 + id.Length)), Is.EqualTo((byte)' '), id);
                Assert.That(cpu.Read8(0x4015), Is.EqualTo(type), id);
                Assert.That(cpu.Read8(0x4016), Is.EqualTo(subtype), id);
                Assert.That(cpu.Read8(0x4017), Is.EqualTo(0x00), id);
                Assert.That(cpu.Read8(0x4018), Is.EqualTo(0x01), id);
            });
        }
    }

    /// <summary>
    /// Verifies a wrong parameter count returns $04 before the unit number is judged.
    /// </summary>
    [Test]
    public void HandleSmartPort_BadParameterCount_ReturnsBadParamCount()
    {
        const ushort list = 0x3000;
        var cpu = new FakeCpu();
        var runtime = CreateRuntime();

        PrepareSmartPortCall(cpu, SmartPortCommand.Read, list);
        WriteCountedUnit(cpu, list, count: 2, unit: 0);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertFailure(cpu, SmartPortError.BadParamCount);

        PrepareSmartPortCall(cpu, SmartPortCommand.Status, list);
        WriteCountedUnit(cpu, list, count: 1, unit: 1);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertFailure(cpu, SmartPortError.BadParamCount);

        PrepareSmartPortCall(cpu, SmartPortCommand.Format, list);
        WriteCountedUnit(cpu, list, count: 3, unit: 1);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertFailure(cpu, SmartPortError.BadParamCount);
    }

    /// <summary>
    /// Verifies STATUS unit 0 reports the highest configured sparse unit.
    /// </summary>
    [Test]
    public void HandleSmartPort_StatusUnitZeroReportsHighestSparseUnit()
    {
        const ushort list = 0x3000;
        const ushort buffer = 0x4000;
        var cpu = new FakeCpu();
        var runtime = CreateRuntime();
        runtime.AddUnit(CreateDeclaration(unit: 1), new FakeBlockMedia(blockCount: 4), "/tmp/unit1.po");
        runtime.AddUnit(CreateDeclaration(unit: 6), new FakeBlockMedia(blockCount: 4), "/tmp/unit6.po");

        PrepareSmartPortCall(cpu, SmartPortCommand.Status, list);
        WriteStatusParameters(cpu, list, unit: 0, buffer, statusCode: 0x00);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
        Assert.That(cpu.Read8(buffer), Is.EqualTo(6));
    }

    /// <summary>
    /// Verifies a custom unit cap supports high-unit reads and reports the highest configured unit.
    /// </summary>
    [Test]
    public void HandleSmartPort_CustomMaximumUnits_SupportsUnitNine()
    {
        const ushort list = 0x3000;
        const ushort buffer = 0x4000;
        using Logger logger = new LoggerConfiguration().CreateLogger();
        var runtime = new BlockDeviceRuntime(new BlockTimingOptions(), logger, maxUnits: 127);
        for (int unit = 1; unit <= 9; unit++)
        {
            runtime.AddUnit(CreateDeclaration(unit), new FakeBlockMedia(blockCount: 4), $"/tmp/unit{unit}.po");
        }

        var readCpu = new FakeCpu();
        PrepareSmartPortCall(readCpu, SmartPortCommand.Read, list);
        WriteReadWriteParameters(readCpu, list, unit: 9, buffer: 0x5000, block: 0);
        runtime.HandleSmartPort(readCpu, CreateBus(), CreateContext());
        AssertSuccess(readCpu);

        var statusCpu = new FakeCpu();
        PrepareSmartPortCall(statusCpu, SmartPortCommand.Status, list);
        WriteStatusParameters(statusCpu, list, unit: 0, buffer, statusCode: 0x00);
        runtime.HandleSmartPort(statusCpu, CreateBus(), CreateContext());

        AssertSuccess(statusCpu);
        Assert.That(statusCpu.Read8(buffer), Is.EqualTo(9));
    }

    /// <summary>
    /// Verifies READ of unit 0 and unit 9 returns bad unit.
    /// </summary>
    /// <param name="unit">The unit number passed in the parameter list.</param>
    [TestCase((byte)0)]
    [TestCase((byte)9)]
    public void HandleSmartPort_Read_UnitOutOfRange_ReturnsBadUnit(byte unit)
    {
        const ushort list = 0x3000;
        var cpu = new FakeCpu();
        var runtime = CreateRuntime();
        runtime.AddUnit(CreateDeclaration(unit: 1), new FakeBlockMedia(blockCount: 4), "/tmp/bad-unit.po");

        PrepareSmartPortCall(cpu, SmartPortCommand.Read, list);
        WriteReadWriteParameters(cpu, list, unit, buffer: 0x0800, block: 0);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());

        AssertFailure(cpu, SmartPortError.BadUnit);
    }

    /// <summary>
    /// Verifies constructor and configured-unit ranges use the per-instance cap.
    /// </summary>
    [Test]
    public void AddUnit_CustomMaximumUnits_ValidatesAgainstInstanceCap()
    {
        using Logger logger = new LoggerConfiguration().CreateLogger();
        var defaultRuntime = new BlockDeviceRuntime(new BlockTimingOptions(), logger);
        var runtime = new BlockDeviceRuntime(new BlockTimingOptions(), logger, maxUnits: 127);

        Assert.Multiple(() =>
        {
            Assert.That(defaultRuntime.MaxUnits, Is.EqualTo(8));
            Assert.That(
                () => defaultRuntime.AddUnit(CreateDeclaration(unit: 9), media: null, imagePath: null),
                Throws.TypeOf<ArgumentOutOfRangeException>().With.Message.Contains("1..8"));
            Assert.That(runtime.MaxUnits, Is.EqualTo(127));
            Assert.DoesNotThrow(() => runtime.AddUnit(CreateDeclaration(unit: 9), media: null, imagePath: null));
            Assert.DoesNotThrow(() => runtime.AddUnit(CreateDeclaration(unit: 127), media: null, imagePath: null));
            Assert.That(
                () => runtime.AddUnit(CreateDeclaration(unit: 0), media: null, imagePath: null),
                Throws.TypeOf<ArgumentOutOfRangeException>().With.Message.Contains("1..127"));
            Assert.That(
                () => runtime.AddUnit(CreateDeclaration(unit: 128), media: null, imagePath: null),
                Throws.TypeOf<ArgumentOutOfRangeException>().With.Message.Contains("1..127"));
            Assert.That(
                () => new BlockDeviceRuntime(new BlockTimingOptions(), logger, maxUnits: 0),
                Throws.TypeOf<ArgumentOutOfRangeException>()
                    .With.Message.Contains("Maximum unit count must be in the range 1..127."));
            Assert.That(
                () => new BlockDeviceRuntime(new BlockTimingOptions(), logger, maxUnits: 128),
                Throws.TypeOf<ArgumentOutOfRangeException>()
                    .With.Message.Contains("Maximum unit count must be in the range 1..127."));
        });
    }

    /// <summary>
    /// Verifies an unconfigured unit returns no-device and a configured empty unit returns offline.
    /// </summary>
    [Test]
    public void HandleSmartPort_Read_EmptyAndUnconfiguredUnits_ReturnDistinctErrors()
    {
        const ushort list = 0x3000;
        var cpu = new FakeCpu();
        var runtime = CreateRuntime();
        runtime.AddUnit(CreateDeclaration(unit: 2, removable: true), media: null, imagePath: null);

        PrepareSmartPortCall(cpu, SmartPortCommand.Read, list);
        WriteReadWriteParameters(cpu, list, unit: 1, buffer: 0x0800, block: 0);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertFailure(cpu, SmartPortError.NoDevice);

        PrepareSmartPortCall(cpu, SmartPortCommand.Read, list);
        WriteReadWriteParameters(cpu, list, unit: 2, buffer: 0x0800, block: 0);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertFailure(cpu, SmartPortError.Offline);
    }

    /// <summary>
    /// Verifies character-device commands $06-$09 return bad command.
    /// </summary>
    /// <param name="command">The unsupported standard command.</param>
    [TestCase((byte)0x06)]
    [TestCase((byte)0x07)]
    [TestCase((byte)0x08)]
    [TestCase((byte)0x09)]
    public void HandleSmartPort_CharacterDeviceCommands_ReturnBadCommand(byte command)
    {
        var cpu = new FakeCpu();
        var runtime = CreateRuntime();
        runtime.AddUnit(CreateDeclaration(unit: 1), new FakeBlockMedia(blockCount: 4), "/tmp/character.po");

        PrepareSmartPortCall(cpu, command, parameterListAddress: 0x3000);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());

        AssertFailure(cpu, SmartPortError.BadCommand);
    }

    /// <summary>
    /// Verifies ProDOS commands at or above $04 return bad command.
    /// </summary>
    /// <param name="command">The ProDOS command byte.</param>
    [TestCase((byte)0x04)]
    [TestCase((byte)0x05)]
    [TestCase((byte)0x10)]
    public void HandleProdos_UnsupportedCommand_ReturnsBadCommand(byte command)
    {
        var cpu = new FakeCpu();
        var runtime = CreateRuntime();
        var media = new FakeBlockMedia(blockCount: 2);
        byte[] original = CreatePattern(0x12);
        media.SetBlock(0, original);
        runtime.AddUnit(CreateDeclaration(unit: 1), media, "/tmp/prodos-bad-command.po");

        SetProdosCommand(cpu, command, unitByte: 0x70, bufferAddress: 0x0800, block: 0);
        runtime.HandleProdos(cpu, CreateBus(), CreateContext());

        AssertFailure(cpu, SmartPortError.BadCommand);
        Assert.That(media.GetBlock(0), Is.EqualTo(original));
    }

    /// <summary>
    /// Verifies ProDOS FORMAT zeroes every block.
    /// </summary>
    [Test]
    public void HandleProdos_Format_WritesZeroes()
    {
        var cpu = new FakeCpu();
        var runtime = CreateRuntime();
        var media = new FakeBlockMedia(blockCount: 3);
        for (int block = 0; block < media.BlockCount; block++)
        {
            media.SetBlock(block, CreatePattern((byte)(0x40 + block)));
        }

        runtime.AddUnit(CreateDeclaration(unit: 1), media, "/tmp/prodos-format.po");
        SetProdosCommand(cpu, command: SmartPortCommand.Format, unitByte: 0x70, bufferAddress: 0x0800, block: 0);
        runtime.HandleProdos(cpu, CreateBus(), CreateContext());

        AssertSuccess(cpu);
        byte[] zeroes = new byte[512];
        Assert.Multiple(() =>
        {
            Assert.That(media.GetBlock(0), Is.EqualTo(zeroes));
            Assert.That(media.GetBlock(1), Is.EqualTo(zeroes));
            Assert.That(media.GetBlock(2), Is.EqualTo(zeroes));
        });
    }

    /// <summary>
    /// Verifies a write-protect declaration rejects writes when the media itself is writable.
    /// </summary>
    [Test]
    public void HandleProdos_DeclarationWriteProtect_RejectsWritableMedia()
    {
        var cpu = new FakeCpu();
        var runtime = CreateRuntime();
        var media = new FakeBlockMedia(blockCount: 4);
        byte[] before = CreatePattern(0x61);
        media.SetBlock(0, before);
        cpu.SetMainSlice(0x0800, CreatePattern(0x62));
        runtime.AddUnit(CreateDeclaration(unit: 1, writeProtect: true), media, "/tmp/declaration-protect.po");

        SetProdosCommand(cpu, command: SmartPortCommand.Write, unitByte: 0x70, bufferAddress: 0x0800, block: 0);
        runtime.HandleProdos(cpu, CreateBus(), CreateContext());

        AssertFailure(cpu, SmartPortError.WriteProtected);
        Assert.Multiple(() =>
        {
            Assert.That(media.IsReadOnly, Is.False);
            Assert.That(media.GetBlock(0), Is.EqualTo(before));
        });
    }

    /// <summary>
    /// Verifies an I/O exception from the media becomes SmartPort error $27.
    /// </summary>
    [Test]
    public void HandleProdos_IoException_ReturnsIoError()
    {
        var readCpu = new FakeCpu();
        var readRuntime = CreateRuntime();
        readRuntime.AddUnit(
            CreateDeclaration(unit: 1),
            new ThrowingReadMedia(blockCount: 4, exception: new IOException("read failed")),
            "/tmp/io-read.po");
        readCpu.FillMain(0x0800, 512, 0xAB);
        SetProdosCommand(readCpu, command: SmartPortCommand.Read, unitByte: 0x70, bufferAddress: 0x0800, block: 0);
        readRuntime.HandleProdos(readCpu, CreateBus(), CreateContext());
        AssertFailure(readCpu, SmartPortError.IoError);
        Assert.That(readCpu.GetMainSlice(0x0800, 512), Is.All.EqualTo(0xAB));

        var writeCpu = new FakeCpu();
        var writeRuntime = CreateRuntime();
        writeRuntime.AddUnit(
            CreateDeclaration(unit: 1),
            new ThrowingReadMedia(blockCount: 4, exception: new IOException("write failed"), throwOnWrite: true),
            "/tmp/io-write.po");
        SetProdosCommand(writeCpu, command: SmartPortCommand.Write, unitByte: 0x70, bufferAddress: 0x0800, block: 0);
        writeRuntime.HandleProdos(writeCpu, CreateBus(), CreateContext());
        AssertFailure(writeCpu, SmartPortError.IoError);
    }

    /// <summary>
    /// Verifies the disk-switched latch on a SmartPort read and on STATUS.
    /// </summary>
    [Test]
    public void HandleSmartPort_DiskSwitched_ConsumesLatchOnReadAndStatus()
    {
        const ushort list = 0x3000;
        var first = new FakeBlockMedia(blockCount: 2);
        var second = new FakeBlockMedia(blockCount: 2);
        byte[] replacement = CreatePattern(0x64);
        second.SetBlock(0, replacement);

        var readCpu = new FakeCpu();
        var readRuntime = CreateRuntime();
        readRuntime.AddUnit(CreateDeclaration(unit: 1), first, "/tmp/switched-a.po");
        readRuntime.AddUnit(CreateDeclaration(unit: 1), second, "/tmp/switched-b.po");
        readCpu.FillMain(0x0800, 512, 0xC3);
        PrepareSmartPortCall(readCpu, SmartPortCommand.Read, list);
        WriteReadWriteParameters(readCpu, list, unit: 1, buffer: 0x0800, block: 0);
        readRuntime.HandleSmartPort(readCpu, CreateBus(), CreateContext());
        AssertFailure(readCpu, SmartPortError.DiskSwitched);
        Assert.That(readCpu.GetMainSlice(0x0800, 512), Is.All.EqualTo(0xC3));

        PrepareSmartPortCall(readCpu, SmartPortCommand.Read, list);
        WriteReadWriteParameters(readCpu, list, unit: 1, buffer: 0x0800, block: 0);
        readRuntime.HandleSmartPort(readCpu, CreateBus(), CreateContext());
        AssertSuccess(readCpu);
        Assert.That(readCpu.GetMainSlice(0x0800, 512), Is.EqualTo(replacement));

        var statusCpu = new FakeCpu();
        var statusRuntime = CreateRuntime();
        statusRuntime.AddUnit(CreateDeclaration(unit: 1), first, "/tmp/switched-status-a.po");
        statusRuntime.AddUnit(CreateDeclaration(unit: 1), second, "/tmp/switched-status-b.po");
        statusCpu.FillMain(0x4000, 4, 0xA5);
        PrepareSmartPortCall(statusCpu, SmartPortCommand.Status, list);
        WriteStatusParameters(statusCpu, list, unit: 1, buffer: 0x4000, statusCode: 0x00);
        statusRuntime.HandleSmartPort(statusCpu, CreateBus(), CreateContext());
        AssertFailure(statusCpu, SmartPortError.DiskSwitched);
        Assert.That(statusCpu.GetMainSlice(0x4000, 4), Is.All.EqualTo(0xA5));

        PrepareSmartPortCall(statusCpu, SmartPortCommand.Status, list);
        WriteStatusParameters(statusCpu, list, unit: 1, buffer: 0x4000, statusCode: 0x00);
        statusRuntime.HandleSmartPort(statusCpu, CreateBus(), CreateContext());
        AssertSuccess(statusCpu);
        Assert.Multiple(() =>
        {
            Assert.That(statusCpu.Read8(0x4000), Is.EqualTo(0xF8));
            Assert.That(statusCpu.Read8(0x4001), Is.EqualTo(2));
        });
    }

    /// <summary>
    /// Verifies mounting into an empty unit does not set the disk-switched latch.
    /// </summary>
    [Test]
    public void AddUnit_MountIntoEmptyUnit_DoesNotSetDiskSwitchedLatch()
    {
        const ushort list = 0x3000;
        var cpu = new FakeCpu();
        var runtime = CreateRuntime();
        var media = new FakeBlockMedia(blockCount: 2);
        byte[] pattern = CreatePattern(0x2A);
        media.SetBlock(0, pattern);
        runtime.AddUnit(CreateDeclaration(unit: 1, removable: true), media: null, imagePath: null);
        runtime.AddUnit(CreateDeclaration(unit: 1, removable: true), media, "/tmp/fresh-mount.po");

        PrepareSmartPortCall(cpu, SmartPortCommand.Read, list);
        WriteReadWriteParameters(cpu, list, unit: 1, buffer: 0x0800, block: 0);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());

        AssertSuccess(cpu);
        Assert.That(cpu.GetMainSlice(0x0800, 512), Is.EqualTo(pattern));
    }

    /// <summary>
    /// Verifies AddUnit rejects a non-512 block size, an empty or oversized volume, and units 0 and 9.
    /// </summary>
    [Test]
    public void AddUnit_RejectsInvalidGeometryAndUnitNumbers()
    {
        var runtime = CreateRuntime();
        Assert.Multiple(() =>
        {
            Assert.That(
                () => runtime.AddUnit(CreateDeclaration(unit: 1), new StubBlockMedia(blockSize: 256, blockCount: 4), imagePath: null),
                Throws.TypeOf<ArgumentException>().With.Message.Contains("block size"));
            Assert.That(
                () => runtime.AddUnit(CreateDeclaration(unit: 1), new StubBlockMedia(blockSize: 512, blockCount: 0), imagePath: null),
                Throws.TypeOf<ArgumentException>().With.Message.Contains("block count"));
            Assert.That(
                () => runtime.AddUnit(CreateDeclaration(unit: 1), new StubBlockMedia(blockSize: 512, blockCount: 65536), imagePath: null),
                Throws.TypeOf<ArgumentException>().With.Message.Contains("block count"));
            Assert.That(
                () => runtime.AddUnit(CreateDeclaration(unit: 0), media: null, imagePath: null),
                Throws.TypeOf<ArgumentOutOfRangeException>());
            Assert.That(
                () => runtime.AddUnit(CreateDeclaration(unit: 9), media: null, imagePath: null),
                Throws.TypeOf<ArgumentOutOfRangeException>());
            Assert.That(
                () => runtime.AddUnit(
                    new DriveDeclaration(1, VolumeKind.Ram, VolumeBacking.Ram, null, null, null, false, false),
                    media: null,
                    imagePath: null),
                Throws.TypeOf<ArgumentException>().With.Message.Contains("require mounted media"));
            Assert.That(
                () => runtime.AddUnit(
                    new DriveDeclaration(1, VolumeKind.Ram, VolumeBacking.Ram, null, null, 2, true, false),
                    new StubBlockMedia(blockSize: 512, blockCount: 2),
                    imagePath: null),
                Throws.TypeOf<ArgumentException>().With.Message.Contains("cannot be removable"));
            Assert.That(
                () => runtime.AddUnit(
                    new DriveDeclaration(1, VolumeKind.Ram, VolumeBacking.Image, null, null, 2, false, false),
                    new StubBlockMedia(blockSize: 512, blockCount: 2),
                    imagePath: null),
                Throws.TypeOf<ArgumentException>().With.Message.Contains("requires RAM backing"));
            Assert.That(
                () => runtime.AddUnit(
                    new DriveDeclaration(1, VolumeKind.Floppy35, VolumeBacking.Image, null, null, null, false, false),
                    media: null,
                    imagePath: null),
                Throws.TypeOf<ArgumentException>().With.Message.Contains("must be removable"));
            Assert.That(
                () => runtime.AddUnit(
                    new DriveDeclaration(1, VolumeKind.Floppy35, VolumeBacking.Image, null, null, 2048, true, false),
                    media: null,
                    imagePath: null),
                Throws.TypeOf<ArgumentException>().With.Message.Contains("not an allowed size").And.Message.Contains("2048").And.Message.Contains("1600"));
            Assert.That(
                () => runtime.AddUnit(
                    new DriveDeclaration(1, VolumeKind.Floppy35, VolumeBacking.Image, null, null, null, true, false),
                    new StubBlockMedia(blockSize: 512, blockCount: 280),
                    imagePath: null),
                Throws.TypeOf<ArgumentException>().With.Message.Contains("not an allowed size").And.Message.Contains("280").And.Message.Contains("800"));
        });
    }

    /// <summary>
    /// Verifies a ProDOS buffer that starts at $FFFF wraps through address 0.
    /// </summary>
    [Test]
    public void HandleProdos_BufferAtAddressSpaceEnd_Wraps()
    {
        const ushort buffer = 0xFFFF;
        var cpu = new FakeCpu();
        var runtime = CreateRuntime();
        var media = new FakeBlockMedia(blockCount: 2);
        byte[] pattern = CreatePattern(0x3C);
        media.SetBlock(1, pattern);
        runtime.AddUnit(CreateDeclaration(unit: 1), media, "/tmp/wrap-buffer.po");

        SetProdosCommand(cpu, command: SmartPortCommand.Read, unitByte: 0x70, bufferAddress: buffer, block: 1);
        runtime.HandleProdos(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
        Assert.Multiple(() =>
        {
            Assert.That(cpu.GetMainSlice(buffer, 512), Is.EqualTo(pattern));
            Assert.That(cpu.Read8(0xFFFF), Is.EqualTo(pattern[0]));
            Assert.That(cpu.Read8(0x0000), Is.EqualTo(pattern[1]));
        });

        byte[] written = CreatePattern(0x91);
        cpu.SetMainSlice(buffer, written);

        // The wrapped buffer runs through zero page, so planting the command replaces those pattern bytes.
        SetProdosCommand(cpu, command: SmartPortCommand.Write, unitByte: 0x70, bufferAddress: buffer, block: 0);
        byte[] visible = cpu.GetMainSlice(buffer, 512);
        runtime.HandleProdos(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
        Assert.Multiple(() =>
        {
            Assert.That(media.GetBlock(0), Is.EqualTo(visible));
            Assert.That(visible[0], Is.EqualTo(written[0]));
            Assert.That(visible[1], Is.EqualTo(written[1]));
            Assert.That(visible[0x43], Is.EqualTo(SmartPortCommand.Write));
        });
    }

    /// <summary>
    /// Verifies a SmartPort parameter list that straddles $FFFF is read with 16-bit wrap.
    /// </summary>
    [Test]
    public void HandleSmartPort_ParameterListAtAddressSpaceEnd_Wraps()
    {
        const ushort list = 0xFFFC;
        const ushort buffer = 0x0800;
        var cpu = new FakeCpu();
        var runtime = CreateRuntime();
        var media = new FakeBlockMedia(blockCount: 4);
        byte[] pattern = CreatePattern(0x55);
        media.SetBlock(2, pattern);
        runtime.AddUnit(CreateDeclaration(unit: 1), media, "/tmp/wrap-list.po");

        PrepareSmartPortCall(cpu, SmartPortCommand.Read, list);
        WriteReadWriteParameters(cpu, list, unit: 1, buffer, block: 2);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());

        AssertSuccess(cpu);
        Assert.That(cpu.GetMainSlice(buffer, 512), Is.EqualTo(pattern));
    }

    /// <summary>
    /// Verifies the stacked return address is rewritten when SP is $FE or $FF.
    /// </summary>
    /// <param name="stackPointer">The stack pointer after the calling JSR.</param>
    [TestCase((byte)0xFE)]
    [TestCase((byte)0xFF)]
    public void HandleSmartPort_StackPointerAtPageEnd_RewritesReturnAddress(byte stackPointer)
    {
        var cpu = new FakeCpu();
        var runtime = CreateRuntime();
        runtime.AddUnit(CreateDeclaration(unit: 1), new FakeBlockMedia(blockCount: 4), "/tmp/stack-wrap.po");

        PrepareSmartPortStatusCall(cpu, SmartPortCommand.Status, parameterListAddress: 0x3000, statusCode: 0x00, stackPointer: stackPointer);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());

        AssertSuccess(cpu);
        Assert.Multiple(() =>
        {
            Assert.That(cpu.Registers.SP.GetByte(), Is.EqualTo(stackPointer));
            Assert.That(ReadStackedReturn(cpu, stackPointer), Is.EqualTo(0x2005));
        });
    }

    /// <summary>
    /// Verifies a ProDOS unit byte with a zero slot nibble still selects the drive.
    /// </summary>
    [Test]
    public void HandleProdos_SlotNibbleZero_ResolvesTheUnit()
    {
        var cpu = new FakeCpu();
        var runtime = CreateRuntime();
        var media = new FakeBlockMedia(blockCount: 2);
        byte[] pattern = CreatePattern(0x17);
        media.SetBlock(0, pattern);
        runtime.AddUnit(CreateDeclaration(unit: 1), media, "/tmp/slot-zero.po");

        SetProdosCommand(cpu, command: SmartPortCommand.Read, unitByte: 0x00, bufferAddress: 0x0800, block: 0);
        runtime.HandleProdos(cpu, CreateBus(), CreateContext());

        AssertSuccess(cpu);
        Assert.That(cpu.GetMainSlice(0x0800, 512), Is.EqualTo(pattern));
    }

    /// <summary>
    /// Verifies FR-T2 default cycle counts and approximate costs for status, write, control, and init.
    /// </summary>
    [Test]
    public void HandleSmartPort_Timing_UsesFrT2DefaultsInBothModes()
    {
        var instant = new BlockTimingOptions();
        Assert.Multiple(() =>
        {
            Assert.That(instant.Mode, Is.EqualTo(BlockTimingMode.Instant));
            Assert.That(instant.StatusCycles, Is.EqualTo(32));
            Assert.That(instant.ReadCycles, Is.EqualTo(64));
            Assert.That(instant.WriteCycles, Is.EqualTo(64));
            Assert.That(instant.FormatCycles, Is.EqualTo(128));
            Assert.That(instant.ControlCycles, Is.EqualTo(32));
            Assert.That(instant.InitCycles, Is.EqualTo(32));
            Assert.That(CyclesFor(instant, SmartPortCommand.Status, (cpu, list) => WriteStatusParameters(cpu, list, 1, 0x4000, 0x00)), Is.EqualTo(32));
            Assert.That(CyclesFor(instant, SmartPortCommand.Read, (cpu, list) => WriteReadWriteParameters(cpu, list, 1, 0x4000, 0)), Is.EqualTo(64));
            Assert.That(CyclesFor(instant, SmartPortCommand.Write, (cpu, list) => WriteReadWriteParameters(cpu, list, 1, 0x4000, 0)), Is.EqualTo(64));
            Assert.That(CyclesFor(instant, SmartPortCommand.Format, (cpu, list) => WriteCountedUnit(cpu, list, 1, 1)), Is.EqualTo(128));
            Assert.That(CyclesFor(instant, SmartPortCommand.Control, (cpu, list) => WriteControlParameters(cpu, list, 1, 0x00)), Is.EqualTo(32));
            Assert.That(CyclesFor(instant, SmartPortCommand.Init, (cpu, list) => WriteCountedUnit(cpu, list, 1, 1)), Is.EqualTo(32));
        });

        var approximate = new BlockTimingOptions(mode: BlockTimingMode.Approximate);
        Assert.Multiple(() =>
        {
            Assert.That(CyclesFor(approximate, SmartPortCommand.Status, (cpu, list) => WriteStatusParameters(cpu, list, 1, 0x4000, 0x00)), Is.EqualTo(32));
            Assert.That(CyclesFor(approximate, SmartPortCommand.Write, (cpu, list) => WriteReadWriteParameters(cpu, list, 1, 0x4000, 0)), Is.EqualTo(64 + 4096));
            Assert.That(CyclesFor(approximate, SmartPortCommand.Control, (cpu, list) => WriteControlParameters(cpu, list, 1, 0x00)), Is.EqualTo(32));
            Assert.That(CyclesFor(approximate, SmartPortCommand.Init, (cpu, list) => WriteCountedUnit(cpu, list, 1, 1)), Is.EqualTo(32));
        });

        var badCommand = new BlockTimingOptions(statusCycles: 19, readCycles: 80, writeCycles: 90);
        Assert.That(
            CyclesFor(badCommand, command: 0x08, writeParameters: (_, _) => { }, expectedError: SmartPortError.BadCommand),
            Is.EqualTo(19));

        var protectedWrite = new BlockTimingOptions(mode: BlockTimingMode.Approximate, writeCycles: 64, cyclesPerBlock: 100);
        Assert.That(
            CyclesFor(
                protectedWrite,
                SmartPortCommand.Write,
                (cpu, list) => WriteReadWriteParameters(cpu, list, 1, 0x4000, 0),
                expectedError: SmartPortError.WriteProtected,
                readOnly: true),
            Is.EqualTo(64));
    }

    /// <summary>
    /// Verifies Mount validates block size and block count synchronously.
    /// </summary>
    [Test]
    public void Mount_BadMediaParameters_ThrowArgumentException()
    {
        var runtime = CreateRuntime();
        runtime.AddUnit(CreateDeclaration(unit: 1), media: null, imagePath: null);
        runtime.AddUnit(CreateDeclaration(unit: 2, kind: VolumeKind.Floppy35, removable: true), media: null, imagePath: null);

        Assert.Multiple(() =>
        {
            Assert.Throws<ArgumentException>(() => runtime.Mount(0, new StubBlockMedia(blockSize: 256, blockCount: 4), null, true));
            Assert.Throws<ArgumentException>(() => runtime.Mount(0, new StubBlockMedia(blockSize: 512, blockCount: 0), null, true));
            Assert.Throws<ArgumentException>(() => runtime.Mount(0, new StubBlockMedia(blockSize: 512, blockCount: 65536), null, true));
            Assert.Throws<ArgumentException>(() => runtime.Mount(1, new StubBlockMedia(blockSize: 512, blockCount: 2048), null, true));
            Assert.DoesNotThrow(() => runtime.Mount(1, new StubBlockMedia(blockSize: 512, blockCount: 800), null, true));
        });
    }

    /// <summary>
    /// Verifies PocketDrive mount size limits use the hard-disk 1..65535 range.
    /// </summary>
    [Test]
    public void Mount_PocketDrive_SizeLimits_MatchHardDisk()
    {
        var runtime = CreateRuntime();
        runtime.AddUnit(CreateDeclaration(unit: 1, kind: VolumeKind.PocketDrive, removable: true), media: null, imagePath: null);

        Assert.Multiple(() =>
        {
            Assert.Throws<ArgumentException>(() => runtime.Mount(0, new StubBlockMedia(blockSize: 512, blockCount: 0), null, true));
            Assert.Throws<ArgumentException>(() => runtime.Mount(0, new StubBlockMedia(blockSize: 512, blockCount: 65536), null, true));
            Assert.DoesNotThrow(() => runtime.Mount(0, new StubBlockMedia(blockSize: 512, blockCount: 2048), null, true));
        });
    }

    private static BlockDeviceRuntime CreateRuntime(BlockTimingOptions? timing = null)
        => new(timing ?? new BlockTimingOptions(), Generator.Log().Object);

    private static void AssertStatus03Dib(HardDiskDibIdentity? identity, byte expectedType, string expectedId)
    {
        var cpu = new FakeCpu();
        var runtime = identity is null
            ? CreateRuntime()
            : new BlockDeviceRuntime(new BlockTimingOptions(), identity.Value, Generator.Log().Object);
        runtime.AddUnit(CreateDeclaration(unit: 1, kind: VolumeKind.HardDisk), new FakeBlockMedia(blockCount: 32), "/tmp/dib.po");

        PrepareSmartPortCall(cpu, command: 0x00, parameterListAddress: 0x3000);
        WriteStatusParameters(cpu, list: 0x3000, unit: 1, buffer: 0x4000, statusCode: 0x03);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());

        AssertSuccess(cpu);
        Assert.Multiple(() =>
        {
            Assert.That(cpu.Read8(0x4015), Is.EqualTo(expectedType));
            Assert.That(cpu.Read8(0x4016), Is.EqualTo(0xE0));
            Assert.That(cpu.Read8(0x4004), Is.EqualTo(expectedId.Length));
            Assert.That(ReadAscii(cpu, 0x4005, 16), Is.EqualTo(expectedId.PadRight(16)));
        });
    }

    private static DriveDeclaration CreateDeclaration(
        int unit,
        VolumeKind kind = VolumeKind.HardDisk,
        bool removable = false,
        bool writeProtect = false)
        => new(
            Unit: unit,
            Kind: kind,
            Backing: kind == VolumeKind.Ram ? VolumeBacking.Ram : VolumeBacking.Image,
            Image: null,
            SaveImage: null,
            Blocks: null,
            Removable: removable,
            WriteProtect: writeProtect);

    private static IMemoryBus CreateBus() => new Mock<IMemoryBus>(MockBehavior.Strict).Object;

    private static IEventContext CreateContext() => new Mock<IEventContext>(MockBehavior.Strict).Object;

    private static string ReadAscii(FakeCpu cpu, ushort address, int length)
    {
        var bytes = new byte[length];
        for (int index = 0; index < length; index++)
        {
            bytes[index] = cpu.Read8((ushort)(address + index));
        }

        return Encoding.ASCII.GetString(bytes);
    }

    private static ulong RunSmartPortReadAndGetObservedCycles(BlockTimingOptions timing)
    {
        var cpu = new FakeCpu();
        var runtime = CreateRuntime(timing);
        var media = new FakeBlockMedia(blockCount: 4);
        media.SetBlock(0, CreatePattern(0x44));
        runtime.AddUnit(CreateDeclaration(unit: 1), media, "/tmp/timing.po");

        PrepareSmartPortCall(cpu, command: 0x01, parameterListAddress: 0x3000);
        cpu.Write8(0x3000, 3);
        cpu.Write8(0x3001, 1);
        cpu.Write8(0x3002, 0x00);
        cpu.Write8(0x3003, 0x40);
        cpu.Write8(0x3004, 0x00);
        cpu.Write8(0x3005, 0x00);
        cpu.Write8(0x3006, 0x00);

        TrapResult result = runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu, result);
        return result.CyclesConsumed.Value + 6;
    }

    private static void PrepareSmartPortStatusCall(FakeCpu cpu, byte command, ushort parameterListAddress, byte statusCode, byte stackPointer = 0xFD)
    {
        PrepareSmartPortCall(cpu, command, parameterListAddress, stackPointer: stackPointer);
        WriteStatusParameters(cpu, parameterListAddress, unit: 1, buffer: 0x4000, statusCode);
    }

    private static void PrepareSmartPortCall(FakeCpu cpu, byte command, ushort parameterListAddress, bool isExtended = false, byte stackPointer = 0xFD)
    {
        const ushort returnAddress = 0x2002;
        cpu.Registers.SP.SetByte(stackPointer);
        cpu.Write8(StackSlot(stackPointer, 1), (byte)(returnAddress & 0xFF));
        cpu.Write8(StackSlot(stackPointer, 2), (byte)((returnAddress >> 8) & 0xFF));
        cpu.Write8((ushort)(returnAddress + 1), command);
        cpu.Write8((ushort)(returnAddress + 2), (byte)(parameterListAddress & 0xFF));
        cpu.Write8((ushort)(returnAddress + 3), (byte)((parameterListAddress >> 8) & 0xFF));
        if (isExtended)
        {
            cpu.Write8((ushort)(returnAddress + 4), 0x00);
            cpu.Write8((ushort)(returnAddress + 5), 0x00);
        }
    }

    private static void WriteStatusParameters(FakeCpu cpu, ushort list, byte unit, ushort buffer, byte statusCode)
    {
        cpu.Write8(list, 3);
        cpu.Write8((ushort)(list + 1), unit);
        cpu.Write8((ushort)(list + 2), (byte)(buffer & 0xFF));
        cpu.Write8((ushort)(list + 3), (byte)((buffer >> 8) & 0xFF));
        cpu.Write8((ushort)(list + 4), statusCode);
    }

    private static void WriteReadWriteParameters(FakeCpu cpu, ushort list, byte unit, ushort buffer, int block)
    {
        cpu.Write8(list, 3);
        cpu.Write8((ushort)(list + 1), unit);
        cpu.Write8((ushort)(list + 2), (byte)(buffer & 0xFF));
        cpu.Write8((ushort)(list + 3), (byte)((buffer >> 8) & 0xFF));
        cpu.Write8((ushort)(list + 4), (byte)(block & 0xFF));
        cpu.Write8((ushort)(list + 5), (byte)((block >> 8) & 0xFF));
        cpu.Write8((ushort)(list + 6), (byte)((block >> 16) & 0xFF));
    }

    private static void WriteExtendedStatusParameters(FakeCpu cpu, ushort list, byte unit, ushort buffer, byte statusCode)
    {
        cpu.Write8(list, 3);
        cpu.Write8((ushort)(list + 1), unit);
        cpu.Write8((ushort)(list + 2), (byte)(buffer & 0xFF));
        cpu.Write8((ushort)(list + 3), (byte)((buffer >> 8) & 0xFF));
        cpu.Write8((ushort)(list + 4), 0x00);
        cpu.Write8((ushort)(list + 5), 0x00);
        cpu.Write8((ushort)(list + 6), statusCode);
    }

    private static void WriteExtendedReadWriteParameters(FakeCpu cpu, ushort list, byte unit, ushort buffer, uint block)
    {
        cpu.Write8(list, 3);
        cpu.Write8((ushort)(list + 1), unit);
        cpu.Write8((ushort)(list + 2), (byte)(buffer & 0xFF));
        cpu.Write8((ushort)(list + 3), (byte)((buffer >> 8) & 0xFF));
        cpu.Write8((ushort)(list + 4), 0x00);
        cpu.Write8((ushort)(list + 5), 0x00);
        cpu.Write8((ushort)(list + 6), (byte)(block & 0xFF));
        cpu.Write8((ushort)(list + 7), (byte)((block >> 8) & 0xFF));
        cpu.Write8((ushort)(list + 8), (byte)((block >> 16) & 0xFF));
        cpu.Write8((ushort)(list + 9), (byte)((block >> 24) & 0xFF));
    }

    private static void WriteControlParameters(FakeCpu cpu, ushort list, byte unit, byte controlCode)
    {
        cpu.Write8(list, 3);
        cpu.Write8((ushort)(list + 1), unit);
        cpu.Write8((ushort)(list + 2), 0x00);
        cpu.Write8((ushort)(list + 3), 0x00);
        cpu.Write8((ushort)(list + 4), controlCode);
    }

    private static void WriteExtendedControlParameters(FakeCpu cpu, ushort list, byte unit, byte controlCode)
    {
        cpu.Write8(list, 3);
        cpu.Write8((ushort)(list + 1), unit);
        cpu.Write8((ushort)(list + 2), 0x00);
        cpu.Write8((ushort)(list + 3), 0x00);
        cpu.Write8((ushort)(list + 4), 0x00);
        cpu.Write8((ushort)(list + 5), 0x00);
        cpu.Write8((ushort)(list + 6), controlCode);
    }

    private static void WriteCountedUnit(FakeCpu cpu, ushort list, byte count, byte unit)
    {
        cpu.Write8(list, count);
        cpu.Write8((ushort)(list + 1), unit);
    }

    private static ushort StackSlot(byte stackPointer, int offset)
        => (ushort)(0x0100 + ((stackPointer + offset) & 0xFF));

    private static ushort ReadStackedReturn(FakeCpu cpu, byte stackPointer)
    {
        byte low = cpu.Read8(StackSlot(stackPointer, 1));
        byte high = cpu.Read8(StackSlot(stackPointer, 2));
        return (ushort)(low | (high << 8));
    }

    private static ulong CyclesFor(
        BlockTimingOptions timing,
        byte command,
        Action<FakeCpu, ushort> writeParameters,
        byte? expectedError = null,
        bool readOnly = false)
    {
        const ushort list = 0x3000;
        var cpu = new FakeCpu();
        var runtime = CreateRuntime(timing);
        var media = new FakeBlockMedia(blockCount: 4, isReadOnly: readOnly);
        media.SetBlock(0, CreatePattern(0x44));
        runtime.AddUnit(CreateDeclaration(unit: 1), media, "/tmp/cycles.po");
        cpu.SetMainSlice(0x4000, CreatePattern(0x20));
        PrepareSmartPortCall(cpu, command, list);
        writeParameters(cpu, list);
        TrapResult result = runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        if (expectedError is null)
        {
            AssertSuccess(cpu, result);
        }
        else
        {
            AssertFailure(cpu, expectedError.Value);
        }

        return result.CyclesConsumed.Value;
    }

    private static void SetProdosCommand(FakeCpu cpu, byte command, byte unitByte, ushort bufferAddress, ushort block)
    {
        cpu.Write8(0x42, command);
        cpu.Write8(0x43, unitByte);
        cpu.Write8(0x44, (byte)(bufferAddress & 0xFF));
        cpu.Write8(0x45, (byte)((bufferAddress >> 8) & 0xFF));
        cpu.Write8(0x46, (byte)(block & 0xFF));
        cpu.Write8(0x47, (byte)((block >> 8) & 0xFF));
    }

    private static byte[] CreatePattern(byte seed)
    {
        var bytes = new byte[512];
        for (int index = 0; index < bytes.Length; index++)
        {
            bytes[index] = (byte)(seed + index);
        }

        return bytes;
    }

    private static void AssertRejectedPointerReadsNothing(
        FakeCpu cpu,
        BlockDeviceRuntime runtime,
        LogCaptureSink sink,
        ushort list,
        ushort inlineBase,
        byte bank,
        byte top)
    {
        cpu.Reads.Clear();
        sink.Clear();
        PrepareSmartPortCall(cpu, SmartPortCommand.ExtendedRead, list, isExtended: true);
        WriteExtendedReadWriteParameters(cpu, list, unit: 1, buffer: 0x5000, block: 1);
        cpu.Write8((ushort)(inlineBase + 3), bank);
        cpu.Write8((ushort)(inlineBase + 4), top);
        cpu.FillMain(0x5000, 8, 0xA5);
        cpu.RecordReads = true;
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        cpu.RecordReads = false;

        ushort[] allowedReads = [0x01FE, 0x01FF, inlineBase, (ushort)(inlineBase + 1), (ushort)(inlineBase + 2), (ushort)(inlineBase + 3), (ushort)(inlineBase + 4)];
        Assert.Multiple(() =>
        {
            AssertFailure(cpu, SmartPortError.UnsupportedAddress);
            Assert.That(ReadStackedReturn(cpu, 0xFD), Is.EqualTo(0x2007));
            Assert.That(cpu.Reads, Is.EqualTo(allowedReads));
            Assert.That(cpu.GetMainSlice(0x5000, 8), Is.All.EqualTo(0xA5));
            Assert.That(cpu.GetMainSlice(0x0000, 16), Is.All.EqualTo(0xEE));
            Assert.That(
                sink.DebugMessages.Any(message => message.Contains("unit", StringComparison.Ordinal) && message.Contains("block", StringComparison.Ordinal)),
                Is.False);
        });
    }

    private static void AssertSuccess(FakeCpu cpu, TrapResult? result = null)
    {
        if (result.HasValue)
        {
            Assert.That(result.Value.Handled, Is.True);
            Assert.That(result.Value.ReturnMethod, Is.EqualTo(TrapReturnMethod.Rts));
        }

        Assert.Multiple(() =>
        {
            Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(0));
            Assert.That(cpu.Registers.P.IsCarrySet(), Is.False);
        });
    }

    private static void AssertFailure(FakeCpu cpu, byte errorCode)
    {
        Assert.Multiple(() =>
        {
            Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(errorCode));
            Assert.That(cpu.Registers.P.IsCarrySet(), Is.True);
        });
    }

    private static void AssertBankedWrite(FakeCpu cpu, BankScenario scenario, byte[] expected, byte mainFill, byte auxFill, byte languageFill)
    {
        if (scenario.Address == 0xD000)
        {
            Assert.Multiple(() =>
            {
                Assert.That(cpu.GetLanguageSlice(scenario.Address, 512), Is.EqualTo(expected));
                Assert.That(cpu.GetMainSlice(scenario.Address, 512), Is.All.EqualTo(mainFill));
            });
            return;
        }

        if (scenario.AuxWrite)
        {
            Assert.Multiple(() =>
            {
                Assert.That(cpu.GetAuxSlice(scenario.Address, 512), Is.EqualTo(expected));
                Assert.That(cpu.GetMainSlice(scenario.Address, 512), Is.All.EqualTo(mainFill));
            });
            return;
        }

        Assert.Multiple(() =>
        {
            Assert.That(cpu.GetMainSlice(scenario.Address, 512), Is.EqualTo(expected));
            Assert.That(cpu.GetAuxSlice(scenario.Address, 512), Is.All.EqualTo(auxFill));
            Assert.That(cpu.GetLanguageSlice(scenario.Address, 512), Is.All.EqualTo(languageFill));
        });
    }

    private static void AssertBankUnchanged(FakeCpu cpu, BankScenario scenario, byte mainFill, byte auxFill, byte languageFill)
    {
        if (scenario.Address == 0xD000)
        {
            Assert.That(cpu.GetMainSlice(scenario.Address, 512), Is.All.EqualTo(mainFill));
            return;
        }

        if (scenario.AuxWrite)
        {
            Assert.That(cpu.GetMainSlice(scenario.Address, 512), Is.All.EqualTo(mainFill));
            return;
        }

        Assert.That(cpu.GetAuxSlice(scenario.Address, 512), Is.All.EqualTo(auxFill));
        Assert.That(cpu.GetLanguageSlice(scenario.Address, 512), Is.All.EqualTo(languageFill));
    }

    private readonly record struct BankScenario(ushort Address, bool AuxRead, bool AuxWrite, bool LanguageRead, bool LanguageWrite);

    private sealed class LogCaptureSink : ILogEventSink
    {
        private readonly List<string> messages = [];

        public IReadOnlyList<string> DebugMessages => messages;

        public void Clear() => messages.Clear();

        public void Emit(LogEvent logEvent)
        {
            ArgumentNullException.ThrowIfNull(logEvent);
            if (logEvent.Level == LogEventLevel.Debug)
            {
                messages.Add(logEvent.RenderMessage());
            }
        }
    }

    private sealed class SparsePatternMedia : IBlockMedia
    {
        private readonly Dictionary<int, byte[]> blocks = [];

        public SparsePatternMedia(int blockCount)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(blockCount, 1);
            BlockCount = blockCount;
        }

        public int BlockSize => 512;

        public int BlockCount { get; }

        public bool IsReadOnly => false;

        public void ReadBlock(int blockIndex, Span<byte> destination)
        {
            ValidateBlock(blockIndex, destination.Length);
            if (!blocks.TryGetValue(blockIndex, out byte[]? data))
            {
                destination.Clear();
                return;
            }

            data.AsSpan().CopyTo(destination);
        }

        public void WriteBlock(int blockIndex, ReadOnlySpan<byte> source)
        {
            ValidateBlock(blockIndex, source.Length);
            blocks[blockIndex] = source.ToArray();
        }

        public void Flush()
        {
        }

        public void SetBlock(int blockIndex, byte[] block)
        {
            ValidateBlock(blockIndex, block.Length);
            blocks[blockIndex] = block.ToArray();
        }

        private void ValidateBlock(int blockIndex, int length)
        {
            if ((uint)blockIndex >= (uint)BlockCount)
            {
                throw new ArgumentOutOfRangeException(nameof(blockIndex));
            }

            if (length != BlockSize)
            {
                throw new ArgumentException("Expected 512-byte block.", nameof(length));
            }
        }
    }

    private sealed class FakeBlockMedia : IBlockMedia
    {
        private readonly byte[][] blocks;

        public FakeBlockMedia(int blockCount, bool isReadOnly = false)
        {
            blocks = new byte[blockCount][];
            for (int index = 0; index < blocks.Length; index++)
            {
                blocks[index] = new byte[512];
            }

            IsReadOnly = isReadOnly;
        }

        public int BlockSize => 512;

        public int BlockCount => blocks.Length;

        public bool IsReadOnly { get; }

        public void ReadBlock(int blockIndex, Span<byte> destination)
        {
            ValidateBlockIndex(blockIndex);
            if (destination.Length != 512)
            {
                throw new ArgumentOutOfRangeException(nameof(destination));
            }

            blocks[blockIndex].AsSpan().CopyTo(destination);
        }

        public void WriteBlock(int blockIndex, ReadOnlySpan<byte> source)
        {
            ValidateBlockIndex(blockIndex);
            if (source.Length != 512)
            {
                throw new ArgumentOutOfRangeException(nameof(source));
            }

            if (IsReadOnly)
            {
                throw new InvalidOperationException("Read only media.");
            }

            source.CopyTo(blocks[blockIndex]);
        }

        public void Flush()
        {
        }

        public void SetBlock(int blockIndex, ReadOnlySpan<byte> source)
        {
            ValidateBlockIndex(blockIndex);
            source.CopyTo(blocks[blockIndex]);
        }

        public byte[] GetBlock(int blockIndex)
        {
            ValidateBlockIndex(blockIndex);
            return blocks[blockIndex].ToArray();
        }

        private void ValidateBlockIndex(int blockIndex)
        {
            if (blockIndex < 0 || blockIndex >= blocks.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(blockIndex));
            }
        }
    }

    private sealed class ThrowingReadMedia : IBlockMedia
    {
        private readonly Exception exception;
        private readonly bool throwOnWrite;

        public ThrowingReadMedia(int blockCount, Exception exception, bool throwOnWrite = false)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(blockCount, 1);
            this.exception = exception;
            this.throwOnWrite = throwOnWrite;
            BlockCount = blockCount;
        }

        public int BlockSize => 512;

        public int BlockCount { get; }

        public bool IsReadOnly => false;

        public void ReadBlock(int blockIndex, Span<byte> destination) => throw exception;

        public void WriteBlock(int blockIndex, ReadOnlySpan<byte> source)
        {
            if (source.Length != 512)
            {
                throw new ArgumentOutOfRangeException(nameof(source));
            }

            if (throwOnWrite)
            {
                throw exception;
            }
        }

        public void Flush()
        {
        }
    }

    private sealed class StubBlockMedia : IBlockMedia
    {
        public StubBlockMedia(int blockSize, int blockCount)
        {
            BlockSize = blockSize;
            BlockCount = blockCount;
        }

        public int BlockSize { get; }

        public int BlockCount { get; }

        public bool IsReadOnly => false;

        public void ReadBlock(int blockIndex, Span<byte> destination) => throw new NotSupportedException();

        public void WriteBlock(int blockIndex, ReadOnlySpan<byte> source) => throw new NotSupportedException();

        public void Flush()
        {
        }
    }

    private sealed class FlushCountingMedia : IBlockMedia
    {
        private readonly byte[] block = new byte[512];

        public FlushCountingMedia(int blockCount)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(blockCount, 1);
            BlockCount = blockCount;
        }

        public int BlockSize => 512;

        public int BlockCount { get; }

        public bool IsReadOnly => false;

        public int FlushCount { get; private set; }

        public void ReadBlock(int blockIndex, Span<byte> destination)
        {
            block.AsSpan().CopyTo(destination);
        }

        public void WriteBlock(int blockIndex, ReadOnlySpan<byte> source)
        {
            source.CopyTo(block);
        }

        public void Flush()
        {
            FlushCount++;
        }
    }

    private sealed class FlushThrowingMedia : IBlockMedia
    {
        private readonly byte[] block = new byte[512];

        public FlushThrowingMedia(int blockCount)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(blockCount, 1);
            BlockCount = blockCount;
        }

        public int BlockSize => 512;

        public int BlockCount { get; }

        public bool IsReadOnly => false;

        public void ReadBlock(int blockIndex, Span<byte> destination)
        {
            block.AsSpan().CopyTo(destination);
        }

        public void WriteBlock(int blockIndex, ReadOnlySpan<byte> source)
        {
            source.CopyTo(block);
        }

        public void Flush() => throw new IOException("flush failed");
    }

    private sealed class DisposeThrowingMedia : IBlockMedia
    {
        private readonly byte[] block = new byte[512];

        public DisposeThrowingMedia(int blockCount)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(blockCount, 1);
            BlockCount = blockCount;
        }

        public int BlockSize => 512;

        public int BlockCount { get; }

        public bool IsReadOnly => false;

        public void ReadBlock(int blockIndex, Span<byte> destination)
        {
            block.AsSpan().CopyTo(destination);
        }

        public void WriteBlock(int blockIndex, ReadOnlySpan<byte> source)
        {
            source.CopyTo(block);
        }

        public void Flush() => throw new ObjectDisposedException(nameof(DisposeThrowingMedia));
    }

    private sealed class UnauthorizedFlushMedia : IBlockMedia
    {
        private readonly byte[] block = new byte[512];

        public UnauthorizedFlushMedia(int blockCount)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(blockCount, 1);
            BlockCount = blockCount;
        }

        public int BlockSize => 512;

        public int BlockCount { get; }

        public bool IsReadOnly => false;

        public void ReadBlock(int blockIndex, Span<byte> destination)
        {
            block.AsSpan().CopyTo(destination);
        }

        public void WriteBlock(int blockIndex, ReadOnlySpan<byte> source)
        {
            source.CopyTo(block);
        }

        public void Flush() => throw new UnauthorizedAccessException("flush unauthorized");
    }

    private sealed class CallbackReadMedia : IBlockMedia
    {
        private readonly Action onRead;
        private readonly byte[] block = new byte[512];

        public CallbackReadMedia(int blockCount, Action onRead)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(blockCount, 1);
            ArgumentNullException.ThrowIfNull(onRead);
            BlockCount = blockCount;
            this.onRead = onRead;
        }

        public int BlockSize => 512;

        public int BlockCount { get; }

        public bool IsReadOnly => false;

        public void ReadBlock(int blockIndex, Span<byte> destination)
        {
            onRead();
            block.AsSpan().CopyTo(destination);
        }

        public void WriteBlock(int blockIndex, ReadOnlySpan<byte> source)
        {
            source.CopyTo(block);
        }

        public void Flush()
        {
        }
    }

    private sealed class FakeCpu : ICpu
    {
        private readonly byte[] main = new byte[0x10000];
        private readonly byte[] auxiliary = new byte[0x10000];
        private readonly byte[] languageCard = new byte[0x10000];
        private Registers registers = new();
        private ulong cycleCount;

        public bool AuxiliaryReadEnabled { get; set; }

        public bool AuxiliaryWriteEnabled { get; set; }

        public bool LanguageCardReadEnabled { get; set; }

        public bool LanguageCardWriteEnabled { get; set; }

        public ushort? ThrowOnReadAddress { get; set; }

        public ushort? ThrowOnWriteAddress { get; set; }

        public bool RecordReads { get; set; }

        public List<ushort> Reads { get; } = [];

        public CpuCapabilities Capabilities => CpuCapabilities.Base6502 | CpuCapabilities.Supports65C02Instructions;

        public ref Registers Registers => ref registers;

        public InstructionTrace Trace { get; set; }

        public bool Halted => false;

        public HaltState HaltReason { get; set; }

        public bool IsWaitingForInterrupt => false;

        public bool IsDebuggerAttached => false;

        public bool IsStopRequested => false;

        public Addr? LastRetiredInstruction => null;

        public byte Read8(Addr address)
        {
            int offset = (int)(address & 0xFFFF);
            if (RecordReads)
            {
                Reads.Add((ushort)offset);
            }

            if (ThrowOnReadAddress.HasValue && offset == ThrowOnReadAddress.Value)
            {
                throw new InvalidOperationException("Simulated read fault.");
            }

            if (offset is >= 0x0200 and <= 0xBFFF && AuxiliaryReadEnabled)
            {
                return auxiliary[offset];
            }

            if (offset is >= 0xD000 and <= 0xFFFF && LanguageCardReadEnabled)
            {
                return languageCard[offset];
            }

            return main[offset];
        }

        public void Write8(Addr address, byte value)
        {
            int offset = (int)(address & 0xFFFF);
            if (ThrowOnWriteAddress.HasValue && offset == ThrowOnWriteAddress.Value)
            {
                throw new InvalidOperationException("Simulated write fault.");
            }

            if (offset is >= 0x0200 and <= 0xBFFF && AuxiliaryWriteEnabled)
            {
                auxiliary[offset] = value;
                return;
            }

            if (offset is >= 0xD000 and <= 0xFFFF && LanguageCardWriteEnabled)
            {
                languageCard[offset] = value;
                return;
            }

            main[offset] = value;
        }

        public byte Peek8(Addr address) => Read8(address);

        public void Poke8(Addr address, byte value) => Write8(address, value);

        public Word Read16(Addr address)
        {
            byte low = Read8(address);
            byte high = Read8((address + 1) & 0xFFFF);
            return (Word)(low | (high << 8));
        }

        public void Write16(Addr address, Word value)
        {
            Write8(address, (byte)(value & 0xFF));
            Write8((address + 1) & 0xFFFF, (byte)((value >> 8) & 0xFF));
        }

        public DWord ReadValue(Addr address, byte sizeInBits)
            => sizeInBits switch
            {
                8 => Read8(address),
                16 => Read16(address),
                _ => throw new NotSupportedException(),
            };

        public void WriteValue(Addr address, DWord value, byte sizeInBits)
        {
            switch (sizeInBits)
            {
                case 8:
                    Write8(address, (byte)value);
                    return;
                case 16:
                    Write16(address, (Word)value);
                    return;
                default:
                    throw new NotSupportedException();
            }
        }

        public Addr PushByte(Addr stackBase = 0)
        {
            byte stackPointer = registers.SP.GetByte();
            registers.SP.SetByte((byte)(stackPointer - 1));
            return (stackBase + stackPointer) & 0xFFFF;
        }

        public Addr PopByte(Addr stackBase = 0)
        {
            byte stackPointer = registers.SP.GetByte();
            stackPointer++;
            registers.SP.SetByte(stackPointer);
            return (stackBase + stackPointer) & 0xFFFF;
        }

        public CpuStepResult Step() => throw new NotSupportedException();

        public void Execute(uint startAddress) => throw new NotSupportedException();

        public void Reset() => throw new NotSupportedException();

        public Registers GetRegisters() => registers;

        public ulong GetCycles() => cycleCount;

        public void SetCycles(ulong cycles) => cycleCount = cycles;

        public void SignalIRQ() => throw new NotSupportedException();

        public void SignalNMI() => throw new NotSupportedException();

        public void AttachDebugger(IDebugStepListener listener) => throw new NotSupportedException();

        public void DetachDebugger() => throw new NotSupportedException();

        public void SetPC(Addr address) => registers.PC.SetAddr(address);

        public Addr GetPC() => registers.PC.GetAddr();

        public void RequestStop() => throw new NotSupportedException();

        public void ClearStopRequest() => throw new NotSupportedException();

        public void FillMain(ushort address, int length, byte value) => FillWrapped(main, address, length, value);

        public void FillAux(ushort address, int length, byte value) => FillWrapped(auxiliary, address, length, value);

        public void FillLanguage(ushort address, int length, byte value) => FillWrapped(languageCard, address, length, value);

        public byte[] GetMainSlice(ushort address, int length) => CopyWrapped(main, address, length);

        public byte[] GetAuxSlice(ushort address, int length) => CopyWrapped(auxiliary, address, length);

        public byte[] GetLanguageSlice(ushort address, int length) => CopyWrapped(languageCard, address, length);

        public void SetMainSlice(ushort address, ReadOnlySpan<byte> source) => WriteWrapped(main, address, source);

        public void SetActiveBankSlice(ushort address, ReadOnlySpan<byte> source)
        {
            for (int index = 0; index < source.Length; index++)
            {
                int offset = (address + index) & 0xFFFF;
                if (offset is >= 0xD000 and <= 0xFFFF && LanguageCardWriteEnabled)
                {
                    languageCard[offset] = source[index];
                    continue;
                }

                if (offset is >= 0x0200 and <= 0xBFFF && AuxiliaryWriteEnabled)
                {
                    auxiliary[offset] = source[index];
                    continue;
                }

                main[offset] = source[index];
            }
        }

        private static void FillWrapped(byte[] memory, ushort address, int length, byte value)
        {
            for (int index = 0; index < length; index++)
            {
                memory[(address + index) & 0xFFFF] = value;
            }
        }

        private static byte[] CopyWrapped(byte[] memory, ushort address, int length)
        {
            var bytes = new byte[length];
            for (int index = 0; index < length; index++)
            {
                bytes[index] = memory[(address + index) & 0xFFFF];
            }

            return bytes;
        }

        private static void WriteWrapped(byte[] memory, ushort address, ReadOnlySpan<byte> source)
        {
            for (int index = 0; index < source.Length; index++)
            {
                memory[(address + index) & 0xFFFF] = source[index];
            }
        }
    }
}