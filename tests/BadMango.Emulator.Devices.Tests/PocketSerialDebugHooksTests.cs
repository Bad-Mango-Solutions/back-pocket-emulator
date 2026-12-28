// <copyright file="PocketSerialDebugHooksTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Interfaces.Signaling;
using BadMango.Emulator.Core.Signaling;

/// <summary>
/// Synthetic tests for PocketSerial debug and inspection hooks.
/// </summary>
[TestFixture]
public sealed class PocketSerialDebugHooksTests
{
    /// <summary>
    /// Verifies FIFO enqueue holds the byte until the receive frame completes.
    /// </summary>
    [Test]
    public void EnqueueReceivedByte_WaitsForReceiveFrame()
    {
        using var harness = DebugHarness.Create();
        harness.EnablePort();

        Assert.That(harness.Card.EnqueueReceivedByte(0x5A), Is.True);
        harness.Pump();

        Assert.Multiple(() =>
        {
            Assert.That(harness.Card.ReceiveShifterBusy, Is.True);
            Assert.That(harness.Card.Acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(0));
            Assert.That(harness.Card.PeekData(), Is.EqualTo(0x00));
        });

        harness.AdvanceReceive();
        Assert.Multiple(() =>
        {
            Assert.That(harness.Card.Acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(Acia6551.StatusRdrf));
            Assert.That(harness.Card.PeekData(), Is.EqualTo(0x5A));
        });
    }

    /// <summary>
    /// Verifies FIFO enqueue can overrun when the guest does not read.
    /// </summary>
    [Test]
    public void EnqueueReceivedByte_TwoBytesWithoutRead_SetsOverrun()
    {
        using var harness = DebugHarness.Create();
        harness.EnablePort();
        harness.Card.EnqueueReceivedByte(0x11);
        harness.Card.EnqueueReceivedByte(0x22);
        harness.Pump();
        harness.AdvanceReceive();
        harness.AdvanceReceive();

        Assert.Multiple(() =>
        {
            Assert.That(harness.Card.OverrunCount, Is.EqualTo(1));
            Assert.That(harness.Card.PeekData(), Is.EqualTo(0x11));
            Assert.That(harness.Card.Acia.PeekStatus() & Acia6551.StatusOvrn, Is.EqualTo(Acia6551.StatusOvrn));
        });
    }

    /// <summary>
    /// Verifies the FIFO snapshot copies bytes without dequeuing them.
    /// </summary>
    [Test]
    public void SnapshotReceiveFifo_IsNonDestructive()
    {
        using var card = new PocketSerialCard();
        card.Acia.WriteCommand(0x01, sideEffectFree: false);
        Assert.That(card.EnqueueReceivedByte(0x41), Is.True);
        Assert.That(card.EnqueueReceivedByte(0x42), Is.True);

        byte[] first = card.SnapshotReceiveFifo();
        byte[] second = card.SnapshotReceiveFifo();

        Assert.Multiple(() =>
        {
            Assert.That(first, Is.EqualTo(new byte[] { 0x41, 0x42 }));
            Assert.That(second, Is.EqualTo(first));
            Assert.That(card.ReceiveFifoCount, Is.EqualTo(2));
        });
    }

    /// <summary>
    /// Verifies debug enqueue preserves earlier transport posts still awaiting drain.
    /// </summary>
    [Test]
    public void EnqueueReceivedByte_PreservesPendingTransportOrder()
    {
        using var harness = DebugHarness.Create();
        harness.EnablePort();
        harness.Card.PostReceive(0x41);
        Assert.That(harness.Card.SnapshotReceiveFifo(), Is.EqualTo(new byte[] { 0x41 }));

        Assert.That(harness.Card.EnqueueReceivedByte(0x42), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(harness.Card.ReceiveShifterBusy, Is.True);
            Assert.That(harness.Card.SnapshotReceiveFifo(), Is.EqualTo(new byte[] { 0x42 }));
        });

        harness.AdvanceReceive();
        Assert.That(harness.Card.PeekData(), Is.EqualTo(0x41));
    }

    /// <summary>
    /// Verifies the card-level data peek leaves RDRF and IRQ set.
    /// </summary>
    [Test]
    public void PeekData_DoesNotClearRdrfOrIrq()
    {
        using var card = new PocketSerialCard();
        card.Acia.WriteCommand(0x09, sideEffectFree: false);
        Assert.That(card.InjectReceivedByte(0x61), Is.True);

        byte peeked = card.PeekData();
        byte status = card.PeekStatus();

        Assert.Multiple(() =>
        {
            Assert.That(peeked, Is.EqualTo(0x61));
            Assert.That(status & Acia6551.StatusRdrf, Is.EqualTo(Acia6551.StatusRdrf));
            Assert.That(status & Acia6551.StatusIrq, Is.EqualTo(Acia6551.StatusIrq));
            Assert.That(card.IrqPending, Is.True);
        });
    }

    /// <summary>
    /// Verifies transmit holding and shifter bytes are visible to debug inspection.
    /// </summary>
    [Test]
    public void TransmitState_ExposesHoldingAndShifterBytes()
    {
        using var harness = DebugHarness.Create();
        harness.EnablePort();
        harness.Card.Acia.WriteData(0x41, sideEffectFree: false);

        Assert.Multiple(() =>
        {
            Assert.That(harness.Card.TransmitHoldingFull, Is.False);
            Assert.That(harness.Card.TransmitShifterBusy, Is.True);
            Assert.That(harness.Card.TransmitShifterByte, Is.EqualTo(0x41));
        });

        harness.Card.Acia.WriteData(0x42, sideEffectFree: false);
        Assert.Multiple(() =>
        {
            Assert.That(harness.Card.TransmitHoldingFull, Is.True);
            Assert.That(harness.Card.TransmitHoldingByte, Is.EqualTo(0x42));
            Assert.That(harness.Card.TransmitShifterByte, Is.EqualTo(0x41));
        });
    }

    /// <summary>
    /// Verifies guest register accesses and line transitions land in the per-card ring.
    /// </summary>
    [Test]
    public void Trace_RecordsGuestAccessAndLineTransitions()
    {
        using var harness = DebugHarness.Install(2);
        harness.Card.SetTraceEnabled(true);
        harness.Write(0x0A, 0x0B);
        harness.Read(0x09);
        harness.Read(0x01);
        harness.Card.OverrideModemLine(PocketSerialModemLine.Dcd, asserted: false);

        PocketSerialTraceEntry[] entries = harness.Card.SnapshotTrace();
        Assert.Multiple(() =>
        {
            Assert.That(entries, Has.Some.Matches<PocketSerialTraceEntry>(entry =>
                entry.AddressOrLine == "$C0AA" && entry.Direction == "write" && entry.Value == 0x0B));
            Assert.That(entries, Has.Some.Matches<PocketSerialTraceEntry>(entry =>
                entry.AddressOrLine == "$C0A9" && entry.Direction == "read"));
            Assert.That(entries, Has.Some.Matches<PocketSerialTraceEntry>(entry =>
                entry.AddressOrLine == "$C0A1" && entry.Direction == "read"));
            Assert.That(entries, Has.Some.Matches<PocketSerialTraceEntry>(entry =>
                entry.AddressOrLine == "modem-dcd" && entry.Direction == "line" && entry.Value == 0));
            Assert.That(entries, Has.Some.Matches<PocketSerialTraceEntry>(entry =>
                entry.AddressOrLine == "card-dcd" && entry.Direction == "line" && entry.Value == 0));
        });
    }

    /// <summary>
    /// Verifies debug peeks are not recorded as guest accesses.
    /// </summary>
    [Test]
    public void Trace_IgnoresSideEffectFreeDebugReads()
    {
        using var harness = DebugHarness.Install(2);
        harness.Card.SetTraceEnabled(true);
        harness.Read(0x08, debug: true);
        harness.Read(0x09, debug: true);
        harness.Write(0x0A, 0x0B, debug: true);

        Assert.That(harness.Card.SnapshotTrace(), Is.Empty);
        Assert.That(harness.Card.PeekData(), Is.EqualTo(0x00));
        Assert.That(harness.Card.SnapshotTrace(), Is.Empty);
    }

    /// <summary>
    /// Verifies the trace ring drops the oldest samples at the default capacity.
    /// </summary>
    [Test]
    public void Trace_CapsAtDefaultCapacity()
    {
        using var harness = DebugHarness.Install(2);
        harness.Card.SetTraceEnabled(true);
        for (int i = 0; i < PocketSerialCard.DefaultTraceCapacity + 5; i++)
        {
            harness.Read(0x0A);
        }

        PocketSerialTraceEntry[] entries = harness.Card.SnapshotTrace();
        Assert.That(entries, Has.Length.EqualTo(PocketSerialCard.DefaultTraceCapacity));
    }

    /// <summary>
    /// Verifies two cards keep independent trace rings.
    /// </summary>
    [Test]
    public void Trace_IsPerCard()
    {
        using var first = DebugHarness.Install(2);
        using var second = DebugHarness.Install(4);
        first.Card.SetTraceEnabled(true);
        second.Card.SetTraceEnabled(true);
        first.Read(0x0B);
        second.Write(0x0B, 0x1E);

        Assert.Multiple(() =>
        {
            Assert.That(first.Card.SnapshotTrace(), Has.Length.EqualTo(1));
            Assert.That(second.Card.SnapshotTrace(), Has.Length.EqualTo(1));
            Assert.That(first.Card.SnapshotTrace()[0].AddressOrLine, Is.EqualTo("$C0AB"));
            Assert.That(second.Card.SnapshotTrace()[0].AddressOrLine, Is.EqualTo("$C0CB"));
        });
    }

    private sealed class DebugHarness : IDisposable
    {
        private readonly IOPageDispatcher? dispatcher;
        private readonly byte pageBase;
        private readonly ManualScheduler? scheduler;

        private DebugHarness(PocketSerialCard card, IOPageDispatcher? dispatcher, int slot, ManualScheduler? scheduler)
        {
            Card = card;
            this.dispatcher = dispatcher;
            pageBase = (byte)(0x80 + (slot << 4));
            this.scheduler = scheduler;
        }

        public PocketSerialCard Card { get; }

        public static DebugHarness Create()
        {
            var scheduler = new ManualScheduler();
            var card = new PocketSerialCard(new PocketSerialConfig(), logger: null, factory: null, PocketSerialCard.DefaultCpuClockHz);
            card.Initialize(new FakeEventContext(scheduler));
            return new DebugHarness(card, dispatcher: null, slot: 2, scheduler);
        }

        public static DebugHarness Install(int slot)
        {
            var dispatcher = new IOPageDispatcher();
            var slots = new SlotManager(dispatcher);
            var card = new PocketSerialCard();
            slots.Install(slot, card);
            return new DebugHarness(card, dispatcher, slot, scheduler: null);
        }

        public void EnablePort()
        {
            Card.Acia.WriteControl(0x1E, sideEffectFree: false);
            Card.Acia.WriteCommand(0x0B, sideEffectFree: false);
        }

        public void Pump() => scheduler?.DispatchDue();

        public void AdvanceReceive()
            => scheduler?.Advance((ulong)Card.ReceiveCyclesPerFrame);

        public byte Read(byte offset, bool debug = false)
        {
            byte pageOffset = (byte)(pageBase + offset);
            Addr address = 0xC000u + pageOffset;
            return dispatcher!.Read(pageOffset, debug ? DebugRead(address) : DataRead(address));
        }

        public void Write(byte offset, byte value, bool debug = false)
        {
            byte pageOffset = (byte)(pageBase + offset);
            Addr address = 0xC000u + pageOffset;
            dispatcher!.Write(pageOffset, value, debug ? DebugWrite(address, value) : DataWrite(address, value));
        }

        public void Dispose() => Card.Dispose();

        private static BusAccess DataRead(Addr address)
            => new(
                Address: address,
                Value: 0,
                WidthBits: 8,
                Mode: BusAccessMode.Decomposed,
                EmulationFlag: true,
                Intent: AccessIntent.DataRead,
                SourceId: 0,
                Cycle: 1,
                Flags: AccessFlags.None);

        private static BusAccess DataWrite(Addr address, byte value)
            => new(
                Address: address,
                Value: value,
                WidthBits: 8,
                Mode: BusAccessMode.Decomposed,
                EmulationFlag: true,
                Intent: AccessIntent.DataWrite,
                SourceId: 0,
                Cycle: 1,
                Flags: AccessFlags.None);

        private static BusAccess DebugRead(Addr address)
            => new(
                Address: address,
                Value: 0,
                WidthBits: 8,
                Mode: BusAccessMode.Decomposed,
                EmulationFlag: true,
                Intent: AccessIntent.DebugRead,
                SourceId: 0,
                Cycle: 1,
                Flags: AccessFlags.NoSideEffects);

        private static BusAccess DebugWrite(Addr address, byte value)
            => new(
                Address: address,
                Value: value,
                WidthBits: 8,
                Mode: BusAccessMode.Decomposed,
                EmulationFlag: true,
                Intent: AccessIntent.DebugWrite,
                SourceId: 0,
                Cycle: 1,
                Flags: AccessFlags.NoSideEffects);
    }

    private sealed class FakeEventContext(IScheduler scheduler) : IEventContext
    {
        public Cycle Now => Scheduler.Now;

        public IScheduler Scheduler { get; } = scheduler;

        public ISignalBus Signals { get; } = new SignalBus();

        public IMemoryBus Bus => throw new NotSupportedException();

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

    private sealed class ManualScheduler : IScheduler
    {
        private readonly List<Scheduled> events = [];
        private ulong now;
        private ulong nextId = 1;

        public Cycle Now => now;

        public int PendingEventCount => events.Count(evt => !evt.Consumed);

        public EventHandle ScheduleAt(Cycle due, ScheduledEventKind kind, int priority, Action<IEventContext> callback, object? tag = null)
        {
            ArgumentNullException.ThrowIfNull(callback);
            var handle = new EventHandle(nextId++);
            events.Add(new Scheduled(handle, due, kind, priority, callback));
            return handle;
        }

        public EventHandle ScheduleAfter(Cycle delta, ScheduledEventKind kind, int priority, Action<IEventContext> callback, object? tag = null)
            => ScheduleAt(now + delta, kind, priority, callback, tag);

        public bool Cancel(EventHandle handle)
        {
            for (int i = 0; i < events.Count; i++)
            {
                if (events[i].Handle.Equals(handle) && !events[i].Consumed)
                {
                    events[i] = events[i] with { Consumed = true };
                    return true;
                }
            }

            return false;
        }

        public void Advance(Cycle delta)
        {
            ulong target = now + delta;
            DispatchUntil(target);
            now = target;
        }

        public void DispatchDue() => DispatchUntil(now);

        public Cycle? PeekNextDue()
        {
            ulong? next = null;
            foreach (Scheduled evt in events)
            {
                if (!evt.Consumed && (next is null || evt.Due < next))
                {
                    next = evt.Due;
                }
            }

            return next;
        }

        public bool JumpToNextEventAndDispatch()
        {
            if (PeekNextDue() is not Cycle due)
            {
                return false;
            }

            if (due > now)
            {
                now = due;
            }

            DispatchUntil(now);
            return true;
        }

        public void FlushPending(bool keepDeferredWork = true)
        {
            for (int i = 0; i < events.Count; i++)
            {
                if (!keepDeferredWork || events[i].Kind != ScheduledEventKind.DeferredWork)
                {
                    events[i] = events[i] with { Consumed = true };
                }
            }
        }

        public void Reset()
        {
            events.Clear();
            now = 0;
        }

        private void DispatchUntil(ulong target)
        {
            while (true)
            {
                int index = -1;
                for (int i = 0; i < events.Count; i++)
                {
                    if (events[i].Consumed || events[i].Due > target)
                    {
                        continue;
                    }

                    if (index < 0
                        || events[i].Due < events[index].Due
                        || (events[i].Due == events[index].Due && events[i].Priority < events[index].Priority))
                    {
                        index = i;
                    }
                }

                if (index < 0)
                {
                    return;
                }

                Scheduled next = events[index];
                events[index] = next with { Consumed = true };
                now = next.Due;
                next.Callback(new FakeEventContext(this));
            }
        }

        private readonly record struct Scheduled(
            EventHandle Handle,
            ulong Due,
            ScheduledEventKind Kind,
            int Priority,
            Action<IEventContext> Callback,
            bool Consumed = false);
    }
}