// <copyright file="PocketSerialReceivePath.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Configuration;

/// <summary>
/// Machine-thread receive FIFO, shifter, timer, and overrun counting for PocketSerial.
/// </summary>
internal sealed class PocketSerialReceivePath
{
    private const string ReceiveTimerTag = "pocketserial-rx";

    private readonly Queue<SerialReceivedByte> receiveFifo = new();
    private readonly PocketSerialHostMailbox mailbox;
    private readonly PocketSerialConfig config;
    private readonly Acia6551 acia;
    private readonly Func<IScheduler?> getScheduler;
    private readonly Func<bool> dcdAsserted;
    private readonly Func<int> receiveCyclesPerFrame;
    private readonly RtsFlowGate rtsGate;
    private EventHandle? receiveTimer;
    private SerialReceivedByte receiveShifterByte;
    private bool receiveShifterBusy;
    private int overrunCount;

    /// <summary>
    /// Initializes a new instance of the <see cref="PocketSerialReceivePath"/> class.
    /// </summary>
    /// <param name="mailbox">The occupancy and backpressure mailbox.</param>
    /// <param name="config">The card configuration.</param>
    /// <param name="acia">The card ACIA.</param>
    /// <param name="getScheduler">Returns the attached scheduler, if any.</param>
    /// <param name="dcdAsserted">Returns whether 6551 <c>/DCD</c> is asserted.</param>
    /// <param name="receiveCyclesPerFrame">Returns the receive frame time in CPU cycles.</param>
    public PocketSerialReceivePath(
        PocketSerialHostMailbox mailbox,
        PocketSerialConfig config,
        Acia6551 acia,
        Func<IScheduler?> getScheduler,
        Func<bool> dcdAsserted,
        Func<int> receiveCyclesPerFrame)
    {
        this.mailbox = mailbox;
        this.config = config;
        this.acia = acia;
        this.getScheduler = getScheduler;
        this.dcdAsserted = dcdAsserted;
        this.receiveCyclesPerFrame = receiveCyclesPerFrame;
        rtsGate = new RtsFlowGate(config.Transport.HonorRts ?? true);
    }

    /// <summary>
    /// Gets a value indicating whether the receive shifter currently holds a byte.
    /// </summary>
    public bool ShifterBusy => receiveShifterBusy;

    /// <summary>
    /// Gets the number of receive overruns observed by this card.
    /// </summary>
    public int OverrunCount => overrunCount;

    /// <summary>
    /// Gets the FIFO bytes in arrival order.
    /// </summary>
    /// <returns>The FIFO values.</returns>
    public byte[] SnapshotFifo()
    {
        byte[] snapshot = new byte[receiveFifo.Count];
        int index = 0;
        foreach (SerialReceivedByte item in receiveFifo)
        {
            snapshot[index++] = item.Value;
        }

        return snapshot;
    }

    /// <summary>
    /// Moves one drained receive byte onto the FIFO, or releases occupancy when the FIFO is full.
    /// </summary>
    /// <param name="received">The received byte.</param>
    public void ApplyReceivedByte(SerialReceivedByte received)
    {
        if (receiveFifo.Count < config.ReceiveBufferBytes)
        {
            receiveFifo.Enqueue(received);
        }
        else
        {
            mailbox.ReleaseOccupancy(1);
        }
    }

    /// <summary>
    /// Discards FIFO bytes after carrier loss. Occupancy is released; notification waits until lines are applied.
    /// </summary>
    /// <returns>The number of discarded bytes.</returns>
    public int DiscardFifo()
    {
        int removed = receiveFifo.Count;
        receiveFifo.Clear();
        mailbox.ReleaseOccupancy(removed);
        return removed;
    }

    /// <summary>
    /// Starts a receive frame when the shifter, lines, and FIFO allow it.
    /// </summary>
    public void TryStartFrame()
    {
        if (!CanStartFrame() || receiveFifo.Count == 0)
        {
            return;
        }

        SerialReceivedByte next = receiveFifo.Dequeue();
        mailbox.ReleaseOccupancy(1);
        receiveShifterByte = next;
        receiveShifterBusy = true;
        IScheduler? scheduler = getScheduler();
        if (scheduler is null)
        {
            CompleteFrame();
        }
        else
        {
            receiveTimer = scheduler.ScheduleAfter(
                (ulong)receiveCyclesPerFrame(),
                ScheduledEventKind.DeviceTimer,
                0,
                _ => OnReceiveTimer(),
                ReceiveTimerTag);
        }

        mailbox.PublishIfChanged();
    }

    /// <summary>
    /// Reschedules an unfinished receive frame after a baud or framing change.
    /// </summary>
    public void RescheduleUnfinished()
    {
        IScheduler? scheduler = getScheduler();
        if (scheduler is null || !receiveShifterBusy)
        {
            return;
        }

        CancelTimer();
        receiveTimer = scheduler.ScheduleAfter(
            (ulong)receiveCyclesPerFrame(),
            ScheduledEventKind.DeviceTimer,
            0,
            _ => OnReceiveTimer(),
            ReceiveTimerTag);
    }

    /// <summary>
    /// Cancels the receive timer.
    /// </summary>
    public void CancelTimer()
    {
        if (receiveTimer is not { } pending)
        {
            return;
        }

        getScheduler()?.Cancel(pending);
        receiveTimer = null;
    }

    /// <summary>
    /// Clears FIFO, shifter, timer, and overrun state.
    /// </summary>
    public void Reset()
    {
        receiveFifo.Clear();
        receiveShifterBusy = false;
        overrunCount = 0;
        CancelTimer();
        rtsGate.Reset();
    }

    /// <summary>
    /// Clears the shifter without touching the FIFO. Used by hardware reset after timers cancel.
    /// </summary>
    public void ClearShifter()
    {
        receiveShifterBusy = false;
        rtsGate.Reset();
    }

    /// <summary>
    /// Records guest RTS for the receive-path flow-control gate.
    /// </summary>
    /// <param name="asserted">Whether guest RTS is asserted.</param>
    internal void UpdateRts(bool asserted) => rtsGate.Update(asserted);

    private bool CanStartFrame()
    {
        if (receiveShifterBusy || !acia.DtrAsserted || !dcdAsserted())
        {
            return false;
        }

        IScheduler? scheduler = getScheduler();
        if (scheduler is null && acia.ReceiveHoldingFull)
        {
            return false;
        }

        if (!rtsGate.AllowsReceive)
        {
            return false;
        }

        return receiveFifo.Count > 0;
    }

    private void OnReceiveTimer()
    {
        receiveTimer = null;
        CompleteFrame();
    }

    private void CompleteFrame()
    {
        if (!receiveShifterBusy)
        {
            return;
        }

        SerialReceivedByte next = receiveShifterByte;
        receiveShifterBusy = false;
        if (next.Break)
        {
            acia.ReportIncomingBreak();
        }

        bool holdingWasFull = acia.ReceiveHoldingFull;
        if (!acia.ReceiveByte(next.Value, next.ParityError, next.FramingError))
        {
            RequeueReceiveFront(next);
            return;
        }

        if (holdingWasFull)
        {
            overrunCount++;
        }

        TryStartFrame();
    }

    private void RequeueReceiveFront(SerialReceivedByte value)
    {
        SerialReceivedByte[] rest = receiveFifo.ToArray();
        receiveFifo.Clear();
        receiveFifo.Enqueue(value);
        foreach (SerialReceivedByte item in rest)
        {
            receiveFifo.Enqueue(item);
        }

        mailbox.IncrementOccupancy();
        mailbox.PublishIfChanged();
    }
}