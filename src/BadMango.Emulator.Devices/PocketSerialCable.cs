// <copyright file="PocketSerialCable.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using BadMango.Emulator.Core.Configuration;

/// <summary>
/// Maps modem-side control lines onto the PocketSerial card DB-25.
/// </summary>
/// <remarks>
/// Wiring follows the serial-port specification §6.5. The jumper layer runs after this mapping.
/// </remarks>
internal static class PocketSerialCable
{
    /// <summary>
    /// Straight-through modem cable.
    /// </summary>
    public const string StraightModem = "straight-modem";

    /// <summary>
    /// ProLine hardware-handshaking cable.
    /// </summary>
    public const string ProlineSsc = "proline-ssc";

    /// <summary>
    /// DTE-to-DTE null-modem cable.
    /// </summary>
    public const string NullModem = "null-modem";

    /// <summary>
    /// Resolves the cable named by <paramref name="config"/>, applying §6.5.5 when the profile omits it.
    /// </summary>
    /// <param name="config">The card configuration.</param>
    /// <returns>A known cable name.</returns>
    public static string Resolve(PocketSerialConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (!string.IsNullOrWhiteSpace(config.Cable) && IsKnown(config.Cable))
        {
            return config.Cable.Trim().ToLowerInvariant();
        }

        return DefaultFor(config.Transport.Kind, config.Loopback.CrossLines);
    }

    /// <summary>
    /// Returns the §6.5.5 default cable for a transport kind.
    /// </summary>
    /// <param name="transportKind">The transport <c>kind</c>.</param>
    /// <param name="loopbackCrossLines">Whether loopback crosses control lines.</param>
    /// <returns>The default cable name.</returns>
    public static string DefaultFor(string? transportKind, bool loopbackCrossLines)
    {
        if (string.Equals(transportKind, "loopback", StringComparison.OrdinalIgnoreCase))
        {
            return loopbackCrossLines ? NullModem : StraightModem;
        }

        if (string.Equals(transportKind, "tcp-listener", StringComparison.OrdinalIgnoreCase)
            || string.Equals(transportKind, "tcp-client", StringComparison.OrdinalIgnoreCase)
            || string.Equals(transportKind, "hayes", StringComparison.OrdinalIgnoreCase))
        {
            return ProlineSsc;
        }

        return StraightModem;
    }

    /// <summary>
    /// Maps modem-side lines onto card DB-25 inputs.
    /// </summary>
    /// <param name="cable">The resolved cable name.</param>
    /// <param name="modem">The modem-side lines.</param>
    /// <returns>The card DB-25 inputs.</returns>
    public static PocketSerialCardLines MapToCard(string cable, in PocketSerialModemLines modem)
    {
        if (string.Equals(cable, ProlineSsc, StringComparison.OrdinalIgnoreCase))
        {
            return new PocketSerialCardLines(
                Cts: modem.Cts,
                Dsr: modem.Dcd,
                Dcd: modem.Cts,
                Ri: modem.Ri,
                Scts: modem.Scts,
                RtsIn: modem.FarEndRts,
                DtrIn: modem.FarEndDtr);
        }

        if (string.Equals(cable, NullModem, StringComparison.OrdinalIgnoreCase))
        {
            return new PocketSerialCardLines(
                Cts: modem.FarEndRts,
                Dsr: modem.FarEndDtr,
                Dcd: modem.FarEndDtr,
                Ri: modem.Ri,
                Scts: modem.Scts,
                RtsIn: modem.FarEndRts,
                DtrIn: modem.FarEndDtr);
        }

        return new PocketSerialCardLines(
            Cts: modem.Cts,
            Dsr: modem.Dsr,
            Dcd: modem.Dcd,
            Ri: modem.Ri,
            Scts: modem.Scts,
            RtsIn: modem.FarEndRts,
            DtrIn: modem.FarEndDtr);
    }

    /// <summary>
    /// Gets a value indicating whether a received modem-side data byte arrives on card RXD pin 3.
    /// </summary>
    /// <param name="cable">The resolved cable name.</param>
    /// <returns>
    /// <see langword="true"/> when the cable delivers peer transmit data to card pin 3.
    /// Every defined cable presents inbound data on card RXD; the jumper then selects the 6551 pin.
    /// </returns>
    public static bool InboundDataOnCardRxd(string cable)
        => IsKnown(cable) || string.IsNullOrWhiteSpace(cable);

    /// <summary>
    /// Gets a value indicating whether <paramref name="cable"/> is a defined wiring.
    /// </summary>
    /// <param name="cable">The cable name.</param>
    /// <returns><see langword="true"/> when the name is known.</returns>
    public static bool IsKnown(string? cable)
        => string.Equals(cable, StraightModem, StringComparison.OrdinalIgnoreCase)
            || string.Equals(cable, ProlineSsc, StringComparison.OrdinalIgnoreCase)
            || string.Equals(cable, NullModem, StringComparison.OrdinalIgnoreCase);
}