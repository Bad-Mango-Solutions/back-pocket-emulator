// <copyright file="CrossWiredSerialTransportFactory.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Creates the two ends of one cross-wired in-memory serial pair.
/// </summary>
internal sealed class CrossWiredSerialTransportFactory : ISerialTransportFactory
{
    private CrossWiredSerialTransport? first;

    /// <inheritdoc />
    public bool CanCreate(string kind)
        => string.Equals(kind, "loopback", StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc />
    public ISerialTransport Create(PocketSerialConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var created = new CrossWiredSerialTransport();
        if (first is null)
        {
            first = created;
            return created;
        }

        first.Pair(created);
        created.Pair(first);
        return created;
    }
}