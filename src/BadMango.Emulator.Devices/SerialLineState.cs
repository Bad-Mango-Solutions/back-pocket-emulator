// <copyright file="SerialLineState.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Modem-side logical line state posted by an <see cref="Interfaces.ISerialTransport"/>.
/// </summary>
/// <param name="Dsr">Whether modem-side DSR is asserted.</param>
/// <param name="Dcd">Whether modem-side DCD is asserted.</param>
/// <param name="Cts">Whether modem-side CTS is asserted.</param>
/// <param name="Ri">Whether modem-side RI is asserted.</param>
/// <param name="FarEndDtr">Far-end DTR stand-in used by <c>null-modem</c> and TERMINAL.</param>
/// <param name="FarEndRts">Far-end RTS stand-in used by <c>null-modem</c> and TERMINAL.</param>
/// <remarks>
/// Booleans are logical asserted/not-asserted on the modem side. The cable and jumper
/// map these lines onto card DB-25 and 6551 pins.
/// </remarks>
public readonly record struct SerialLineState(
    bool Dsr,
    bool Dcd,
    bool Cts,
    bool Ri,
    bool FarEndDtr = false,
    bool FarEndRts = false)
{
    /// <summary>
    /// Gets the idle line state with every modem-side line not asserted.
    /// </summary>
    public static SerialLineState None { get; } = new(false, false, false, false);

    /// <summary>
    /// Gets the hold-carrier idle state: DSR, DCD, and CTS asserted, RI not asserted.
    /// </summary>
    public static SerialLineState HoldCarrier { get; } = new(
        Dsr: true,
        Dcd: true,
        Cts: true,
        Ri: false,
        FarEndDtr: true,
        FarEndRts: true);
}