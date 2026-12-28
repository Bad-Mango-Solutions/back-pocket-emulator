// <copyright file="PocketSerialSessionEvent.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Session event queued by a transport for the PocketSerial line-state policy.
/// </summary>
internal enum PocketSerialSessionEvent
{
    /// <summary>
    /// An inbound caller has arrived.
    /// </summary>
    Arrival,

    /// <summary>
    /// A remote session is up.
    /// </summary>
    SessionUp,

    /// <summary>
    /// The remote peer has disconnected.
    /// </summary>
    Disconnect,
}