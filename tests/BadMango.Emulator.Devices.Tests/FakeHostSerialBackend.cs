// <copyright file="FakeHostSerialBackend.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Collections.Concurrent;

using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// In-memory host-serial backend used by CI tests.
/// </summary>
internal sealed class FakeHostSerialBackend : IHostSerialBackend
{
    private readonly ConcurrentDictionary<string, FakeHostSerialConnection> existing = new(StringComparer.Ordinal);

    /// <summary>
    /// Initializes a new instance of the <see cref="FakeHostSerialBackend"/> class.
    /// </summary>
    /// <param name="capabilities">Supported connection modes.</param>
    /// <param name="platformName">Platform name used in diagnostics.</param>
    public FakeHostSerialBackend(
        HostSerialCapabilities? capabilities = null,
        string platformName = "Linux")
    {
        Capabilities = capabilities ?? new HostSerialCapabilities(true, true);
        PlatformName = platformName;
    }

    /// <inheritdoc />
    public HostSerialCapabilities Capabilities { get; set; }

    /// <inheritdoc />
    public string PlatformName { get; set; }

    /// <summary>
    /// Gets the connections opened or created by this backend.
    /// </summary>
    public List<FakeHostSerialConnection> Connections { get; } = [];

    /// <summary>
    /// Gets or sets a value indicating whether the next open fails.
    /// </summary>
    public bool FailOpen { get; set; }

    /// <summary>
    /// Adds an existing path the backend can open.
    /// </summary>
    /// <param name="path">The synthetic path.</param>
    /// <param name="reportsModemLines">Whether the fake reports modem lines.</param>
    /// <returns>The connection that <see cref="OpenExisting"/> will return.</returns>
    public FakeHostSerialConnection AddExisting(string path, bool reportsModemLines)
    {
        var connection = new FakeHostSerialConnection(path, createdPty: false, reportsModemLines);
        existing[path] = connection;
        return connection;
    }

    /// <inheritdoc />
    public IHostSerialConnection OpenExisting(string path)
    {
        if (FailOpen || !existing.TryGetValue(path, out FakeHostSerialConnection? connection))
        {
            throw new IOException($"Synthetic open failed for '{path}'.");
        }

        connection.Reopen();
        Connections.Add(connection);
        return connection;
    }

    /// <inheritdoc />
    public IHostSerialConnection CreatePty()
    {
        if (!Capabilities.SupportsCreatedPty)
        {
            throw new PlatformNotSupportedException($"Creating a PTY is not supported on {PlatformName}.");
        }

        if (FailOpen)
        {
            throw new IOException("Synthetic PTY create failed.");
        }

        var connection = new FakeHostSerialConnection($"/dev/pts/fake-{Connections.Count + 1}", createdPty: true, reportsModemLines: false);
        Connections.Add(connection);
        return connection;
    }
}