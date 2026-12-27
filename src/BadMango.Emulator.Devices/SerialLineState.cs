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
/// <remarks>
/// Booleans are logical asserted/not-asserted on the modem side. Cable and jumper mapping
/// onto card DB-25 and 6551 pins is a later story; until then the card applies these lines 1:1.
/// </remarks>
public readonly record struct SerialLineState(bool Dsr, bool Dcd, bool Cts, bool Ri)
{
    /// <summary>
    /// Gets the idle line state with every modem-side line not asserted.
    /// </summary>
    public static SerialLineState None { get; } = new(false, false, false, false);

    /// <summary>
    /// Gets the hold-carrier idle state: DSR, DCD, and CTS asserted, RI not asserted.
    /// </summary>
    public static SerialLineState HoldCarrier { get; } = new(true, true, true, false);
}