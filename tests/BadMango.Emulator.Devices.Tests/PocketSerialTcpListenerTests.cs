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
    private const byte TelnetIac = 255;
    private const byte TelnetWill = 251;
    private const byte TelnetWont = 252;
    private const byte TelnetDo = 253;
    private const byte TelnetDont = 254;
    private const byte TelnetSb = 250;
    private const byte TelnetSe = 240;
    private static readonly byte[] BinaryOffer =
    [
        TelnetIac, TelnetWill, 0x00,
        TelnetIac, TelnetDo, 0x00,
    ];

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

        WriteAll(stream, [0x41, 0xFF, 0x0D, 0x00]);
        Assert.That(ReadGuestBytes(card, 4), Is.EqualTo(new byte[] { 0x41, 0xFF, 0x0D, 0x00 }));

        WriteGuestByte(card, 0x42);
        Assert.That(ReadClientBytes(stream, 1), Is.EqualTo(new byte[] { 0x42 }));
        WriteGuestByte(card, 0xFF);
        Assert.That(ReadClientBytes(stream, 1), Is.EqualTo(new byte[] { 0xFF }));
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

        Assert.That(ReadClientBytes(stream, 6), Is.EqualTo(BinaryOffer));
        WriteAll(
            stream,
            [
                TelnetIac, TelnetDo, 0x01,
                TelnetIac, TelnetWill, 0x03,
                TelnetIac, TelnetDont, 0x00,
                TelnetIac, TelnetWont, 0x01,
                TelnetIac, TelnetSb, 0x18, 0x01, TelnetIac, TelnetSe,
                TelnetIac, 244,
                0x48, TelnetIac, TelnetIac, 0x49,
            ]);

        Assert.That(ReadClientBytes(stream, 6), Is.EqualTo(new byte[]
        {
            TelnetIac, TelnetWont, 0x01,
            TelnetIac, TelnetDont, 0x03,
        }));
        Assert.That(ReadGuestBytes(card, 3), Is.EqualTo(new byte[] { 0x48, 0xFF, 0x49 }));

        WriteGuestByte(card, 0xFF);
        Assert.That(ReadClientBytes(stream, 2), Is.EqualTo(new byte[] { TelnetIac, TelnetIac }));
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
        Assert.That(ReadClientBytes(stream, 6), Is.EqualTo(BinaryOffer));

        for (int i = 0; i < 511; i++)
        {
            WriteGuestByte(card, 0x41);
        }

        WriteAll(stream, [TelnetIac, TelnetDo, 0x01]);
        WriteGuestByte(card, 0xFF);

        byte[] received = ReadClientBytes(stream, 511 + 2 + 3);
        Assert.Multiple(() =>
        {
            Assert.That(received.Count(value => value == 0x41), Is.EqualTo(511));
            Assert.That(HasIntactEscapedFf(received), Is.True, "Escaped guest $FF must remain IAC IAC.");
            Assert.That(ContainsReply(received), Is.True);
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

        WriteAll(stream, [0x0D]);
        PocketSerialLiveCard.WaitUntil(() => card.ReceiveFifoCount + HoldingCount(card) >= 1, live!);
        WriteAll(stream, [0x00, 0x41, 0x00]);
        Assert.That(ReadGuestBytes(card, 3), Is.EqualTo(new byte[] { 0x0D, 0x41, 0x00 }));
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
        WriteAll(client.GetStream(), [0x0D, 0x00]);
        Assert.That(ReadGuestBytes(card, 2), Is.EqualTo(new byte[] { 0x0D, 0x00 }));
    }

    /// <summary>
    /// Verifies <c>stripLfAfterCr</c> drops LF after CR, including a split read.
    /// </summary>
    [Test]
    public void StripLfAfterCr_DropsLfIncludingSplitReads()
    {
        using PocketSerialLiveCard session = StartCard(ListenerConfig(mode: "raw", stripLfAfterCr: true));
        PocketSerialCard card = session.Card;
        using TcpClient client = Connect(card);
        NetworkStream stream = client.GetStream();

        WriteAll(stream, [0x0D]);
        PocketSerialLiveCard.WaitUntil(() => card.ReceiveFifoCount + HoldingCount(card) >= 1, live!);
        WriteAll(stream, [0x0A, 0x42, 0x0A]);
        Assert.That(ReadGuestBytes(card, 3), Is.EqualTo(new byte[] { 0x0D, 0x42, 0x0A }));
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
        AssertPeerClosed(client);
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
            WriteAll(first.GetStream(), [0x31]);
            Assert.That(ReadGuestBytes(card, 1), Is.EqualTo(new byte[] { 0x31 }));
        }

        PocketSerialLiveCard.WaitUntil(() => !((TcpListenerSerialTransport)card.Transport).HasClient, live!);

        using TcpClient second = Connect(card);
        WriteAll(second.GetStream(), [0x32]);
        Assert.That(ReadGuestBytes(card, 1), Is.EqualTo(new byte[] { 0x32 }));
        WriteGuestByte(card, 0x33);
        Assert.That(ReadClientBytes(second.GetStream(), 1), Is.EqualTo(new byte[] { 0x33 }));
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
        WriteAll(client.GetStream(), [0x55, 0x56]);
        PocketSerialLiveCard.WaitForProcessedInput(session);

        Assert.Multiple(() =>
        {
            Assert.That(card.Acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(0));
            Assert.That(card.ReceiveFifoCount, Is.EqualTo(0));
            Assert.That(card.ModemCtsAsserted, Is.True);
            Assert.That(card.CtsAsserted, Is.True);
        });

        card.Acia.WriteCommand(0x0B, sideEffectFree: false);
        Assert.That(ReadGuestBytes(card, 2), Is.EqualTo(new byte[] { 0x55, 0x56 }));
        Assert.That(card.ModemCtsAsserted, Is.True);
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
        WriteAll(second.GetStream(), [0x61]);
        Assert.That(
            ReadGuestBytes(harness.Card, 1, pump: () =>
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
        AssertPeerClosed(second);

        WriteAll(first.GetStream(), [0x61]);
        Assert.That(ReadGuestBytes(card, 1), Is.EqualTo(new byte[] { 0x61 }));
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
        WriteAll(client.GetStream(), [0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08]);
        PocketSerialLiveCard.WaitUntil(() => card.ReceiveFifoFull || card.ReceiveFifoCount >= 4, live!);
        Assert.That(card.ReceiveFifoCount, Is.LessThanOrEqualTo(4));

        byte[] first = ReadGuestBytes(card, 4);
        Assert.That(first, Is.EqualTo(new byte[] { 0x01, 0x02, 0x03, 0x04 }));
        Assert.That(ReadGuestBytes(card, 4), Is.EqualTo(new byte[] { 0x05, 0x06, 0x07, 0x08 }));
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

    private PocketSerialLiveCard StartCard(PocketSerialConfig config)
    {
        live = PocketSerialLiveCard.Start(config);
        activeContext = live.Context;
        live.Card.Acia.WriteCommand(0x0B, sideEffectFree: false);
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

    private void WriteAll(NetworkStream stream, byte[] bytes)
    {
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush();
    }

    private byte[] ReadClientBytes(NetworkStream stream, int count)
    {
        byte[] buffer = new byte[count];
        int offset = 0;
        if (live is not null)
        {
            PocketSerialLiveCard.WaitUntil(
                () =>
                {
                    if (stream.DataAvailable)
                    {
                        offset += stream.Read(buffer, offset, count - offset);
                    }

                    return offset >= count;
                },
                live,
                sockets: stream.Socket);
        }
        else
        {
            PocketSerialLiveCard.WaitUntil(
                () =>
                {
                    if (stream.DataAvailable)
                    {
                        offset += stream.Read(buffer, offset, count - offset);
                    }

                    return offset >= count;
                },
                activeContext!,
                sockets: stream.Socket);
        }

        return buffer;
    }

    private byte[] ReadGuestBytes(PocketSerialCard card, int count, Action? pump = null)
    {
        byte[] buffer = new byte[count];
        for (int i = 0; i < count; i++)
        {
            if (live is not null)
            {
                PocketSerialLiveCard.WaitUntil(
                    () =>
                    {
                        pump?.Invoke();
                        return (card.Acia.PeekStatus() & Acia6551.StatusRdrf) != 0;
                    },
                    live);
            }
            else
            {
                PocketSerialLiveCard.WaitUntil(
                    () =>
                    {
                        pump?.Invoke();
                        return (card.Acia.PeekStatus() & Acia6551.StatusRdrf) != 0;
                    },
                    activeContext!);
            }

            buffer[i] = card.Acia.ReadData(sideEffectFree: false);

            // Direct ACIA reads skip the card bus handler that starts the next receive frame.
            card.Acia.WriteCommand(card.RtsAsserted ? (byte)0x0B : (byte)0x01, sideEffectFree: false);
            pump?.Invoke();
        }

        return buffer;
    }

    private void WriteGuestByte(PocketSerialCard card, byte value)
    {
        if (live is not null)
        {
            PocketSerialLiveCard.WaitUntil(() => (card.Acia.PeekStatus() & Acia6551.StatusTdre) != 0, live);
        }
        else
        {
            PocketSerialLiveCard.WaitUntil(() => (card.Acia.PeekStatus() & Acia6551.StatusTdre) != 0, activeContext!);
        }

        card.Acia.WriteData(value, sideEffectFree: false);
        activeContext?.Pump();
        activeContext?.AdvanceTransmit(card);
        activeContext?.Pump();
        if (live is not null)
        {
            PocketSerialLiveCard.WaitUntil(() => (card.Acia.PeekStatus() & Acia6551.StatusTdre) != 0, live);
        }
        else
        {
            PocketSerialLiveCard.WaitUntil(() => (card.Acia.PeekStatus() & Acia6551.StatusTdre) != 0, activeContext!);
        }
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
        catch (IOException ex) when (IsConnectionClosed(ex))
        {
            Assert.That(IsConnectionClosed(ex), Is.True);
        }
    }

    private bool HasIntactEscapedFf(byte[] received)
    {
        for (int i = 0; i < received.Length - 1; i++)
        {
            if (received[i] == TelnetIac
                && received[i + 1] == TelnetIac
                && (i + 2 == received.Length || received[i + 2] != TelnetWont))
            {
                return true;
            }
        }

        return false;
    }

    private bool ContainsReply(byte[] received)
    {
        for (int i = 0; i < received.Length - 2; i++)
        {
            if (received[i] == TelnetIac && received[i + 1] == TelnetWont && received[i + 2] == 0x01)
            {
                return true;
            }
        }

        return false;
    }

    private bool IsConnectionClosed(IOException exception)
    {
        if (exception.InnerException is not SocketException socket)
        {
            return false;
        }

        return socket.SocketErrorCode is SocketError.ConnectionReset
            or SocketError.ConnectionAborted
            or SocketError.Shutdown
            or SocketError.Disconnecting
            or SocketError.OperationAborted
            or SocketError.NetworkReset;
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