// <copyright file="CrossWiredSerialTransport.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// One end of a paired in-memory serial transport that delivers bytes to the peer card.
/// </summary>
internal sealed class CrossWiredSerialTransport : ISerialTransport
{
    private readonly Lock gate = new();
    private readonly Queue<byte> inbound = new();
    private CrossWiredSerialTransport? peer;
    private ISerialTransportHost? host;
    private bool delivering;
    private bool disposed;

    /// <inheritdoc />
    public string Kind => "loopback";

    /// <summary>
    /// Pairs this end with <paramref name="other"/>.
    /// </summary>
    /// <param name="other">The peer transport.</param>
    public void Pair(CrossWiredSerialTransport other)
    {
        ArgumentNullException.ThrowIfNull(other);
        peer = other;
    }

    /// <inheritdoc />
    public void Start(ISerialTransportHost host)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(host);
        lock (gate)
        {
            this.host = host;
            host.ReceiveBackpressureChanged += OnBackpressureChanged;
        }

        Deliver();
        peer?.Deliver();
    }

    /// <inheritdoc />
    public void Stop()
    {
        ISerialTransportHost? current;
        lock (gate)
        {
            current = host;
            host = null;
        }

        if (current is not null)
        {
            current.ReceiveBackpressureChanged -= OnBackpressureChanged;
        }
    }

    /// <inheritdoc />
    public void ApplyIdleLines()
    {
    }

    /// <inheritdoc />
    public bool TryEnqueueTransmit(byte value)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        CrossWiredSerialTransport? other = peer;
        if (other is null)
        {
            return true;
        }

        other.Enqueue(value);
        other.Deliver();
        return true;
    }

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

    private void Enqueue(byte value)
    {
        lock (gate)
        {
            inbound.Enqueue(value);
        }
    }

    private void OnBackpressureChanged(bool canAccept)
    {
        if (canAccept)
        {
            Deliver();
        }
    }

    private void Deliver()
    {
        lock (gate)
        {
            if (delivering || host is null)
            {
                return;
            }

            delivering = true;
        }

        try
        {
            while (true)
            {
                byte value;
                ISerialTransportHost? current;
                lock (gate)
                {
                    current = host;
                    if (current is null || inbound.Count == 0)
                    {
                        return;
                    }

                    value = inbound.Peek();
                }

                if (!current.PostReceive(value))
                {
                    return;
                }

                lock (gate)
                {
                    if (inbound.Count > 0 && inbound.Peek() == value)
                    {
                        inbound.Dequeue();
                    }
                }
            }
        }
        finally
        {
            lock (gate)
            {
                delivering = false;
            }
        }
    }
}