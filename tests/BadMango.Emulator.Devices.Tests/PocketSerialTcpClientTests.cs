// <copyright file="PocketSerialTcpClientTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Net;
using System.Net.Sockets;

using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Synthetic loopback tests for the PocketSerial <c>tcp-client</c> transport.
/// </summary>
[TestFixture]
public sealed class PocketSerialTcpClientTests
{
    private const byte TelnetIac = 255;
    private const byte TelnetWill = 251;
    private const byte TelnetDo = 253;
    private const byte TelnetWont = 252;
    private static readonly byte[] BinaryOffer =
    [
        TelnetIac, TelnetWill, 0x00,
        TelnetIac, TelnetDo, 0x00,
    ];

    private PocketSerialLiveCard? live;

    /// <summary>
    /// Verifies the built-in factory creates a <c>tcp-client</c> transport.
    /// </summary>
    [Test]
    public void Factory_CreatesTcpClientTransport()
    {
        PocketSerialConfig config = ClientConfig(port: 6502, mode: "raw");
        using ISerialTransport transport = SerialTransportFactory.BuiltIn.Create(config);
        Assert.Multiple(() =>
        {
            Assert.That(SerialTransportFactory.BuiltIn.CanCreate("tcp-client"), Is.True);
            Assert.That(transport.Kind, Is.EqualTo("tcp-client"));
            Assert.That(transport, Is.InstanceOf<TcpClientSerialTransport>());
        });
    }

    /// <summary>
    /// Verifies unspecified cable and line policy follow the tcp-client defaults.
    /// </summary>
    [Test]
    public void Defaults_UnspecifiedCableAndPolicy_UseProlineSscAndFollowSession()
    {
        using var card = new PocketSerialCard(ClientConfig(port: 6502, mode: "raw"));
        Assert.Multiple(() =>
        {
            Assert.That(card.Transport.Kind, Is.EqualTo("tcp-client"));
            Assert.That(card.Cable, Is.EqualTo("proline-ssc"));
            Assert.That(card.ResolvedLinePolicy, Is.EqualTo("follow-session"));
            Assert.That(card.ModemDcdAsserted, Is.False);
            Assert.That(card.ModemCtsAsserted, Is.True);
        });
    }

    /// <summary>
    /// Verifies DTR assertion connects, asserts modem DCD, and drops DCD on close.
    /// </summary>
    [Test]
    public void FollowSession_ConnectAndClose_AssertsThenDropsModemDcd()
    {
        using var server = StartServer(out int port);
        using PocketSerialLiveCard session = StartCard(ClientConfig(port, "raw"));
        PocketSerialCard card = session.Card;
        using TcpClient peer = Accept(server);
        PocketSerialLiveCard.WaitUntil(() => card.ModemDcdAsserted, live!);
        Assert.That(card.ModemCtsAsserted, Is.True);

        peer.Close();
        PocketSerialLiveCard.WaitUntil(() => !card.ModemDcdAsserted, live!);
        Assert.That(((TcpClientSerialTransport)card.Transport).IsConnected, Is.False);
    }

    /// <summary>
    /// Verifies raw mode exchanges bytes both ways through the 6551 data register.
    /// </summary>
    [Test]
    public void RawMode_BidirectionalExchange_PassesBytesUnchanged()
    {
        using var server = StartServer(out int port);
        using PocketSerialLiveCard session = StartCard(ClientConfig(port, "raw"));
        PocketSerialCard card = session.Card;
        using TcpClient peer = Accept(server);
        NetworkStream stream = peer.GetStream();

        WriteAll(stream, [0x41, 0xFF, 0x0D, 0x00]);
        Assert.That(ReadGuestBytes(card, 4), Is.EqualTo(new byte[] { 0x41, 0xFF, 0x0D, 0x00 }));

        WriteGuestByte(card, 0x42);
        Assert.That(ReadPeerBytes(stream, 1), Is.EqualTo(new byte[] { 0x42 }));
        WriteGuestByte(card, 0xFF);
        Assert.That(ReadPeerBytes(stream, 1), Is.EqualTo(new byte[] { 0xFF }));
    }

    /// <summary>
    /// Verifies telnet IAC sequences are stripped, escaped, and answered per §10.1.
    /// </summary>
    [Test]
    public void TelnetMode_IacNegotiationAndEscaping_DeliversDataAndSection101Replies()
    {
        using var server = StartServer(out int port);
        using PocketSerialLiveCard session = StartCard(ClientConfig(port, "telnet", stripNullAfterCr: false));
        PocketSerialCard card = session.Card;
        using TcpClient peer = Accept(server);
        NetworkStream stream = peer.GetStream();

        Assert.That(ReadPeerBytes(stream, 6), Is.EqualTo(BinaryOffer));
        WriteAll(stream, [TelnetIac, TelnetDo, 0x01, 0x48, TelnetIac, TelnetIac, 0x49]);
        Assert.That(ReadPeerBytes(stream, 3), Is.EqualTo(new byte[] { TelnetIac, TelnetWont, 0x01 }));
        Assert.That(ReadGuestBytes(card, 3), Is.EqualTo(new byte[] { 0x48, 0xFF, 0x49 }));

        WriteGuestByte(card, 0xFF);
        Assert.That(ReadPeerBytes(stream, 2), Is.EqualTo(new byte[] { TelnetIac, TelnetIac }));
    }

    /// <summary>
    /// Verifies <c>stripNullAfterCr</c> drops NUL after CR, including a split read.
    /// </summary>
    [Test]
    public void StripNullAfterCr_DropsNulIncludingSplitReads()
    {
        using var server = StartServer(out int port);
        using PocketSerialLiveCard session = StartCard(ClientConfig(port, "raw", stripNullAfterCr: true));
        PocketSerialCard card = session.Card;
        using TcpClient peer = Accept(server);
        NetworkStream stream = peer.GetStream();

        WriteAll(stream, [0x0D]);
        PocketSerialLiveCard.WaitUntil(() => card.ReceiveFifoCount + HoldingCount(card) >= 1, live!);
        WriteAll(stream, [0x00, 0x41, 0x00]);
        Assert.That(ReadGuestBytes(card, 3), Is.EqualTo(new byte[] { 0x0D, 0x41, 0x00 }));
    }

    /// <summary>
    /// Verifies <c>stripLfAfterCr</c> drops LF after CR.
    /// </summary>
    [Test]
    public void StripLfAfterCr_DropsLfAfterCr()
    {
        using var server = StartServer(out int port);
        using PocketSerialLiveCard session = StartCard(ClientConfig(port, "raw", stripLfAfterCr: true));
        PocketSerialCard card = session.Card;
        using TcpClient peer = Accept(server);
        WriteAll(peer.GetStream(), [0x0D, 0x0A, 0x42]);
        Assert.That(ReadGuestBytes(card, 2), Is.EqualTo(new byte[] { 0x0D, 0x42 }));
    }

    /// <summary>
    /// Verifies guest DTR drop closes the outbound session when <c>dtrHangup</c> is true.
    /// </summary>
    [Test]
    public void DtrHangup_GuestDtrDrop_ClosesSession()
    {
        using var server = StartServer(out int port);
        using PocketSerialLiveCard session = StartCard(ClientConfig(port, "raw", dtrHangup: true));
        PocketSerialCard card = session.Card;
        using TcpClient peer = Accept(server);
        card.Acia.WriteCommand(0x00, sideEffectFree: false);
        PocketSerialLiveCard.WaitUntil(() => !((TcpClientSerialTransport)card.Transport).IsConnected, live!);
        AssertPeerClosed(peer);
        Assert.That(((TcpClientSerialTransport)card.Transport).IsConnected, Is.False);
        Assert.That(card.ModemDcdAsserted, Is.False);
    }

    /// <summary>
    /// Verifies RTS drop pauses inbound data without dropping modem CTS.
    /// </summary>
    [Test]
    public void HonorRts_RtsDrop_PausesReadsWithoutDroppingCts()
    {
        using var server = StartServer(out int port);
        using PocketSerialLiveCard session = StartCard(ClientConfig(port, "raw", honorRts: true));
        PocketSerialCard card = session.Card;
        using TcpClient peer = Accept(server);
        card.Acia.WriteCommand(0x01, sideEffectFree: false);
        WriteAll(peer.GetStream(), [0x55, 0x56]);
        PocketSerialLiveCard.WaitForProcessedInput(session);

        Assert.Multiple(() =>
        {
            Assert.That(card.Acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(0));
            Assert.That(card.ReceiveFifoCount, Is.EqualTo(0));
            Assert.That(card.ModemCtsAsserted, Is.True);
        });

        card.Acia.WriteCommand(0x0B, sideEffectFree: false);
        Assert.That(ReadGuestBytes(card, 2), Is.EqualTo(new byte[] { 0x55, 0x56 }));
        Assert.That(card.ModemCtsAsserted, Is.True);
    }

    /// <summary>
    /// Verifies a full receive FIFO applies TCP backpressure until the guest drains bytes.
    /// </summary>
    [Test]
    public void ReceiveFifoFull_StopsPeerReadsUntilGuestDrains()
    {
        using var server = StartServer(out int port);
        PocketSerialConfig config = ClientConfig(port, "raw");
        config.ReceiveBufferBytes = 4;
        using PocketSerialLiveCard session = StartCard(config);
        PocketSerialCard card = session.Card;
        using TcpClient peer = Accept(server);
        WriteAll(peer.GetStream(), [0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08]);
        PocketSerialLiveCard.WaitUntil(() => card.ReceiveFifoFull || card.ReceiveFifoCount + HoldingCount(card) >= 4, live!);
        Assert.That(card.ReceiveFifoCount, Is.LessThanOrEqualTo(4));
        Assert.That(
            ReadGuestBytes(card, 8),
            Is.EqualTo(new byte[] { 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08 }));
    }

    /// <summary>
    /// Verifies concurrent guest reads and transport posts keep every received byte.
    /// </summary>
    [Test]
    public void ConcurrentGuestReads_KeepEveryPostedByte()
    {
        using var server = StartServer(out int port);
        PocketSerialConfig config = ClientConfig(port, "raw");
        config.ReceiveBufferBytes = 8;
        using PocketSerialLiveCard session = StartCard(config);
        PocketSerialCard card = session.Card;
        using TcpClient peer = Accept(server);
        PocketSerialLiveCard.WaitUntil(() => card.ModemDcdAsserted, live!);

        byte[] expected = new byte[64];
        for (int i = 0; i < expected.Length; i++)
        {
            expected[i] = (byte)(i + 1);
        }

        WriteAll(peer.GetStream(), expected);
        Assert.That(ReadGuestBytes(card, expected.Length), Is.EqualTo(expected));
    }

    private TcpListener StartServer(out int port)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        port = ((IPEndPoint)listener.LocalEndpoint).Port;
        return listener;
    }

    private PocketSerialLiveCard StartCard(PocketSerialConfig config)
    {
        live = PocketSerialLiveCard.Start(config);
        live.Card.Acia.WriteCommand(0x0B, sideEffectFree: false);
        live.Context.Pump();
        return live;
    }

    private TcpClient Accept(TcpListener listener)
    {
        TcpClient? accepted = null;
        PocketSerialLiveCard.WaitUntil(
            () =>
            {
                if (!listener.Pending())
                {
                    return false;
                }

                accepted = listener.AcceptTcpClient();
                accepted.NoDelay = true;
                accepted.ReceiveTimeout = 5000;
                return true;
            },
            live!,
            sockets: listener.Server);
        return accepted!;
    }

    private void WriteAll(NetworkStream stream, byte[] bytes)
    {
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush();
    }

    private byte[] ReadPeerBytes(NetworkStream stream, int count)
    {
        byte[] buffer = new byte[count];
        int offset = 0;
        PocketSerialLiveCard.WaitUntil(
            () =>
            {
                if (stream.DataAvailable)
                {
                    offset += stream.Read(buffer, offset, count - offset);
                }

                return offset >= count;
            },
            live!,
            sockets: stream.Socket);
        return buffer;
    }

    private byte[] ReadGuestBytes(PocketSerialCard card, int count)
    {
        byte[] buffer = new byte[count];
        for (int i = 0; i < count; i++)
        {
            PocketSerialLiveCard.WaitUntil(() => (card.Acia.PeekStatus() & Acia6551.StatusRdrf) != 0, live!);
            buffer[i] = card.Acia.ReadData(sideEffectFree: false);
            card.Acia.WriteCommand(card.RtsAsserted ? (byte)0x0B : (byte)0x01, sideEffectFree: false);
        }

        return buffer;
    }

    private void WriteGuestByte(PocketSerialCard card, byte value)
    {
        PocketSerialLiveCard.WaitUntil(() => (card.Acia.PeekStatus() & Acia6551.StatusTdre) != 0, live!);
        card.Acia.WriteData(value, sideEffectFree: false);
        live?.Context.Pump();
        live?.Context.AdvanceTransmit(card);
        live?.Context.Pump();
        PocketSerialLiveCard.WaitUntil(() => (card.Acia.PeekStatus() & Acia6551.StatusTdre) != 0, live!);
    }

    private int HoldingCount(PocketSerialCard card)
        => (card.Acia.PeekStatus() & Acia6551.StatusRdrf) != 0 ? 1 : 0;

    private void AssertPeerClosed(TcpClient client)
    {
        client.ReceiveTimeout = 2000;
        NetworkStream stream = client.GetStream();
        try
        {
            int read = stream.ReadByte();
            Assert.That(read, Is.EqualTo(-1), "A closed peer returns EOF.");
        }
        catch (IOException ex) when (ex.InnerException is SocketException socket
            && socket.SocketErrorCode is SocketError.ConnectionReset
                or SocketError.ConnectionAborted
                or SocketError.Shutdown
                or SocketError.Disconnecting
                or SocketError.OperationAborted
                or SocketError.NetworkReset)
        {
            Assert.That(ex.InnerException, Is.InstanceOf<SocketException>());
        }
    }

    private PocketSerialConfig ClientConfig(
        int port,
        string mode,
        bool? stripNullAfterCr = null,
        bool? stripLfAfterCr = null,
        bool? dtrHangup = null,
        bool? honorRts = null)
        => new()
        {
            Transport = new PocketSerialConfig.PocketSerialTransportConfig
            {
                Kind = "tcp-client",
                Host = "127.0.0.1",
                Port = port,
                Mode = mode,
                StripNullAfterCr = stripNullAfterCr,
                StripLfAfterCr = stripLfAfterCr,
                DtrHangup = dtrHangup,
                HonorRts = honorRts,
            },
        };
}