// <copyright file="TelnetTestClient.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Net.Sockets;

/// <summary>
/// Loopback telnet client that records negotiation, encodes <c>$FF</c>, and reports guest data.
/// </summary>
internal sealed class TelnetTestClient : IDisposable
{
    /// <summary>
    /// Telnet Interpret As Command byte.
    /// </summary>
    public const byte TelnetIac = 255;

    /// <summary>
    /// Telnet WILL verb.
    /// </summary>
    public const byte TelnetWill = 251;

    /// <summary>
    /// Telnet WONT verb.
    /// </summary>
    public const byte TelnetWont = 252;

    /// <summary>
    /// Telnet DO verb.
    /// </summary>
    public const byte TelnetDo = 253;

    /// <summary>
    /// Telnet DONT verb.
    /// </summary>
    public const byte TelnetDont = 254;

    /// <summary>
    /// Telnet subnegotiation begin.
    /// </summary>
    public const byte TelnetSb = 250;

    /// <summary>
    /// Telnet subnegotiation end.
    /// </summary>
    public const byte TelnetSe = 240;

    /// <summary>
    /// Expected <c>IAC WILL 0</c> / <c>IAC DO 0</c> binary offer.
    /// </summary>
    public static readonly byte[] ExpectedBinaryOffer =
    [
        TelnetIac, TelnetWill, 0x00,
        TelnetIac, TelnetDo, 0x00,
    ];

    private const byte TransmitBinary = 0;

    private readonly TcpClient client;
    private readonly NetworkStream stream;
    private readonly bool answerBinary;
    private readonly List<byte> data = [];
    private readonly List<byte> negotiation = [];
    private readonly List<byte> recordedOffer = [];
    private ParseState state;
    private byte pendingVerb;
    private bool disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="TelnetTestClient"/> class.
    /// </summary>
    /// <param name="client">The connected loopback client. The instance owns disposal.</param>
    /// <param name="answerBinary">
    /// <see langword="true"/> to answer the binary offer; <see langword="false"/> to ignore it.
    /// </param>
    public TelnetTestClient(TcpClient client, bool answerBinary)
    {
        ArgumentNullException.ThrowIfNull(client);
        this.client = client;
        this.answerBinary = answerBinary;
        client.NoDelay = true;
        stream = client.GetStream();
    }

    private enum ParseState
    {
        Data,
        Iac,
        Negotiate,
        Subnegotiation,
        SubnegotiationIac,
    }

    /// <summary>
    /// Gets the decoded guest data bytes received so far.
    /// </summary>
    public IReadOnlyList<byte> Data => data;

    /// <summary>
    /// Gets the negotiation bytes received so far, including the binary offer.
    /// </summary>
    public IReadOnlyList<byte> Negotiation => negotiation;

    /// <summary>
    /// Gets the recorded <c>IAC WILL 0</c> / <c>IAC DO 0</c> offer bytes.
    /// </summary>
    public IReadOnlyList<byte> BinaryOffer => recordedOffer;

    /// <summary>
    /// Gets the underlying TCP client.
    /// </summary>
    public TcpClient Client => client;

    /// <summary>
    /// Connects a loopback client to <paramref name="port"/>.
    /// </summary>
    /// <param name="port">The listener port.</param>
    /// <param name="answerBinary">Whether to answer the binary offer.</param>
    /// <returns>The connected telnet client.</returns>
    public static TelnetTestClient Connect(int port, bool answerBinary)
        => new(PocketSerialTestHelpers.ConnectLoopback(port), answerBinary);

    /// <summary>
    /// Returns whether <paramref name="bytes"/> contains <c>IAC WONT 1</c>.
    /// </summary>
    /// <param name="bytes">The bytes to search.</param>
    /// <returns><see langword="true"/> when the reply is present.</returns>
    public static bool ContainsWontEcho(IReadOnlyList<byte> bytes)
        => ContainsReply(bytes, TelnetWont, 0x01);

    /// <summary>
    /// Returns whether <paramref name="bytes"/> contains the given IAC reply.
    /// </summary>
    /// <param name="bytes">The bytes to search.</param>
    /// <param name="verb">The telnet verb.</param>
    /// <param name="option">The telnet option.</param>
    /// <returns><see langword="true"/> when the reply is present.</returns>
    public static bool ContainsReply(IReadOnlyList<byte> bytes, byte verb, byte option)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        for (int i = 0; i < bytes.Count - 2; i++)
        {
            if (bytes[i] == TelnetIac && bytes[i + 1] == verb && bytes[i + 2] == option)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Encodes and writes payload bytes, doubling every <c>$FF</c>.
    /// </summary>
    /// <param name="payload">The guest payload to send.</param>
    public void Write(byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var encoded = new List<byte>(payload.Length + 4);
        foreach (byte value in payload)
        {
            encoded.Add(value);
            if (value == TelnetIac)
            {
                encoded.Add(TelnetIac);
            }
        }

        PocketSerialTestHelpers.WriteAll(stream, [.. encoded]);
    }

    /// <summary>
    /// Writes raw telnet bytes without payload encoding.
    /// </summary>
    /// <param name="bytes">The raw bytes to send.</param>
    public void WriteRaw(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        PocketSerialTestHelpers.WriteAll(stream, bytes);
    }

    /// <summary>
    /// Reads bytes already available on the socket and updates decoded data.
    /// </summary>
    public void Pump()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        PocketSerialTestHelpers.ReadAvailable(client, Decode);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        client.Dispose();
    }

    private void Decode(byte value)
    {
        switch (state)
        {
            case ParseState.Data:
                if (value == TelnetIac)
                {
                    state = ParseState.Iac;
                    return;
                }

                data.Add(value);
                return;
            case ParseState.Iac:
                DecodeCommand(value);
                return;
            case ParseState.Negotiate:
                negotiation.Add(pendingVerb);
                negotiation.Add(value);
                RecordOffer(pendingVerb, value);
                if (answerBinary)
                {
                    Answer(pendingVerb, value);
                }

                state = ParseState.Data;
                return;
            case ParseState.Subnegotiation:
                if (value == TelnetIac)
                {
                    state = ParseState.SubnegotiationIac;
                }

                return;
            default:
                state = value == TelnetSe ? ParseState.Data : ParseState.Subnegotiation;
                return;
        }
    }

    private void DecodeCommand(byte value)
    {
        if (value == TelnetIac)
        {
            data.Add(TelnetIac);
            state = ParseState.Data;
            return;
        }

        negotiation.Add(TelnetIac);
        if (value is TelnetWill or TelnetWont or TelnetDo or TelnetDont)
        {
            pendingVerb = value;
            state = ParseState.Negotiate;
            return;
        }

        negotiation.Add(value);
        state = value == TelnetSb ? ParseState.Subnegotiation : ParseState.Data;
    }

    private void RecordOffer(byte verb, byte option)
    {
        if (option != TransmitBinary)
        {
            return;
        }

        if (verb is TelnetWill or TelnetDo)
        {
            recordedOffer.Add(TelnetIac);
            recordedOffer.Add(verb);
            recordedOffer.Add(option);
        }
    }

    private void Answer(byte verb, byte option)
    {
        if (option != TransmitBinary)
        {
            return;
        }

        if (verb == TelnetWill)
        {
            WriteRaw([TelnetIac, TelnetDo, TransmitBinary]);
            return;
        }

        if (verb == TelnetDo)
        {
            WriteRaw([TelnetIac, TelnetWill, TransmitBinary]);
        }
    }
}