// <copyright file="ISerialTransportFactory.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Interfaces;

using BadMango.Emulator.Core.Configuration;

/// <summary>
/// Creates an <see cref="ISerialTransport"/> from a <see cref="PocketSerialConfig"/>.
/// </summary>
/// <remarks>
/// Shared factories are immutable after construction. Tests inject a factory. Production
/// hosts register socket, PTY, or file transports on the host-service boundary; the device
/// model sees only <see cref="ISerialTransport"/>.
/// </remarks>
public interface ISerialTransportFactory
{
    /// <summary>
    /// Returns whether this factory can create a transport for <paramref name="kind"/>.
    /// </summary>
    /// <param name="kind">The <c>config.transport.kind</c> value.</param>
    /// <returns><see langword="true"/> when <see cref="Create"/> can build that kind.</returns>
    bool CanCreate(string kind);

    /// <summary>
    /// Creates a transport for <paramref name="config"/>.
    /// </summary>
    /// <param name="config">The card configuration. The factory does not retain this instance.</param>
    /// <returns>A transport owned by the calling card.</returns>
    ISerialTransport Create(PocketSerialConfig config);
}