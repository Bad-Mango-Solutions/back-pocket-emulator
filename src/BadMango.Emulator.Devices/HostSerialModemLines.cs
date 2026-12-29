// <copyright file="HostSerialModemLines.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Host-reported modem-control inputs for a <c>host-serial</c> connection.
/// </summary>
/// <param name="Dsr">Whether host DSR is asserted.</param>
/// <param name="Dcd">Whether host DCD is asserted.</param>
/// <param name="Cts">Whether host CTS is asserted.</param>
/// <param name="Ri">Whether host RI is asserted.</param>
/// <param name="RingAvailable">
/// <see langword="true"/> when RI was read from the host. When <see langword="false"/>,
/// the transport keeps RI deasserted and still maps the other reported lines.
/// </param>
public readonly record struct HostSerialModemLines(
    bool Dsr,
    bool Dcd,
    bool Cts,
    bool Ri,
    bool RingAvailable);