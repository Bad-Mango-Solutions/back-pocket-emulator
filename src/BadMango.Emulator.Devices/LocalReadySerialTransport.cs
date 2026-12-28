// <copyright file="LocalReadySerialTransport.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Present-card PocketSerial transport with a stable idle line and no live peer.
/// </summary>
/// <remarks>
/// Default policy is hold-carrier. Transmitted bytes are discarded. Received bytes arrive
/// only through debug injection on the host.
/// </remarks>
public sealed class LocalReadySerialTransport : ISerialTransport
{
    private ISerialTransportHost? host;
    private bool disposed;

    /// <inheritdoc />
    public string Kind => "local-ready";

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

    /// <summary>
    /// Posts one received byte as debug injection would.
    /// </summary>
    /// <param name="value">The received data byte.</param>
    /// <param name="parityError">Whether to report a parity error on this byte.</param>
    /// <param name="framingError">Whether to report a framing error on this byte.</param>
    public void Inject(byte value, bool parityError = false, bool framingError = false)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        host?.PostReceive(value, parityError, framingError);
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