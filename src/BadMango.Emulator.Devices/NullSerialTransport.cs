// <copyright file="NullSerialTransport.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Disconnected PocketSerial transport: no peer, lines down, transmitted bytes discarded.
/// </summary>
public sealed class NullSerialTransport : ISerialTransport
{
    private ISerialTransportHost? host;
    private bool disposed;

    /// <inheritdoc />
    public string Kind => "null";

    /// <inheritdoc />
    public void Start(ISerialTransportHost host)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(host);
        this.host = host;
        ApplyIdleLines();
    }

    /// <inheritdoc />
    public void Stop()
    {
        host = null;
    }

    /// <inheritdoc />
    public void ApplyIdleLines()
    {
        // The card line-state policy owns modem-side idle lines for this transport.
    }

    /// <inheritdoc />
    public bool TryEnqueueTransmit(byte value) => true;

    /// <inheritdoc />
    public void SetDtr(bool asserted)
    {
    }

    /// <inheritdoc />
    public void SetRts(bool asserted)
    {
    }

    /// <inheritdoc />
    public void SetBreak(bool asserted)
    {
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        Stop();
    }
}