// <copyright file="IHostSerialBackend.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Interfaces;

using BadMango.Emulator.Devices;

/// <summary>
/// Opens host serial devices and creates PTY pairs for <c>host-serial</c>.
/// </summary>
/// <remarks>
/// Production uses <see cref="SystemHostSerialBackend"/>. Tests inject a double so CI
/// covers transport logic without a real port.
/// </remarks>
public interface IHostSerialBackend
{
    /// <summary>
    /// Gets the connection modes this backend supports.
    /// </summary>
    HostSerialCapabilities Capabilities { get; }

    /// <summary>
    /// Gets a platform name used in unsupported-<c>auto</c> diagnostics.
    /// </summary>
    string PlatformName { get; }

    /// <summary>
    /// Opens an existing serial device or PTY path.
    /// </summary>
    /// <param name="path">The host path to open.</param>
    /// <returns>An open connection owned by the calling transport.</returns>
    IHostSerialConnection OpenExisting(string path);

    /// <summary>
    /// Creates a raw PTY pair and keeps the master end.
    /// </summary>
    /// <returns>An open master connection whose <see cref="IHostSerialConnection.Path"/> is the slave path.</returns>
    IHostSerialConnection CreatePty();
}