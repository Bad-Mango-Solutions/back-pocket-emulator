// <copyright file="ISerialHostStatus.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Optional host-serial status reported by <c>serial status</c>.
/// </summary>
public interface ISerialHostStatus
{
    /// <summary>
    /// Gets the opened device path or created PTY slave path.
    /// </summary>
    string? HostPath { get; }

    /// <summary>
    /// Gets a value indicating whether the host port or PTY is open.
    /// </summary>
    bool HostConnected { get; }
}