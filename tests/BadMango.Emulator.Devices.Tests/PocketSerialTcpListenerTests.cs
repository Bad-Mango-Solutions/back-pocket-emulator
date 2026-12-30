// <copyright file="PocketSerialTcpListenerTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Collections.Concurrent;
using System.Net.Sockets;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Interfaces.Signaling;
using BadMango.Emulator.Core.Signaling;
using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Synthetic loopback tests for the PocketSerial <c>tcp-listener</c> transport.
/// </summary>
[TestFixture]
public sealed class PocketSerialTcpListenerTests
{
    private const double CpuClockHz = 1_020_484;

    private PocketSerialLiveCard? live;
    private PocketSerialTestContext? activeContext;

    /// <summary>
    /// Verifies the built-in factory creates a <c>tcp-listener</c> transport.
    /// </summary>
    [Test]
    public void Factory_CreatesTcpListenerTransport()
    {
        PocketSerialConfig config = ListenerConfig(mode: "raw");
        using ISerialTransport transport = SerialTransportFactory.BuiltIn.Create(config);
        Assert.Multiple(() =>
        {
            Assert.That(SerialTransportFactory.BuiltIn.CanCreate("tcp-listener"), Is.True);
            Assert.That(transport.Kind, Is.EqualTo("tcp-listener"));
            Assert.That(transport, Is.InstanceOf<TcpListenerSerialTransport>());
        });
    }

    /// <summary>
    /// Verifies unspecified cable and line policy follow the tcp-listener defaults.
    /// </summary>
    [Test]
    public void Defaults_UnspecifiedCableAndPolicy_UseProlineSscAndPulseCarrier()
    {
        using var card = new PocketSerialCard(ListenerConfig(mode: "raw"));
        Assert.Multiple(() =>
        {
            Assert.That(card.Transport.Kind, Is.EqualTo("tcp-listener"));
            Assert.That(card.Cable, Is.EqualTo("proline-ssc"));
            Assert.That(card.ResolvedLinePolicy, Is.EqualTo("pulse-carrier"));
        });
    }

    /// <summary>
    /// Verifies raw mode exchanges bytes both ways through the 6551 data register.
    /// </summary>
    [Test]
    public void RawMode_BidirectionalExchange_PassesBytesUnchanged()
    {
        using PocketSerialLiveCard session = StartCard(ListenerConfig(mode: "raw"));
        PocketSerialCard card = session.Card;
        using TcpClient client = Connect(card);
        NetworkStream stream = client.GetStream();

        PocketSerialTestHelpers.WriteAll(stream, [0x41, 0xFF, 0x0D, 0x00]);
        Assert.That(PocketSerialTestHelpers.ReadGuestBytes(live!, 4, card => card.RtsAsserted ? (byte)0x0B : (byte)0x01), Is.EqualTo(new byte[] { 0x41, 0xFF, 0x0D, 0x00 }));

        PocketSerialTestHelpers.WriteGuestByte(activeContext!, card, 0x42, live);
        Assert.That(PocketSerialTestHelpers.ReadPeerBytes(live!, stream, 1), Is.EqualTo(new byte[] { 0x42 }));
        PocketSerialTestHelpers.WriteGuestByte(activeContext!, card, 0xFF, live);
        Assert.That(PocketSerialTestHelpers.ReadPeerBytes(live!, stream, 1), Is.EqualTo(new byte[] { 0xFF }));
    }

    /// <summary>
    /// Verifies telnet IAC sequences are stripped, escaped, and answered per §10.1.
    /// </summary>
    [Test]
    public void TelnetMode_IacNegotiationAndEscaping_DeliversDataAndSection101Replies()
    {
        using PocketSerialLiveCard session = StartCard(ListenerConfig(mode: "telnet", stripNullAfterCr: false));
        PocketSerialCard card = session.Card;
        using TcpClient client = Connect(card);
        NetworkStream stream = client.GetStream();

        Assert.That(PocketSerialTestHelpers.ReadPeerBytes(live!, stream, 6), Is.EqualTo(TelnetTestClient.ExpectedBinaryOffer));
        PocketSerialTestHelpers.WriteAll(
            stream,
            [
                TelnetTestClient.TelnetIac, TelnetTestClient.TelnetDo, 0x01,
                TelnetTestClient.TelnetIac, TelnetTestClient.TelnetWill, 0x03,
                TelnetTestClient.TelnetIac, TelnetTestClient.TelnetDont, 0x00,
                TelnetTestClient.TelnetIac, TelnetTestClient.TelnetWont, 0x01,
                TelnetTestClient.TelnetIac, TelnetTestClient.TelnetSb, 0x18, 0x01, TelnetTestClient.TelnetIac, TelnetTestClient.TelnetSe,
                TelnetTestClient.TelnetIac, 244,
                0x48, TelnetTestClient.TelnetIac, TelnetTestClient.TelnetIac, 0x49,
            ]);

        Assert.That(PocketSerialTestHelpers.ReadPeerBytes(live!, stream, 6), Is.EqualTo(new byte[]
        {
            TelnetTestClient.TelnetIac, TelnetTestClient.TelnetWont, 0x01,
            TelnetTestClient.TelnetIac, TelnetTestClient.TelnetDont, 0x03,
        }));
        Assert.That(PocketSerialTestHelpers.ReadGuestBytes(live!, 3, card => card.RtsAsserted ? (byte)0x0B : (byte)0x01), Is.EqualTo(new byte[] { 0x48, 0xFF, 0x49 }));

        PocketSerialTestHelpers.WriteGuestByte(activeContext!, card, 0xFF, live);
        Assert.That(PocketSerialTestHelpers.ReadPeerBytes(live!, stream, 2), Is.EqualTo(new byte[] { TelnetTestClient.TelnetIac, TelnetTestClient.TelnetIac }));
    }

    /// <summary>
    /// Verifies a guest <c>$FF</c> at a 512-byte chunk boundary stays an atomic IAC IAC pair.
    /// </summary>
    [Test]
    public void TelnetMode_EscapedFfAtChunkBoundary_DoesNotSplitAcrossNegotiationReply()
    {
        using PocketSerialLiveCard session = StartCard(ListenerConfig(mode: "telnet", stripNullAfterCr: false));
        PocketSerialCard card = session.Card;
        using TcpClient client = Connect(card);
        NetworkStream stream = client.GetStream();
        Assert.That(PocketSerialTestHelpers.ReadPeerBytes(live!, stream, 6), Is.EqualTo(TelnetTestClient.ExpectedBinaryOffer));

        for (int i = 0; i < 511; i++)
        {
            PocketSerialTestHelpers.WriteGuestByte(activeContext!, card, 0x41, live);
        }

        PocketSerialTestHelpers.WriteAll(stream, [TelnetTestClient.TelnetIac, TelnetTestClient.TelnetDo, 0x01]);
        PocketSerialTestHelpers.WriteGuestByte(activeContext!, card, 0xFF, live);

        byte[] received = PocketSerialTestHelpers.ReadPeerBytes(live!, stream, 511 + 2 + 3);
        Assert.Multiple(() =>
        {
            Assert.That(received.Count(value => value == 0x41), Is.EqualTo(511));
            Assert.That(HasIntactEscapedFf(received), Is.True, "Escaped guest $FF must remain IAC IAC.");
            Assert.That(TelnetTestClient.ContainsWontEcho(received), Is.True);
        });
    }

    /// <summary>
    /// Verifies <c>stripNullAfterCr</c> drops NUL after CR, including a split read.
    /// </summary>
    [Test]
    public void StripNullAfterCr_DropsNulIncludingSplitReads()
    {
        PocketSerialConfig config = ListenerConfig(mode: "raw", stripNullAfterCr: true);
        using PocketSerialLiveCard session = StartCard(config);
        PocketSerialCard card = session.Card;
        using TcpClient client = Connect(card);
        NetworkStream stream = client.GetStream();

        PocketSerialTestHelpers.WriteAll(stream, [0x0D]);
        PocketSerialLiveCard.WaitUntil(() => card.ReceiveFifoCount + PocketSerialTestHelpers.HoldingCount(card) >= 1, live!);
        PocketSerialTestHelpers.WriteAll(stream, [0x00, 0x41, 0x00]);
        Assert.That(PocketSerialTestHelpers.ReadGuestBytes(live!, 3, card => card.RtsAsserted ? (byte)0x0B : (byte)0x01), Is.EqualTo(new byte[] { 0x0D, 0x41, 0x00 }));
    }

    /// <summary>
    /// Verifies disabled <c>stripNullAfterCr</c> keeps NUL after CR.
    /// </summary>
    [Test]
    public void StripNullAfterCr_WhenOff_KeepsNulAfterCr()
    {
        using PocketSerialLiveCard session = StartCard(ListenerConfig(mode: "raw", stripNullAfterCr: false));
        PocketSerialCard card = session.Card;
        using TcpClient client = Connect(card);
        PocketSerialTestHelpers.WriteAll(client.GetStream(), [0x0D, 0x00]);
        Assert.That(PocketSerialTestHelpers.ReadGuestBytes(live!, 2, card => card.RtsAsserted ? (byte)0x0B : (byte)0x01), Is.EqualTo(new byte[] { 0x0D, 0x00 }));
    }

    /// <summary>
    /// Verifies <c>stripLfAfterCr</c> drops LF after CR, including a split read.
    /// </summary>
    [Test]
    public void StripLfAfterCr_DropsLfIncludingSplitReads()
    {
        AssertStripLfAfterCrDropsLfIncludingSplitReads(ListenerConfig(mode: "raw", stripLfAfterCr: true));
    }

    /// <summary>
    /// Verifies telnet mode with omitted <c>stripLfAfterCr</c> delivers CR LF as CR, including a split read.
    /// </summary>
    [Test]
    public void StripLfAfterCr_TelnetOmitted_DeliversCrLfAsCrIncludingSplitReads()
    {
        using PocketSerialLiveCard session = StartCard(ListenerConfig(mode: "telnet"));
        PocketSerialCard card = session.Card;
        using TcpClient client = Connect(card);
        NetworkStream stream = client.GetStream();
        Assert.That(PocketSerialTestHelpers.ReadPeerBytes(live!, stream, 6), Is.EqualTo(TelnetTestClient.ExpectedBinaryOffer));

        PocketSerialTestHelpers.WriteAll(stream, [0x70, 0x77, 0x64, 0x0D, 0x0A, 0x41]);
        Assert.That(
            PocketSerialTestHelpers.ReadGuestBytes(live!, 5, card => card.RtsAsserted ? (byte)0x0B : (byte)0x01),
            Is.EqualTo(new byte[] { 0x70, 0x77, 0x64, 0x0D, 0x41 }));
        AssertSplitLfAfterCrDroppedIncludingReads(card, stream);
    }

    /// <summary>
    /// Verifies raw mode with omitted <c>stripLfAfterCr</c> keeps CR LF.
    /// </summary>
    [Test]
    public void StripLfAfterCr_RawOmitted_KeepsCrLf()
    {
        using PocketSerialLiveCard session = StartCard(ListenerConfig(mode: "raw"));
        using TcpClient client = Connect(session.Card);
        PocketSerialTestHelpers.WriteAll(client.GetStream(), [0x0D, 0x0A, 0x41]);
        Assert.That(
            PocketSerialTestHelpers.ReadGuestBytes(live!, 3, card => card.RtsAsserted ? (byte)0x0B : (byte)0x01),
            Is.EqualTo(new byte[] { 0x0D, 0x0A, 0x41 }));
    }

    /// <summary>
    /// Verifies an explicit telnet <c>stripLfAfterCr</c> of false keeps CR LF.
    /// </summary>
    [Test]
    public void StripLfAfterCr_TelnetExplicitFalse_KeepsCrLf()
    {
        using PocketSerialLiveCard session = StartCard(ListenerConfig(mode: "telnet", stripLfAfterCr: false));
        using TcpClient client = Connect(session.Card);
        NetworkStream stream = client.GetStream();
        Assert.That(PocketSerialTestHelpers.ReadPeerBytes(live!, stream, 6), Is.EqualTo(TelnetTestClient.ExpectedBinaryOffer));
        PocketSerialTestHelpers.WriteAll(stream, [0x0D, 0x0A, 0x41]);
        Assert.That(
            PocketSerialTestHelpers.ReadGuestBytes(live!, 3, card => card.RtsAsserted ? (byte)0x0B : (byte)0x01),
            Is.EqualTo(new byte[] { 0x0D, 0x0A, 0x41 }));
    }

    /// <summary>
    /// Verifies pulse-carrier and proline-ssc drive card DSR across idle, connect, session, and disconnect.
    /// </summary>
    [Test]
    public void PulseCarrier_ProlineSsc_DrivesCardDsrLifecycle()
    {
        PocketSerialConfig config = ListenerConfig(mode: "raw");
        config.Cable = "proline-ssc";
        config.RingPulseMs = 10;
        using TcpHarness harness = TcpHarness.Create(config);
        activeContext = harness.Context;
        harness.Card.Acia.WriteCommand(0x0B, sideEffectFree: false);
        Assert.That(harness.Card.CardDsrAsserted, Is.True, "Idle keeps card DSR asserted");

        using TcpClient client = Connect(harness.Card);
        PocketSerialLiveCard.WaitUntil(() => !harness.Card.CardDsrAsserted, harness.Context);
        Assert.That(harness.Card.RiAsserted, Is.True);

        harness.AdvancePulse();
        Assert.That(harness.Card.CardDsrAsserted, Is.True, "Session restores card DSR");

        client.Close();
        PocketSerialLiveCard.WaitUntil(() => !harness.Card.CardDsrAsserted, harness.Context);

        harness.AdvancePulse();
        Assert.That(harness.Card.CardDsrAsserted, Is.True, "Idle restore brings card DSR back");
    }

    /// <summary>
    /// Verifies guest DTR drop closes the TCP client when <c>dtrHangup</c> is true.
    /// </summary>
    [Test]
    public void DtrHangup_GuestDtrDrop_ClosesClient()
    {
        using PocketSerialLiveCard session = StartCard(ListenerConfig(mode: "raw", dtrHangup: true));
        PocketSerialCard card = session.Card;
        using TcpClient client = Connect(card);
        card.Acia.WriteCommand(0x00, sideEffectFree: false);
        PocketSerialTestHelpers.AssertPeerClosed(client);
        Assert.That(((TcpListenerSerialTransport)card.Transport).HasClient, Is.False);
    }

    /// <summary>
    /// Verifies a later caller can connect after the previous session ends.
    /// </summary>
    [Test]
    public void SessionReplacement_AfterDisconnect_AcceptsNextClient()
    {
        using PocketSerialLiveCard session = StartCard(ListenerConfig(mode: "raw"));
        PocketSerialCard card = session.Card;
        using (TcpClient first = Connect(card))
        {
            PocketSerialTestHelpers.WriteAll(first.GetStream(), [0x31]);
            Assert.That(PocketSerialTestHelpers.ReadGuestBytes(live!, 1, card => card.RtsAsserted ? (byte)0x0B : (byte)0x01), Is.EqualTo(new byte[] { 0x31 }));
        }

        PocketSerialLiveCard.WaitUntil(() => !((TcpListenerSerialTransport)card.Transport).HasClient, live!);

        using TcpClient second = Connect(card);
        PocketSerialTestHelpers.WriteAll(second.GetStream(), [0x32]);
        Assert.That(PocketSerialTestHelpers.ReadGuestBytes(live!, 1, card => card.RtsAsserted ? (byte)0x0B : (byte)0x01), Is.EqualTo(new byte[] { 0x32 }));
        PocketSerialTestHelpers.WriteGuestByte(activeContext!, card, 0x33, live);
        Assert.That(PocketSerialTestHelpers.ReadPeerBytes(live!, second.GetStream(), 1), Is.EqualTo(new byte[] { 0x33 }));
        Assert.That(((TcpListenerSerialTransport)card.Transport).HasClient, Is.True);
    }

    /// <summary>
    /// Verifies RTS drop pauses inbound data without dropping modem CTS.
    /// </summary>
    [Test]
    public void HonorRts_RtsDrop_PausesReadsWithoutDroppingCts()
    {
        using PocketSerialLiveCard session = StartCard(ListenerConfig(mode: "raw", honorRts: true));
        PocketSerialCard card = session.Card;
        card.Acia.WriteCommand(0x01, sideEffectFree: false);
        using TcpClient client = Connect(card);
        var transport = (TcpListenerSerialTransport)card.Transport;
        PocketSerialTestHelpers.WriteAll(client.GetStream(), [0x55, 0x56]);
        int pauses = transport.GetReadPauseCount();
        PocketSerialLiveCard.WaitUntil(() => transport.GetReadPauseCount() >= pauses + 2, session, signals: [transport.GetReadPauseSignal()]);
        session.Context.Pump();

        Assert.Multiple(() =>
        {
            Assert.That(card.Acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(0));
            Assert.That(card.ReceiveFifoCount, Is.EqualTo(0));
            Assert.That(card.ModemCtsAsserted, Is.True);
            Assert.That(card.CtsAsserted, Is.True);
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
        using PocketSerialLiveCard session = StartCard(ListenerConfig(mode: "raw"), command: 0x01);
        PocketSerialCard card = session.Card;
        card.Acia.WriteControl(0x1E, sideEffectFree: false);
        using (TcpClient first = Connect(card))
        {
            PocketSerialTestHelpers.WriteAll(first.GetStream(), [0x55]);
            Assert.That(PocketSerialTestHelpers.ReadGuestBytes(live!, 1, _ => (byte)0x01), Is.EqualTo(new byte[] { 0x55 }));

            card.Acia.WriteCommand(0x09, sideEffectFree: false);
            card.Acia.WriteCommand(0x01, sideEffectFree: false);
            var transport = (TcpListenerSerialTransport)card.Transport;
            PocketSerialTestHelpers.WriteAll(first.GetStream(), [0x56]);
            int pauses = transport.GetReadPauseCount();
            PocketSerialLiveCard.WaitUntil(() => transport.GetReadPauseCount() >= pauses + 2, session, signals: [transport.GetReadPauseSignal()]);
            session.Context.Pump();
            Assert.That(card.ReceiveFifoCount, Is.EqualTo(0));
        }

        card.Reset();
        PocketSerialLiveCard.WaitUntil(() => !((TcpListenerSerialTransport)card.Transport).HasClient, live!);
        card.Acia.WriteControl(0x1E, sideEffectFree: false);
        card.Acia.WriteCommand(0x01, sideEffectFree: false);
        using TcpClient second = Connect(card);
        PocketSerialTestHelpers.WriteAll(second.GetStream(), [0x57]);
        Assert.That(PocketSerialTestHelpers.ReadGuestBytes(live!, 1, _ => (byte)0x01), Is.EqualTo(new byte[] { 0x57 }));
    }

    /// <summary>
    /// Verifies a peer close while RTS is low still clears the session and carrier path.
    /// </summary>
    [Test]
    public void HonorRts_PeerCloseWhilePaused_ClearsSessionAndAcceptsNextCaller()
    {
        PocketSerialConfig config = ListenerConfig(mode: "raw", honorRts: true);
        config.Cable = "proline-ssc";
        config.RingPulseMs = 10;
        using TcpHarness harness = TcpHarness.Create(config);
        activeContext = harness.Context;
        harness.Card.Acia.WriteCommand(0x0B, sideEffectFree: false);
        harness.Card.Acia.WriteCommand(0x01, sideEffectFree: false);

        using (TcpClient first = Connect(harness.Card))
        {
            PocketSerialLiveCard.WaitUntil(
                () => harness.Card.CardDsrAsserted || harness.Card.RiAsserted,
                harness.Context);
            first.Close();
        }

        PocketSerialLiveCard.WaitUntil(
            () => !((TcpListenerSerialTransport)harness.Card.Transport).HasClient,
            harness.Context);
        harness.AdvancePulse();
        Assert.That(((TcpListenerSerialTransport)harness.Card.Transport).HasClient, Is.False);

        harness.Card.Acia.WriteCommand(0x0B, sideEffectFree: false);
        using TcpClient second = Connect(harness.Card);
        PocketSerialTestHelpers.WriteAll(second.GetStream(), [0x61]);
        Assert.That(
            PocketSerialTestHelpers.ReadGuestBytes(
                harness.Context,
                harness.Card,
                1,
                card => card.RtsAsserted ? (byte)0x0B : (byte)0x01,
                pump: () =>
                {
                    harness.Pump();
                    harness.AdvanceReceive();
                }),
            Is.EqualTo(new byte[] { 0x61 }));
    }

    /// <summary>
    /// Verifies a second client is closed while one session is active.
    /// </summary>
    [Test]
    public void MaxClients_SecondConnection_IsClosed()
    {
        using PocketSerialLiveCard session = StartCard(ListenerConfig(mode: "raw", maxClients: 1));
        PocketSerialCard card = session.Card;
        using TcpClient first = Connect(card);
        using TcpClient second = new();
        second.Connect("127.0.0.1", BoundPort(card));
        PocketSerialTestHelpers.AssertPeerClosed(second);

        PocketSerialTestHelpers.WriteAll(first.GetStream(), [0x61]);
        Assert.That(PocketSerialTestHelpers.ReadGuestBytes(live!, 1, card => card.RtsAsserted ? (byte)0x0B : (byte)0x01), Is.EqualTo(new byte[] { 0x61 }));
    }

    /// <summary>
    /// Verifies a full receive FIFO applies TCP backpressure until the guest drains bytes.
    /// </summary>
    [Test]
    public void ReceiveFifoFull_StopsPeerReadsUntilGuestDrains()
    {
        PocketSerialConfig config = ListenerConfig(mode: "raw");
        config.ReceiveBufferBytes = 4;
        using PocketSerialLiveCard session = StartCard(config);
        PocketSerialCard card = session.Card;
        using TcpClient client = Connect(card);
        PocketSerialTestHelpers.WriteAll(client.GetStream(), [0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08]);
        PocketSerialLiveCard.WaitUntil(() => card.ReceiveFifoFull || card.ReceiveFifoCount >= 4, live!);
        Assert.That(card.ReceiveFifoCount, Is.LessThanOrEqualTo(4));

        byte[] first = PocketSerialTestHelpers.ReadGuestBytes(live!, 4, card => card.RtsAsserted ? (byte)0x0B : (byte)0x01);
        Assert.That(first, Is.EqualTo(new byte[] { 0x01, 0x02, 0x03, 0x04 }));
        Assert.That(PocketSerialTestHelpers.ReadGuestBytes(live!, 4, card => card.RtsAsserted ? (byte)0x0B : (byte)0x01), Is.EqualTo(new byte[] { 0x05, 0x06, 0x07, 0x08 }));
    }

    /// <summary>
    /// Verifies dispose releases the listen port.
    /// </summary>
    [Test]
    public void Dispose_ReleasesListenerAndPort()
    {
        using PocketSerialLiveCard session = StartCard(ListenerConfig(mode: "raw"));
        PocketSerialCard card = session.Card;
        int port = BoundPort(card);
        using (Connect(card))
        {
        }

        card.Dispose();
        using var probe = new TcpClient();
        Assert.Throws<SocketException>(() => probe.Connect("127.0.0.1", port));
    }

    private void AssertStripLfAfterCrDropsLfIncludingSplitReads(PocketSerialConfig config)
    {
        using PocketSerialLiveCard session = StartCard(config);
        PocketSerialCard card = session.Card;
        using TcpClient client = Connect(card);
        AssertSplitLfAfterCrDroppedIncludingReads(card, client.GetStream());
    }

    private void AssertSplitLfAfterCrDroppedIncludingReads(PocketSerialCard card, NetworkStream stream)
    {
        PocketSerialTestHelpers.WriteAll(stream, [0x0D]);
        PocketSerialLiveCard.WaitUntil(() => card.ReceiveFifoCount + PocketSerialTestHelpers.HoldingCount(card) >= 1, live!);
        PocketSerialTestHelpers.WriteAll(stream, [0x0A, 0x42, 0x0A]);
        Assert.That(
            PocketSerialTestHelpers.ReadGuestBytes(live!, 3, card => card.RtsAsserted ? (byte)0x0B : (byte)0x01),
            Is.EqualTo(new byte[] { 0x0D, 0x42, 0x0A }));
    }

    private PocketSerialLiveCard StartCard(PocketSerialConfig config, byte command = 0x0B)
    {
        live = PocketSerialLiveCard.Start(config);
        activeContext = live.Context;
        live.Card.Acia.WriteCommand(command, sideEffectFree: false);
        live.Context.Pump();
        Assert.That(BoundPort(live.Card), Is.GreaterThan(0));
        return live;
    }

    private TcpClient Connect(PocketSerialCard card)
    {
        var client = new TcpClient
        {
            ReceiveTimeout = 5000,
            NoDelay = true,
        };
        if (live is not null)
        {
            PocketSerialLiveCard.WaitUntil(() => TryConnect(client, card), live);
            PocketSerialLiveCard.WaitUntil(() => ((TcpListenerSerialTransport)card.Transport).HasClient, live);
        }
        else
        {
            PocketSerialLiveCard.WaitUntil(() => TryConnect(client, card), activeContext!);
            PocketSerialLiveCard.WaitUntil(() => ((TcpListenerSerialTransport)card.Transport).HasClient, activeContext!);
        }

        return client;
    }

    private int BoundPort(PocketSerialCard card)
        => ((TcpListenerSerialTransport)card.Transport).BoundPort;

    private bool HasIntactEscapedFf(byte[] received)
    {
        for (int i = 0; i < received.Length - 1; i++)
        {
            if (received[i] == TelnetTestClient.TelnetIac
                && received[i + 1] == TelnetTestClient.TelnetIac
                && (i + 2 == received.Length || received[i + 2] != TelnetTestClient.TelnetWont))
            {
                return true;
            }
        }

        return false;
    }

    private bool TryConnect(TcpClient client, PocketSerialCard card)
    {
        try
        {
            client.Connect("127.0.0.1", BoundPort(card));
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    private PocketSerialConfig ListenerConfig(
        string mode,
        bool? stripNullAfterCr = null,
        bool? stripLfAfterCr = null,
        int? maxClients = null,
        bool? dtrHangup = null,
        bool? honorRts = null)
        => new()
        {
            Transport = new PocketSerialConfig.PocketSerialTransportConfig
            {
                Kind = "tcp-listener",
                Bind = "127.0.0.1",
                Port = 0,
                Mode = mode,
                StripNullAfterCr = stripNullAfterCr,
                StripLfAfterCr = stripLfAfterCr,
                MaxClients = maxClients,
                DtrHangup = dtrHangup,
                HonorRts = honorRts,
            },
        };

    private sealed class TcpHarness : IDisposable
    {
        private readonly PocketSerialTestContext context;

        private TcpHarness(PocketSerialCard card, PocketSerialTestContext context)
        {
            Card = card;
            this.context = context;
        }

        public PocketSerialCard Card { get; }

        public IScheduler Scheduler => context.Scheduler;

        public PocketSerialTestContext Context => context;

        public static TcpHarness Create(PocketSerialConfig config)
        {
            var context = new PocketSerialTestContext();
            var card = new PocketSerialCard(config);
            context.Attach(card);
            return new TcpHarness(card, context);
        }

        public void Pump() => context.Pump();

        public void AdvancePulse()
        {
            ulong pulseCycles = (ulong)Math.Max(
                1,
                Math.Round(CpuClockHz * Card.Config.RingPulseMs / 1000.0, MidpointRounding.AwayFromZero));
            Pump();
            context.Advance(pulseCycles);
            Pump();
        }

        public void AdvanceReceive()
            => context.AdvanceReceive(Card);

        public void Dispose() => Card.Dispose();
    }
}