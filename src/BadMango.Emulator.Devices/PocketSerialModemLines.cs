// <copyright file="PocketSerialModemLines.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Modem-side control lines presented to the PocketSerial cable layer.
/// </summary>
/// <param name="Dsr">Whether modem-side DSR is asserted.</param>
/// <param name="Dcd">Whether modem-side DCD is asserted.</param>
/// <param name="Cts">Whether modem-side CTS is asserted.</param>
/// <param name="Ri">Whether modem-side RI is asserted.</param>
/// <param name="Scts">Whether modem-side secondary CTS is asserted.</param>
/// <param name="FarEndDtr">Far-end DTE DTR stand-in used by <c>null-modem</c>.</param>
/// <param name="FarEndRts">Far-end DTE RTS stand-in used by <c>null-modem</c>.</param>
internal readonly record struct PocketSerialModemLines(
    bool Dsr,
    bool Dcd,
    bool Cts,
    bool Ri,
    bool Scts,
    bool FarEndDtr,
    bool FarEndRts)
{
    /// <summary>
    /// Gets the idle asserted line state used until a transport posts modem-side lines.
    /// </summary>
    public static PocketSerialModemLines Ready { get; } = new(
        Dsr: true,
        Dcd: true,
        Cts: true,
        Ri: false,
        Scts: true,
        FarEndDtr: true,
        FarEndRts: true);
}