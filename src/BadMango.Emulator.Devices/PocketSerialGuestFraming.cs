// <copyright file="PocketSerialGuestFraming.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Guest ACIA baud and framing reported to a serial transport.
/// </summary>
/// <param name="BaudRate">The guest transmitter baud rate in bits per second.</param>
/// <param name="DataBits">The selected data-bit count.</param>
/// <param name="Parity">The selected parity mode.</param>
/// <param name="StopBits">The selected stop-bit count, including 1.5.</param>
public readonly record struct PocketSerialGuestFraming(
    double BaudRate,
    int DataBits,
    AciaParityMode Parity,
    double StopBits);