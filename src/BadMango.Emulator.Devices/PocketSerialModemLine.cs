// <copyright file="PocketSerialModemLine.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Modem-side control line that debug overrides and pulses can force.
/// </summary>
public enum PocketSerialModemLine
{
    /// <summary>
    /// Modem-side DSR.
    /// </summary>
    Dsr,

    /// <summary>
    /// Modem-side DCD.
    /// </summary>
    Dcd,

    /// <summary>
    /// Modem-side CTS.
    /// </summary>
    Cts,

    /// <summary>
    /// Modem-side RI.
    /// </summary>
    Ri,
}