// <copyright file="PocketSerialTraceLog.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Core;

/// <summary>
/// Per-card PocketSerial debug trace ring for guest accesses and line transitions.
/// </summary>
internal sealed class PocketSerialTraceLog
{
    private readonly PocketSerialTraceEntry[] traceRing = new PocketSerialTraceEntry[PocketSerialCard.DefaultTraceCapacity];
    private bool traceEnabled;
    private int traceCount;
    private int traceStart;
    private bool lineTracePrimed;
    private bool tracedModemDsr;
    private bool tracedModemDcd;
    private bool tracedModemCts;
    private bool tracedModemRi;
    private bool tracedCardDsr;
    private bool tracedCardDcd;
    private bool tracedCardCts;

    /// <summary>
    /// Gets a value indicating whether tracing is enabled.
    /// </summary>
    public bool Enabled => traceEnabled;

    /// <summary>
    /// Enables or disables the trace ring.
    /// </summary>
    /// <param name="enabled"><see langword="true"/> to record guest accesses and line transitions.</param>
    /// <param name="modemLines">The current modem-side lines used to prime the ring.</param>
    /// <param name="cardLines">The current card-side lines used to prime the ring.</param>
    public void SetEnabled(bool enabled, PocketSerialModemLines modemLines, PocketSerialCardLines cardLines)
    {
        traceEnabled = enabled;
        if (enabled)
        {
            PrimeLineTrace(modemLines, cardLines);
        }
    }

    /// <summary>
    /// Copies the debug trace ring in chronological order.
    /// </summary>
    /// <returns>The recorded samples. The copy is independent of later recording.</returns>
    public PocketSerialTraceEntry[] Snapshot()
    {
        var snapshot = new PocketSerialTraceEntry[traceCount];
        for (int i = 0; i < traceCount; i++)
        {
            snapshot[i] = traceRing[(traceStart + i) % traceRing.Length];
        }

        return snapshot;
    }

    /// <summary>
    /// Records a guest register access when tracing is enabled.
    /// </summary>
    /// <param name="context">The bus access.</param>
    /// <param name="offset">The slot I/O offset.</param>
    /// <param name="direction">The access direction.</param>
    /// <param name="value">The accessed byte.</param>
    /// <param name="slotNumber">The card slot.</param>
    /// <param name="now">The current cycle when the access does not carry one.</param>
    public void RecordGuestAccess(
        in BusAccess context,
        byte offset,
        string direction,
        byte value,
        int slotNumber,
        Cycle now)
    {
        if (!traceEnabled || context.IsSideEffectFree || context.IsDebugAccess)
        {
            return;
        }

        uint address = context.Address != 0
            ? context.Address
            : 0xC000u + (uint)(0x80 + (slotNumber << 4) + offset);
        Append(new PocketSerialTraceEntry(
            context.Cycle != 0 ? context.Cycle : now,
            $"${address:X4}",
            direction,
            value));
    }

    /// <summary>
    /// Records modem-side and card-side line transitions.
    /// </summary>
    /// <param name="modemLines">The current modem-side lines.</param>
    /// <param name="cardLines">The current card-side lines.</param>
    /// <param name="now">The current cycle.</param>
    public void RecordLineTransitions(
        PocketSerialModemLines modemLines,
        PocketSerialCardLines cardLines,
        Cycle now)
    {
        if (!traceEnabled)
        {
            PrimeLineTrace(modemLines, cardLines);
            return;
        }

        if (!lineTracePrimed)
        {
            PrimeLineTrace(modemLines, cardLines);
            return;
        }

        RecordLineChange("modem-dsr", ref tracedModemDsr, modemLines.Dsr, now);
        RecordLineChange("modem-dcd", ref tracedModemDcd, modemLines.Dcd, now);
        RecordLineChange("modem-cts", ref tracedModemCts, modemLines.Cts, now);
        RecordLineChange("modem-ri", ref tracedModemRi, modemLines.Ri, now);
        RecordLineChange("card-dsr", ref tracedCardDsr, cardLines.Dsr, now);
        RecordLineChange("card-dcd", ref tracedCardDcd, cardLines.Dcd, now);
        RecordLineChange("card-cts", ref tracedCardCts, cardLines.Cts, now);
    }

    private void PrimeLineTrace(PocketSerialModemLines modemLines, PocketSerialCardLines cardLines)
    {
        tracedModemDsr = modemLines.Dsr;
        tracedModemDcd = modemLines.Dcd;
        tracedModemCts = modemLines.Cts;
        tracedModemRi = modemLines.Ri;
        tracedCardDsr = cardLines.Dsr;
        tracedCardDcd = cardLines.Dcd;
        tracedCardCts = cardLines.Cts;
        lineTracePrimed = true;
    }

    private void RecordLineChange(string name, ref bool previous, bool current, Cycle now)
    {
        if (previous == current)
        {
            return;
        }

        previous = current;
        Append(new PocketSerialTraceEntry(
            now,
            name,
            "line",
            current ? (byte)1 : (byte)0));
    }

    private void Append(PocketSerialTraceEntry entry)
    {
        if (traceCount < traceRing.Length)
        {
            traceRing[(traceStart + traceCount) % traceRing.Length] = entry;
            traceCount++;
            return;
        }

        traceRing[traceStart] = entry;
        traceStart = (traceStart + 1) % traceRing.Length;
    }
}