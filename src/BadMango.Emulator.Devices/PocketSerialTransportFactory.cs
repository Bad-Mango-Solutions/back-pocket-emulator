// <copyright file="PocketSerialTransportFactory.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Devices.Interfaces;

using Serilog;

/// <summary>
/// Creates a PocketSerial transport, falling back to <c>local-ready</c> for an unknown kind.
/// </summary>
internal static class PocketSerialTransportFactory
{
    /// <summary>
    /// Creates the configured transport or the local-ready fallback.
    /// </summary>
    /// <param name="factory">The transport factory.</param>
    /// <param name="config">The card configuration.</param>
    /// <param name="logger">Optional logger for an unknown kind.</param>
    /// <returns>The created transport.</returns>
    public static ISerialTransport Create(
        ISerialTransportFactory factory,
        PocketSerialConfig config,
        ILogger? logger)
    {
        if (factory.CanCreate(config.Transport.Kind))
        {
            return factory.Create(config);
        }

        logger?.Warning(
            "PocketSerial transport kind {Kind} is unknown. Using the local-ready transport.",
            config.Transport.Kind);
        PocketSerialConfig fallback = config.Clone();
        fallback.Transport.Kind = "local-ready";
        return factory.CanCreate("local-ready")
            ? factory.Create(fallback)
            : SerialTransportFactory.BuiltIn.Create(fallback);
    }
}