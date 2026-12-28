// <copyright file="PocketSerialPolicyLines.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Modem-side DSR, DCD, CTS, and RI produced by a PocketSerial line-state policy.
/// </summary>
/// <param name="Dsr">Whether modem-side DSR is asserted.</param>
/// <param name="Dcd">Whether modem-side DCD is asserted.</param>
/// <param name="Cts">Whether modem-side CTS is asserted.</param>
/// <param name="Ri">Whether modem-side RI is asserted.</param>
internal readonly record struct PocketSerialPolicyLines(bool Dsr, bool Dcd, bool Cts, bool Ri)
{
    /// <summary>
    /// Gets the disconnected line state with every modem-side line not asserted.
    /// </summary>
    public static PocketSerialPolicyLines None { get; } = new(false, false, false, false);

    /// <summary>
    /// Gets the hold-carrier idle state: DSR, DCD, and CTS asserted, RI not asserted.
    /// </summary>
    public static PocketSerialPolicyLines HoldCarrier { get; } = new(
        Dsr: true,
        Dcd: true,
        Cts: true,
        Ri: false);
}