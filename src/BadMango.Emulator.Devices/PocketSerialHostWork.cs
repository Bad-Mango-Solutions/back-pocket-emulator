// <copyright file="PocketSerialHostWork.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// One host-posted PocketSerial update, kept in posting order for the machine-thread drain.
/// </summary>
/// <param name="Kind">The work kind.</param>
/// <param name="Received">The received byte when <paramref name="Kind"/> is receive.</param>
/// <param name="Lines">The modem-side lines when <paramref name="Kind"/> is lines.</param>
/// <param name="FarEndDtr">Far-end DTR when <paramref name="Kind"/> is far-end.</param>
/// <param name="FarEndRts">Far-end RTS when <paramref name="Kind"/> is far-end.</param>
/// <param name="SessionEvent">The session event when <paramref name="Kind"/> is session.</param>
/// <param name="ProtectionEnabled">The protection flag when <paramref name="Kind"/> is command-mode protection.</param>
internal readonly record struct PocketSerialHostWork(
    PocketSerialHostWorkKind Kind,
    SerialReceivedByte Received = default,
    SerialLineState Lines = default,
    bool FarEndDtr = false,
    bool FarEndRts = false,
    PocketSerialSessionEvent SessionEvent = default,
    bool ProtectionEnabled = false);