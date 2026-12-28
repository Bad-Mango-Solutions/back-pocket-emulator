// <copyright file="PocketSerialTelnetCodec.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Shared §10 telnet parser and escaper for PocketSerial TCP transports.
/// </summary>
/// <remarks>
/// One codec instance owns the inbound parse state for a single data connection.
/// Negotiation replies are produced for the peer and never forwarded to the guest.
/// </remarks>
internal sealed class PocketSerialTelnetCodec
{
    /// <summary>
    /// Telnet Interpret As Command byte.
    /// </summary>
    public const byte Iac = 255;

    private const byte Se = 240;
    private const byte Nop = 241;
    private const byte Break = 243;
    private const byte Ip = 244;
    private const byte Ao = 245;
    private const byte Ayt = 246;
    private const byte Ec = 247;
    private const byte El = 248;
    private const byte Ga = 249;
    private const byte Sb = 250;
    private const byte Will = 251;
    private const byte Wont = 252;
    private const byte Do = 253;
    private const byte Dont = 254;

    private readonly bool observeIncomingBreak;
    private TelnetParseState state;
    private byte command;

    /// <summary>
    /// Initializes a new instance of the <see cref="PocketSerialTelnetCodec"/> class.
    /// </summary>
    /// <param name="observeIncomingBreak">Whether IAC BRK is reported as an incoming break.</param>
    public PocketSerialTelnetCodec(bool observeIncomingBreak = false)
    {
        this.observeIncomingBreak = observeIncomingBreak;
    }

    private enum TelnetParseState
    {
        Data,
        Iac,
        Negotiate,
        Subnegotiation,
        SubnegotiationIac,
    }

    /// <summary>
    /// Returns the number of peer bytes produced by encoding one guest transmit byte.
    /// </summary>
    /// <param name="value">The guest transmit byte.</param>
    /// <param name="telnetMode">Whether telnet escaping is enabled.</param>
    /// <returns><c>2</c> when <paramref name="value"/> is escaped as IAC IAC; otherwise <c>1</c>.</returns>
    public static int EncodedTransmitLength(byte value, bool telnetMode)
        => telnetMode && value == Iac ? 2 : 1;

    /// <summary>
    /// Enqueues one guest transmit byte, escaping <c>$FF</c> as IAC IAC in telnet mode.
    /// </summary>
    /// <param name="queue">The peer transmit queue.</param>
    /// <param name="value">The guest transmit byte.</param>
    /// <param name="telnetMode">Whether telnet escaping is enabled.</param>
    public static void EnqueueTransmit(Queue<byte> queue, byte value, bool telnetMode)
    {
        ArgumentNullException.ThrowIfNull(queue);
        if (telnetMode && value == Iac)
        {
            queue.Enqueue(Iac);
            queue.Enqueue(Iac);
            return;
        }

        queue.Enqueue(value);
    }

    /// <summary>
    /// Resets the inbound parse state for a new connection.
    /// </summary>
    public void Reset()
    {
        state = TelnetParseState.Data;
        command = 0;
    }

    /// <summary>
    /// Decodes one inbound peer byte into guest data, negotiation replies, and optional break.
    /// </summary>
    /// <param name="value">The inbound peer byte.</param>
    /// <param name="guest">Guest-visible data bytes produced by this decode step.</param>
    /// <param name="replies">Negotiation replies to send to the peer.</param>
    /// <param name="incomingBreak">Set when IAC BRK is observed and break reporting is enabled.</param>
    public void Decode(byte value, ICollection<byte> guest, ICollection<byte> replies, ref bool incomingBreak)
    {
        ArgumentNullException.ThrowIfNull(guest);
        ArgumentNullException.ThrowIfNull(replies);
        switch (state)
        {
            case TelnetParseState.Data:
                if (value == Iac)
                {
                    state = TelnetParseState.Iac;
                    return;
                }

                guest.Add(value);
                return;
            case TelnetParseState.Iac:
                DecodeCommand(value, guest, replies, ref incomingBreak);
                return;
            case TelnetParseState.Negotiate:
                if (command == Do)
                {
                    replies.Add(Iac);
                    replies.Add(Wont);
                    replies.Add(value);
                }
                else if (command == Will)
                {
                    replies.Add(Iac);
                    replies.Add(Dont);
                    replies.Add(value);
                }

                state = TelnetParseState.Data;
                return;
            case TelnetParseState.Subnegotiation:
                if (value == Iac)
                {
                    state = TelnetParseState.SubnegotiationIac;
                }

                return;
            default:
                state = value == Se
                    ? TelnetParseState.Data
                    : TelnetParseState.Subnegotiation;
                return;
        }
    }

    private void DecodeCommand(
        byte value,
        ICollection<byte> guest,
        ICollection<byte> replies,
        ref bool incomingBreak)
    {
        switch (value)
        {
            case Iac:
                guest.Add(Iac);
                state = TelnetParseState.Data;
                return;
            case Will:
            case Wont:
            case Do:
            case Dont:
                command = value;
                state = TelnetParseState.Negotiate;
                return;
            case Sb:
                state = TelnetParseState.Subnegotiation;
                return;
            case Break:
                incomingBreak = observeIncomingBreak;
                state = TelnetParseState.Data;
                return;
            case Se:
            case Nop:
            case Ip:
            case Ao:
            case Ayt:
            case Ec:
            case El:
            case Ga:
                state = TelnetParseState.Data;
                return;
            default:
                state = TelnetParseState.Data;
                return;
        }
    }
}