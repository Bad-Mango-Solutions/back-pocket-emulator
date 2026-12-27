// <copyright file="PocketSerialJumper.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Maps card DB-25 pins onto the 6551 and the live <c>$C0n2</c> CTS bit.
/// </summary>
/// <remarks>
/// MODEM is a straight DTE mapping. TERMINAL swaps TXD/RXD and the DTE/DCE control lines
/// per the serial-port specification §6.3.
/// </remarks>
internal static class PocketSerialJumper
{
    /// <summary>
    /// MODEM jumper position.
    /// </summary>
    public const string Modem = "modem";

    /// <summary>
    /// TERMINAL jumper position.
    /// </summary>
    public const string Terminal = "terminal";

    /// <summary>
    /// Resolves the jumper name, defaulting to MODEM.
    /// </summary>
    /// <param name="jumper">The configured jumper value.</param>
    /// <returns><see cref="Modem"/> or <see cref="Terminal"/>.</returns>
    public static string Resolve(string? jumper)
        => string.Equals(jumper, Terminal, StringComparison.OrdinalIgnoreCase) ? Terminal : Modem;

    /// <summary>
    /// Gets a value indicating whether the jumper is TERMINAL.
    /// </summary>
    /// <param name="jumper">The resolved jumper name.</param>
    /// <returns><see langword="true"/> for TERMINAL.</returns>
    public static bool IsTerminal(string jumper)
        => string.Equals(jumper, Terminal, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Maps card DB-25 inputs onto 6551 CTS, DSR, and <c>/DCD</c>.
    /// </summary>
    /// <param name="jumper">The resolved jumper name.</param>
    /// <param name="card">The card DB-25 inputs after cable wiring.</param>
    /// <param name="useSecondaryCtsForDcd">Whether SW1-7 / SW2-7 select secondary CTS for <c>/DCD</c>.</param>
    /// <returns>The 6551 pin inputs.</returns>
    public static PocketSerialAciaLines MapToAcia(
        string jumper,
        in PocketSerialCardLines card,
        bool useSecondaryCtsForDcd)
    {
        if (IsTerminal(jumper))
        {
            bool dcd = useSecondaryCtsForDcd ? card.Cts : card.RtsIn;
            return new PocketSerialAciaLines(Cts: card.Dcd, Dsr: card.DtrIn, Dcd: dcd);
        }

        bool modemDcd = useSecondaryCtsForDcd ? card.Scts : card.Dcd;
        return new PocketSerialAciaLines(Cts: card.Cts, Dsr: card.Dsr, Dcd: modemDcd);
    }

    /// <summary>
    /// Gets the card DB-25 pin that carries 6551 transmit data.
    /// </summary>
    /// <param name="jumper">The resolved jumper name.</param>
    /// <returns>Pin 2 in MODEM, pin 3 in TERMINAL.</returns>
    public static int TransmitPin(string jumper) => IsTerminal(jumper) ? 3 : 2;

    /// <summary>
    /// Gets the card DB-25 pin that feeds 6551 receive data.
    /// </summary>
    /// <param name="jumper">The resolved jumper name.</param>
    /// <returns>Pin 3 in MODEM, pin 2 in TERMINAL.</returns>
    public static int ReceivePin(string jumper) => IsTerminal(jumper) ? 2 : 3;

    /// <summary>
    /// Gets a value indicating whether inbound cable data on card RXD pin 3 reaches the 6551.
    /// </summary>
    /// <param name="jumper">The resolved jumper name.</param>
    /// <returns><see langword="true"/> in MODEM; TERMINAL listens on pin 2 instead.</returns>
    public static bool ReceivesFromCardRxd(string jumper) => !IsTerminal(jumper);
}