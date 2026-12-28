// <copyright file="SerialCardLinesPayload.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Abstractions;

/// <summary>
/// PocketSerial modem, card, and 6551 line state for <c>serial lines</c>.
/// </summary>
/// <param name="Slot">The slot that holds the card.</param>
/// <param name="ModemDsr">Whether modem-side DSR is asserted.</param>
/// <param name="ModemDcd">Whether modem-side DCD is asserted.</param>
/// <param name="ModemCts">Whether modem-side CTS is asserted.</param>
/// <param name="ModemRi">Whether modem-side RI is asserted.</param>
/// <param name="CardDsr">Whether card DB-25 DSR is asserted.</param>
/// <param name="CardDcd">Whether card DB-25 DCD is asserted.</param>
/// <param name="CardCts">Whether card DB-25 CTS is asserted.</param>
/// <param name="AciaDsr">Whether 6551 DSR is asserted.</param>
/// <param name="AciaDcd">Whether 6551 <c>/DCD</c> is asserted.</param>
/// <param name="AciaCts">Whether 6551 CTS is asserted.</param>
/// <param name="Dtr">Whether guest DTR is asserted.</param>
/// <param name="Rts">Whether guest RTS is asserted.</param>
/// <param name="Break">Whether the transmitter is sending break.</param>
/// <param name="StatusDsrBit">Active-low status bit 6 as the guest would read it.</param>
/// <param name="StatusDcdBit">Active-low status bit 5 as the guest would read it.</param>
public sealed record SerialCardLinesPayload(
    int Slot,
    bool ModemDsr,
    bool ModemDcd,
    bool ModemCts,
    bool ModemRi,
    bool CardDsr,
    bool CardDcd,
    bool CardCts,
    bool AciaDsr,
    bool AciaDcd,
    bool AciaCts,
    bool Dtr,
    bool Rts,
    bool Break,
    bool StatusDsrBit,
    bool StatusDcdBit);