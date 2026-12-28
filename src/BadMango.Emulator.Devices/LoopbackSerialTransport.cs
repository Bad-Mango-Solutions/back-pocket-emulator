// <copyright file="LoopbackSerialTransport.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Deterministic PocketSerial transport that queues each transmitted byte back for receive.
/// </summary>
/// <remarks>
/// No sockets. When <c>config.loopback.crossLines</c> is true (the default), RTS ties to CTS
/// and DTR ties to DSR and DCD. When it is false, idle lines stay at hold-carrier.
/// </remarks>
public sealed class LoopbackSerialTransport : ISerialTransport
{
    private readonly bool crossLines;
    private ISerialTransportHost? host;
    private bool dtrAsserted;
    private bool rtsAsserted;
    private bool disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="LoopbackSerialTransport"/> class.
    /// </summary>
    /// <param name="crossLines">
    /// Whether RTS ties to CTS and DTR ties to DSR and DCD.
    /// </param>
    public LoopbackSerialTransport(bool crossLines = true)
    {
        this.crossLines = crossLines;
    }

    /// <inheritdoc />
    public string Kind => "loopback";

    /// <summary>
    /// Gets a value indicating whether this transport crosses control lines.
    /// </summary>
    public bool CrossLines => crossLines;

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
        => host?.PostLines(CurrentLines());

    /// <inheritdoc />
    public bool TryEnqueueTransmit(byte value)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (host is null)
        {
            return true;
        }

        if (!host.ReceiveCanAccept)
        {
            return false;
        }

        host.PostReceive(value);
        return true;
    }

    /// <inheritdoc />
    public void SetDtr(bool asserted)
    {
        dtrAsserted = asserted;
        if (crossLines)
        {
            ApplyIdleLines();
        }
    }

    /// <inheritdoc />
    public void SetRts(bool asserted)
    {
        rtsAsserted = asserted;
        if (crossLines)
        {
            ApplyIdleLines();
        }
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

    private SerialLineState CurrentLines()
        => crossLines
            ? new SerialLineState(
                Dsr: dtrAsserted,
                Dcd: dtrAsserted,
                Cts: rtsAsserted,
                Ri: false,
                FarEndDtr: dtrAsserted,
                FarEndRts: rtsAsserted)
            : SerialLineState.HoldCarrier;
}