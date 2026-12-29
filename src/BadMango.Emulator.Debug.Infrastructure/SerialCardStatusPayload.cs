// <copyright file="SerialCardStatusPayload.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Abstractions;

/// <summary>
/// Side-effect-free PocketSerial status for <c>serial status</c>.
/// </summary>
/// <param name="Slot">The slot that holds the card.</param>
/// <param name="Data">The receive data register peeked without clearing RDRF.</param>
/// <param name="Status">The status register peeked without clearing IRQ.</param>
/// <param name="Command">The command register.</param>
/// <param name="Control">The control register.</param>
/// <param name="TransmitBaud">The independent transmitter baud rate.</param>
/// <param name="ReceiveBaud">The independent receiver baud rate.</param>
/// <param name="DataBits">The selected data-bit count.</param>
/// <param name="Parity">The selected parity mode.</param>
/// <param name="StopBits">The selected stop-bit count.</param>
/// <param name="IrqPending"><see langword="true"/> when the ACIA IRQ flag is set.</param>
/// <param name="IrqSourceAsserted"><see langword="true"/> when this card's IRQ source is asserted.</param>
/// <param name="Sw1">The guest-visible SW1 byte.</param>
/// <param name="Sw2">The guest-visible SW2 byte.</param>
/// <param name="Jumper">The resolved jumper position.</param>
/// <param name="Cable">The resolved cable wiring.</param>
/// <param name="FirmwareMode">The resolved firmware mode.</param>
/// <param name="TransportKind">The live transport kind.</param>
/// <param name="LinePolicy">The resolved modem-side line policy.</param>
/// <param name="HostPath">The host serial path or created PTY slave path.</param>
/// <param name="HostConnected"><see langword="true"/> when the host port or PTY is open.</param>
public sealed record SerialCardStatusPayload(
    int Slot,
    byte Data,
    byte Status,
    byte Command,
    byte Control,
    double TransmitBaud,
    double ReceiveBaud,
    int DataBits,
    string Parity,
    double StopBits,
    bool IrqPending,
    bool IrqSourceAsserted,
    byte Sw1,
    byte Sw2,
    string Jumper,
    string Cable,
    string FirmwareMode,
    string TransportKind,
    string LinePolicy,
    string? HostPath = null,
    bool? HostConnected = null);