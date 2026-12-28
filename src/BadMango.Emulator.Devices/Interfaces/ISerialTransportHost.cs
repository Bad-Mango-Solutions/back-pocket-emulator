// <copyright file="ISerialTransportHost.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Machine-side sink that a serial transport posts received bytes and modem-side lines into.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="PostReceive(byte)"/> and <see cref="PostLines"/> are thread-safe. They enqueue
/// and marshal a drain onto the machine thread. The drain schedules
/// <c>ScheduledEventKind.DeferredWork</c> that applies the queue. Transport I/O never touches
/// the scheduler, the signal bus, or ACIA registers from a host thread.
/// </para>
/// <para>
/// Line booleans are logical asserted/not-asserted on the modem side.
/// </para>
/// <para>
/// When <see cref="ReceiveCanAccept"/> is <see langword="false"/>, the card receive FIFO is
/// at its cap. Transports stop reading the peer until the card signals that space is free.
/// </para>
/// </remarks>
public interface ISerialTransportHost
{
    /// <summary>
    /// Raised when FIFO-full backpressure changes. The argument is the new
    /// <see cref="ReceiveCanAccept"/> value.
    /// </summary>
    event Action<bool>? ReceiveBackpressureChanged;

    /// <summary>
    /// Gets a value indicating whether the card can accept another received byte.
    /// </summary>
    /// <remarks>
    /// This is thread-safe. It is <see langword="false"/> when the receive FIFO and any
    /// not-yet-drained host posts have reached <c>config.receiveBufferBytes</c>.
    /// </remarks>
    bool ReceiveCanAccept { get; }

    /// <summary>
    /// Queues one received byte for delivery on the machine thread.
    /// </summary>
    /// <param name="value">The received data byte.</param>
    void PostReceive(byte value);

    /// <summary>
    /// Queues one received byte with optional parity, framing, and break flags.
    /// </summary>
    /// <param name="value">The received data byte.</param>
    /// <param name="parityError">Whether to report a parity error on this byte.</param>
    /// <param name="framingError">Whether to report a framing error on this byte.</param>
    /// <param name="breakCondition">Whether this post reports an incoming break.</param>
    void PostReceive(byte value, bool parityError, bool framingError, bool breakCondition = false);

    /// <summary>
    /// Queues a modem-side line-state change for application on the machine thread.
    /// </summary>
    /// <param name="lines">The modem-side DSR, DCD, CTS, and RI state.</param>
    void PostLines(SerialLineState lines);
}