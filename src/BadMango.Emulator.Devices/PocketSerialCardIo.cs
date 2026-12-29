// <copyright file="PocketSerialCardIo.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using BadMango.Emulator.Bus;

/// <summary>
/// Slot I/O handlers for PocketSerial DIP and ACIA registers.
/// </summary>
internal sealed class PocketSerialCardIo
{
    private readonly PocketSerialCard card;
    private readonly PocketSerialDip dip;
    private readonly Acia6551 acia;
    private readonly PocketSerialReceivePath receivePath;
    private readonly Action notifyGuestFraming;
    private readonly Action rescheduleUnfinishedTransfers;
    private readonly Action<BusAccess, byte, string, byte> recordGuestAccess;

    /// <summary>
    /// Initializes a new instance of the <see cref="PocketSerialCardIo"/> class.
    /// </summary>
    /// <param name="card">The owning card.</param>
    /// <param name="dip">The card DIP switches.</param>
    /// <param name="acia">The card ACIA.</param>
    /// <param name="receivePath">The receive path started after a data read.</param>
    /// <param name="handlers">The slot handler table to fill.</param>
    /// <param name="notifyGuestFraming">Publishes guest framing to the transport.</param>
    /// <param name="rescheduleUnfinishedTransfers">Reschedules unfinished frames.</param>
    /// <param name="recordGuestAccess">Records a guest access when tracing is enabled.</param>
    public PocketSerialCardIo(
        PocketSerialCard card,
        PocketSerialDip dip,
        Acia6551 acia,
        PocketSerialReceivePath receivePath,
        SlotIOHandlers handlers,
        Action notifyGuestFraming,
        Action rescheduleUnfinishedTransfers,
        Action<BusAccess, byte, string, byte> recordGuestAccess)
    {
        this.card = card;
        this.dip = dip;
        this.acia = acia;
        this.receivePath = receivePath;
        this.notifyGuestFraming = notifyGuestFraming;
        this.rescheduleUnfinishedTransfers = rescheduleUnfinishedTransfers;
        this.recordGuestAccess = recordGuestAccess;
        for (byte offset = 0; offset < 0x10; offset++)
        {
            handlers.Set(offset, ReadUnused, WriteIgnored);
        }

        handlers.Set(0x01, ReadDipSw1, WriteIgnored);
        handlers.Set(0x02, ReadDipSw2, WriteIgnored);
        handlers.Set(0x08, ReadData, WriteData);
        handlers.Set(0x09, ReadStatus, WriteProgrammedReset);
        handlers.Set(0x0A, ReadCommand, WriteCommand);
        handlers.Set(0x0B, ReadControl, WriteControl);
    }

    private static bool IsSideEffectFree(in BusAccess context)
        => context.IsSideEffectFree || context.IsDebugAccess;

    private static byte ReadUnused(byte offset, in BusAccess context) => 0x00;

    private static void WriteIgnored(byte offset, byte value, in BusAccess context)
    {
    }

    private byte ReadDipSw1(byte offset, in BusAccess context)
    {
        byte value = dip.EncodeSw1();
        recordGuestAccess(context, offset, "read", value);
        return value;
    }

    private byte ReadDipSw2(byte offset, in BusAccess context)
    {
        byte value = card.PeekSw2();
        recordGuestAccess(context, offset, "read", value);
        return value;
    }

    private byte ReadData(byte offset, in BusAccess context)
    {
        bool sideEffectFree = IsSideEffectFree(in context);
        byte value = acia.ReadData(sideEffectFree);
        if (!sideEffectFree)
        {
            receivePath.TryStartFrame();
        }

        recordGuestAccess(context, offset, "read", value);
        return value;
    }

    private void WriteData(byte offset, byte value, in BusAccess context)
    {
        bool sideEffectFree = IsSideEffectFree(in context);
        acia.WriteData(value, sideEffectFree);
        if (!sideEffectFree)
        {
            recordGuestAccess(context, offset, "write", value);
        }
    }

    private byte ReadStatus(byte offset, in BusAccess context)
    {
        byte value = acia.ReadStatus(IsSideEffectFree(in context));
        recordGuestAccess(context, offset, "read", value);
        return value;
    }

    private void WriteProgrammedReset(byte offset, byte value, in BusAccess context)
    {
        bool sideEffectFree = IsSideEffectFree(in context);
        acia.ProgrammedReset(sideEffectFree);
        if (!sideEffectFree)
        {
            recordGuestAccess(context, offset, "write", value);
        }
    }

    private byte ReadCommand(byte offset, in BusAccess context)
    {
        byte value = acia.Command;
        recordGuestAccess(context, offset, "read", value);
        return value;
    }

    private void WriteCommand(byte offset, byte value, in BusAccess context)
    {
        if (IsSideEffectFree(in context))
        {
            return;
        }

        double previousFrameBits = acia.FrameBits;
        recordGuestAccess(context, offset, "write", value);
        acia.WriteCommand(value, sideEffectFree: false);
        if (acia.FrameBits != previousFrameBits)
        {
            rescheduleUnfinishedTransfers();
        }

        notifyGuestFraming();
        receivePath.TryStartFrame();
    }

    private byte ReadControl(byte offset, in BusAccess context)
    {
        byte value = acia.Control;
        recordGuestAccess(context, offset, "read", value);
        return value;
    }

    private void WriteControl(byte offset, byte value, in BusAccess context)
    {
        if (IsSideEffectFree(in context))
        {
            return;
        }

        byte previous = acia.Control;
        double previousFrameBits = acia.FrameBits;
        double previousTxBaud = acia.TransmitBaud;
        double previousRxBaud = acia.ReceiveBaud;
        recordGuestAccess(context, offset, "write", value);
        acia.WriteControl(value, sideEffectFree: false);
        if (acia.Control != previous
            && (acia.FrameBits != previousFrameBits
                || acia.TransmitBaud != previousTxBaud
                || acia.ReceiveBaud != previousRxBaud
                || ((previous ^ acia.Control) & 0x1F) != 0))
        {
            rescheduleUnfinishedTransfers();
        }

        notifyGuestFraming();
    }
}