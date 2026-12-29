// <copyright file="ISerialTransportHost.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Machine-side sink that a serial transport posts received bytes and modem-side lines into.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="PostReceive(byte)"/>, <see cref="PostLines"/>, <see cref="PostFarEndLines"/>,
/// session notifications, and <see cref="SetCommandModeProtection"/> are thread-safe. After
/// <c>PocketSerialCard.Initialize</c> they enqueue into the card mailbox and marshal a drain
/// onto the machine thread. The drain schedules <c>ScheduledEventKind.DeferredWork</c> that
/// applies the queue in posting order. Before <c>Initialize</c>, those posts apply immediately
/// on the calling thread. Transport I/O never touches the scheduler, the signal bus, or ACIA
/// registers from a host thread.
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
    /// <see cref="ReceiveCanAccept"/> value. <see langword="true"/> is raised whenever
    /// space opens after a published <see langword="false"/> or a refused sender.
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
    /// <returns>
    /// <see langword="true"/> when the byte was queued;
    /// <see langword="false"/> when the receive FIFO is full and the caller must retry later.
    /// </returns>
    bool PostReceive(byte value);

    /// <summary>
    /// Queues one received byte with optional parity, framing, and break flags.
    /// </summary>
    /// <param name="value">The received data byte.</param>
    /// <param name="parityError">Whether to report a parity error on this byte.</param>
    /// <param name="framingError">Whether to report a framing error on this byte.</param>
    /// <param name="breakCondition">Whether this post reports an incoming break.</param>
    /// <returns>
    /// <see langword="true"/> when the byte was queued;
    /// <see langword="false"/> when the receive FIFO is full and the caller must retry later.
    /// </returns>
    bool PostReceive(byte value, bool parityError, bool framingError, bool breakCondition = false);

    /// <summary>
    /// Queues a modem-side line-state change for application on the machine thread.
    /// </summary>
    /// <param name="lines">The modem-side DSR, DCD, CTS, and RI state.</param>
    void PostLines(SerialLineState lines);

    /// <summary>
    /// Updates the far-end DTR and RTS stand-in used by <c>null-modem</c> without replacing policy lines.
    /// </summary>
    /// <param name="farEndDtr">Whether far-end DTR is asserted.</param>
    /// <param name="farEndRts">Whether far-end RTS is asserted.</param>
    /// <remarks>This method is thread-safe and applies on the machine thread.</remarks>
    void PostFarEndLines(bool farEndDtr, bool farEndRts);

    /// <summary>
    /// Reports that an inbound caller has arrived. Thread-safe; applied on the machine thread.
    /// </summary>
    void NotifyInboundArrival();

    /// <summary>
    /// Reports that a remote session is up. Thread-safe; applied on the machine thread.
    /// </summary>
    void NotifySessionUp();

    /// <summary>
    /// Reports that the remote peer has disconnected. Thread-safe; applied on the machine thread.
    /// </summary>
    void NotifyRemoteDisconnect();

    /// <summary>
    /// Protects unread receive FIFO bytes from discard while Hayes command-mode results are pending.
    /// </summary>
    /// <param name="enabled">
    /// <see langword="true"/> to keep FIFO bytes when modem-side DCD is down;
    /// <see langword="false"/> to restore the policy discard rule.
    /// </param>
    /// <remarks>This method is thread-safe and applies on the machine thread.</remarks>
    void SetCommandModeProtection(bool enabled);

    /// <summary>
    /// Schedules <paramref name="callback"/> after <paramref name="milliseconds"/> of emulated time.
    /// </summary>
    /// <param name="milliseconds">Delay in milliseconds of emulated time.</param>
    /// <param name="callback">The callback to run when the delay elapses.</param>
    /// <remarks>
    /// This method is thread-safe. Hayes RING cadence uses emulated time so unthrottled runs
    /// keep the 2-second interval. Calls before <c>Initialize</c> throw
    /// <see cref="InvalidOperationException"/>. Calls after disposal are ignored.
    /// </remarks>
    void ScheduleEmulatedDelay(int milliseconds, Action callback);
}