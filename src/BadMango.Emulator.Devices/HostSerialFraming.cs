// <copyright file="HostSerialFraming.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Host serial baud and framing applied to an existing device.
/// </summary>
/// <param name="BaudRate">The host baud rate in bits per second.</param>
/// <param name="DataBits">The host data-bit count.</param>
/// <param name="Parity">The host parity mode.</param>
/// <param name="StopBits">The host stop-bit count, including 1.5.</param>
public readonly record struct HostSerialFraming(
    int BaudRate,
    int DataBits,
    AciaParityMode Parity,
    double StopBits);