// <copyright file="PocketSerialTelnetBinaryTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Net;
using System.Net.Sockets;
using System.Text;

using BadMango.Emulator.Core.Configuration;

/// <summary>
/// Loopback coverage for PocketSerial telnet <c>TRANSMIT-BINARY</c> on TCP transports.
/// </summary>
[TestFixture]
public sealed class PocketSerialTelnetBinaryTests
{
    private const byte TelnetIac = 255;
    private const byte TelnetWill = 251;
    private const byte TelnetWont = 252;
    private const byte TelnetDo = 253;
    private const byte TelnetDont = 254;
    private static readonly byte[] BinaryOffer =
    [
        TelnetIac, TelnetWill, 0x00,
        TelnetIac, TelnetDo, 0x00,
    ];

    private PocketSerialLiveCard? live;

    /// <summary>
    /// Verifies a telnet listener offers BINARY, accepts the peer ack, and keeps IAC escaping.
    /// </summary>
    [Test]
    public void Listener_OffersBinaryAndKeepsIacEscaping()
    {
        using PocketSerialLiveCard session = StartListener(ListenerConfig(mode: "telnet", stripNullAfterCr: false));
        PocketSerialCard card = session.Card;
        using TcpClient client = ConnectListener(card);
        NetworkStream stream = client.GetStream();

        Assert.That(ReadBytes(stream, 6), Is.EqualTo(BinaryOffer));
        WriteAll(stream, [TelnetIac, TelnetDo, 0x00, TelnetIac, TelnetWill, 0x00, TelnetIac, TelnetIac]);
        Assert.That(ReadGuestBytes(card, 1), Is.EqualTo(new byte[] { TelnetIac }));

        WriteGuestByte(card, TelnetIac);
        Assert.That(ReadBytes(stream, 2), Is.EqualTo(new byte[] { TelnetIac, TelnetIac }));
    }

    /// <summary>
    /// Verifies an omitted listener mode defaults to telnet and offers BINARY.
    /// </summary>
    [Test]
    public void Listener_OmittedMode_DefaultsToTelnetOffer()
    {
        PocketSerialConfig config = ListenerConfig(mode: "telnet");
        config.Transport.Mode = null;
        using PocketSerialLiveCard session = StartListener(config);
        PocketSerialCard card = session.Card;
        using TcpClient client = ConnectListener(card);
        Assert.That(ReadBytes(client.GetStream(), 6), Is.EqualTo(BinaryOffer));
    }

    /// <summary>
    /// Verifies inbound BINARY bypasses CR filters, including a split pair and a pending NVT CR.
    /// </summary>
    [Test]
    public void Listener_InboundBinary_BypassesCrFilters()
    {
        using PocketSerialLiveCard session = StartListener(ListenerConfig(mode: "telnet", stripNullAfterCr: true, stripLfAfterCr: true));
        PocketSerialCard card = session.Card;
        using TcpClient client = ConnectListener(card);
        NetworkStream stream = client.GetStream();
        Assert.That(ReadBytes(stream, 6), Is.EqualTo(BinaryOffer));

        WriteAll(stream, [0x0D]);
        PocketSerialLiveCard.WaitUntil(() => card.ReceiveFifoCount + HoldingCount(card) >= 1, live!);
        WriteAll(stream, [TelnetIac, TelnetWill, 0x00, 0x00, 0x0D]);
        PocketSerialLiveCard.WaitUntil(() => card.ReceiveFifoCount + HoldingCount(card) >= 2, live!);
        WriteAll(stream, [0x0A, 0x0D, 0x00]);
        Assert.That(ReadGuestBytes(card, 6), Is.EqualTo(new byte[] { 0x0D, 0x00, 0x0D, 0x0A, 0x0D, 0x00 }));
        Assert.That(stream.DataAvailable, Is.False);
    }

    /// <summary>
    /// Verifies negotiating inbound BINARY off restores the configured CR filters.
    /// </summary>
    [Test]
    public void Listener_InboundBinaryOff_RestoresCrFilters()
    {
        using PocketSerialLiveCard session = StartListener(ListenerConfig(mode: "telnet", stripNullAfterCr: true));
        PocketSerialCard card = session.Card;
        using TcpClient client = ConnectListener(card);
        NetworkStream stream = client.GetStream();
        Assert.That(ReadBytes(stream, 6), Is.EqualTo(BinaryOffer));
        WriteAll(stream, [TelnetIac, TelnetWill, 0x00, 0x0D, 0x00]);
        Assert.That(ReadGuestBytes(card, 2), Is.EqualTo(new byte[] { 0x0D, 0x00 }));
        Assert.That(stream.DataAvailable, Is.False);

        WriteAll(stream, [TelnetIac, TelnetWont, 0x00, 0x0D, 0x00, 0x41]);
        Assert.That(ReadBytes(stream, 3), Is.EqualTo(new byte[] { TelnetIac, TelnetDont, 0x00 }));
        Assert.That(ReadGuestBytes(card, 2), Is.EqualTo(new byte[] { 0x0D, 0x41 }));
    }

    /// <summary>
    /// Verifies a refused BINARY offer leaves NVT CR filtering in place.
    /// </summary>
    [Test]
    public void Listener_RefusedBinary_KeepsNvtFilters()
    {
        using PocketSerialLiveCard session = StartListener(ListenerConfig(mode: "telnet", stripNullAfterCr: true));
        PocketSerialCard card = session.Card;
        using TcpClient client = ConnectListener(card);
        NetworkStream stream = client.GetStream();
        Assert.That(ReadBytes(stream, 6), Is.EqualTo(BinaryOffer));
        WriteAll(stream, [TelnetIac, TelnetDont, 0x00, TelnetIac, TelnetWont, 0x00, 0x0D, 0x00, 0x41]);
        Assert.That(ReadGuestBytes(card, 2), Is.EqualTo(new byte[] { 0x0D, 0x41 }));
        Assert.That(stream.DataAvailable, Is.False);
    }

    /// <summary>
    /// Verifies a new listener connection starts in NVT mode with CR filters active.
    /// </summary>
    [Test]
    public void Listener_NewConnection_StartsInNvtMode()
    {
        using PocketSerialLiveCard session = StartListener(ListenerConfig(mode: "telnet", stripNullAfterCr: true));
        PocketSerialCard card = session.Card;
        using (TcpClient first = ConnectListener(card))
        {
            NetworkStream stream = first.GetStream();
            Assert.That(ReadBytes(stream, 6), Is.EqualTo(BinaryOffer));
            WriteAll(stream, [TelnetIac, TelnetWill, 0x00, 0x0D, 0x00]);
            Assert.That(ReadGuestBytes(card, 2), Is.EqualTo(new byte[] { 0x0D, 0x00 }));
        }

        PocketSerialLiveCard.WaitUntil(() => !((TcpListenerSerialTransport)card.Transport).HasClient, live!);
        using TcpClient second = ConnectListener(card);
        NetworkStream next = second.GetStream();
        Assert.That(ReadBytes(next, 6), Is.EqualTo(BinaryOffer));
        WriteAll(next, [0x0D, 0x00, 0x42]);
        Assert.That(ReadGuestBytes(card, 2), Is.EqualTo(new byte[] { 0x0D, 0x42 }));
    }

    /// <summary>
    /// Verifies the listener closes a session whose negotiation replies would exceed 4096 bytes.
    /// </summary>
    [Test]
    public void Listener_ReplyQueueOverflow_ClosesConnection()
    {
        using PocketSerialLiveCard session = StartListener(ListenerConfig(mode: "telnet", stripNullAfterCr: false));
        PocketSerialCard card = session.Card;
        using TcpClient client = ConnectListener(card, receiveBufferSize: 1024);
        NetworkStream stream = client.GetStream();

        byte[] flood = new byte[3000];
        for (int i = 0; i < flood.Length; i += 3)
        {
            flood[i] = TelnetIac;
            flood[i + 1] = TelnetDo;
            flood[i + 2] = 0x01;
        }

        DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (((TcpListenerSerialTransport)card.Transport).HasClient && DateTime.UtcNow < deadline)
        {
            try
            {
                WriteAll(stream, flood);
            }
            catch (IOException)
            {
                break;
            }
        }

        PocketSerialLiveCard.WaitUntil(() => !((TcpListenerSerialTransport)card.Transport).HasClient, live!);
        DrainUntilClosed(client);
    }

    /// <summary>
    /// Verifies a refused offer can still accept a later peer WILL BINARY with a DO reply.
    /// </summary>
    [Test]
    public void Listener_PeerWillAfterRefusal_RepliesDo()
    {
        using PocketSerialLiveCard session = StartListener(ListenerConfig(mode: "telnet", stripNullAfterCr: true));
        PocketSerialCard card = session.Card;
        using TcpClient client = ConnectListener(card);
        NetworkStream stream = client.GetStream();
        Assert.That(ReadBytes(stream, 6), Is.EqualTo(BinaryOffer));
        WriteAll(stream, [TelnetIac, TelnetWont, 0x00, TelnetIac, TelnetWill, 0x00, 0x0D, 0x00]);
        Assert.That(ReadBytes(stream, 3), Is.EqualTo(new byte[] { TelnetIac, TelnetDo, 0x00 }));
        Assert.That(ReadGuestBytes(card, 2), Is.EqualTo(new byte[] { 0x0D, 0x00 }));
    }

    /// <summary>
    /// Verifies raw listener mode does not offer BINARY.
    /// </summary>
    [Test]
    public void Listener_RawMode_DoesNotOfferBinary()
    {
        using PocketSerialLiveCard session = StartListener(ListenerConfig(mode: "raw"));
        PocketSerialCard card = session.Card;
        using TcpClient client = ConnectListener(card);
        NetworkStream stream = client.GetStream();
        WriteAll(stream, [0x41]);
        Assert.That(ReadGuestBytes(card, 1), Is.EqualTo(new byte[] { 0x41 }));
        Assert.That(stream.DataAvailable, Is.False);
    }

    /// <summary>
    /// Verifies a telnet client offers BINARY and bypasses CR filters after inbound WILL.
    /// </summary>
    [Test]
    public void Client_OffersBinaryAndBypassesCrFilters()
    {
        using var server = StartServer(out int port);
        using PocketSerialLiveCard session = StartClient(ClientConfig(port, "telnet", stripNullAfterCr: true));
        PocketSerialCard card = session.Card;
        using TcpClient peer = Accept(server);
        NetworkStream stream = peer.GetStream();
        Assert.That(ReadBytes(stream, 6), Is.EqualTo(BinaryOffer));

        WriteAll(stream, [TelnetIac, TelnetDo, 0x00, TelnetIac, TelnetWill, 0x00, 0x0D, 0x00, TelnetIac, TelnetIac]);
        Assert.That(ReadGuestBytes(card, 3), Is.EqualTo(new byte[] { 0x0D, 0x00, TelnetIac }));
        WriteGuestByte(card, TelnetIac);
        Assert.That(ReadBytes(stream, 2), Is.EqualTo(new byte[] { TelnetIac, TelnetIac }));
    }

    /// <summary>
    /// Verifies Hayes telnet mode offers BINARY only after CONNECT, never during RING.
    /// </summary>
    [Test]
    public void Hayes_OffersBinaryOnlyAfterConnect()
    {
        using PocketSerialLiveCard session = StartHayes(HayesConfig(mode: "telnet"));
        PocketSerialCard card = session.Card;
        DisableEcho(card);
        using var caller = new TcpClient { NoDelay = true, ReceiveTimeout = 5000 };
        caller.Connect("127.0.0.1", BoundHayesPort(card));
        NetworkStream stream = caller.GetStream();
        Assert.That(ReadGuestText(card, "RING"), Does.Contain("RING"));
        PocketSerialLiveCard.WaitForProcessedInput(session, sockets: stream.Socket);
        Assert.That(stream.DataAvailable, Is.False);

        SendAt(card, "ATA");
        Assert.That(ReadGuestText(card, "CONNECT"), Does.Contain("CONNECT"));
        Assert.That(ReadBytes(stream, 6), Is.EqualTo(BinaryOffer));

        WriteAll(stream, [TelnetIac, TelnetWill, 0x00, 0x0D, 0x00]);
        Assert.That(ReadGuestBytes(card, 2), Is.EqualTo(new byte[] { 0x0D, 0x00 }));
        Assert.That(stream.DataAvailable, Is.False);

        caller.Close();
        Assert.That(ReadGuestText(card, "NO CARRIER"), Does.Contain("NO CARRIER"));

        using var next = new TcpClient { NoDelay = true, ReceiveTimeout = 5000 };
        next.Connect("127.0.0.1", BoundHayesPort(card));
        Assert.That(ReadGuestText(card, "RING"), Does.Contain("RING"));
        PocketSerialLiveCard.WaitForProcessedInput(session, sockets: next.GetStream().Socket);
        Assert.That(next.GetStream().DataAvailable, Is.False);
        SendAt(card, "ATA");
        Assert.That(ReadGuestText(card, "CONNECT"), Does.Contain("CONNECT"));
        Assert.That(ReadBytes(next.GetStream(), 6), Is.EqualTo(BinaryOffer));
        WriteAll(next.GetStream(), [0x0D, 0x00, 0x43]);
        Assert.That(ReadGuestBytes(card, 2), Is.EqualTo(new byte[] { 0x0D, 0x43 }));
    }

    /// <summary>
    /// Verifies Hayes outbound dial offers BINARY after CONNECT.
    /// </summary>
    [Test]
    public void Hayes_Dial_OffersBinaryAfterConnect()
    {
        using var server = StartServer(out int port);
        using PocketSerialLiveCard session = StartHayes(HayesConfig(mode: "telnet"));
        PocketSerialCard card = session.Card;
        DisableEcho(card);
        SendAt(card, $"ATDT127.0.0.1:{port}");
        using TcpClient peer = Accept(server);
        Assert.That(ReadGuestText(card, "CONNECT"), Does.Contain("CONNECT"));
        Assert.That(ReadBytes(peer.GetStream(), 6), Is.EqualTo(BinaryOffer));
    }

    private PocketSerialLiveCard StartListener(PocketSerialConfig config)
    {
        live = PocketSerialLiveCard.Start(config);
        live.Card.Acia.WriteCommand(0x0B, sideEffectFree: false);
        live.Context.Pump();
        Assert.That(((TcpListenerSerialTransport)live.Card.Transport).BoundPort, Is.GreaterThan(0));
        return live;
    }

    private PocketSerialLiveCard StartClient(PocketSerialConfig config)
    {
        live = PocketSerialLiveCard.Start(config);
        live.Card.Acia.WriteCommand(0x0B, sideEffectFree: false);
        live.Context.Pump();
        return live;
    }

    private PocketSerialLiveCard StartHayes(PocketSerialConfig config)
    {
        live = PocketSerialLiveCard.Start(config);
        live.Card.Acia.WriteCommand(0x0B, sideEffectFree: false);
        live.Context.Pump();
        Assert.That(BoundHayesPort(live.Card), Is.GreaterThan(0));
        return live;
    }

    private TcpClient ConnectListener(PocketSerialCard card, int? receiveBufferSize = null)
    {
        var client = new TcpClient
        {
            ReceiveTimeout = 5000,
            NoDelay = true,
        };
        if (receiveBufferSize is int size)
        {
            client.ReceiveBufferSize = size;
        }

        int port = ((TcpListenerSerialTransport)card.Transport).BoundPort;
        PocketSerialLiveCard.WaitUntil(
            () =>
            {
                try
                {
                    client.Connect("127.0.0.1", port);
                    return true;
                }
                catch (SocketException)
                {
                    return false;
                }
            },
            live!);
        PocketSerialLiveCard.WaitUntil(() => ((TcpListenerSerialTransport)card.Transport).HasClient, live!);
        return client;
    }

    private TcpListener StartServer(out int port)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        port = ((IPEndPoint)listener.LocalEndpoint).Port;
        return listener;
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

    private int BoundHayesPort(PocketSerialCard card)
        => ((HayesSerialTransport)card.Transport).BoundListenPort;

    private void DisableEcho(PocketSerialCard card)
    {
        SendAt(card, "ATE0");
        ReadGuestText(card, "OK");
    }

    private void SendAt(PocketSerialCard card, string command)
    {
        foreach (char ch in command)
        {
            WriteGuestByte(card, (byte)ch);
        }

        WriteGuestByte(card, 0x0D);
    }

    private string ReadGuestText(PocketSerialCard card, string token)
    {
        var builder = new StringBuilder();
        PocketSerialLiveCard.WaitUntil(
            () =>
            {
                while ((card.Acia.PeekStatus() & Acia6551.StatusRdrf) != 0)
                {
                    builder.Append((char)card.Acia.ReadData(sideEffectFree: false));
                    card.Acia.WriteCommand(0x0B, sideEffectFree: false);
                    live?.Context.PumpLive(card);
                }

                return builder.ToString().Contains(token, StringComparison.Ordinal);
            },
            live!);
        return builder.ToString();
    }

    private void WriteAll(NetworkStream stream, byte[] bytes)
    {
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush();
    }

    private byte[] ReadBytes(NetworkStream stream, int count)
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

    private void DrainUntilClosed(TcpClient client)
    {
        client.ReceiveTimeout = 2000;
        NetworkStream stream = client.GetStream();
        byte[] buffer = new byte[1024];
        try
        {
            while (stream.Read(buffer, 0, buffer.Length) > 0)
            {
                // Drain leftover negotiation replies until the closed peer returns EOF.
            }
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

    private PocketSerialConfig ListenerConfig(
        string mode,
        bool? stripNullAfterCr = null,
        bool? stripLfAfterCr = null)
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
            },
        };

    private PocketSerialConfig ClientConfig(int port, string mode, bool? stripNullAfterCr = null)
        => new()
        {
            Transport = new PocketSerialConfig.PocketSerialTransportConfig
            {
                Kind = "tcp-client",
                Host = "127.0.0.1",
                Port = port,
                Mode = mode,
                StripNullAfterCr = stripNullAfterCr,
            },
        };

    private PocketSerialConfig HayesConfig(string mode)
        => new()
        {
            Transport = new PocketSerialConfig.PocketSerialTransportConfig
            {
                Kind = "hayes",
                Bind = "127.0.0.1",
                ListenPort = 0,
                Mode = mode,
                StripNullAfterCr = true,
            },
        };
}