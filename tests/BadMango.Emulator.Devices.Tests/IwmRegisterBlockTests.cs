// <copyright file="IwmRegisterBlockTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Interfaces.Signaling;
using BadMango.Emulator.Storage.Backends;
using BadMango.Emulator.Storage.Formats;
using BadMango.Emulator.Storage.Gcr;
using BadMango.Emulator.Storage.Media;

using Moq;

using Serilog;

/// <summary>
/// Soft-switch, mode-register, host-binding, nibble-read, and nibble-write tests
/// for <see cref="IwmRegisterBlock"/>.
/// Media is a synthetic temp nibble image, created and removed in <c>try</c> / <c>finally</c>.
/// </summary>
[TestFixture]
public class IwmRegisterBlockTests
{
    /// <summary>
    /// Phase-on and phase-off accesses step one supplied drive and arm head settle.
    /// </summary>
    [Test]
    public void PhaseStepping_OneDrive_MovesTheHeadThroughTheSoftSwitches()
    {
        using var logger = NewLogger();
        var block = new IwmRegisterBlock(logger);
        var access = Access();
        WithDrives(logger, count: 1, protectFirst: false, drives =>
        {
            block.SupplyDrives(drives);
            var drive = drives[0];

            Pulse(block, drive, direction: 1, in access);
            Assert.Multiple(() =>
            {
                Assert.That(drive.QuarterTrack, Is.EqualTo(2));
                Assert.That(drive.PhaseLines, Is.EqualTo(1 << 1));
                Assert.That(drive.SettleUntil, Is.EqualTo((Cycle)(ulong)DiskIIController.DefaultTrackStepSettleCycles));
            });

            Pulse(block, drive, direction: 1, in access);
            Assert.That(drive.QuarterTrack, Is.EqualTo(4));

            Pulse(block, drive, direction: -1, in access);
            Assert.Multiple(() =>
            {
                Assert.That(drive.QuarterTrack, Is.EqualTo(2));
                Assert.That(drive.PhaseLines, Is.EqualTo(1 << 1));
            });
        });
    }

    /// <summary>
    /// With two drives, a phase access steps only the selected mechanism.
    /// </summary>
    [Test]
    public void PhaseStepping_TwoDrives_StepsOnlyTheSelectedDrive()
    {
        using var logger = NewLogger();
        var block = new IwmRegisterBlock(logger);
        var access = Access();
        WithDrives(logger, count: 2, protectFirst: false, drives =>
        {
            block.SupplyDrives(drives);
            Pulse(block, drives[0], direction: 1, in access);
            Pulse(block, drives[0], direction: 1, in access);
            Assert.That(drives[0].QuarterTrack, Is.EqualTo(4));
            Assert.That(drives[1].QuarterTrack, Is.EqualTo(0));

            block.Write(0x0B, 0, in access);
            Assert.That(block.SelectedDriveIndex, Is.EqualTo(1));
            Pulse(block, drives[1], direction: 1, in access);

            Assert.Multiple(() =>
            {
                Assert.That(drives[0].QuarterTrack, Is.EqualTo(4));
                Assert.That(drives[0].PhaseLines, Is.EqualTo(1 << 2));
                Assert.That(drives[1].QuarterTrack, Is.EqualTo(2));
                Assert.That(drives[1].PhaseLines, Is.EqualTo(1 << 1));
            });
        });
    }

    /// <summary>
    /// Motor enable follows the selected drive, and the sense line follows that drive's write-protect.
    /// </summary>
    [Test]
    public void MotorAndDriveSelect_SteerEnableAndSense()
    {
        using var logger = NewLogger();
        var block = new IwmRegisterBlock(logger);
        var access = Access();
        WithDrives(logger, count: 2, protectFirst: true, drives =>
        {
            block.SupplyDrives(drives);
            Assert.Multiple(() =>
            {
                Assert.That(block.Sense, Is.True);
                Assert.That(drives[0].DriveEnable, Is.False);
                Assert.That(drives[1].DriveEnable, Is.False);
            });

            block.Write(0x09, 0, in access);
            Assert.Multiple(() =>
            {
                Assert.That(block.IsMotorOn, Is.True);
                Assert.That(drives[0].DriveEnable, Is.True);
                Assert.That(drives[1].DriveEnable, Is.False);
                Assert.That(drives[0].SettleUntil, Is.EqualTo((Cycle)(ulong)DiskIIController.DefaultMotorSettleCycles));
            });

            block.Read(0x0B, in access);
            Assert.Multiple(() =>
            {
                Assert.That(block.SelectedDriveIndex, Is.EqualTo(1));
                Assert.That(block.Sense, Is.False);
                Assert.That(drives[0].DriveEnable, Is.False);
                Assert.That(drives[1].DriveEnable, Is.True);
            });

            block.Write(0x0A, 0, in access);
            Assert.Multiple(() =>
            {
                Assert.That(block.SelectedDriveIndex, Is.EqualTo(0));
                Assert.That(block.Sense, Is.True);
                Assert.That(drives[0].DriveEnable, Is.True);
                Assert.That(drives[1].DriveEnable, Is.False);
            });

            block.Write(0x08, 0, in access);
            Assert.Multiple(() =>
            {
                Assert.That(block.IsMotorOn, Is.False);
                Assert.That(drives[0].DriveEnable, Is.False);
                Assert.That(drives[1].DriveEnable, Is.False);
            });
        });
    }

    /// <summary>
    /// Deselect and a completed motor-off flush the outgoing mechanism. Selecting the
    /// current drive again does not.
    /// </summary>
    [Test]
    public void DriveSelectAndMotorStop_FlushTheOutgoingDrive()
    {
        using var logger = NewLogger();
        var block = new IwmRegisterBlock(logger);
        var access = Access();
        WithDrives(logger, count: 2, protectFirst: false, drives =>
        {
            block.SupplyDrives(drives);
            var outgoing = drives[0];
            var firstSlot = Dirty(outgoing, 0xD5);
            block.Write(0x0A, 0, in access);
            Assert.That(outgoing.IsTrackDirty, Is.True, "Selecting the drive that is already selected does not flush.");

            block.Write(0x0B, 0, in access);
            Assert.That(outgoing.IsTrackDirty, Is.False);
            AssertTrackByte(outgoing, firstSlot, 0xD5);

            block.Write(0x0A, 0, in access);
            block.Write(0x09, 0, in access);
            var secondSlot = Dirty(outgoing, 0xAA);
            block.Write(0x08, 0, in access);
            Assert.Multiple(() =>
            {
                Assert.That(block.IsMotorOn, Is.False);
                Assert.That(outgoing.IsTrackDirty, Is.False);
            });
            AssertTrackByte(outgoing, secondSlot, 0xAA);
        });
    }

    /// <summary>
    /// Enable drops on the motor-off access when no clock is bound, when the hold is zero,
    /// when the mode register disables the timer, and when the host rebinds the clock.
    /// </summary>
    [Test]
    public void MotorOff_DropsEnableImmediatelyWhenTheHoldCannotRun()
    {
        using var logger = NewLogger();
        var access = Access();
        WithDrives(logger, count: 1, protectFirst: false, drives =>
        {
            var drive = drives[0];
            var unclocked = new IwmRegisterBlock(logger);
            unclocked.SupplyDrives(drives);
            unclocked.Write(0x09, 0, in access);
            unclocked.Write(0x08, 0, in access);
            Assert.Multiple(() =>
            {
                Assert.That(unclocked.IsMotorOn, Is.False);
                Assert.That(unclocked.IsMotorOffPending, Is.False);
                Assert.That(drive.DriveEnable, Is.False);
            });

            var clock = NewClock();
            var zeroHold = new IwmRegisterBlock(logger, motorOffDelayCycles: 0);
            zeroHold.BindClock(clock.Context);
            zeroHold.SupplyDrives(drives);
            zeroHold.Write(0x09, 0, in access);
            zeroHold.Write(0x08, 0, in access);
            Assert.Multiple(() =>
            {
                Assert.That(zeroHold.IsMotorOn, Is.False);
                Assert.That(drive.DriveEnable, Is.False);
                Assert.That(clock.Scheduler.PendingEventCount, Is.Zero);
            });

            var disabled = new IwmRegisterBlock(logger, motorOffDelayCycles: 1000);
            disabled.BindClock(clock.Context);
            disabled.SupplyDrives(drives);
            disabled.Write(0x0D, 0, in access);
            disabled.Write(0x0F, (byte)IwmMode.TimerDisabled, in access);
            Assert.That(disabled.IsDiskIICompatible, Is.False);
            disabled.Write(0x09, 0, in access);
            disabled.Write(0x08, 0, in access);
            Assert.Multiple(() =>
            {
                Assert.That(disabled.Mode, Is.EqualTo(IwmMode.TimerDisabled));
                Assert.That(disabled.IsMotorOn, Is.False);
                Assert.That(drive.DriveEnable, Is.False);
                Assert.That(clock.Scheduler.PendingEventCount, Is.Zero);
            });

            var held = new IwmRegisterBlock(logger, motorOffDelayCycles: 1000);
            held.BindClock(clock.Context);
            held.SupplyDrives(drives);
            held.Write(0x09, 0, in access);
            held.Write(0x08, 0, in access);
            Assert.That(drive.DriveEnable, Is.True);
            held.BindClock(null);
            Assert.Multiple(() =>
            {
                Assert.That(held.IsMotorOn, Is.False);
                Assert.That(held.IsMotorOffPending, Is.False);
                Assert.That(drive.DriveEnable, Is.False);
            });
        });
    }

    /// <summary>
    /// In Disk II-compatible mode the motor-off access holds enable until the deadline.
    /// A motor-on access before then cancels the hold and does not arm a new spin-up.
    /// </summary>
    [Test]
    public void MotorOffTimer_HoldsEnableUntilTheDeadline_AndMotorOnCancelsIt()
    {
        using var logger = NewLogger();
        var access = Access();
        const int delay = 80;
        const int spinUp = 40;
        WithDrives(logger, count: 1, protectFirst: false, drives =>
        {
            var drive = drives[0];
            var clock = NewClock();
            var block = new IwmRegisterBlock(logger, motorSettleCycles: spinUp, motorOffDelayCycles: delay);
            block.BindClock(clock.Context);
            block.SupplyDrives(drives);

            block.Write(0x09, 0, in access);
            Assert.That(drive.SettleUntil, Is.EqualTo(new Cycle(spinUp)));
            clock.Scheduler.Advance(new Cycle(10));
            block.Write(0x08, 0, in access);
            Assert.Multiple(() =>
            {
                Assert.That(block.IsMotorOn, Is.True);
                Assert.That(block.IsMotorOffPending, Is.True);
                Assert.That(drive.DriveEnable, Is.True);
            });

            clock.Scheduler.Advance(new Cycle(delay - 11));
            Assert.That(drive.DriveEnable, Is.True, "The hold has not reached its deadline.");

            block.Write(0x09, 0, in access);
            Assert.Multiple(() =>
            {
                Assert.That(block.IsMotorOffPending, Is.False);
                Assert.That(block.IsMotorOn, Is.True);
                Assert.That(drive.DriveEnable, Is.True);
                Assert.That(drive.SettleUntil, Is.EqualTo(new Cycle(spinUp)));
            });

            clock.Scheduler.Advance(new Cycle(delay));
            Assert.That(drive.DriveEnable, Is.True, "Cancelling the hold leaves the platter spinning.");

            block.Write(0x08, 0, in access);
            clock.Scheduler.Advance(new Cycle(delay));
            Assert.Multiple(() =>
            {
                Assert.That(block.IsMotorOn, Is.False);
                Assert.That(block.IsMotorOffPending, Is.False);
                Assert.That(drive.DriveEnable, Is.False);
            });
        });
    }

    /// <summary>
    /// While the hold is counting, selecting the other drive moves enable onto it and
    /// arms that drive's spin-up. The original deadline still stops whichever drive is selected.
    /// </summary>
    [Test]
    public void DriveSelect_DuringTheHold_SteersEnableAndSettle()
    {
        using var logger = NewLogger();
        var access = Access();
        const int delay = 80;
        const int spinUp = 40;
        WithDrives(logger, count: 2, protectFirst: false, drives =>
        {
            var clock = NewClock();
            var block = new IwmRegisterBlock(logger, motorSettleCycles: spinUp, motorOffDelayCycles: delay);
            block.BindClock(clock.Context);
            block.SupplyDrives(drives);
            block.Write(0x09, 0, in access);
            clock.Scheduler.Advance(new Cycle(10));
            block.Write(0x08, 0, in access);
            block.Write(0x0B, 0, in access);

            Assert.Multiple(() =>
            {
                Assert.That(drives[0].DriveEnable, Is.False);
                Assert.That(drives[1].DriveEnable, Is.True);
                Assert.That(drives[1].SettleUntil, Is.EqualTo(new Cycle(10 + spinUp)));
                Assert.That(drives[1].LastUpdateCycle, Is.EqualTo(new Cycle(10)));
                Assert.That(block.IsMotorOffPending, Is.True);
            });

            clock.Scheduler.Advance(new Cycle(delay - 1));
            Assert.That(drives[1].DriveEnable, Is.True);
            clock.Scheduler.Advance(new Cycle(1));
            Assert.Multiple(() =>
            {
                Assert.That(block.IsMotorOn, Is.False);
                Assert.That(drives[0].DriveEnable, Is.False);
                Assert.That(drives[1].DriveEnable, Is.False);
            });
        });
    }

    /// <summary>
    /// Q6 and Q7 accesses change latch state. With no clock bound, a Q6-low / Q7-low read
    /// returns the nibble under the head and leaves the spin position alone. Write-protect
    /// reads return the sense bit, and a write-load byte is not stored in the mode register.
    /// </summary>
    [Test]
    public void Q6Q7_UpdateLatches_DataReadReturnsTheNibble_WriteProtectReturnsSense()
    {
        using var logger = NewLogger();
        var block = new IwmRegisterBlock(logger);
        var access = Access();
        WithDrives(logger, count: 1, protectFirst: true, drives =>
        {
            var drive = drives[0];
            block.SupplyDrives(drives);
            block.Write(0x09, 0, in access);
            Assert.Multiple(() =>
            {
                Assert.That(block.IsQ6High, Is.False);
                Assert.That(block.IsQ7High, Is.False);
                Assert.That(block.IsDiskIICompatible, Is.True);
            });

            Assert.That(block.Read(0x0C, in access), Is.EqualTo(0x80));
            Assert.That(block.IsQ6High, Is.False);

            block.Write(0x0D, 0, in access);
            Assert.That(block.IsQ6High, Is.True);
            block.Write(0x0F, 0x3F, in access);
            Assert.Multiple(() =>
            {
                Assert.That(block.IsQ7High, Is.True);
                Assert.That(block.IsDiskIICompatible, Is.True);
                Assert.That(drive.WriteRequest, Is.True);
            });

            block.Write(0x0E, 0, in access);
            Assert.That(block.IsQ7High, Is.False);
            Assert.That(block.IsQ6High, Is.True);
            Assert.That(drive.WriteRequest, Is.False);
            var sensed = block.Read(0x0D, in access);
            Assert.Multiple(() =>
            {
                Assert.That(block.Sense, Is.True);
                Assert.That(sensed, Is.EqualTo(0x80));
            });

            block.Write(0x0C, 0, in access);
            block.Write(0x0E, 0, in access);
            var sample = drive.ReadData(null);
            var dataPath = block.Read(0x0C, in access);
            Assert.Multiple(() =>
            {
                Assert.That(block.IsQ6High, Is.False);
                Assert.That(block.IsQ7High, Is.False);
                Assert.That(sample.Data, Is.EqualTo(0x80));
                Assert.That(dataPath, Is.EqualTo(sample.Data));
                Assert.That(dataPath, Is.Not.EqualTo(IwmRegisterBlock.DataPathPlaceholder));
                Assert.That(drive.SpinPosition, Is.EqualTo(0));
            });

            // A side-effect-free read in read mode returns the latch and does not strobe.
            var peek = Access(AccessFlags.NoSideEffects);
            for (var offset = 0; offset < IwmRegisterBlock.RegisterCount; offset++)
            {
                Assert.That(block.Read((byte)offset, in peek), Is.EqualTo(0x80));
            }

            Assert.That(block.IsQ6High, Is.False);
            Assert.That(drive.QuarterTrack, Is.EqualTo(0));
        });
    }

    /// <summary>
    /// The mode register loads from a Q6=1, Q7=1 write only while enable is clear.
    /// Reset returns Disk II-compatible mode, including the motor-off hold, after that write.
    /// </summary>
    [Test]
    public void ModeRegister_LoadsOnlyWhileEnableIsClear_AndResetRestoresDiskIIMode()
    {
        using var logger = NewLogger();
        var access = Access();
        const int delay = 50;
        WithDrives(logger, count: 1, protectFirst: false, drives =>
        {
            var drive = drives[0];
            var clock = NewClock();
            var block = new IwmRegisterBlock(logger, motorOffDelayCycles: delay);
            block.BindClock(clock.Context);
            block.SupplyDrives(drives);
            Assert.That(block.IsDiskIICompatible, Is.True);

            block.Write(0x0D, 0x89, in access);
            Assert.That(block.Read(0x0F, in access), Is.EqualTo(0xFF), "Motor off in write mode is the floating bus.");
            Assert.Multiple(() =>
            {
                Assert.That(block.IsQ6High, Is.True);
                Assert.That(block.IsQ7High, Is.True);
                Assert.That(block.IsDiskIICompatible, Is.True);
            });

            block.Write(0x0F, 0x89, in access);
            Assert.Multiple(() =>
            {
                Assert.That((byte)block.Mode, Is.EqualTo(0x89));
                Assert.That(block.IsDiskIICompatible, Is.False);
            });

            Pulse(block, drive, direction: 1, in access);
            block.Write(0x0B, 0, in access);
            block.Write(0x09, 0, in access);
            block.Write(0x0F, (byte)IwmMode.TimerDisabled, in access);
            Assert.Multiple(() =>
            {
                Assert.That((byte)block.Mode, Is.EqualTo(0x89), "Enable is asserted, so the byte is a write-load.");
                Assert.That(drive.IsTrackDirty, Is.False, "Write-load stores the latch. The strobe is offset $C.");
            });

            block.Reset();
            Assert.Multiple(() =>
            {
                Assert.That(block.IsDiskIICompatible, Is.True);
                Assert.That(block.Mode, Is.EqualTo(IwmMode.None));
                Assert.That(block.IsQ6High, Is.False);
                Assert.That(block.IsQ7High, Is.False);
                Assert.That(block.IsMotorOn, Is.False);
                Assert.That(block.IsMotorOffPending, Is.False);
                Assert.That(block.SelectedDriveIndex, Is.EqualTo(0));
                Assert.That(drive.DriveEnable, Is.False);
                Assert.That(drive.QuarterTrack, Is.EqualTo(0));
                Assert.That(drive.PhaseLines, Is.EqualTo(0));
            });

            block.Write(0x09, 0, in access);
            block.Write(0x08, 0, in access);
            Assert.That(drive.DriveEnable, Is.True, "Reset restored the Disk II motor-off hold.");
            clock.Scheduler.Advance(new Cycle(delay - 1));
            Assert.That(drive.DriveEnable, Is.True);
            clock.Scheduler.Advance(new Cycle(1));
            Assert.That(drive.DriveEnable, Is.False);
        });
    }

    /// <summary>
    /// Test mode lets a mode write land while the motor-off timer is still holding enable.
    /// Setting the timer-disabled bit then drops that hold.
    /// </summary>
    [Test]
    public void TestMode_AllowsAModeWriteWhileTheTimerHoldsEnable()
    {
        using var logger = NewLogger();
        var access = Access();
        const int delay = 200;
        WithDrives(logger, count: 1, protectFirst: false, drives =>
        {
            var drive = drives[0];
            var clock = NewClock();
            var block = new IwmRegisterBlock(logger, motorOffDelayCycles: delay);
            block.BindClock(clock.Context);
            block.SupplyDrives(drives);

            block.Write(0x0D, 0, in access);
            block.Write(0x0F, (byte)IwmMode.TestMode, in access);
            block.Write(0x09, 0, in access);
            block.Write(0x08, 0, in access);
            Assert.Multiple(() =>
            {
                Assert.That(block.IsMotorOffPending, Is.True);
                Assert.That(drive.DriveEnable, Is.True);
            });

            // Test mode is already set, so this write is accepted while the hold still asserts enable.
            block.Write(0x0F, (byte)(IwmMode.TestMode | IwmMode.TimerDisabled), in access);
            Assert.Multiple(() =>
            {
                Assert.That(block.Mode, Is.EqualTo(IwmMode.TestMode | IwmMode.TimerDisabled));
                Assert.That(block.IsDiskIICompatible, Is.False);
                Assert.That(block.IsMotorOn, Is.False);
                Assert.That(block.IsMotorOffPending, Is.False);
                Assert.That(drive.DriveEnable, Is.False);
            });

            clock.Scheduler.Advance(new Cycle(delay));
            Assert.That(drive.DriveEnable, Is.False);
        });
    }

    /// <summary>
    /// A mode write that completes by raising Q6, rather than Q7, is stored the same way.
    /// While the hold is counting and test mode is clear, the same shape is ignored.
    /// </summary>
    [Test]
    public void ModeRegister_AlsoLoadsWhenQ6CompletesThePair_AndTheHoldBlocksIt()
    {
        using var logger = NewLogger();
        var access = Access();
        WithDrives(logger, count: 1, protectFirst: false, drives =>
        {
            var block = new IwmRegisterBlock(logger, motorOffDelayCycles: 100);
            var clock = NewClock();
            block.BindClock(clock.Context);
            block.SupplyDrives(drives);

            block.Write(0x0F, (byte)IwmMode.FastBitCell, in access);
            Assert.That(block.IsDiskIICompatible, Is.True, "Q7 alone does not select the mode register.");
            block.Write(0x0D, (byte)IwmMode.FastBitCell, in access);
            Assert.That(block.Mode, Is.EqualTo(IwmMode.FastBitCell));

            block.Reset();
            block.Write(0x09, 0, in access);
            block.Write(0x08, 0, in access);
            Assert.That(block.IsMotorOffPending, Is.True);
            block.Write(0x0F, 0, in access);
            block.Write(0x0D, (byte)IwmMode.FastBitCell, in access);
            Assert.Multiple(() =>
            {
                Assert.That(block.IsQ6High, Is.True);
                Assert.That(block.IsQ7High, Is.True);
                Assert.That(block.IsDiskIICompatible, Is.True);
            });
        });
    }

    /// <summary>
    /// At most two drives. A third mechanism, a repeated instance, a null entry, and a
    /// drive index outside 0..1 are rejected and leave the previous selection in place.
    /// </summary>
    [Test]
    public void SupplyAndSelect_RejectMoreThanTwoDrives()
    {
        using var logger = NewLogger();
        var access = Access();
        var block = new IwmRegisterBlock(logger);
        var first = BareDrive(logger, 0);
        var second = BareDrive(logger, 1);
        var extra = BareDrive(logger, 2);

        block.Write(0x09, 0, in access);
        block.SupplyDrives([first]);
        Assert.That(first.DriveEnable, Is.True);

        block.SupplyDrives([first, second]);
        block.Write(0x0B, 0, in access);
        Assert.Multiple(() =>
        {
            Assert.That(IwmRegisterBlock.DriveCountValue, Is.EqualTo(2));
            Assert.That(block.SelectedDriveIndex, Is.EqualTo(1));
            Assert.That(second.DriveEnable, Is.True);
            Assert.That(first.DriveEnable, Is.False);
        });

        Assert.Throws<ArgumentOutOfRangeException>(() => block.SupplyDrives([first, second, extra]));
        Assert.Throws<ArgumentException>(() => block.SupplyDrives([first, first]));
        Assert.Throws<ArgumentNullException>(() => block.SupplyDrives(null!));
        Assert.Throws<ArgumentNullException>(() => block.SupplyDrives([first, null!]));
        Assert.Multiple(() =>
        {
            Assert.That(second.DriveEnable, Is.True);
            Assert.That(extra.DriveEnable, Is.False);
            Assert.That(block.SelectedDriveIndex, Is.EqualTo(1));
        });

        Assert.Throws<ArgumentOutOfRangeException>(() => block.SelectDrive(2));
        Assert.Throws<ArgumentOutOfRangeException>(() => block.SelectDrive(-1));
        Assert.That(block.SelectedDriveIndex, Is.EqualTo(1));

        block.SupplyDrives([]);
        Assert.Multiple(() =>
        {
            Assert.That(block.IsMotorOn, Is.True);
            Assert.That(block.SelectedDriveIndex, Is.EqualTo(1));
            Assert.That(second.DriveEnable, Is.False);
            Assert.That(block.Sense, Is.False);
        });
    }

    /// <summary>
    /// A side-effect-free read or write does not step, run the motor, or move Q6/Q7.
    /// </summary>
    [Test]
    public void SideEffectFreeAccess_DoesNotChangeLatchesOrTheHead()
    {
        using var logger = NewLogger();
        var block = new IwmRegisterBlock(logger);
        var peek = Access(AccessFlags.NoSideEffects);
        WithDrives(logger, count: 1, protectFirst: false, drives =>
        {
            var drive = drives[0];
            block.SupplyDrives(drives);
            Assert.That(block.Read(0x03, in peek), Is.EqualTo(0xFF), "Motor off in read mode is the floating bus.");
            block.Write(0x09, 0, in peek);
            block.Write(0x0D, 0, in peek);
            block.Write(0x0F, (byte)IwmMode.LatchMode, in peek);

            Assert.Multiple(() =>
            {
                Assert.That(drive.QuarterTrack, Is.EqualTo(0));
                Assert.That(drive.PhaseLines, Is.EqualTo(0));
                Assert.That(drive.DriveEnable, Is.False);
                Assert.That(block.IsMotorOn, Is.False);
                Assert.That(block.IsQ6High, Is.False);
                Assert.That(block.IsQ7High, Is.False);
                Assert.That(block.IsDiskIICompatible, Is.True);
            });
        });
    }

    /// <summary>
    /// Motor-off data-path reads return the configured floating-bus byte.
    /// </summary>
    [Test]
    public void DataRead_MotorOff_WithFloatingBusSource_ReturnsFloatingByte()
    {
        using var logger = NewLogger();
        var source = new Mock<IFloatingBusSource>();
        source.Setup(s => s.ReadFloatingBus(It.IsAny<ulong>())).Returns(0x99);

        var context = new Mock<IEventContext>();
        context.Setup(c => c.GetComponent<IFloatingBusSource>()).Returns(source.Object);

        var block = new IwmRegisterBlock(logger);
        block.BindClock(context.Object);
        var access = Access();

        byte result = block.Read(0x03, in access);

        Assert.That(result, Is.EqualTo(0x99));
    }

    /// <summary>
    /// The host installs the handlers. Slot 3 receives them; slot 6 is left alone.
    /// </summary>
    [Test]
    public void AttachToIoPage_MapsTheBlockOntoTheHostSlot()
    {
        using var logger = NewLogger();
        var block = new IwmRegisterBlock(logger);
        var access = Access();
        WithDrives(logger, count: 2, protectFirst: false, drives =>
        {
            block.SupplyDrives(drives);
            var handlers = new SlotIOHandlers();
            block.AttachToIoPage(handlers);
            var dispatcher = new IOPageDispatcher();
            dispatcher.InstallSlotHandlers(3, handlers);

            // Motor-on leaves Q6 and Q7 low. No clock is bound, so the empty latch is the floating bus.
            Assert.That(dispatcher.Read(0xB9, in access), Is.EqualTo(0xFF));
            Assert.Multiple(() =>
            {
                Assert.That(block.IsMotorOn, Is.True);
                Assert.That(drives[0].DriveEnable, Is.True);
                Assert.That(drives[1].DriveEnable, Is.False);
            });

            dispatcher.Write(0xBB, 0, in access);
            Assert.Multiple(() =>
            {
                Assert.That(block.SelectedDriveIndex, Is.EqualTo(1));
                Assert.That(drives[0].DriveEnable, Is.False);
                Assert.That(drives[1].DriveEnable, Is.True);
            });

            var untouched = dispatcher.Read(0xE9, in access);
            Assert.Multiple(() =>
            {
                Assert.That(untouched, Is.EqualTo(0xFF));
                Assert.That(drives[1].DriveEnable, Is.True);
                Assert.That(block.IsMotorOn, Is.True);
            });
        });
    }

    /// <summary>
    /// RESET' restores Disk II-compatible mode and drops the switches without rewinding the head.
    /// Power-on <see cref="IwmRegisterBlock.Reset"/> does rewind it.
    /// </summary>
    [Test]
    public void OnResetAsserted_RestoresDiskIIMode_AndKeepsTheHead()
    {
        using var logger = NewLogger();
        var access = Access();
        WithDrives(logger, count: 1, protectFirst: false, drives =>
        {
            var drive = drives[0];
            var clock = NewClock();
            var block = new IwmRegisterBlock(logger, motorOffDelayCycles: 500);
            block.BindClock(clock.Context);
            block.SupplyDrives(drives);
            Pulse(block, drive, direction: 1, in access);
            block.Write(0x0D, 0, in access);
            block.Write(0x0F, (byte)IwmMode.Asynchronous, in access);
            block.Write(0x0B, 0, in access);
            block.Write(0x09, 0, in access);
            block.Write(0x08, 0, in access);
            Assert.That(block.IsMotorOffPending, Is.True);
            Assert.That(drive.QuarterTrack, Is.EqualTo(2));

            block.OnResetAsserted(new Cycle(10));
            Assert.Multiple(() =>
            {
                Assert.That(block.IsDiskIICompatible, Is.True);
                Assert.That(block.IsQ6High, Is.False);
                Assert.That(block.IsQ7High, Is.False);
                Assert.That(block.IsMotorOn, Is.False);
                Assert.That(block.IsMotorOffPending, Is.False);
                Assert.That(block.SelectedDriveIndex, Is.EqualTo(0));
                Assert.That(drive.DriveEnable, Is.False);
                Assert.That(drive.PhaseLines, Is.EqualTo(0));
                Assert.That(drive.QuarterTrack, Is.EqualTo(2));
            });

            block.Write(0x09, 0, in access);
            clock.Scheduler.Advance(new Cycle(500));
            Assert.Multiple(() =>
            {
                Assert.That(block.IsMotorOn, Is.True);
                Assert.That(drive.DriveEnable, Is.True);
            });

            block.OnResetReleased(new Cycle(11));
            Assert.That(drive.QuarterTrack, Is.EqualTo(2));
            Assert.That(block.IsMotorOn, Is.True);

            block.Reset();
            Assert.Multiple(() =>
            {
                Assert.That(block.IsDiskIICompatible, Is.True);
                Assert.That(drive.QuarterTrack, Is.EqualTo(0));
            });
        });
    }

    /// <summary>
    /// Selecting drive 2 when only drive 1 was supplied releases drive 1 and steps nothing.
    /// </summary>
    [Test]
    public void SelectingAnUnsuppliedSecondDrive_ReleasesTheFirst()
    {
        using var logger = NewLogger();
        var block = new IwmRegisterBlock(logger);
        var access = Access();
        WithDrives(logger, count: 1, protectFirst: false, drives =>
        {
            var drive = drives[0];
            block.SupplyDrives(drives);
            block.Write(0x09, 0, in access);
            Pulse(block, drive, direction: 1, in access);
            block.Write(0x0B, 0, in access);

            Assert.Multiple(() =>
            {
                Assert.That(block.SelectedDriveIndex, Is.EqualTo(1));
                Assert.That(block.IsMotorOn, Is.True);
                Assert.That(drive.DriveEnable, Is.False);
                Assert.That(drive.QuarterTrack, Is.EqualTo(2));
                Assert.That(block.Sense, Is.False);
            });

            block.Read(0x03, in access);
            Assert.That(drive.QuarterTrack, Is.EqualTo(2));
            Assert.That(drive.PhaseLines, Is.EqualTo(1 << 1));
        });
    }

    /// <summary>
    /// One motor-on drive returns the nibble stream through the host mapping.
    /// A poll inside the same spin position clears bit 7, and the next byte-time
    /// serves the successor. A phase read in read mode serves that same latch.
    /// </summary>
    [Test]
    public void DataRead_OneDrive_LatchesTheStreamAndGatesByteReady()
    {
        using var logger = NewLogger();
        var access = Access();
        var peek = Access(AccessFlags.NoSideEffects);
        WithDrives(logger, count: 1, protectFirst: false, drives =>
        {
            var drive = drives[0];
            var clock = NewClock();
            var block = new IwmRegisterBlock(logger, motorSettleCycles: 0);
            block.BindClock(clock.Context);
            block.SupplyDrives(drives);
            var handlers = new SlotIOHandlers();
            block.AttachToIoPage(handlers);
            var dispatcher = new IOPageDispatcher();
            dispatcher.InstallSlotHandlers(6, handlers);

            _ = dispatcher.Read(0xE9, in access);
            var primed = dispatcher.Read(0xEC, in access);
            Assert.Multiple(() =>
            {
                Assert.That(primed, Is.EqualTo(TrackByte(0)));
                Assert.That(primed & 0x80, Is.EqualTo(0x80));
                Assert.That(drive.SpinPosition, Is.EqualTo(0));
                Assert.That(drive.BytesServedOnCurrentTrack, Is.EqualTo(1));
            });

            clock.Scheduler.Advance(new Cycle(4));
            var poll = block.Read(0x0C, in access);
            Assert.Multiple(() =>
            {
                Assert.That(poll, Is.EqualTo((byte)(primed & 0x7F)));
                Assert.That(drive.SpinPosition, Is.EqualTo(0));
                Assert.That(drive.BytesServedOnCurrentTrack, Is.EqualTo(1));
            });

            clock.Scheduler.Advance(new Cycle(DiskIIController.CyclesPerByte - 4));
            var successor = block.Read(0x0C, in access);
            Assert.Multiple(() =>
            {
                Assert.That(successor, Is.EqualTo(TrackByte(1)));
                Assert.That(drive.SpinPosition, Is.EqualTo(1));
                Assert.That(drive.BytesServedOnCurrentTrack, Is.EqualTo(2));
            });

            // Phase 0 is already off, so this read does not step. It still serves the latch.
            var phaseRead = block.Read(0x00, in access);
            Assert.Multiple(() =>
            {
                Assert.That(phaseRead, Is.EqualTo((byte)(successor & 0x7F)));
                Assert.That(drive.SpinPosition, Is.EqualTo(1));
                Assert.That(drive.QuarterTrack, Is.EqualTo(0));
                Assert.That(drive.BytesServedOnCurrentTrack, Is.EqualTo(2));
            });

            var peeked = block.Read(0x0C, in peek);
            Assert.Multiple(() =>
            {
                Assert.That(peeked, Is.EqualTo(successor));
                Assert.That(drive.SpinPosition, Is.EqualTo(1));
            });
        });
    }

    /// <summary>
    /// A write of offset <c>$C</c> clocks the latch and ignores the data bus.
    /// </summary>
    [Test]
    public void DataRead_Q6LWrite_ClocksTheLatchAndIgnoresTheBus()
    {
        using var logger = NewLogger();
        var access = Access();
        var peek = Access(AccessFlags.NoSideEffects);
        WithDrives(logger, count: 1, protectFirst: false, drives =>
        {
            var drive = drives[0];
            var clock = NewClock();
            var block = new IwmRegisterBlock(logger, motorSettleCycles: 0);
            block.BindClock(clock.Context);
            block.SupplyDrives(drives);
            block.Write(0x09, 0, in access);

            Assert.That(block.Read(0x0C, in access), Is.EqualTo(TrackByte(0)));
            clock.Scheduler.Advance(new Cycle(DiskIIController.CyclesPerByte));
            block.Write(0x0C, 0x00, in access);
            var held = block.Read(0x0C, in peek);
            Assert.Multiple(() =>
            {
                Assert.That(drive.SpinPosition, Is.EqualTo(1));
                Assert.That(held, Is.EqualTo(TrackByte(1)));
                Assert.That(held, Is.Not.EqualTo(0x00));
                Assert.That(block.IsDiskIICompatible, Is.True);
            });
        });
    }

    /// <summary>
    /// Drive select chooses which mechanism's stream is latched, and the
    /// deselected mechanism stays where the head left it.
    /// </summary>
    [Test]
    public void DataRead_TwoDrives_SelectSwitchesTheStream()
    {
        using var logger = NewLogger();
        var access = Access();
        WithDrives(logger, count: 2, protectFirst: false, PaintDistinctTracks, drives =>
        {
            var clock = NewClock();
            var block = new IwmRegisterBlock(logger, motorSettleCycles: 0);
            block.BindClock(clock.Context);
            block.SupplyDrives(drives);
            block.Write(0x09, 0, in access);

            Assert.That(block.Read(0x0C, in access), Is.EqualTo(TrackByte(0)));
            clock.Scheduler.Advance(new Cycle(DiskIIController.CyclesPerByte));
            Assert.That(block.Read(0x0C, in access), Is.EqualTo(TrackByte(1)));
            Assert.That(drives[0].SpinPosition, Is.EqualTo(1));

            block.Write(0x0B, 0, in access);
            var fromSecond = block.Read(0x0C, in access);
            Assert.Multiple(() =>
            {
                Assert.That(block.SelectedDriveIndex, Is.EqualTo(1));
                Assert.That(fromSecond, Is.EqualTo(ShiftedTrackByte(1, 0)));
                Assert.That(drives[1].SpinPosition, Is.EqualTo(0));
                Assert.That(drives[0].SpinPosition, Is.EqualTo(1));
            });

            clock.Scheduler.Advance(new Cycle(DiskIIController.CyclesPerByte));
            Assert.That(block.Read(0x0C, in access), Is.EqualTo(ShiftedTrackByte(1, 1)));
            Assert.That(drives[1].SpinPosition, Is.EqualTo(1));
            Assert.That(drives[0].SpinPosition, Is.EqualTo(1));

            block.Write(0x0A, 0, in access);
            var back = block.Read(0x0C, in access);
            Assert.Multiple(() =>
            {
                Assert.That(back, Is.EqualTo(TrackByte(1)));
                Assert.That(drives[0].SpinPosition, Is.EqualTo(1));
                Assert.That(drives[1].SpinPosition, Is.EqualTo(1));
            });
        });
    }

    /// <summary>
    /// Replacing the selected mechanism serves the new stream with bit 7 set.
    /// </summary>
    [Test]
    public void DataRead_ReplacingTheSelectedDrive_ServesTheNewNibbleFresh()
    {
        using var logger = NewLogger();
        var access = Access();
        WithDrives(logger, count: 2, protectFirst: false, PaintDistinctTracks, drives =>
        {
            var clock = NewClock();
            var block = new IwmRegisterBlock(logger, motorSettleCycles: 0);
            block.BindClock(clock.Context);
            block.SupplyDrives([drives[0]]);
            block.Write(0x09, 0, in access);
            Assert.That(block.Read(0x0C, in access), Is.EqualTo(TrackByte(0)));

            block.SupplyDrives([drives[1]]);
            var fresh = block.Read(0x0C, in access);
            Assert.Multiple(() =>
            {
                Assert.That(fresh, Is.EqualTo(ShiftedTrackByte(1, 0)));
                Assert.That(fresh & 0x80, Is.EqualTo(0x80));
                Assert.That(drives[0].DriveEnable, Is.False);
                Assert.That(drives[1].DriveEnable, Is.True);
                Assert.That(drives[0].SpinPosition, Is.EqualTo(0));
            });
        });
    }

    /// <summary>
    /// Motor off returns the floating bus and leaves the platter where it stopped.
    /// The latch is still the previous nibble for the next spin-up window.
    /// </summary>
    [Test]
    public void DataRead_MotorOff_ReturnsTheFloatingBusAndLeavesThePlatter()
    {
        using var logger = NewLogger();
        var access = Access();
        WithDrives(logger, count: 1, protectFirst: false, PaintConstant, drives =>
        {
            var drive = drives[0];
            var clock = NewClock();
            var block = new IwmRegisterBlock(logger, motorSettleCycles: 80, motorOffDelayCycles: 0);
            block.BindClock(clock.Context);
            block.SupplyDrives(drives);
            block.Write(0x09, 0, in access);
            clock.Scheduler.Advance(new Cycle(80));
            Assert.That(block.Read(0x0C, in access), Is.EqualTo(0xD5));
            var spin = drive.SpinPosition;

            block.Write(0x08, 0, in access);
            Assert.Multiple(() =>
            {
                Assert.That(block.IsMotorOn, Is.False);
                Assert.That(block.Read(0x0C, in access), Is.EqualTo(0xFF));
                Assert.That(drive.SpinPosition, Is.EqualTo(spin));
            });

            clock.Scheduler.Advance(new Cycle(DiskIIController.CyclesPerByte * 4));
            Assert.Multiple(() =>
            {
                Assert.That(block.Read(0x0C, in access), Is.EqualTo(0xFF));
                Assert.That(drive.SpinPosition, Is.EqualTo(spin));
            });

            block.Write(0x09, 0, in access);
            var duringSettle = block.Read(0x0C, in access);
            Assert.Multiple(() =>
            {
                Assert.That(duringSettle, Is.EqualTo(0x55));
                Assert.That(drive.SpinPosition, Is.EqualTo(spin));
            });
        });
    }

    /// <summary>
    /// During the motor-off hold the stream keeps advancing. After the deadline
    /// the data register is the floating bus.
    /// </summary>
    [Test]
    public void DataRead_MotorOffHold_KeepsServingNibblesUntilTheDeadline()
    {
        using var logger = NewLogger();
        var access = Access();
        const int delay = 100;
        WithDrives(logger, count: 1, protectFirst: false, drives =>
        {
            var drive = drives[0];
            var clock = NewClock();
            var block = new IwmRegisterBlock(logger, motorSettleCycles: 0, motorOffDelayCycles: delay);
            block.BindClock(clock.Context);
            block.SupplyDrives(drives);
            block.Write(0x09, 0, in access);

            Assert.That(block.Read(0x0C, in access), Is.EqualTo(TrackByte(0)));
            clock.Scheduler.Advance(new Cycle(DiskIIController.CyclesPerByte));
            Assert.That(block.Read(0x0C, in access), Is.EqualTo(TrackByte(1)));

            block.Write(0x08, 0, in access);
            Assert.That(block.IsMotorOffPending, Is.True);
            clock.Scheduler.Advance(new Cycle(DiskIIController.CyclesPerByte));
            Assert.Multiple(() =>
            {
                Assert.That(block.IsMotorOn, Is.True);
                Assert.That(block.Read(0x0C, in access), Is.EqualTo(TrackByte(2)));
                Assert.That(drive.SpinPosition, Is.EqualTo(2));
            });

            clock.Scheduler.Advance(new Cycle(delay));
            Assert.Multiple(() =>
            {
                Assert.That(block.IsMotorOn, Is.False);
                Assert.That(block.Read(0x0C, in access), Is.EqualTo(0xFF));
                Assert.That(drive.SpinPosition, Is.EqualTo(2));
            });
        });
    }

    /// <summary>
    /// An empty mechanism latches the floating bus. Settle clears bit 7, and the
    /// platter does not advance once the window expires.
    /// </summary>
    [Test]
    public void DataRead_EmptyDrive_LatchesTheFloatingBus()
    {
        using var logger = NewLogger();
        var access = Access();
        const int settle = DiskIIController.CyclesPerByte * 2;
        var drive = BareDrive(logger, 0);
        var clock = NewClock();
        var block = new IwmRegisterBlock(logger, motorSettleCycles: settle);
        block.BindClock(clock.Context);
        block.SupplyDrives([drive]);
        block.Write(0x09, 0, in access);

        clock.Scheduler.Advance(new Cycle(settle - 1));
        var during = block.Read(0x0C, in access);
        Assert.Multiple(() =>
        {
            Assert.That(during, Is.EqualTo(0x7F));
            Assert.That(drive.SpinPosition, Is.EqualTo(0));
        });

        clock.Scheduler.Advance(Cycle.One);
        var live = block.Read(0x0C, in access);
        var again = block.Read(0x0C, in access);
        Assert.Multiple(() =>
        {
            Assert.That(live, Is.EqualTo(0xFF));
            Assert.That(again, Is.EqualTo(0x7F));
            Assert.That(drive.SpinPosition, Is.EqualTo(0));
            Assert.That(drive.Media, Is.Null);
        });
    }

    /// <summary>
    /// Selecting a drive that was not supplied latches the floating bus as well.
    /// </summary>
    [Test]
    public void DataRead_UnsuppliedDrive_LatchesTheFloatingBus()
    {
        using var logger = NewLogger();
        var access = Access();
        WithDrives(logger, count: 1, protectFirst: false, drives =>
        {
            var clock = NewClock();
            var block = new IwmRegisterBlock(logger, motorSettleCycles: 0);
            block.BindClock(clock.Context);
            block.SupplyDrives(drives);
            block.Write(0x09, 0, in access);
            Assert.That(block.Read(0x0C, in access), Is.EqualTo(TrackByte(0)));

            block.Write(0x0B, 0, in access);
            var floating = block.Read(0x0C, in access);
            var again = block.Read(0x0C, in access);
            Assert.Multiple(() =>
            {
                Assert.That(block.SelectedDriveIndex, Is.EqualTo(1));
                Assert.That(floating, Is.EqualTo(0xFF));
                Assert.That(again, Is.EqualTo(0x7F));
                Assert.That(drives[0].SpinPosition, Is.EqualTo(0));
                Assert.That(drives[0].DriveEnable, Is.False);
            });
        });
    }

    /// <summary>
    /// Motor spin-up holds the latch. The track nibble appears after the window,
    /// and a read inside the window leaves the spin position alone.
    /// </summary>
    [Test]
    public void DataRead_MotorSettle_DoesNotLatchTheTrackEarly()
    {
        using var logger = NewLogger();
        var access = Access();
        const int settle = DiskIIController.CyclesPerByte * 2;
        WithDrives(logger, count: 1, protectFirst: false, PaintConstant, drives =>
        {
            var drive = drives[0];
            var clock = NewClock();
            var block = new IwmRegisterBlock(logger, motorSettleCycles: settle);
            block.BindClock(clock.Context);
            block.SupplyDrives(drives);
            block.Write(0x09, 0, in access);

            clock.Scheduler.Advance(new Cycle(settle - 1));
            var during = block.Read(0x0C, in access);
            Assert.Multiple(() =>
            {
                Assert.That(during, Is.EqualTo(0x7F));
                Assert.That(during, Is.Not.EqualTo((byte)(0xD5 & 0x7F)));
                Assert.That(drive.SpinPosition, Is.EqualTo(0));
                Assert.That(drive.BytesServedOnCurrentTrack, Is.EqualTo(0));
            });

            clock.Scheduler.Advance(Cycle.One);
            var live = block.Read(0x0C, in access);
            Assert.Multiple(() =>
            {
                Assert.That(live, Is.EqualTo(0xD5));
                Assert.That(drive.SpinPosition, Is.EqualTo(2));
                Assert.That(drive.BytesServedOnCurrentTrack, Is.EqualTo(1));
            });
        });
    }

    /// <summary>
    /// A track step holds the previous latch until head settle expires.
    /// The half-track under the head is then a gap byte.
    /// </summary>
    [Test]
    public void DataRead_TrackStepSettle_HoldsThePreviousLatch()
    {
        using var logger = NewLogger();
        var access = Access();
        const int settle = DiskIIController.CyclesPerByte * 2;
        WithDrives(logger, count: 1, protectFirst: false, PaintConstant, drives =>
        {
            var drive = drives[0];
            var clock = NewClock();
            var block = new IwmRegisterBlock(logger, motorSettleCycles: 0, trackStepSettleCycles: settle);
            block.BindClock(clock.Context);
            block.SupplyDrives(drives);
            block.Write(0x09, 0, in access);
            Assert.That(block.Read(0x0C, in access), Is.EqualTo(0xD5));

            Pulse(block, drive, direction: 1, in access);
            Assert.That(drive.QuarterTrack, Is.EqualTo(2));

            clock.Scheduler.Advance(new Cycle(settle - 1));
            var during = block.Read(0x0C, in access);
            Assert.Multiple(() =>
            {
                Assert.That(during, Is.EqualTo(0x55));
                Assert.That(drive.SpinPosition, Is.EqualTo(0));

                // The step clears the served-byte count, and a settle poll does not add one.
                Assert.That(drive.BytesServedOnCurrentTrack, Is.EqualTo(0));
            });

            clock.Scheduler.Advance(Cycle.One);
            var live = block.Read(0x0C, in access);
            Assert.Multiple(() =>
            {
                Assert.That(live, Is.EqualTo(GcrEncoder.GapByte));
                Assert.That(drive.SpinPosition, Is.EqualTo(2));
                Assert.That(drive.QuarterTrack, Is.EqualTo(2));
                Assert.That(drive.BytesServedOnCurrentTrack, Is.EqualTo(1));
            });
        });
    }

    /// <summary>
    /// Q7 high asserts write request and blocks the read strobe. A non-strobe read in
    /// that state returns the latch and leaves the platter where it was. Dropping Q7
    /// clears write request, serves the held latch, and the next Q6-low read catches
    /// the platter up.
    /// </summary>
    [Test]
    public void DataRead_Q7High_DoesNotClockTheReadPath_AndLeavingWriteModeServesTheLatch()
    {
        using var logger = NewLogger();
        var access = Access();
        WithDrives(logger, count: 1, protectFirst: false, drives =>
        {
            var drive = drives[0];
            var clock = NewClock();
            var block = new IwmRegisterBlock(logger, motorSettleCycles: 0);
            block.BindClock(clock.Context);
            block.SupplyDrives(drives);
            block.Write(0x09, 0, in access);
            Assert.That(block.Read(0x0C, in access), Is.EqualTo(TrackByte(0)));

            block.Write(0x0F, 0, in access);
            clock.Scheduler.Advance(new Cycle(DiskIIController.CyclesPerByte));
            var blocked = block.Read(0x0F, in access);
            Assert.Multiple(() =>
            {
                Assert.That(block.IsQ6High, Is.False);
                Assert.That(block.IsQ7High, Is.True);
                Assert.That(blocked, Is.EqualTo(TrackByte(0)));
                Assert.That(drive.SpinPosition, Is.EqualTo(0));
                Assert.That(drive.WriteRequest, Is.True);
                Assert.That(drive.CachedTrack![0], Is.EqualTo(TrackByte(0)));
            });

            var held = block.Read(0x0E, in access);
            Assert.Multiple(() =>
            {
                Assert.That(block.IsQ7High, Is.False);
                Assert.That(drive.WriteRequest, Is.False);
                Assert.That(held, Is.EqualTo(TrackByte(0)));
                Assert.That(drive.SpinPosition, Is.EqualTo(0));
            });

            var caughtUp = block.Read(0x0C, in access);
            Assert.Multiple(() =>
            {
                Assert.That(caughtUp, Is.EqualTo(TrackByte(1)));
                Assert.That(drive.SpinPosition, Is.EqualTo(1));
            });
        });
    }

    /// <summary>
    /// RESET' keeps the data latch, so the next spin-up window serves it with bit 7 clear.
    /// Power-on reset clears the latch, so that window is the floating bus.
    /// </summary>
    [Test]
    public void DataRead_ResetLine_PreservesTheLatch_PowerOnClearsIt()
    {
        using var logger = NewLogger();
        var access = Access();
        const int settle = 40;
        WithDrives(logger, count: 1, protectFirst: false, PaintConstant, drives =>
        {
            var drive = drives[0];
            var clock = NewClock();
            var block = new IwmRegisterBlock(logger, motorSettleCycles: settle);
            block.BindClock(clock.Context);
            block.SupplyDrives(drives);
            block.Write(0x09, 0, in access);
            clock.Scheduler.Advance(new Cycle(settle));
            Assert.That(block.Read(0x0C, in access), Is.EqualTo(0xD5));

            block.OnResetAsserted(clock.Scheduler.Now);
            Assert.Multiple(() =>
            {
                Assert.That(block.IsMotorOn, Is.False);
                Assert.That(block.Read(0x0C, in access), Is.EqualTo(0xFF));
                Assert.That(drive.QuarterTrack, Is.EqualTo(0));
            });

            block.Write(0x09, 0, in access);
            Assert.That(block.Read(0x0C, in access), Is.EqualTo(0x55));

            block.Reset();
            block.Write(0x09, 0, in access);
            Assert.Multiple(() =>
            {
                Assert.That(block.Read(0x0C, in access), Is.EqualTo(0x7F));
                Assert.That(drive.QuarterTrack, Is.EqualTo(0));
            });
        });
    }

    /// <summary>The constructor rejects a null logger and a negative settle or hold.</summary>
    [Test]
    public void Constructor_RejectsANullLoggerAndANegativeSettle()
    {
        using var logger = NewLogger();
        Assert.Throws<ArgumentNullException>(() => new IwmRegisterBlock(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => new IwmRegisterBlock(logger, motorSettleCycles: -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new IwmRegisterBlock(logger, trackStepSettleCycles: -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new IwmRegisterBlock(logger, motorOffDelayCycles: -1));
    }

    /// <summary>
    /// Write-load then a Q6-low access stores the loaded nibble. The bus value on the
    /// strobe is ignored, a side-effect-free access does not shift, and power-on reset
    /// clears the write latch.
    /// </summary>
    [Test]
    public void WriteLoadThenStrobe_StoresTheLoadedNibble_AndIgnoresTheBus()
    {
        using var logger = NewLogger();
        var access = Access();
        var peek = Access(AccessFlags.NoSideEffects);
        WithDrives(logger, count: 1, protectFirst: false, drives =>
        {
            var drive = drives[0];
            var clock = NewClock();
            var block = new IwmRegisterBlock(logger, motorSettleCycles: 0);
            block.BindClock(clock.Context);
            block.SupplyDrives(drives);
            block.Write(0x09, 0, in access);
            block.Write(0x0F, 0, in access);
            block.Write(0x0D, 0xD5, in access);
            block.Write(0x0C, 0x00, in peek);
            Assert.Multiple(() =>
            {
                Assert.That(drive.IsTrackDirty, Is.False);
                Assert.That(drive.SpinPosition, Is.EqualTo(0));
                Assert.That(block.IsDiskIICompatible, Is.True);
            });

            var presented = block.Read(0x0C, in access);
            Assert.Multiple(() =>
            {
                Assert.That(presented, Is.EqualTo(0xFF));
                Assert.That(drive.WriteRequest, Is.True);
                Assert.That(drive.IsTrackDirty, Is.True);
                Assert.That(drive.SpinPosition, Is.EqualTo(1));
                Assert.That(drive.CachedTrack![0], Is.EqualTo(0xD5));
                Assert.That(drive.CachedTrack[1], Is.EqualTo(TrackByte(1)));
            });

            block.Reset();
            block.BindClock(clock.Context);
            block.Write(0x09, 0, in access);
            block.Write(0x0F, 0, in access);
            block.Read(0x0C, in access);
            Assert.That(drive.CachedTrack![0], Is.EqualTo(0x00));
        });
    }

    /// <summary>
    /// Four 40-cycle <c>$FF</c> strobes insert one extra gap nibble. A 32-cycle field
    /// byte occupies the next slot, and a two-byte gap skips one.
    /// </summary>
    [Test]
    public void WriteStrobe_SelfSyncCarryAndGapSkip_MatchDiskIISlotRules()
    {
        using var logger = NewLogger();
        var access = Access();
        WithDrives(logger, count: 1, protectFirst: false, drives =>
        {
            var drive = drives[0];
            var clock = NewClock();
            var block = new IwmRegisterBlock(logger, motorSettleCycles: 0);
            block.BindClock(clock.Context);
            block.SupplyDrives(drives);
            block.Write(0x09, 0, in access);
            block.Write(0x0F, 0, in access);
            block.Write(0x0D, GcrEncoder.GapByte, in access);

            for (var strobe = 1; strobe <= 4; strobe++)
            {
                clock.Scheduler.Advance(new Cycle(40));
                block.Write(0x0C, 0x00, in access);
            }

            Assert.Multiple(() =>
            {
                Assert.That(drive.CachedTrack![0], Is.EqualTo(GcrEncoder.GapByte));
                Assert.That(drive.CachedTrack[1], Is.EqualTo(GcrEncoder.GapByte));
                Assert.That(drive.CachedTrack[2], Is.EqualTo(GcrEncoder.GapByte));
                Assert.That(drive.CachedTrack[3], Is.EqualTo(GcrEncoder.GapByte));
                Assert.That(drive.CachedTrack[4], Is.EqualTo(GcrEncoder.GapByte));
                Assert.That(drive.CachedTrack[5], Is.EqualTo(TrackByte(5)));
                Assert.That(drive.SpinPosition, Is.EqualTo(5));
            });

            block.Write(0x0D, 0xD5, in access);
            clock.Scheduler.Advance(new Cycle(DiskIIController.CyclesPerByte));
            block.Write(0x0C, 0x11, in access);
            Assert.Multiple(() =>
            {
                Assert.That(drive.CachedTrack![5], Is.EqualTo(0xD5));
                Assert.That(drive.CachedTrack[6], Is.EqualTo(TrackByte(6)));
                Assert.That(drive.SpinPosition, Is.EqualTo(6));
            });

            clock.Scheduler.Advance(new Cycle(DiskIIController.CyclesPerByte * 2));
            block.Read(0x0C, in access);
            Assert.Multiple(() =>
            {
                Assert.That(drive.CachedTrack![6], Is.EqualTo(TrackByte(6)));
                Assert.That(drive.CachedTrack[7], Is.EqualTo(0xD5));
                Assert.That(drive.SpinPosition, Is.EqualTo(8));
            });
        });
    }

    /// <summary>
    /// A strobe inside the spin-up window leaves the track alone. The same loaded
    /// nibble stores once the window has passed.
    /// </summary>
    [Test]
    public void WriteDuringSettle_DoesNotStore()
    {
        using var logger = NewLogger();
        var access = Access();
        const int settle = 50;
        WithDrives(logger, count: 1, protectFirst: false, drives =>
        {
            var drive = drives[0];
            var clock = NewClock();
            var block = new IwmRegisterBlock(logger, motorSettleCycles: settle);
            block.BindClock(clock.Context);
            block.SupplyDrives(drives);
            block.Write(0x09, 0, in access);
            clock.Scheduler.Advance(new Cycle(10));
            block.Write(0x0F, 0, in access);
            block.Write(0x0D, 0xD5, in access);
            block.Write(0x0C, 0, in access);
            Assert.Multiple(() =>
            {
                Assert.That(drive.IsTrackDirty, Is.False);
                Assert.That(drive.SpinPosition, Is.EqualTo(0));
                Assert.That(drive.CachedTrack, Is.Null);
            });

            clock.Scheduler.Advance(new Cycle(settle - 10));
            block.Read(0x0C, in access);
            Assert.Multiple(() =>
            {
                Assert.That(drive.IsTrackDirty, Is.True);
                Assert.That(drive.CachedTrack![0], Is.EqualTo(0xD5));
                Assert.That(drive.SpinPosition, Is.EqualTo(1));
            });
        });
    }

    /// <summary>
    /// Q6=1, Q7=0 returns <c>$80</c> or <c>$00</c> from the selected medium. A protected
    /// drive accepts the strobe and leaves the image unchanged. The other drive can be written.
    /// </summary>
    [Test]
    public void WriteProtectSense_ReturnsTheHighBit_AndAProtectedWriteDoesNotLand()
    {
        using var logger = NewLogger();
        var access = Access();
        WithDrives(logger, count: 2, protectFirst: true, drives =>
        {
            var clock = NewClock();
            var block = new IwmRegisterBlock(logger, motorSettleCycles: 0);
            block.BindClock(clock.Context);
            block.SupplyDrives(drives);

            block.Write(0x0D, 0, in access);
            Assert.That(block.Read(0x0D, in access), Is.EqualTo(0x80));

            block.Write(0x09, 0, in access);
            block.Write(0x0F, 0, in access);
            block.Write(0x0D, 0xD5, in access);
            block.Write(0x0C, 0x00, in access);
            Assert.Multiple(() =>
            {
                Assert.That(drives[0].WriteRequest, Is.True);
                Assert.That(drives[0].IsTrackDirty, Is.False);
                Assert.That(drives[0].SpinPosition, Is.EqualTo(0));
            });
            AssertTrackByte(drives[0], 0, TrackByte(0));

            block.Write(0x0E, 0, in access);
            block.Write(0x0B, 0, in access);
            Assert.Multiple(() =>
            {
                Assert.That(drives[0].WriteRequest, Is.False);
                Assert.That(drives[1].WriteRequest, Is.False);
                Assert.That(block.Read(0x0D, in access), Is.EqualTo(0x00));
            });

            block.Write(0x0F, 0, in access);
            block.Write(0x0D, 0xD5, in access);
            block.Write(0x0C, 0x55, in access);
            Assert.Multiple(() =>
            {
                Assert.That(drives[1].WriteRequest, Is.True);
                Assert.That(drives[1].IsTrackDirty, Is.True);
                Assert.That(drives[1].SpinPosition, Is.EqualTo(1));
                Assert.That(drives[1].CachedTrack![0], Is.EqualTo(0xD5));
                Assert.That(drives[0].SpinPosition, Is.EqualTo(0));
            });
            AssertTrackByte(drives[0], 0, TrackByte(0));
        });
    }

    /// <summary>
    /// The write latch follows the controller. Selecting the other drive between the
    /// load and the strobe ships the nibble to the drive that is selected at the strobe.
    /// </summary>
    [Test]
    public void WriteStrobe_FollowsTheSelectedDrive()
    {
        using var logger = NewLogger();
        var access = Access();
        WithDrives(logger, count: 2, protectFirst: false, drives =>
        {
            var clock = NewClock();
            var block = new IwmRegisterBlock(logger, motorSettleCycles: 0);
            block.BindClock(clock.Context);
            block.SupplyDrives(drives);
            block.Write(0x09, 0, in access);
            block.Write(0x0F, 0, in access);
            block.Write(0x0D, 0xD5, in access);
            Assert.That(drives[0].WriteRequest, Is.True);

            block.Write(0x0B, 0, in access);
            Assert.Multiple(() =>
            {
                Assert.That(drives[0].WriteRequest, Is.False);
                Assert.That(drives[1].WriteRequest, Is.True);
            });

            block.Write(0x0C, 0x00, in access);
            Assert.Multiple(() =>
            {
                Assert.That(drives[1].CachedTrack![0], Is.EqualTo(0xD5));
                Assert.That(drives[1].SpinPosition, Is.EqualTo(1));
                Assert.That(drives[0].IsTrackDirty, Is.False);
                Assert.That(drives[0].SpinPosition, Is.EqualTo(0));
            });
            AssertTrackByte(drives[0], 0, TrackByte(0));
        });
    }

    /// <summary>
    /// An empty mechanism and a drive that was not supplied absorb the strobe.
    /// Sense for both is <c>$00</c>.
    /// </summary>
    [Test]
    public void WriteToAnEmptyOrUnsuppliedDrive_DoesNotThrowOrMoveTheHead()
    {
        using var logger = NewLogger();
        var access = Access();
        var drive = BareDrive(logger, 0);
        var block = new IwmRegisterBlock(logger, motorSettleCycles: 0);
        block.SupplyDrives([drive]);
        block.Write(0x09, 0, in access);
        block.Write(0x0F, 0, in access);
        block.Write(0x0D, 0xD5, in access);
        block.Write(0x0C, 0xAA, in access);
        block.Write(0x0E, 0, in access);
        Assert.Multiple(() =>
        {
            Assert.That(drive.Media, Is.Null);
            Assert.That(drive.IsTrackDirty, Is.False);
            Assert.That(drive.SpinPosition, Is.EqualTo(0));
            Assert.That(block.Read(0x0D, in access), Is.EqualTo(0x00));
        });

        block.Write(0x0B, 0, in access);
        block.Write(0x0F, 0, in access);
        block.Write(0x0D, 0xAA, in access);
        block.Read(0x0C, in access);
        Assert.Multiple(() =>
        {
            Assert.That(drive.DriveEnable, Is.False);
            Assert.That(drive.WriteRequest, Is.False);
            Assert.That(drive.IsTrackDirty, Is.False);
            Assert.That(drive.SpinPosition, Is.EqualTo(0));
            Assert.That(block.Read(0x0E, in access), Is.EqualTo(0xFF));
            Assert.That(block.Read(0x0D, in access), Is.EqualTo(0x00));
        });
    }

    /// <summary>
    /// A nibble loaded while the drive is enabled still shifts after enable drops.
    /// A mode-register write in that state leaves the write latch in place.
    /// </summary>
    [Test]
    public void WriteStrobe_WithTheMotorOff_ShipsTheLoadedNibble_ModeWriteKeepsTheLatch()
    {
        using var logger = NewLogger();
        var access = Access();
        WithDrives(logger, count: 1, protectFirst: false, drives =>
        {
            var drive = drives[0];
            var clock = NewClock();
            var block = new IwmRegisterBlock(logger, motorSettleCycles: 0, motorOffDelayCycles: 0);
            block.BindClock(clock.Context);
            block.SupplyDrives(drives);
            block.Write(0x09, 0, in access);
            block.Write(0x0F, 0, in access);
            block.Write(0x0D, 0xD5, in access);
            block.Write(0x08, 0, in access);
            Assert.Multiple(() =>
            {
                Assert.That(block.IsMotorOn, Is.False);
                Assert.That(block.IsQ7High, Is.True);
                Assert.That(drive.WriteRequest, Is.True);
                Assert.That(drive.DriveEnable, Is.False);
            });

            block.Write(0x0F, (byte)IwmMode.FastBitCell, in access);
            Assert.Multiple(() =>
            {
                Assert.That(block.Mode, Is.EqualTo(IwmMode.FastBitCell));
                Assert.That(drive.IsTrackDirty, Is.False);
            });

            block.Write(0x0C, (byte)IwmMode.FastBitCell, in access);
            Assert.Multiple(() =>
            {
                Assert.That(drive.IsTrackDirty, Is.True);
                Assert.That(drive.CachedTrack![0], Is.EqualTo(0xD5));
                Assert.That(drive.SpinPosition, Is.EqualTo(1));
            });
        });
    }

    /// <summary>
    /// Explicit flush commits a dirty track and leaves the medium mounted. Eject with
    /// the motor on waits one cycle and keeps a nibble shifted in that window.
    /// Eject with the motor off drops the medium on the call.
    /// </summary>
    [Test]
    public void FlushAndEject_PersistADirtyWrite()
    {
        using var logger = NewLogger();
        var access = Access();
        WithDrives(logger, count: 1, protectFirst: false, drives =>
        {
            var drive = drives[0];
            var media = drive.Media;
            var clock = NewClock();
            var block = new IwmRegisterBlock(logger, motorSettleCycles: 0, motorOffDelayCycles: 0);
            block.BindClock(clock.Context);
            block.SupplyDrives(drives);
            block.Write(0x09, 0, in access);
            block.Write(0x0F, 0, in access);
            block.Write(0x0D, 0xD5, in access);
            block.Read(0x0C, in access);
            block.Flush(0);
            Assert.Multiple(() =>
            {
                Assert.That(drive.IsTrackDirty, Is.False);
                Assert.That(drive.Media, Is.SameAs(media));
            });
            AssertTrackByte(drive, 0, 0xD5);

            block.Write(0x0D, 0xAA, in access);
            block.Write(0x0C, 0x00, in access);
            Assert.That(block.Eject(0), Is.True);
            Assert.That(drive.Media, Is.SameAs(media));
            block.Write(0x0D, 0x96, in access);
            block.Read(0x0C, in access);
            clock.Scheduler.Advance(Cycle.One);
            Assert.Multiple(() =>
            {
                Assert.That(drive.Media, Is.Null);
                Assert.That(drive.QuarterTrack, Is.EqualTo(0));
                Assert.That(block.Eject(0), Is.False);
            });
            AssertMediaByte(media!, 0, 0xD5);
            AssertMediaByte(media!, 1, 0xAA);
            AssertMediaByte(media!, 2, 0x96);

            Assert.Throws<ArgumentOutOfRangeException>(() => block.Flush(2));
            Assert.Throws<ArgumentOutOfRangeException>(() => block.Eject(-1));
        });

        WithDrives(logger, count: 1, protectFirst: false, drives =>
        {
            var drive = drives[0];
            var block = new IwmRegisterBlock(logger, motorSettleCycles: 0, motorOffDelayCycles: 0);
            var clock = NewClock();
            block.BindClock(clock.Context);
            block.SupplyDrives(drives);
            block.Write(0x09, 0, in access);
            block.Write(0x0F, 0, in access);
            block.Write(0x0D, 0x96, in access);
            block.Write(0x0C, 0, in access);
            block.Write(0x08, 0, in access);
            Assert.That(drive.IsTrackDirty, Is.False);
            AssertTrackByte(drive, 0, 0x96);
            Assert.That(block.Eject(0), Is.True);
            Assert.That(drive.Media, Is.Null);
        });
    }

    /// <summary>
    /// A medium that refuses the write makes explicit flush throw and makes eject
    /// return false with the disk still mounted. Motor-off uses the best-effort flush
    /// and retains the dirty track.
    /// </summary>
    [Test]
    public void FlushAndEject_ReportAFailedWriteBack()
    {
        using var logger = NewLogger();
        var access = Access();
        var drive = BareDrive(logger, 0);
        var media = new ThrowingWriteMedia();
        drive.Media = media;
        var block = new IwmRegisterBlock(logger, motorSettleCycles: 0, motorOffDelayCycles: 0);
        block.SupplyDrives([drive]);
        block.Write(0x09, 0, in access);
        block.Write(0x0F, 0, in access);
        block.Write(0x0D, 0xD5, in access);
        block.Write(0x0C, 0, in access);
        Assert.That(drive.IsTrackDirty, Is.True);

        Assert.Throws<InvalidOperationException>(() => block.Flush(0));
        Assert.Multiple(() =>
        {
            Assert.That(drive.IsTrackDirty, Is.True);
            Assert.That(drive.Media, Is.SameAs(media));
            Assert.That(block.Eject(0), Is.False);
            Assert.That(drive.Media, Is.SameAs(media));
            Assert.That(drive.IsTrackDirty, Is.True);
        });

        block.Write(0x08, 0, in access);
        Assert.Multiple(() =>
        {
            Assert.That(block.IsMotorOn, Is.False);
            Assert.That(drive.IsTrackDirty, Is.True);
            Assert.That(drive.Media, Is.SameAs(media));
        });
    }

    /// <summary>
    /// Builds a decomposed data-read bus access for IWM soft-switch tests.
    /// </summary>
    /// <param name="flags">Optional access flags, such as a side-effect-free peek.</param>
    /// <returns>The bus access passed to <see cref="IwmRegisterBlock"/> reads and writes.</returns>
    internal static BusAccess Access(AccessFlags flags = AccessFlags.None) => new(
        Address: 0,
        Value: 0,
        WidthBits: 8,
        Mode: BusAccessMode.Decomposed,
        EmulationFlag: true,
        Intent: AccessIntent.DataRead,
        SourceId: 0,
        Cycle: 0,
        Flags: flags);

    private static void Pulse(IwmRegisterBlock block, Drive525 drive, int direction, in BusAccess access)
    {
        var current = (drive.QuarterTrack >> 1) & 3;
        var next = (current + direction) & 3;
        block.Write((byte)((next << 1) | 1), 0, in access);
        _ = block.Read((byte)(current << 1), in access);
    }

    private static int Dirty(Drive525 drive, byte nibble)
    {
        var slot = drive.SpinPosition;
        drive.SetWriteRequest(true);
        var stored = drive.WriteData(nibble, null);
        Assert.That(stored.Stored, Is.True);
        drive.SetWriteRequest(false);
        return slot;
    }

    private static void AssertTrackByte(Drive525 drive, int slot, byte expected)
        => AssertMediaByte(drive.Media!, slot, expected);

    private static void AssertMediaByte(I525Media media, int slot, byte expected)
    {
        var buffer = new byte[GcrEncoder.StandardTrackLength];
        media.ReadTrack(0, buffer);
        Assert.That(buffer[slot], Is.EqualTo(expected));
    }

    private static Drive525 BareDrive(ILogger logger, int index)
        => new(index, logger, static _ => { }, static (_, _, _) => { });

    private static (Scheduler Scheduler, IEventContext Context) NewClock()
    {
        var scheduler = new Scheduler();
        var context = new EventContext(scheduler, new Mock<ISignalBus>().Object, new Mock<IMemoryBus>().Object);
        scheduler.SetEventContext(context);
        return (scheduler, context);
    }

    private static Serilog.Core.Logger NewLogger() => new LoggerConfiguration().CreateLogger();

    private static byte TrackByte(int index) => (byte)(0x80 | (index & 0x7F));

    private static byte ShiftedTrackByte(int drive, int index) => TrackByte(index + (drive * 0x11));

    private static void PaintDistinctTracks(int drive, byte[] image)
    {
        var bias = drive * 0x11;
        for (var i = 0; i < GcrEncoder.StandardTrackLength; i++)
        {
            image[i] = TrackByte(i + bias);
        }
    }

    private static void PaintConstant(int drive, byte[] image)
    {
        // One nibble on track 0 for every mechanism this fixture mounts.
        ArgumentOutOfRangeException.ThrowIfNegative(drive);
        for (var i = 0; i < GcrEncoder.StandardTrackLength; i++)
        {
            image[i] = 0xD5;
        }
    }

    private static void WithDrives(
        ILogger logger,
        int count,
        bool protectFirst,
        Action<int, byte[]> paint,
        Action<Drive525[]> body)
        => WithDrives(logger, count, protectFirst, body, paint);

    private static void WithDrives(
        ILogger logger,
        int count,
        bool protectFirst,
        Action<Drive525[]> body,
        Action<int, byte[]>? paint = null)
    {
        var root = Path.Join(Path.GetTempPath(), "bpe-iwm-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var backends = new List<FileStorageBackend>(count);
        try
        {
            var drives = new Drive525[count];
            for (var i = 0; i < count; i++)
            {
                var path = Path.Join(root, "disk" + i + ".nib");
                var raw = new byte[35 * GcrEncoder.StandardTrackLength];
                if (paint is null)
                {
                    for (var nibble = 0; nibble < GcrEncoder.StandardTrackLength; nibble++)
                    {
                        raw[nibble] = TrackByte(nibble);
                    }
                }
                else
                {
                    paint(i, raw);
                }

                File.WriteAllBytes(path, raw);
                var protect = protectFirst && i == 0;
                var backend = new FileStorageBackend(path, readOnly: protect);
                backends.Add(backend);
                var drive = new Drive525(i, logger, static _ => { }, static (_, _, _) => { });
                drive.Media = new NibbleImageMedia(backend, trackCount: 35, writeProtected: protect);
                drives[i] = drive;
            }

            body(drives);
        }
        finally
        {
            for (var i = 0; i < backends.Count; i++)
            {
                backends[i].Dispose();
            }

            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Writable medium whose track write always fails, so flush and eject can report a write-back error.
    /// </summary>
    private sealed class ThrowingWriteMedia : I525Media
    {
        public DiskGeometry Geometry => DiskGeometry.Standard525Dos;

        public int OptimalTrackLength => GcrEncoder.StandardTrackLength;

        public bool IsReadOnly => false;

        public void ReadTrack(int quarterTrack, Span<byte> destination) => destination.Clear();

        public void WriteTrack(int quarterTrack, ReadOnlySpan<byte> source)
            => throw new InvalidOperationException("backing store rejected the write");

        public void Flush()
        {
        }
    }
}