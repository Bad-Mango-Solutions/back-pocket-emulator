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
        using var server = PocketSerialTestHelpers.StartServer(out int port);
        using PocketSerialLiveCard session = StartCard(ClientConfig(port, "raw"));
        PocketSerialCard card = session.Card;
        using TcpClient peer = PocketSerialTestHelpers.Accept(live!, server);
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
        using var server = PocketSerialTestHelpers.StartServer(out int port);
        using PocketSerialLiveCard session = StartCard(ClientConfig(port, "raw"));
        PocketSerialCard card = session.Card;
        using TcpClient peer = PocketSerialTestHelpers.Accept(live!, server);
        NetworkStream stream = peer.GetStream();

        PocketSerialTestHelpers.WriteAll(stream, [0x41, 0xFF, 0x0D, 0x00]);
        Assert.That(PocketSerialTestHelpers.ReadGuestBytes(live!, 4, card => card.RtsAsserted ? (byte)0x0B : (byte)0x01), Is.EqualTo(new byte[] { 0x41, 0xFF, 0x0D, 0x00 }));

        PocketSerialTestHelpers.WriteGuestByte(live!, 0x42);
        Assert.That(PocketSerialTestHelpers.ReadPeerBytes(live!, stream, 1), Is.EqualTo(new byte[] { 0x42 }));
        PocketSerialTestHelpers.WriteGuestByte(live!, 0xFF);
        Assert.That(PocketSerialTestHelpers.ReadPeerBytes(live!, stream, 1), Is.EqualTo(new byte[] { 0xFF }));
    }

    /// <summary>
    /// Verifies telnet IAC sequences are stripped, escaped, and answered per §10.1.
    /// </summary>
    [Test]
    public void TelnetMode_IacNegotiationAndEscaping_DeliversDataAndSection101Replies()
    {
        using var server = PocketSerialTestHelpers.StartServer(out int port);
        using PocketSerialLiveCard session = StartCard(ClientConfig(port, "telnet", stripNullAfterCr: false));
        PocketSerialCard card = session.Card;
        using TcpClient peer = PocketSerialTestHelpers.Accept(live!, server);
        NetworkStream stream = peer.GetStream();

        Assert.That(PocketSerialTestHelpers.ReadPeerBytes(live!, stream, 6), Is.EqualTo(TelnetTestClient.ExpectedBinaryOffer));
        PocketSerialTestHelpers.WriteAll(stream, [TelnetTestClient.TelnetIac, TelnetTestClient.TelnetDo, 0x01, 0x48, TelnetTestClient.TelnetIac, TelnetTestClient.TelnetIac, 0x49]);
        Assert.That(PocketSerialTestHelpers.ReadPeerBytes(live!, stream, 3), Is.EqualTo(new byte[] { TelnetTestClient.TelnetIac, TelnetTestClient.TelnetWont, 0x01 }));
        Assert.That(PocketSerialTestHelpers.ReadGuestBytes(live!, 3, card => card.RtsAsserted ? (byte)0x0B : (byte)0x01), Is.EqualTo(new byte[] { 0x48, 0xFF, 0x49 }));

        PocketSerialTestHelpers.WriteGuestByte(live!, 0xFF);
        Assert.That(PocketSerialTestHelpers.ReadPeerBytes(live!, stream, 2), Is.EqualTo(new byte[] { TelnetTestClient.TelnetIac, TelnetTestClient.TelnetIac }));
    }

    /// <summary>
    /// Verifies <c>stripNullAfterCr</c> drops NUL after CR, including a split read.
    /// </summary>
    [Test]
    public void StripNullAfterCr_DropsNulIncludingSplitReads()
    {
        using var server = PocketSerialTestHelpers.StartServer(out int port);
        using PocketSerialLiveCard session = StartCard(ClientConfig(port, "raw", stripNullAfterCr: true));
        PocketSerialCard card = session.Card;
        using TcpClient peer = PocketSerialTestHelpers.Accept(live!, server);
        NetworkStream stream = peer.GetStream();

        PocketSerialTestHelpers.WriteAll(stream, [0x0D]);
        PocketSerialLiveCard.WaitUntil(() => card.ReceiveFifoCount + PocketSerialTestHelpers.HoldingCount(card) >= 1, live!);
        PocketSerialTestHelpers.WriteAll(stream, [0x00, 0x41, 0x00]);
        Assert.That(PocketSerialTestHelpers.ReadGuestBytes(live!, 3, card => card.RtsAsserted ? (byte)0x0B : (byte)0x01), Is.EqualTo(new byte[] { 0x0D, 0x41, 0x00 }));
    }

    /// <summary>
    /// Verifies <c>stripLfAfterCr</c> drops LF after CR.
    /// </summary>
    [Test]
    public void StripLfAfterCr_DropsLfAfterCr()
    {
        using var server = PocketSerialTestHelpers.StartServer(out int port);
        using PocketSerialLiveCard session = StartCard(ClientConfig(port, "raw", stripLfAfterCr: true));
        PocketSerialCard card = session.Card;
        using TcpClient peer = PocketSerialTestHelpers.Accept(live!, server);
        PocketSerialTestHelpers.WriteAll(peer.GetStream(), [0x0D, 0x0A, 0x42]);
        Assert.That(PocketSerialTestHelpers.ReadGuestBytes(live!, 2, card => card.RtsAsserted ? (byte)0x0B : (byte)0x01), Is.EqualTo(new byte[] { 0x0D, 0x42 }));
    }

    /// <summary>
    /// Verifies guest DTR drop closes the outbound session when <c>dtrHangup</c> is true.
    /// </summary>
    [Test]
    public void DtrHangup_GuestDtrDrop_ClosesSession()
    {
        using var server = PocketSerialTestHelpers.StartServer(out int port);
        using PocketSerialLiveCard session = StartCard(ClientConfig(port, "raw", dtrHangup: true));
        PocketSerialCard card = session.Card;
        using TcpClient peer = PocketSerialTestHelpers.Accept(live!, server);
        card.Acia.WriteCommand(0x00, sideEffectFree: false);
        PocketSerialLiveCard.WaitUntil(() => !((TcpClientSerialTransport)card.Transport).IsConnected, live!);
        PocketSerialTestHelpers.AssertPeerClosed(peer);
        Assert.That(((TcpClientSerialTransport)card.Transport).IsConnected, Is.False);
        Assert.That(card.ModemDcdAsserted, Is.False);
    }

    /// <summary>
    /// Verifies RTS drop pauses inbound data without dropping modem CTS.
    /// </summary>
    [Test]
    public void HonorRts_RtsDrop_PausesReadsWithoutDroppingCts()
    {
        using var server = PocketSerialTestHelpers.StartServer(out int port);
        using PocketSerialLiveCard session = StartCard(ClientConfig(port, "raw", honorRts: true));
        PocketSerialCard card = session.Card;
        using TcpClient peer = PocketSerialTestHelpers.Accept(live!, server);
        card.Acia.WriteCommand(0x01, sideEffectFree: false);
        var transport = (TcpClientSerialTransport)card.Transport;
        PocketSerialTestHelpers.WriteAll(peer.GetStream(), [0x55, 0x56]);
        int pauses = transport.GetReadPauseCount();
        PocketSerialLiveCard.WaitUntil(() => transport.GetReadPauseCount() >= pauses + 2, session, signals: [transport.GetReadPauseSignal()]);
        session.Context.Pump();

        Assert.Multiple(() =>
        {
            Assert.That(card.Acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(0));
            Assert.That(card.ReceiveFifoCount, Is.EqualTo(0));
            Assert.That(card.ModemCtsAsserted, Is.True);
        });

        card.Acia.WriteCommand(0x0B, sideEffectFree: false);
        Assert.That(PocketSerialTestHelpers.ReadGuestBytes(live!, 2, card => card.RtsAsserted ? (byte)0x0B : (byte)0x01), Is.EqualTo(new byte[] { 0x55, 0x56 }));
        Assert.That(card.ModemCtsAsserted, Is.True);
    }

    /// <summary>
    /// Verifies inbound bytes flow while RTS stays deasserted until the guest first asserts RTS, then pause, and flow again after reset.
    /// </summary>
    [Test]
    public void HonorRts_UnarmedUntilFirstAssert_ThenPause_ResetDisarms()
    {
        using var server = PocketSerialTestHelpers.StartServer(out int port);
        using PocketSerialLiveCard session = StartCard(ClientConfig(port, "raw"), command: 0x01);
        PocketSerialCard card = session.Card;
        card.Acia.WriteControl(0x1E, sideEffectFree: false);
        using (TcpClient peer = PocketSerialTestHelpers.Accept(live!, server))
        {
            PocketSerialLiveCard.WaitUntil(() => card.ModemDcdAsserted, live!);
            PocketSerialTestHelpers.WriteAll(peer.GetStream(), [0x55]);
            Assert.That(PocketSerialTestHelpers.ReadGuestBytes(live!, 1, _ => (byte)0x01), Is.EqualTo(new byte[] { 0x55 }));

            card.Acia.WriteCommand(0x09, sideEffectFree: false);
            card.Acia.WriteCommand(0x01, sideEffectFree: false);
            var transport = (TcpClientSerialTransport)card.Transport;
            PocketSerialTestHelpers.WriteAll(peer.GetStream(), [0x56]);
            int pauses = transport.GetReadPauseCount();
            PocketSerialLiveCard.WaitUntil(() => transport.GetReadPauseCount() >= pauses + 2, session, signals: [transport.GetReadPauseSignal()]);
            session.Context.Pump();
            Assert.That(card.ReceiveFifoCount, Is.EqualTo(0));
        }

        card.Reset();
        PocketSerialLiveCard.WaitUntil(() => !((TcpClientSerialTransport)card.Transport).IsConnected, live!);
        card.Acia.WriteControl(0x1E, sideEffectFree: false);
        card.Acia.WriteCommand(0x01, sideEffectFree: false);
        using TcpClient next = PocketSerialTestHelpers.Accept(live!, server);
        PocketSerialLiveCard.WaitUntil(() => card.ModemDcdAsserted, live!);
        PocketSerialTestHelpers.WriteAll(next.GetStream(), [0x57]);
        Assert.That(PocketSerialTestHelpers.ReadGuestBytes(live!, 1, _ => (byte)0x01), Is.EqualTo(new byte[] { 0x57 }));
    }

    /// <summary>
    /// Verifies a full receive FIFO applies TCP backpressure until the guest drains bytes.
    /// </summary>
    [Test]
    public void ReceiveFifoFull_StopsPeerReadsUntilGuestDrains()
    {
        using var server = PocketSerialTestHelpers.StartServer(out int port);
        PocketSerialConfig config = ClientConfig(port, "raw");
        config.ReceiveBufferBytes = 4;
        using PocketSerialLiveCard session = StartCard(config);
        PocketSerialCard card = session.Card;
        using TcpClient peer = PocketSerialTestHelpers.Accept(live!, server);
        PocketSerialTestHelpers.WriteAll(peer.GetStream(), [0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08]);
        PocketSerialLiveCard.WaitUntil(() => card.ReceiveFifoFull || card.ReceiveFifoCount + PocketSerialTestHelpers.HoldingCount(card) >= 4, live!);
        Assert.That(card.ReceiveFifoCount, Is.LessThanOrEqualTo(4));
        Assert.That(
            PocketSerialTestHelpers.ReadGuestBytes(live!, 8, card => card.RtsAsserted ? (byte)0x0B : (byte)0x01),
            Is.EqualTo(new byte[] { 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08 }));
    }

    /// <summary>
    /// Verifies concurrent guest reads and transport posts keep every received byte.
    /// </summary>
    [Test]
    public void ConcurrentGuestReads_KeepEveryPostedByte()
    {
        using var server = PocketSerialTestHelpers.StartServer(out int port);
        PocketSerialConfig config = ClientConfig(port, "raw");
        config.ReceiveBufferBytes = 8;
        using PocketSerialLiveCard session = StartCard(config);
        PocketSerialCard card = session.Card;
        using TcpClient peer = PocketSerialTestHelpers.Accept(live!, server);
        PocketSerialLiveCard.WaitUntil(() => card.ModemDcdAsserted, live!);

        byte[] expected = new byte[64];
        for (int i = 0; i < expected.Length; i++)
        {
            expected[i] = (byte)(i + 1);
        }

        PocketSerialTestHelpers.WriteAll(peer.GetStream(), expected);
        Assert.That(PocketSerialTestHelpers.ReadGuestBytes(live!, expected.Length, card => card.RtsAsserted ? (byte)0x0B : (byte)0x01), Is.EqualTo(expected));
    }

    private PocketSerialLiveCard StartCard(PocketSerialConfig config, byte command = 0x0B)
    {
        live = PocketSerialLiveCard.Start(config);
        live.Card.Acia.WriteCommand(command, sideEffectFree: false);
        live.Context.Pump();
        return live;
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