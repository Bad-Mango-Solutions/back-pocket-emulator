// <copyright file="PocketSerialTransmitPath.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Machine-thread transmit echoes, timer, and retry for PocketSerial.
/// </summary>
internal sealed class PocketSerialTransmitPath
{
    private const string TransmitTimerTag = "pocketserial-tx";

    private readonly LinkedList<byte> pendingEchoes = new();
    private readonly Acia6551 acia;
    private readonly Func<IScheduler?> getScheduler;
    private readonly Func<ISerialTransport> getTransport;
    private readonly Func<int> transmitCyclesPerFrame;
    private EventHandle? transmitTimer;
    private bool transmitRetryPosted;
    private bool deliveringTransmit;

    /// <summary>
    /// Initializes a new instance of the <see cref="PocketSerialTransmitPath"/> class.
    /// </summary>
    /// <param name="acia">The card ACIA.</param>
    /// <param name="getScheduler">Returns the attached scheduler, if any.</param>
    /// <param name="getTransport">Returns the live transport.</param>
    /// <param name="transmitCyclesPerFrame">Returns the transmit frame time in CPU cycles.</param>
    public PocketSerialTransmitPath(
        Acia6551 acia,
        Func<IScheduler?> getScheduler,
        Func<ISerialTransport> getTransport,
        Func<int> transmitCyclesPerFrame)
    {
        this.acia = acia;
        this.getScheduler = getScheduler;
        this.getTransport = getTransport;
        this.transmitCyclesPerFrame = transmitCyclesPerFrame;
    }

    /// <summary>
    /// Queues an echo when the shifter cannot start it immediately.
    /// </summary>
    /// <param name="value">The echo byte.</param>
    public void OnEchoRequested(byte value)
    {
        if (!acia.TryStartEchoTransmit(value))
        {
            pendingEchoes.AddLast(value);
        }
    }

    /// <summary>
    /// Starts or continues a transmit frame, including a pending echo.
    /// </summary>
    public void TrySchedule()
    {
        if (!acia.TransmitShifterBusy)
        {
            if (pendingEchoes.Count > 0)
            {
                byte echo = pendingEchoes.First!.Value;
                pendingEchoes.RemoveFirst();
                if (!acia.TryStartEchoTransmit(echo))
                {
                    pendingEchoes.AddFirst(echo);
                }
            }

            if (!acia.TransmitShifterBusy)
            {
                return;
            }
        }

        IScheduler? scheduler = getScheduler();
        if (scheduler is null)
        {
            DeliverTransmitFrame();
            return;
        }

        if (transmitTimer is not null)
        {
            return;
        }

        transmitTimer = scheduler.ScheduleAfter(
            (ulong)transmitCyclesPerFrame(),
            ScheduledEventKind.DeviceTimer,
            0,
            _ => OnTransmitTimer(),
            TransmitTimerTag);
    }

    /// <summary>
    /// Reschedules an unfinished transmit frame after a baud or framing change.
    /// </summary>
    public void RescheduleUnfinished()
    {
        if (getScheduler() is null || !acia.TransmitShifterBusy)
        {
            return;
        }

        CancelTimer();
        transmitRetryPosted = false;
        TrySchedule();
    }

    /// <summary>
    /// Cancels the transmit timer and retry flag.
    /// </summary>
    public void CancelTimer()
    {
        if (transmitTimer is { } pending)
        {
            getScheduler()?.Cancel(pending);
            transmitTimer = null;
        }

        transmitRetryPosted = false;
    }

    /// <summary>
    /// Clears pending echoes and the transmit timer.
    /// </summary>
    public void Reset()
    {
        pendingEchoes.Clear();
        CancelTimer();
    }

    private void OnTransmitTimer()
    {
        transmitTimer = null;
        DeliverTransmitFrame();
    }

    private void DeliverTransmitFrame()
    {
        if (deliveringTransmit || !acia.TransmitShifterBusy)
        {
            return;
        }

        deliveringTransmit = true;
        try
        {
            if (!getTransport().TryEnqueueTransmit(acia.TransmitShifterByte))
            {
                ScheduleTransmitRetry();
                return;
            }

            transmitRetryPosted = false;
            acia.CompleteTransmit();
        }
        finally
        {
            deliveringTransmit = false;
        }

        TrySchedule();
    }

    private void ScheduleTransmitRetry()
    {
        IScheduler? scheduler = getScheduler();
        if (scheduler is null || transmitRetryPosted)
        {
            return;
        }

        transmitRetryPosted = true;
        transmitTimer = scheduler.ScheduleAfter(
            (ulong)transmitCyclesPerFrame(),
            ScheduledEventKind.DeviceTimer,
            0,
            _ =>
            {
                transmitTimer = null;
                transmitRetryPosted = false;
                DeliverTransmitFrame();
            },
            TransmitTimerTag);
    }
}