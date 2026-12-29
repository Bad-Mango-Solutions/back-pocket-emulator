// <copyright file="ISerialTransport.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Host-service contract for PocketSerial bytes and modem-control lines.
/// </summary>
/// <remarks>
/// <para>
/// The card calls this interface only on the machine thread, except where a method is
/// documented as thread-safe for enqueue. Toward the cable the transport posts received
/// bytes, modem-side DSR, DCD, CTS, and RI, and optional break and PE/FE on a byte.
/// From the cable the card reports transmitted bytes, DTR, RTS, and break.
/// </para>
/// <para>
/// <see cref="IDisposable.Dispose"/> is idempotent. <see cref="Stop"/> runs on machine
/// teardown and drops listeners, sockets, and threads.
/// </para>
/// </remarks>
public interface ISerialTransport : IDisposable
{
    /// <summary>
    /// Gets the transport kind, such as <c>null</c>, <c>local-ready</c>, <c>loopback</c>, <c>tcp-listener</c>, <c>tcp-client</c>, <c>hayes</c>, or <c>host-serial</c>.
    /// </summary>
    string Kind { get; }

    /// <summary>
    /// Binds the transport to <paramref name="host"/> and applies the idle line state.
    /// </summary>
    /// <param name="host">The card host that receives posted bytes and lines.</param>
    void Start(ISerialTransportHost host);

    /// <summary>
    /// Stops the transport and releases host resources.
    /// </summary>
    void Stop();

    /// <summary>
    /// Re-applies this transport's idle modem-side line state after a card reset.
    /// </summary>
    void ApplyIdleLines();

    /// <summary>
    /// Attempts to accept one transmitted byte from the card.
    /// </summary>
    /// <param name="value">The transmitted data byte.</param>
    /// <returns>
    /// <see langword="true"/> when the transport accepted the byte;
    /// <see langword="false"/> when the card should keep the byte and retry later.
    /// </returns>
    bool TryEnqueueTransmit(byte value);

    /// <summary>
    /// Reports guest DTR toward the transport.
    /// </summary>
    /// <param name="asserted">Whether DTR is asserted.</param>
    void SetDtr(bool asserted);

    /// <summary>
    /// Reports guest RTS toward the transport.
    /// </summary>
    /// <param name="asserted">Whether RTS is asserted.</param>
    void SetRts(bool asserted);

    /// <summary>
    /// Reports whether the transmitter is holding break.
    /// </summary>
    /// <param name="asserted">Whether break is asserted.</param>
    void SetBreak(bool asserted);

    /// <summary>
    /// Reports the guest ACIA baud and framing.
    /// </summary>
    /// <param name="framing">The current guest baud, data bits, parity, and stop bits.</param>
    /// <remarks>
    /// The default implementation ignores the notification. <c>host-serial</c> applies
    /// the settings to an existing serial device.
    /// </remarks>
    void SetGuestFraming(PocketSerialGuestFraming framing)
    {
    }
}