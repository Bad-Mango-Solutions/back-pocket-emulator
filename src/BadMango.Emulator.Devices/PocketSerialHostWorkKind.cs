// <copyright file="PocketSerialHostWorkKind.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Kind of host-posted work applied on the PocketSerial machine-thread drain.
/// </summary>
internal enum PocketSerialHostWorkKind
{
    /// <summary>
    /// A received data byte.
    /// </summary>
    Receive,

    /// <summary>
    /// A raw modem-side line post.
    /// </summary>
    Lines,

    /// <summary>
    /// A far-end DTR/RTS update.
    /// </summary>
    FarEnd,

    /// <summary>
    /// A session arrival, session-up, or disconnect notification.
    /// </summary>
    Session,

    /// <summary>
    /// A Hayes command-mode FIFO protection change.
    /// </summary>
    CommandModeProtection,
}