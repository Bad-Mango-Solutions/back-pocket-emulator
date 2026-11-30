// <copyright file="EjectKind.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Specifies how block media should be ejected.
/// </summary>
public enum EjectKind
{
    /// <summary>
    /// Normal unmount, subject to the device's eject rules.
    /// </summary>
    Unmount,

    /// <summary>
    /// Requests a soft eject.
    /// </summary>
    Soft,

    /// <summary>
    /// Forces media removal even if flushing fails.
    /// </summary>
    Force,
}