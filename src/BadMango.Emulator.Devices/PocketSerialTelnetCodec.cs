// <copyright file="PocketSerialTelnetCodec.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Shared §10 telnet parser and escaper for PocketSerial TCP transports.
/// </summary>
/// <remarks>
/// One codec instance owns the inbound parse state and RFC 1143
/// <c>TRANSMIT-BINARY</c> negotiation state for a single data connection.
/// Negotiation replies are produced for the peer and never forwarded to the guest.
/// </remarks>
internal sealed class PocketSerialTelnetCodec
{
    /// <summary>
    /// Telnet Interpret As Command byte.
    /// </summary>
    public const byte Iac = 255;

    /// <summary>
    /// RFC 856 <c>TRANSMIT-BINARY</c> option code.
    /// </summary>
    public const byte TransmitBinary = 0;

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
    private OptionState usBinary;
    private OptionQueue usBinaryQueue;
    private OptionState himBinary;
    private OptionQueue himBinaryQueue;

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

    private enum OptionState
    {
        No,
        Yes,
        WantNo,
        WantYes,
    }

    private enum OptionQueue
    {
        Empty,
        Opposite,
    }

    /// <summary>
    /// Gets a value indicating whether inbound <c>TRANSMIT-BINARY</c> is enabled.
    /// </summary>
    public bool InboundBinaryActive => himBinary == OptionState.Yes;

    /// <summary>
    /// Gets a value indicating whether outbound <c>TRANSMIT-BINARY</c> is enabled.
    /// </summary>
    public bool OutboundBinaryActive => usBinary == OptionState.Yes;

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
    /// Resets the inbound parse state and BINARY negotiation state for a new connection.
    /// </summary>
    public void Reset()
    {
        state = TelnetParseState.Data;
        command = 0;
        usBinary = OptionState.No;
        usBinaryQueue = OptionQueue.Empty;
        himBinary = OptionState.No;
        himBinaryQueue = OptionQueue.Empty;
    }

    /// <summary>
    /// Offers <c>WILL BINARY</c> and <c>DO BINARY</c> once for a new telnet data session.
    /// </summary>
    /// <param name="replies">Negotiation bytes to send to the peer.</param>
    public void OfferBinary(ICollection<byte> replies)
    {
        ArgumentNullException.ThrowIfNull(replies);
        AskUsEnable(replies);
        AskHimEnable(replies);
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
                Negotiate(value, replies);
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

    private static void Reply(ICollection<byte> replies, byte verb, byte option)
    {
        replies.Add(Iac);
        replies.Add(verb);
        replies.Add(option);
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

    private void Negotiate(byte option, ICollection<byte> replies)
    {
        if (option == TransmitBinary)
        {
            NegotiateBinary(replies);
            return;
        }

        if (command == Do)
        {
            Reply(replies, Wont, option);
        }
        else if (command == Will)
        {
            Reply(replies, Dont, option);
        }
    }

    private void NegotiateBinary(ICollection<byte> replies)
    {
        switch (command)
        {
            case Do:
                ReceiveUsDo(replies);
                return;
            case Dont:
                ReceiveUsDont(replies);
                return;
            case Will:
                ReceiveHimWill(replies);
                return;
            case Wont:
                ReceiveHimWont(replies);
                return;
        }
    }

    private void ReceiveUsDo(ICollection<byte> replies)
    {
        switch (usBinary)
        {
            case OptionState.No:
                usBinary = OptionState.Yes;
                Reply(replies, Will, TransmitBinary);
                return;
            case OptionState.Yes:
                return;
            case OptionState.WantNo:
                usBinary = usBinaryQueue == OptionQueue.Empty
                    ? OptionState.No
                    : OptionState.Yes;
                usBinaryQueue = OptionQueue.Empty;
                return;
            case OptionState.WantYes:
                if (usBinaryQueue == OptionQueue.Empty)
                {
                    usBinary = OptionState.Yes;
                    return;
                }

                usBinary = OptionState.WantNo;
                usBinaryQueue = OptionQueue.Empty;
                Reply(replies, Wont, TransmitBinary);
                return;
        }
    }

    private void ReceiveUsDont(ICollection<byte> replies)
    {
        switch (usBinary)
        {
            case OptionState.No:
                return;
            case OptionState.Yes:
                usBinary = OptionState.No;
                Reply(replies, Wont, TransmitBinary);
                return;
            case OptionState.WantNo:
                if (usBinaryQueue == OptionQueue.Empty)
                {
                    usBinary = OptionState.No;
                    return;
                }

                usBinary = OptionState.WantYes;
                usBinaryQueue = OptionQueue.Empty;
                Reply(replies, Will, TransmitBinary);
                return;
            case OptionState.WantYes:
                usBinary = OptionState.No;
                usBinaryQueue = OptionQueue.Empty;
                return;
        }
    }

    private void ReceiveHimWill(ICollection<byte> replies)
    {
        switch (himBinary)
        {
            case OptionState.No:
                himBinary = OptionState.Yes;
                Reply(replies, Do, TransmitBinary);
                return;
            case OptionState.Yes:
                return;
            case OptionState.WantNo:
                himBinary = himBinaryQueue == OptionQueue.Empty
                    ? OptionState.No
                    : OptionState.Yes;
                himBinaryQueue = OptionQueue.Empty;
                return;
            case OptionState.WantYes:
                if (himBinaryQueue == OptionQueue.Empty)
                {
                    himBinary = OptionState.Yes;
                    return;
                }

                himBinary = OptionState.WantNo;
                himBinaryQueue = OptionQueue.Empty;
                Reply(replies, Dont, TransmitBinary);
                return;
        }
    }

    private void ReceiveHimWont(ICollection<byte> replies)
    {
        switch (himBinary)
        {
            case OptionState.No:
                return;
            case OptionState.Yes:
                himBinary = OptionState.No;
                Reply(replies, Dont, TransmitBinary);
                return;
            case OptionState.WantNo:
                if (himBinaryQueue == OptionQueue.Empty)
                {
                    himBinary = OptionState.No;
                    return;
                }

                himBinary = OptionState.WantYes;
                himBinaryQueue = OptionQueue.Empty;
                Reply(replies, Do, TransmitBinary);
                return;
            case OptionState.WantYes:
                himBinary = OptionState.No;
                himBinaryQueue = OptionQueue.Empty;
                return;
        }
    }

    private void AskUsEnable(ICollection<byte> replies)
    {
        switch (usBinary)
        {
            case OptionState.No:
                usBinary = OptionState.WantYes;
                Reply(replies, Will, TransmitBinary);
                return;
            case OptionState.Yes:
                return;
            case OptionState.WantNo:
                if (usBinaryQueue == OptionQueue.Empty)
                {
                    usBinaryQueue = OptionQueue.Opposite;
                }

                return;
            case OptionState.WantYes:
                if (usBinaryQueue == OptionQueue.Opposite)
                {
                    usBinaryQueue = OptionQueue.Empty;
                }

                return;
        }
    }

    private void AskHimEnable(ICollection<byte> replies)
    {
        switch (himBinary)
        {
            case OptionState.No:
                himBinary = OptionState.WantYes;
                Reply(replies, Do, TransmitBinary);
                return;
            case OptionState.Yes:
                return;
            case OptionState.WantNo:
                if (himBinaryQueue == OptionQueue.Empty)
                {
                    himBinaryQueue = OptionQueue.Opposite;
                }

                return;
            case OptionState.WantYes:
                if (himBinaryQueue == OptionQueue.Opposite)
                {
                    himBinaryQueue = OptionQueue.Empty;
                }

                return;
        }
    }
}