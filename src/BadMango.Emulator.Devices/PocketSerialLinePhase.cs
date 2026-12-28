// <copyright file="PocketSerialLinePhase.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Session phase that a PocketSerial line-state policy uses to choose modem-side lines.
/// </summary>
internal enum PocketSerialLinePhase
{
    /// <summary>
    /// No remote session is present.
    /// </summary>
    Idle,

    /// <summary>
    /// An inbound caller has arrived and the arrival sequence is running.
    /// </summary>
    Arrival,

    /// <summary>
    /// A remote session is up.
    /// </summary>
    Session,

    /// <summary>
    /// The remote peer has disconnected and the hangup path is visible.
    /// </summary>
    Disconnect,
}