// <copyright file="PocketSerialPacingTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Interfaces.Signaling;
using BadMango.Emulator.Core.Signaling;
using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Synthetic tests for PocketSerial baud pacing, receive buffering, and flow control.
/// </summary>
[TestFixture]
public sealed class PocketSerialPacingTests
{
    private const double CpuClockHz = 1_020_484;

    /// <summary>
    /// Verifies §8.1 frame times for representative baud rates, word lengths, parity, and stop bits.
    /// </summary>
    /// <param name="control">The control register value.</param>
    /// <param name="command">The command register value.</param>
    /// <param name="externalBaud">The external baud used when SBR or RCS selects it.</param>
    [TestCase(0x1E, 0x0B, 9600)]
    [TestCase(0x16, 0x0B, 9600)]
    [TestCase(0x00, 0x0B, 9600)]
    [TestCase(0x3E, 0x2B, 9600)]
    [TestCase(0xBE, 0x0B, 9600)]
    [TestCase(0xE0, 0x0B, 9600)]
    [TestCase(0x8E, 0x2B, 9600)]
    public void FrameTimes_RepresentativeFormats_MatchSection81(byte control, byte command, int externalBaud)
    {
        var acia = new Acia6551(externalBaud);
        acia.WriteControl(control, sideEffectFree: false);
        acia.WriteCommand(command, sideEffectFree: false);

        int expectedTx = Acia6551.CyclesPerFrame(CpuClockHz, acia.FrameBits, acia.TransmitBaud);
        int expectedRx = Acia6551.CyclesPerFrame(CpuClockHz, acia.FrameBits, acia.ReceiveBaud);

        Assert.Multiple(() =>
        {
            Assert.That(acia.TransmitCyclesPerFrame(CpuClockHz), Is.EqualTo(expectedTx));
            Assert.That(acia.ReceiveCyclesPerFrame(CpuClockHz), Is.EqualTo(expectedRx));
            Assert.That(expectedTx, Is.GreaterThanOrEqualTo(1));
            Assert.That(expectedRx, Is.GreaterThanOrEqualTo(1));
        });
    }

    /// <summary>
    /// Verifies 8N1 at 9600 baud uses the Pocket2e cycle count from §8.1.
    /// </summary>
    [Test]
    public void FrameTimes_EightN1At9600_MatchesRoundedCycleCount()
    {
        var acia = new Acia6551();
        acia.WriteControl(0x1E, sideEffectFree: false);
        acia.WriteCommand(0x0B, sideEffectFree: false);

        int expected = (int)Math.Round(CpuClockHz * 10 / 9600, MidpointRounding.AwayFromZero);
        Assert.Multiple(() =>
        {
            Assert.That(acia.FrameBits, Is.EqualTo(10));
            Assert.That(acia.TransmitCyclesPerFrame(CpuClockHz), Is.EqualTo(expected));
            Assert.That(acia.ReceiveCyclesPerFrame(CpuClockHz), Is.EqualTo(expected));
        });
    }

    /// <summary>
    /// Verifies five data bits without parity and SBN set use 1.5 stop bits.
    /// </summary>
    [Test]
    public void FrameTimes_FiveDataBitsWithoutParity_UseOneAndAHalfStopBits()
    {
        var acia = new Acia6551();
        acia.WriteControl(0xFE, sideEffectFree: false);
        acia.WriteCommand(0x0B, sideEffectFree: false);

        Assert.Multiple(() =>
        {
            Assert.That(acia.StopBits, Is.EqualTo(1.5));
            Assert.That(acia.FrameBits, Is.EqualTo(7.5));
            Assert.That(
                acia.TransmitCyclesPerFrame(CpuClockHz),
                Is.EqualTo(Acia6551.CyclesPerFrame(CpuClockHz, 7.5, acia.TransmitBaud)));
        });
    }

    /// <summary>
    /// Verifies RCS clear keeps independent transmit and receive frame clocks.
    /// </summary>
    [Test]
    public void FrameTimes_RcsClear_UsesIndependentTransmitAndReceiveRates()
    {
        using var harness = PacingHarness.Create(externalBaud: 9600);
        harness.Card.Acia.WriteControl(0x0F, sideEffectFree: false);
        harness.Card.Acia.WriteCommand(0x0B, sideEffectFree: false);

        Assert.Multiple(() =>
        {
            Assert.That(harness.Card.TransmitBaud, Is.EqualTo(19200));
            Assert.That(harness.Card.ReceiveBaud, Is.EqualTo(9600));
            Assert.That(harness.Card.TransmitCyclesPerFrame, Is.Not.EqualTo(harness.Card.ReceiveCyclesPerFrame));
            Assert.That(
                harness.Card.TransmitCyclesPerFrame,
                Is.EqualTo(Acia6551.CyclesPerFrame(CpuClockHz, 10, 19200)));
            Assert.That(
                harness.Card.ReceiveCyclesPerFrame,
                Is.EqualTo(Acia6551.CyclesPerFrame(CpuClockHz, 10, 9600)));
        });
    }

    /// <summary>
    /// Verifies TDRE sets when the shifter loads and the transport sees the byte after the TX frame.
    /// </summary>
    [Test]
    public void Transmit_TdreSetsOnShifterLoad_ByteDeliveredAfterFrame()
    {
        using var harness = PacingHarness.Create();
        PocketSerialTestHelpers.EnablePort(harness.Card);
        harness.Card.CaptureTransmittedBytes = true;
        harness.Card.Acia.WriteData(0x41, sideEffectFree: false);

        Assert.Multiple(() =>
        {
            Assert.That(harness.Card.Acia.PeekStatus() & Acia6551.StatusTdre, Is.EqualTo(Acia6551.StatusTdre));
            Assert.That(harness.Card.TransmitShifterBusy, Is.True);
            Assert.That(harness.Card.TransmittedBytes, Is.Empty);
        });

        harness.Scheduler.Advance((ulong)(harness.Card.TransmitCyclesPerFrame - 1));
        Assert.That(harness.Card.TransmittedBytes, Is.Empty);

        harness.Scheduler.Advance(1);
        Assert.Multiple(() =>
        {
            Assert.That(harness.Card.TransmittedBytes, Is.EqualTo(new byte[] { 0x41 }));
            Assert.That(harness.Card.TransmitShifterBusy, Is.False);
            Assert.That(harness.Card.Acia.PeekStatus() & Acia6551.StatusTdre, Is.EqualTo(Acia6551.StatusTdre));
        });
    }

    /// <summary>
    /// Verifies RDRF sets only after the receive frame clock completes.
    /// </summary>
    [Test]
    public void Receive_RdrfSetsAfterFrameClock()
    {
        using var harness = PacingHarness.Create();
        PocketSerialTestHelpers.EnablePort(harness.Card);
        harness.Card.PostReceive(0x5A);
        harness.Pump();

        Assert.Multiple(() =>
        {
            Assert.That(harness.Card.ReceiveShifterBusy, Is.True);
            Assert.That(harness.Card.Acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(0));
        });

        harness.Scheduler.Advance((ulong)(harness.Card.ReceiveCyclesPerFrame - 1));
        Assert.That(harness.Card.Acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(0));

        harness.Scheduler.Advance(1);
        Assert.Multiple(() =>
        {
            Assert.That(harness.Card.Acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(Acia6551.StatusRdrf));
            Assert.That(harness.Card.Acia.ReadData(sideEffectFree: false), Is.EqualTo(0x5A));
        });
    }

    /// <summary>
    /// Verifies overrun is reachable when two queued bytes complete and the guest does not read.
    /// </summary>
    [Test]
    public void Receive_TwoQueuedBytesWithoutRead_SetsOverrun()
    {
        using var harness = PacingHarness.Create();
        PocketSerialTestHelpers.EnablePort(harness.Card);
        harness.Card.PostReceive(0x11);
        harness.Card.PostReceive(0x22);
        harness.Pump();
        harness.AdvanceReceive();

        Assert.Multiple(() =>
        {
            Assert.That(harness.Card.Acia.ReadData(sideEffectFree: true), Is.EqualTo(0x11));
            Assert.That(harness.Card.Acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(Acia6551.StatusRdrf));
            Assert.That(harness.Card.ReceiveShifterBusy, Is.True);
        });

        harness.AdvanceReceive();
        Assert.Multiple(() =>
        {
            Assert.That(harness.Card.Acia.PeekStatus() & Acia6551.StatusOvrn, Is.EqualTo(Acia6551.StatusOvrn));
            Assert.That(harness.Card.Acia.ReadData(sideEffectFree: true), Is.EqualTo(0x11));
            Assert.That(harness.Card.OverrunCount, Is.EqualTo(1));
        });
    }

    /// <summary>
    /// Verifies RTS deassert pauses a new receive frame, lets an in-flight frame finish, and resumes on reassert.
    /// </summary>
    [Test]
    public void HonorRts_DeassertPausesNewFrames_InFlightFinishes_ReassertResumes()
    {
        using var harness = PacingHarness.Create();
        PocketSerialTestHelpers.EnablePort(harness.Card);
        harness.Card.PostReceive(0x31);
        harness.Card.PostReceive(0x32);
        harness.Pump();
        Assert.That(harness.Card.ReceiveShifterBusy, Is.True);

        harness.Card.Acia.WriteCommand(0x01, sideEffectFree: false);
        Assert.That(harness.Card.RtsAsserted, Is.False);

        harness.AdvanceReceive();
        Assert.Multiple(() =>
        {
            Assert.That(harness.Card.Acia.ReadData(sideEffectFree: false), Is.EqualTo(0x31));
            Assert.That(harness.Card.ReceiveFifoCount, Is.EqualTo(1));
            Assert.That(harness.Card.ReceiveShifterBusy, Is.False);
        });

        harness.AdvanceReceive();
        Assert.That(harness.Card.Acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(0));

        harness.Card.Acia.WriteCommand(0x0B, sideEffectFree: false);
        Assert.That(harness.Card.ReceiveShifterBusy, Is.True);
        harness.AdvanceReceive();
        Assert.That(harness.Card.Acia.ReadData(sideEffectFree: false), Is.EqualTo(0x32));
    }

    /// <summary>
    /// Verifies honor-RTS stays disarmed until the guest first asserts RTS, then pauses, and hardware reset disarms again.
    /// </summary>
    [Test]
    public void HonorRts_UnarmedUntilFirstAssert_ThenPause_HardwareResetDisarms()
    {
        using var harness = PacingHarness.Create();
        harness.Card.Acia.WriteControl(0x1E, sideEffectFree: false);
        harness.Card.Acia.WriteCommand(0x01, sideEffectFree: false);
        harness.Card.PostReceive(0x55);
        harness.Pump();
        harness.AdvanceReceive();
        Assert.That(harness.Card.Acia.ReadData(sideEffectFree: false), Is.EqualTo(0x55));

        harness.Card.Acia.WriteCommand(0x09, sideEffectFree: false);
        harness.Card.Acia.WriteCommand(0x01, sideEffectFree: false);
        harness.Card.PostReceive(0x56);
        harness.Pump();
        harness.AdvanceReceive();
        Assert.Multiple(() =>
        {
            Assert.That(harness.Card.ReceiveFifoCount, Is.EqualTo(1));
            Assert.That(harness.Card.Acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(0));
        });

        harness.Card.OnResetAsserted(new Cycle(0));
        harness.Card.Acia.WriteControl(0x1E, sideEffectFree: false);
        harness.Card.Acia.WriteCommand(0x01, sideEffectFree: false);
        harness.Pump();
        harness.AdvanceReceive();
        Assert.That(harness.Card.Acia.ReadData(sideEffectFree: false), Is.EqualTo(0x56));
    }

    /// <summary>
    /// Verifies a programmed reset after RTS was asserted leaves honor-RTS armed, so inbound data stays paused.
    /// </summary>
    [Test]
    public void HonorRts_ProgrammedReset_LeavesGateArmedAndPausesReceive()
    {
        using var harness = PacingHarness.Create();
        harness.Card.Acia.WriteControl(0x1E, sideEffectFree: false);
        harness.Card.Acia.WriteCommand(0x09, sideEffectFree: false);
        harness.Card.Acia.ProgrammedReset(sideEffectFree: false);
        harness.Card.Acia.WriteCommand(0x01, sideEffectFree: false);
        harness.Card.PostReceive(0x57);
        harness.Pump();
        harness.AdvanceReceive();
        Assert.Multiple(() =>
        {
            Assert.That(harness.Card.ReceiveFifoCount, Is.EqualTo(1));
            Assert.That(harness.Card.Acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(0));
        });
    }

    /// <summary>
    /// Verifies stepping cycle-by-cycle and jumping to the next event observe RDRF at the same cycle.
    /// </summary>
    [Test]
    public void Pacing_SteppedAndJumpedRuns_ShareGuestVisibleCycleCounts()
    {
        ulong stepped = ObserveReceiveCycle(jump: false);
        ulong jumped = ObserveReceiveCycle(jump: true);
        Assert.That(stepped, Is.EqualTo(jumped));
        Assert.That(stepped, Is.GreaterThan(0UL));
    }

    /// <summary>
    /// Verifies a full receive FIFO refuses further posts and signals backpressure.
    /// </summary>
    [Test]
    public void ReceiveFifo_WhenFull_SignalsBackpressureAndRejectsPosts()
    {
        var config = LocalReadyConfig();
        config.ReceiveBufferBytes = 2;
        using var harness = PacingHarness.Create(config);
        var changes = new List<bool>();
        harness.Card.ReceiveBackpressureChanged += changes.Add;

        harness.Card.PostReceive(0x01);
        harness.Card.PostReceive(0x02);
        harness.Pump();
        Assert.Multiple(() =>
        {
            Assert.That(harness.Card.ReceiveFifoFull, Is.True);
            Assert.That(harness.Card.ReceiveCanAccept, Is.False);
            Assert.That(changes, Does.Contain(false));
        });

        harness.Card.PostReceive(0x03);
        Assert.That(harness.Card.ReceiveFifoCount, Is.EqualTo(2));

        PocketSerialTestHelpers.EnablePort(harness.Card);
        harness.Pump();
        harness.AdvanceReceive();
        harness.Card.Acia.ReadData(sideEffectFree: false);
        Assert.That(harness.Card.ReceiveCanAccept, Is.True);
    }

    /// <summary>
    /// Verifies a rejected post still wakes the sender after unchanged line work clocks the buffer empty.
    /// </summary>
    [Test]
    public void ReceiveBackpressure_RejectedPostThenUnchangedLines_WakesSender()
    {
        var config = LocalReadyConfig();
        config.ReceiveBufferBytes = 1;
        using var harness = PacingHarness.Create(config);
        PocketSerialTestHelpers.EnablePort(harness.Card);
        var changes = new List<bool>();
        harness.Card.ReceiveBackpressureChanged += changes.Add;

        Assert.That(harness.Card.PostReceive(0x41), Is.True);
        Assert.That(harness.Card.PostReceive(0x42), Is.False);
        harness.Card.PostLines(SerialLineState.HoldCarrier);
        harness.Pump();
        harness.AdvanceReceive();

        Assert.Multiple(() =>
        {
            Assert.That(changes, Does.Contain(true));
            Assert.That(harness.Card.ReceiveCanAccept, Is.True);
            Assert.That(harness.Card.PostReceive(0x42), Is.True);
        });
    }

    /// <summary>
    /// Verifies a refused sender's availability handler can enqueue the next byte without losing order.
    /// </summary>
    [Test]
    public void ReceiveBackpressure_HandlerEnqueue_DeliversBothBytesInOrder()
    {
        var config = LocalReadyConfig();
        config.ReceiveBufferBytes = 1;
        using var harness = PacingHarness.Create(config);
        PocketSerialTestHelpers.EnablePort(harness.Card);
        var received = new List<byte>();
        bool enqueued = false;
        harness.Card.ReceiveBackpressureChanged += canAccept =>
        {
            if (canAccept && !enqueued)
            {
                enqueued = true;
                harness.Card.EnqueueReceivedByte(0x42);
            }
        };

        Assert.That(harness.Card.PostReceive(0x41), Is.True);
        Assert.That(harness.Card.PostReceive(0x42), Is.False);
        harness.Pump();
        Assert.That(harness.Card.ReceiveShifterBusy, Is.True);

        harness.AdvanceReceive();
        Assert.That(harness.Card.Acia.ReadData(sideEffectFree: false), Is.EqualTo(0x41));
        received.Add(0x41);
        harness.Pump();
        harness.AdvanceReceive();
        Assert.That(harness.Card.Acia.ReadData(sideEffectFree: false), Is.EqualTo(0x42));
        received.Add(0x42);

        Assert.Multiple(() =>
        {
            Assert.That(received, Is.EqualTo(new byte[] { 0x41, 0x42 }));
            Assert.That(harness.Card.ReceiveShifterBusy, Is.False);
            Assert.That(harness.Card.ReceiveFifoCount, Is.EqualTo(0));
        });
    }

    /// <summary>
    /// Verifies filling a one-byte buffer publishes false, then true once the frame starts.
    /// </summary>
    [Test]
    public void ReceiveBackpressure_ExactFillWithoutRefusal_RaisesFalseThenTrue()
    {
        var config = LocalReadyConfig();
        config.ReceiveBufferBytes = 1;
        using var harness = PacingHarness.Create(config);
        PocketSerialTestHelpers.EnablePort(harness.Card);
        var changes = new List<bool>();
        harness.Card.ReceiveBackpressureChanged += changes.Add;

        Assert.That(harness.Card.PostReceive(0x41), Is.True);
        harness.Pump();

        Assert.That(changes, Is.EqualTo(new[] { false, true }));
        Assert.That(harness.Card.ReceiveShifterBusy, Is.True);
    }

    /// <summary>
    /// Verifies a same-batch line update that starts a receive frame still publishes fullness first.
    /// </summary>
    [Test]
    public void ReceiveBackpressure_LineWorkStartsFrame_RaisesFalseThenTrue()
    {
        var config = LocalReadyConfig();
        config.ReceiveBufferBytes = 1;
        using var harness = PacingHarness.Create(config);
        PocketSerialTestHelpers.EnablePort(harness.Card);
        harness.Pump();

        var changes = new List<bool>();
        bool shifterBusyDuringFalse = true;
        harness.Card.ReceiveBackpressureChanged += canAccept =>
        {
            changes.Add(canAccept);
            if (!canAccept)
            {
                shifterBusyDuringFalse = harness.Card.ReceiveShifterBusy;
            }
        };

        harness.Card.PostReceive(0x41);
        harness.Card.PostLines(SerialLineState.HoldCarrier);
        harness.Pump();

        Assert.Multiple(() =>
        {
            Assert.That(changes, Is.EqualTo(new[] { false, true }));
            Assert.That(shifterBusyDuringFalse, Is.False);
            Assert.That(harness.Card.ReceiveShifterBusy, Is.True);
        });
    }

    /// <summary>
    /// Verifies a power-on reset during the early fullness callback drops the detached receive batch.
    /// </summary>
    [Test]
    public void ReceiveBackpressure_PowerOnResetDuringFalseEvent_DropsDetachedBatch()
    {
        var config = LocalReadyConfig();
        config.ReceiveBufferBytes = 1;
        using var harness = PacingHarness.Create(config);
        harness.Card.ReceiveBackpressureChanged += canAccept =>
        {
            if (!canAccept)
            {
                harness.Card.PowerOnReset();
            }
        };

        Assert.That(harness.Card.PostReceive(0x41), Is.True);
        harness.Pump();

        Assert.Multiple(() =>
        {
            Assert.That(harness.Card.SnapshotReceiveFifo(), Is.Empty);
            Assert.That(harness.Card.ReceiveFifoCount, Is.EqualTo(0));
            Assert.That(harness.Card.ReceiveCanAccept, Is.True);
            Assert.That(harness.Card.Acia.ReceiveHoldingFull, Is.False);
        });
    }

    /// <summary>
    /// Verifies a refused post before drain still publishes false, then true once space opens.
    /// </summary>
    [Test]
    public void ReceiveBackpressure_RefusedPostBeforeDrain_RaisesFalseThenTrue()
    {
        var config = LocalReadyConfig();
        config.ReceiveBufferBytes = 1;
        using var harness = PacingHarness.Create(config);
        var changes = new List<bool>();
        harness.Card.ReceiveBackpressureChanged += changes.Add;

        Assert.That(harness.Card.PostReceive(0x41), Is.True);
        Assert.That(harness.Card.PostReceive(0x42), Is.False);
        harness.Pump();
        Assert.That(changes, Is.EqualTo(new[] { false }));

        PocketSerialTestHelpers.EnablePort(harness.Card);
        harness.Pump();
        harness.AdvanceReceive();
        Assert.That(changes, Is.EqualTo(new[] { false, true }));
    }

    /// <summary>
    /// Verifies a pre-Initialize availability handler post is applied without a later unrelated post.
    /// </summary>
    [Test]
    public void ReceiveBackpressure_BeforeInitialize_HandlerPostIsApplied()
    {
        var config = LocalReadyConfig();
        config.ReceiveBufferBytes = 1;
        using var card = new PocketSerialCard(config);
        card.Acia.WriteCommand(0x0B, sideEffectFree: false);
        bool posted = false;
        card.ReceiveBackpressureChanged += canAccept =>
        {
            if (canAccept && !posted)
            {
                posted = true;
                card.PostReceive(0x42);
            }
        };

        Assert.That(card.PostReceive(0x41), Is.True);
        Assert.That(posted, Is.True);
        Assert.That(card.Acia.ReadData(sideEffectFree: false), Is.EqualTo(0x41));
        card.SetLineInputs(cts: true, dsr: true, dcd: true);
        Assert.That(card.Acia.ReadData(sideEffectFree: false), Is.EqualTo(0x42));
    }

    /// <summary>
    /// Verifies one pending receive occupies a single buffer slot before and after drain.
    /// </summary>
    [Test]
    public void ReceiveOccupancy_PendingByte_IsNotDoubleCounted()
    {
        var config = LocalReadyConfig();
        config.ReceiveBufferBytes = 2;
        using var harness = PacingHarness.Create(config);

        Assert.That(harness.Card.PostReceive(0x51), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(harness.Card.ReceiveFifoCount, Is.EqualTo(1));
            Assert.That(harness.Card.ReceiveCanAccept, Is.True);
        });

        harness.Pump();
        Assert.Multiple(() =>
        {
            Assert.That(harness.Card.ReceiveFifoCount, Is.EqualTo(1));
            Assert.That(harness.Card.ReceiveCanAccept, Is.True);
            Assert.That(harness.Card.PostReceive(0x52), Is.True);
        });
    }

    /// <summary>
    /// Verifies host posts can fill the FIFO while the scheduler is idle and do not set RDRF.
    /// </summary>
    [Test]
    public void PausedMachine_HostPostsFillFifo_WithoutClockingAcia()
    {
        using var harness = PacingHarness.Create();
        PocketSerialTestHelpers.EnablePort(harness.Card);
        harness.Card.PostReceive(0x41);
        harness.Card.PostReceive(0x42);

        Assert.Multiple(() =>
        {
            Assert.That(harness.Card.ReceiveFifoCount, Is.EqualTo(2));
            Assert.That(harness.Card.Acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(0));
            Assert.That(harness.Card.ReceiveShifterBusy, Is.False);
        });
    }

    /// <summary>
    /// Verifies a control write reschedules an unfinished transfer from the current cycle.
    /// </summary>
    [Test]
    public void ControlWrite_ReschedulesUnfinishedTransmitFromCurrentCycle()
    {
        using var harness = PacingHarness.Create();
        PocketSerialTestHelpers.EnablePort(harness.Card);
        harness.Card.CaptureTransmittedBytes = true;
        harness.Card.Acia.WriteControl(0x1E, sideEffectFree: false);
        harness.Card.Acia.WriteData(0x55, sideEffectFree: false);
        harness.Scheduler.Advance(10);

        harness.Card.Acia.WriteControl(0x1F, sideEffectFree: false);
        int faster = harness.Card.TransmitCyclesPerFrame;
        harness.Scheduler.Advance((ulong)(faster - 1));
        Assert.That(harness.Card.TransmittedBytes, Is.Empty);

        harness.Scheduler.Advance(1);
        Assert.That(harness.Card.TransmittedBytes, Is.EqualTo(new byte[] { 0x55 }));
    }

    /// <summary>
    /// Verifies a transport reject keeps the shifter byte and leaves TDRE set.
    /// </summary>
    [Test]
    public void Transmit_TransportReject_KeepsByteAndLeavesTdreSet()
    {
        var factory = new RejectOnceFactory();
        using var harness = PacingHarness.Create(LocalReadyConfig(), factory);
        PocketSerialTestHelpers.EnablePort(harness.Card);
        harness.Card.Acia.WriteData(0x77, sideEffectFree: false);
        harness.AdvanceTransmit();

        Assert.Multiple(() =>
        {
            Assert.That(harness.Card.TransmitShifterBusy, Is.True);
            Assert.That(harness.Card.Acia.PeekStatus() & Acia6551.StatusTdre, Is.EqualTo(Acia6551.StatusTdre));
        });

        harness.AdvanceTransmit();
        Assert.That(harness.Card.TransmitShifterBusy, Is.False);
        Assert.That(factory.Accepted, Is.EqualTo(new byte[] { 0x77 }));
    }

    /// <summary>
    /// Verifies carrier loss prevents a new receive frame from starting.
    /// </summary>
    [Test]
    public void CarrierLoss_DoesNotStartNewReceiveFrame()
    {
        using var harness = PacingHarness.Create();
        PocketSerialTestHelpers.EnablePort(harness.Card);
        harness.Card.SetLineInputs(cts: true, dsr: true, dcd: false);
        harness.Card.PostReceive(0x61);
        harness.Pump();

        Assert.Multiple(() =>
        {
            Assert.That(harness.Card.ReceiveShifterBusy, Is.False);
            Assert.That(harness.Card.ReceiveFifoCount, Is.EqualTo(1));
            Assert.That(harness.Card.Acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(0));
        });
    }

    /// <summary>
    /// Verifies XON and XOFF are delivered as ordinary transmit bytes.
    /// </summary>
    [Test]
    public void Transmit_XonAndXoff_AreOrdinaryDataBytes()
    {
        using var harness = PacingHarness.Create();
        PocketSerialTestHelpers.EnablePort(harness.Card);
        harness.Card.CaptureTransmittedBytes = true;
        harness.Card.Acia.WriteData(0x11, sideEffectFree: false);
        harness.AdvanceTransmit();
        harness.Card.Acia.WriteData(0x13, sideEffectFree: false);
        harness.AdvanceTransmit();

        Assert.That(harness.Card.TransmittedBytes, Is.EqualTo(new byte[] { 0x11, 0x13 }));
    }

    /// <summary>
    /// Verifies two cards keep independent pacing, FIFO, and overrun state.
    /// </summary>
    [Test]
    public void TwoCards_KeepIndependentPacingAndBuffers()
    {
        using var first = PacingHarness.Create(externalBaud: 9600);
        using var second = PacingHarness.Create(externalBaud: 19200);
        PocketSerialTestHelpers.EnablePort(first.Card);
        PocketSerialTestHelpers.EnablePort(second.Card);
        first.Card.Acia.WriteControl(0x0E, sideEffectFree: false);
        second.Card.Acia.WriteControl(0x0E, sideEffectFree: false);

        first.Card.PostReceive(0xA1);
        first.Card.PostReceive(0xA2);
        first.Pump();
        first.AdvanceReceive();
        first.AdvanceReceive();

        second.Card.PostReceive(0xB1);
        second.Pump();

        Assert.Multiple(() =>
        {
            Assert.That(first.Card.ReceiveBaud, Is.EqualTo(9600));
            Assert.That(second.Card.ReceiveBaud, Is.EqualTo(19200));
            Assert.That(first.Card.OverrunCount, Is.EqualTo(1));
            Assert.That(second.Card.OverrunCount, Is.EqualTo(0));
            Assert.That(second.Card.ReceiveShifterBusy, Is.True);
            Assert.That(second.Card.Acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(0));
            Assert.That(first.Card.Acia, Is.Not.SameAs(second.Card.Acia));
        });
    }

    /// <summary>
    /// Verifies every RTS change is reported to the transport.
    /// </summary>
    [Test]
    public void RtsChanges_AreReportedToTransport()
    {
        var factory = new RecordingRtsFactory();
        using var harness = PacingHarness.Create(LocalReadyConfig(), factory);
        harness.Card.Acia.WriteCommand(0x0B, sideEffectFree: false);
        harness.Card.Acia.WriteCommand(0x01, sideEffectFree: false);

        Assert.That(factory.Transport.RtsStates, Is.EqualTo(new[] { false, true, false }));
    }

    /// <summary>
    /// Verifies loopback rejects a completed transmit while the receive FIFO is full.
    /// </summary>
    [Test]
    public void Loopback_FullReceiveFifo_RejectsTransmitUntilSpaceFrees()
    {
        var config = new PocketSerialConfig
        {
            ReceiveBufferBytes = 1,
            Transport = new PocketSerialConfig.PocketSerialTransportConfig { Kind = "loopback" },
            Loopback = new PocketSerialConfig.PocketSerialLoopbackConfig { CrossLines = false },
        };
        using var harness = PacingHarness.Create(config);
        PocketSerialTestHelpers.EnablePort(harness.Card);
        harness.Card.SetLineInputs(cts: true, dsr: true, dcd: false);
        harness.Card.PostReceive(0x01);
        harness.Pump();
        Assert.That(harness.Card.ReceiveFifoFull, Is.True);

        harness.Card.Acia.WriteData(0x33, sideEffectFree: false);
        harness.AdvanceTransmit();
        Assert.That(harness.Card.TransmitShifterBusy, Is.True);

        harness.Card.SetLineInputs(cts: true, dsr: true, dcd: true);
        harness.AdvanceReceive();
        harness.Card.Acia.ReadData(sideEffectFree: false);
        harness.AdvanceTransmit();
        Assert.That(harness.Card.TransmitShifterBusy, Is.False);
    }

    /// <summary>
    /// Verifies pending echo bytes stay ordered when receive outruns transmit.
    /// </summary>
    [Test]
    public void Echo_WhenReceiveOutrunsTransmit_PreservesByteOrder()
    {
        var config = LocalReadyConfig(externalBaud: 19200);
        config.Transport.HonorRts = false;
        using var harness = PacingHarness.Create(config);
        harness.Card.CaptureTransmittedBytes = true;
        harness.Card.Acia.WriteControl(0x0E, sideEffectFree: false);
        harness.Card.Acia.WriteCommand(0x11, sideEffectFree: false);

        harness.Card.PostReceive(0xA1);
        harness.Card.PostReceive(0xA2);
        harness.Card.PostReceive(0xA3);
        harness.Pump();
        harness.AdvanceReceive();
        harness.AdvanceReceive();
        harness.AdvanceReceive();

        for (int i = 0; i < 6; i++)
        {
            harness.AdvanceTransmit();
        }

        Assert.That(harness.Card.TransmittedBytes, Is.EqualTo(new byte[] { 0xA1, 0xA2, 0xA3 }));
    }

    /// <summary>
    /// Verifies a queued echo starts once after a rejected transmit is accepted.
    /// </summary>
    [Test]
    public void Echo_AfterRejectedTransmit_DoesNotRetransmitPendingByte()
    {
        var factory = new RejectOnceFactory();
        var config = LocalReadyConfig();
        config.Transport.HonorRts = false;
        using var harness = PacingHarness.Create(config, factory);
        harness.Card.Acia.WriteControl(0x1E, sideEffectFree: false);
        harness.Card.Acia.WriteCommand(0x11, sideEffectFree: false);

        harness.Card.PostReceive(0xB1);
        harness.Pump();
        harness.AdvanceReceive();
        harness.AdvanceTransmit();
        harness.Card.Acia.ReadData(sideEffectFree: false);

        harness.Card.PostReceive(0xB2);
        harness.Pump();
        harness.AdvanceReceive();
        harness.AdvanceTransmit();
        harness.AdvanceTransmit();

        Assert.That(factory.Accepted, Is.EqualTo(new byte[] { 0xB1, 0xB2 }));
    }

    /// <summary>
    /// Verifies concurrent FIFO fill and drain leave backpressure matching the final occupancy.
    /// </summary>
    [Test]
    public void ReceiveBackpressure_ConcurrentPostAndDrain_EndsConsistent()
    {
        var config = LocalReadyConfig();
        config.ReceiveBufferBytes = 4;
        using var harness = PacingHarness.Create(config);
        PocketSerialTestHelpers.EnablePort(harness.Card);
        bool? last = null;
        harness.Card.ReceiveBackpressureChanged += canAccept => last = canAccept;

        var worker = new Thread(() =>
        {
            for (int i = 0; i < 32; i++)
            {
                harness.Card.PostReceive((byte)i);
            }
        });
        worker.Start();
        for (int i = 0; i < 16; i++)
        {
            harness.Pump();
            if ((harness.Card.Acia.PeekStatus() & Acia6551.StatusRdrf) != 0)
            {
                harness.Card.Acia.ReadData(sideEffectFree: false);
            }

            harness.AdvanceReceive();
        }

        Assert.That(worker.Join(TimeSpan.FromSeconds(5)), Is.True);
        harness.Pump();
        Assert.That(last ?? harness.Card.ReceiveCanAccept, Is.EqualTo(harness.Card.ReceiveCanAccept));
        Assert.That(harness.Card.ReceiveCanAccept, Is.EqualTo(!harness.Card.ReceiveFifoFull));
    }

    private static ulong ObserveReceiveCycle(bool jump)
    {
        using var harness = PacingHarness.Create();
        PocketSerialTestHelpers.EnablePort(harness.Card);
        harness.Card.PostReceive(0x7E);
        harness.Pump();
        if (jump)
        {
            harness.Scheduler.JumpToNextEventAndDispatch();
        }
        else
        {
            while ((harness.Card.Acia.PeekStatus() & Acia6551.StatusRdrf) == 0)
            {
                harness.Scheduler.Advance(1);
            }
        }

        return harness.Scheduler.Now.Value;
    }

    private static PocketSerialConfig LocalReadyConfig(int externalBaud = 9600)
        => new()
        {
            ExternalBaud = externalBaud,
            Transport = new PocketSerialConfig.PocketSerialTransportConfig { Kind = "local-ready" },
        };

    private sealed class PacingHarness : IDisposable
    {
        private readonly PocketSerialTestContext context;

        private PacingHarness(PocketSerialCard card, PocketSerialTestContext context)
        {
            Card = card;
            this.context = context;
        }

        public PocketSerialCard Card { get; }

        public IScheduler Scheduler => context.Scheduler;

        public static PacingHarness Create(int externalBaud = 9600)
            => Create(LocalReadyConfig(externalBaud));

        public static PacingHarness Create(PocketSerialConfig config, ISerialTransportFactory? factory = null)
        {
            var context = new PocketSerialTestContext();
            var card = new PocketSerialCard(config, logger: null, factory, CpuClockHz);
            context.Attach(card);
            return new PacingHarness(card, context);
        }

        public void Pump() => context.Pump();

        public void AdvanceTransmit()
            => context.AdvanceTransmit(Card);

        public void AdvanceReceive()
            => context.AdvanceReceive(Card);

        public void Dispose() => Card.Dispose();
    }

    private sealed class RejectOnceFactory : ISerialTransportFactory
    {
        public List<byte> Accepted { get; } = [];

        public bool CanCreate(string kind) => true;

        public ISerialTransport Create(PocketSerialConfig config) => new RejectOnceTransport(Accepted);
    }

    private sealed class RejectOnceTransport(List<byte> accepted) : ISerialTransport
    {
        private bool rejected;
        private bool disposed;

        public string Kind => "local-ready";

        public void Start(ISerialTransportHost host)
        {
        }

        public void Stop()
        {
        }

        public void ApplyIdleLines()
        {
        }

        public bool TryEnqueueTransmit(byte value)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (!rejected)
            {
                rejected = true;
                return false;
            }

            accepted.Add(value);
            return true;
        }

        public void SetDtr(bool asserted)
        {
        }

        public void SetRts(bool asserted)
        {
        }

        public void SetBreak(bool asserted)
        {
        }

        public void Dispose() => disposed = true;
    }

    private sealed class RecordingRtsFactory : ISerialTransportFactory
    {
        public RecordingRtsTransport Transport { get; } = new();

        public bool CanCreate(string kind) => true;

        public ISerialTransport Create(PocketSerialConfig config) => Transport;
    }

    private sealed class RecordingRtsTransport : ISerialTransport
    {
        public List<bool> RtsStates { get; } = [];

        public string Kind => "local-ready";

        public void Start(ISerialTransportHost host)
        {
        }

        public void Stop()
        {
        }

        public void ApplyIdleLines()
        {
        }

        public bool TryEnqueueTransmit(byte value) => true;

        public void SetDtr(bool asserted)
        {
        }

        public void SetRts(bool asserted) => RtsStates.Add(asserted);

        public void SetBreak(bool asserted)
        {
        }

        public void Dispose()
        {
        }
    }
}