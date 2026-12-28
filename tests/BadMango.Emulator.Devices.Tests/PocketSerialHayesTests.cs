// <copyright file="PocketSerialHayesTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Net;
using System.Net.Sockets;
using System.Text;

using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Synthetic tests for the PocketSerial <c>hayes</c> virtual modem.
/// </summary>
[TestFixture]
public sealed class PocketSerialHayesTests
{
    private const double CpuClockHz = 1_020_484;
    private const byte TelnetIac = 255;
    private const byte TelnetDo = 253;
    private const byte TelnetWont = 252;

    /// <summary>
    /// Verifies the built-in factory creates a <c>hayes</c> transport.
    /// </summary>
    [Test]
    public void Factory_CreatesHayesTransport()
    {
        PocketSerialConfig config = HayesConfig();
        using ISerialTransport transport = SerialTransportFactory.BuiltIn.Create(config);
        Assert.Multiple(() =>
        {
            Assert.That(SerialTransportFactory.BuiltIn.CanCreate("hayes"), Is.True);
            Assert.That(transport.Kind, Is.EqualTo("hayes"));
            Assert.That(transport, Is.InstanceOf<HayesSerialTransport>());
        });
    }

    /// <summary>
    /// Verifies unspecified cable and line policy follow the Hayes defaults.
    /// </summary>
    [Test]
    public void Defaults_UnspecifiedCableAndPolicy_UseProlineSscAndFollowSession()
    {
        using var card = new PocketSerialCard(HayesConfig());
        Assert.Multiple(() =>
        {
            Assert.That(card.Transport.Kind, Is.EqualTo("hayes"));
            Assert.That(card.Cable, Is.EqualTo("proline-ssc"));
            Assert.That(card.ResolvedLinePolicy, Is.EqualTo("follow-session"));
            Assert.That(card.ModemDcdAsserted, Is.False);
            Assert.That(card.ModemCtsAsserted, Is.True);
        });
    }

    /// <summary>
    /// Verifies <c>AT</c> returns <c>OK</c> to the guest on <c>proline-ssc</c> with no TCP session.
    /// </summary>
    [Test]
    public void ProlineSsc_At_ReturnsOkBeforeAnyTcpSession()
    {
        using PocketSerialCard card = StartCard(HayesConfig(cable: "proline-ssc"));
        SendAt(card, "AT");
        Assert.That(ReadGuestText(card, "OK"), Does.Contain("OK"));
        Assert.That(card.ModemDcdAsserted, Is.False);
        Assert.That(card.ModemCtsAsserted, Is.True);
    }

    /// <summary>
    /// Verifies <c>straight-modem</c> does not deliver command-mode bytes while modem DCD is down.
    /// </summary>
    [Test]
    public void StraightModem_At_DoesNotReachGuestWhileDcdDeasserted()
    {
        using PocketSerialCard card = StartCard(HayesConfig(cable: "straight-modem"));
        SendAt(card, "ATE0");
        Thread.Sleep(150);
        Assert.That(card.Acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(0));
        Assert.That(card.ReceiveFifoCount, Is.GreaterThan(0));
        Assert.That(card.ModemDcdAsserted, Is.False);
    }

    /// <summary>
    /// Verifies echo, verbal/numeric, and quiet settings are honored.
    /// </summary>
    [Test]
    public void AteAtvAtq_HonorEchoVerbalAndQuiet()
    {
        using PocketSerialCard card = StartCard(HayesConfig());
        SendAt(card, "ATE0");
        Assert.That(ReadGuestText(card, "OK"), Does.Contain("OK"));

        SendAt(card, "AT");
        string quietEcho = ReadAvailableGuestText(card);
        Assert.That(quietEcho, Does.Not.Contain("AT"));
        Assert.That(quietEcho, Does.Contain("OK"));

        SendAt(card, "ATV0");
        Assert.That(ReadGuestText(card, "0"), Does.Contain("0"));

        SendAt(card, "ATQ1");
        SendAt(card, "AT");
        Thread.Sleep(100);
        Assert.That(card.Acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(0));

        SendAt(card, "ATQ0");
        SendAt(card, "ATV1");
        SendAt(card, "ATE1");
        SendAt(card, "AT");
        Assert.That(ReadGuestText(card, "OK"), Does.Contain("OK"));
    }

    /// <summary>
    /// Verifies <c>ATZ</c> restores echo, verbal, quiet, and S0 defaults.
    /// </summary>
    [Test]
    public void Atz_ResetsModemState()
    {
        using PocketSerialCard card = StartCard(HayesConfig());
        SendAt(card, "ATE0");
        ReadGuestText(card, "OK");
        SendAt(card, "ATV0");
        ReadGuestText(card, "0");
        SendAt(card, "ATZ");
        Assert.That(ReadGuestText(card, "OK"), Does.Contain("OK"));

        SendAt(card, "AT");
        string echoed = ReadGuestText(card, "OK");
        Assert.That(echoed, Does.Contain("AT"));
        Assert.That(echoed, Does.Contain("OK"));
    }

    /// <summary>
    /// Verifies <c>ATD</c> with <c>host:port</c> connects and enters data mode.
    /// </summary>
    [Test]
    public void AtdHostPort_ConnectsAndExchangesData()
    {
        using var server = StartServer(out int port);
        using PocketSerialCard card = StartCard(HayesConfig(mode: "raw"));
        DisableEcho(card);
        SendAt(card, $"ATDT127.0.0.1:{port}");
        using TcpClient peer = Accept(server);
        Assert.That(ReadGuestText(card, "CONNECT"), Does.Contain("CONNECT"));
        WaitUntil(() => card.ModemDcdAsserted);

        WriteAll(peer.GetStream(), [0x41]);
        Assert.That(ReadGuestBytes(card, 1), Is.EqualTo(new byte[] { 0x41 }));
        WriteGuestByte(card, 0x42);
        Assert.That(ReadPeerBytes(peer.GetStream(), 1), Is.EqualTo(new byte[] { 0x42 }));
    }

    /// <summary>
    /// Verifies a named <c>dialTargets</c> entry opens the mapped host and port.
    /// </summary>
    [Test]
    public void DialTargets_NamedTarget_Connects()
    {
        using var server = StartServer(out int port);
        PocketSerialConfig config = HayesConfig(mode: "raw");
        config.Transport.DialTargets = new Dictionary<string, string> { ["lab"] = $"127.0.0.1:{port}" };
        using PocketSerialCard card = StartCard(config);
        DisableEcho(card);
        SendAt(card, "ATDTlab");
        using TcpClient peer = Accept(server);
        Assert.That(ReadGuestText(card, "CONNECT"), Does.Contain("CONNECT"));
        Assert.That(peer.Connected, Is.True);
    }

    /// <summary>
    /// Verifies inbound RING, ATA, CONNECT, and NO CARRIER on disconnect.
    /// </summary>
    [Test]
    public void InboundCall_RingAtaConnectAndNoCarrier()
    {
        using PocketSerialCard card = StartCard(HayesConfig(mode: "raw"));
        DisableEcho(card);
        using var caller = new TcpClient { NoDelay = true, ReceiveTimeout = 5000 };
        caller.Connect("127.0.0.1", BoundPort(card));
        Assert.That(ReadGuestText(card, "RING"), Does.Contain("RING"));
        Assert.That(card.RiAsserted, Is.True);
        Assert.That(card.ModemDcdAsserted, Is.False);

        SendAt(card, "ATA");
        Assert.That(ReadGuestText(card, "CONNECT"), Does.Contain("CONNECT"));
        WaitUntil(() => card.ModemDcdAsserted);

        WriteAll(caller.GetStream(), [0x51]);
        Assert.That(ReadGuestBytes(card, 1), Is.EqualTo(new byte[] { 0x51 }));

        caller.Close();
        Assert.That(ReadGuestText(card, "NO CARRIER"), Does.Contain("NO CARRIER"));
        WaitUntil(() => !card.ModemDcdAsserted);
        Assert.That(card.ModemCtsAsserted, Is.True);
    }

    /// <summary>
    /// Verifies <c>ATS0=1</c> auto-answers after one ring and <c>S0=0</c> disables auto-answer.
    /// </summary>
    [Test]
    public void Ats0_AutoAnswerAfterNRings_AndZeroDisables()
    {
        using PocketSerialCard card = StartCard(HayesConfig(mode: "raw"));
        DisableEcho(card);
        SendAt(card, "ATS0=1");
        Assert.That(ReadGuestText(card, "OK"), Does.Contain("OK"));

        using (var caller = new TcpClient { NoDelay = true, ReceiveTimeout = 5000 })
        {
            caller.Connect("127.0.0.1", BoundPort(card));
            Assert.That(ReadGuestText(card, "CONNECT"), Does.Contain("CONNECT"));
            WaitUntil(() => card.ModemDcdAsserted);
        }

        Assert.That(ReadGuestText(card, "NO CARRIER"), Does.Contain("NO CARRIER"));

        SendAt(card, "ATS0=0");
        Assert.That(ReadGuestText(card, "OK"), Does.Contain("OK"));
        using var second = new TcpClient { NoDelay = true, ReceiveTimeout = 5000 };
        second.Connect("127.0.0.1", BoundPort(card));
        Assert.That(ReadGuestText(card, "RING"), Does.Contain("RING"));
        Thread.Sleep(100);
        Assert.That(((HayesSerialTransport)card.Transport).IsOnline, Is.False);
        SendAt(card, "ATH");
        Assert.That(ReadGuestText(card, "OK"), Does.Contain("OK"));
    }

    /// <summary>
    /// Verifies RING repeats on a 2-second emulated cadence.
    /// </summary>
    [Test]
    public void Ring_RepeatsOnTwoSecondEmulatedCadence()
    {
        using PocketSerialCard card = StartCard(HayesConfig(mode: "raw"));
        DisableEcho(card);
        using var caller = new TcpClient { NoDelay = true, ReceiveTimeout = 5000 };
        caller.Connect("127.0.0.1", BoundPort(card));
        Assert.That(ReadGuestText(card, "RING"), Does.Contain("RING"));
        Assert.That(ReadGuestText(card, "RING"), Does.Contain("RING"));
    }

    /// <summary>
    /// Verifies guest DTR drop hangs up when <c>dtrHangup</c> is true.
    /// </summary>
    [Test]
    public void DtrHangup_GuestDtrDrop_HangsUpAndReportsNoCarrier()
    {
        using var server = StartServer(out int port);
        using PocketSerialCard card = StartCard(HayesConfig(mode: "raw", dtrHangup: true));
        DisableEcho(card);
        SendAt(card, $"ATDT127.0.0.1:{port}");
        using TcpClient peer = Accept(server);
        Assert.That(ReadGuestText(card, "CONNECT"), Does.Contain("CONNECT"));

        card.Acia.WriteCommand(0x0A, sideEffectFree: false);
        card.Acia.WriteCommand(0x0B, sideEffectFree: false);
        Assert.That(ReadGuestText(card, "NO CARRIER"), Does.Contain("NO CARRIER"));
        AssertPeerClosed(peer);
        Assert.That(card.ModemDcdAsserted, Is.False);
        Assert.That(card.ModemCtsAsserted, Is.True);
    }

    /// <summary>
    /// Verifies telnet mode applies §10 handling on the data connection.
    /// </summary>
    [Test]
    public void TelnetMode_OnDataConnection_StripsIacAndEscapesGuestFf()
    {
        using var server = StartServer(out int port);
        using PocketSerialCard card = StartCard(HayesConfig(mode: "telnet"));
        DisableEcho(card);
        SendAt(card, $"ATDT127.0.0.1:{port}");
        using TcpClient peer = Accept(server);
        Assert.That(ReadGuestText(card, "CONNECT"), Does.Contain("CONNECT"));
        NetworkStream stream = peer.GetStream();

        WriteAll(stream, [TelnetIac, TelnetDo, 0x01, 0x48]);
        Assert.That(ReadPeerBytes(stream, 3), Is.EqualTo(new byte[] { TelnetIac, TelnetWont, 0x01 }));
        Assert.That(ReadGuestBytes(card, 1), Is.EqualTo(new byte[] { 0x48 }));

        WriteGuestByte(card, 0xFF);
        Assert.That(ReadPeerBytes(stream, 2), Is.EqualTo(new byte[] { TelnetIac, TelnetIac }));
    }

    /// <summary>
    /// Verifies <c>ATH</c> hangs up an online session.
    /// </summary>
    [Test]
    public void Ath_WhileRinging_HangsUp()
    {
        using PocketSerialCard card = StartCard(HayesConfig(mode: "raw"));
        DisableEcho(card);
        using var caller = new TcpClient { NoDelay = true, ReceiveTimeout = 5000 };
        caller.Connect("127.0.0.1", BoundPort(card));
        Assert.That(ReadGuestText(card, "RING"), Does.Contain("RING"));
        SendAt(card, "ATH0");
        Assert.That(ReadGuestText(card, "OK"), Does.Contain("OK"));
        AssertPeerClosed(caller);
        Assert.That(card.RiAsserted, Is.False);
    }

    private static TcpListener StartServer(out int port)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        port = ((IPEndPoint)listener.LocalEndpoint).Port;
        return listener;
    }

    private static PocketSerialCard StartCard(PocketSerialConfig config)
    {
        var card = new PocketSerialCard(config);
        card.Acia.WriteCommand(0x0B, sideEffectFree: false);
        Assert.That(BoundPort(card), Is.GreaterThan(0));
        return card;
    }

    private static int BoundPort(PocketSerialCard card)
        => ((HayesSerialTransport)card.Transport).BoundListenPort;

    private static void DisableEcho(PocketSerialCard card)
    {
        SendAt(card, "ATE0");
        ReadGuestText(card, "OK");
    }

    private static void SendAt(PocketSerialCard card, string command)
    {
        foreach (char ch in command)
        {
            WriteGuestByte(card, (byte)ch);
        }

        WriteGuestByte(card, 0x0D);
    }

    private static string ReadGuestText(PocketSerialCard card, string token)
    {
        var builder = new StringBuilder();
        DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            DrainGuest(card, builder);
            if (builder.ToString().Contains(token, StringComparison.Ordinal))
            {
                return builder.ToString();
            }

            Thread.Sleep(10);
        }

        Assert.Fail($"Timed out waiting for '{token}'.");
        return builder.ToString();
    }

    private static string ReadAvailableGuestText(PocketSerialCard card)
    {
        var builder = new StringBuilder();
        WaitUntil(() =>
        {
            DrainGuest(card, builder);
            return builder.ToString().Contains("OK", StringComparison.Ordinal)
                || builder.ToString().Contains('0');
        });
        DrainGuest(card, builder);
        return builder.ToString();
    }

    private static void DrainGuest(PocketSerialCard card, StringBuilder builder)
    {
        while ((card.Acia.PeekStatus() & Acia6551.StatusRdrf) != 0)
        {
            builder.Append((char)card.Acia.ReadData(sideEffectFree: false));
            card.Acia.WriteCommand(0x0B, sideEffectFree: false);
        }
    }

    private static TcpClient Accept(TcpListener listener)
    {
        TcpClient? accepted = null;
        WaitUntil(() =>
        {
            if (!listener.Pending())
            {
                return false;
            }

            accepted = listener.AcceptTcpClient();
            accepted.NoDelay = true;
            accepted.ReceiveTimeout = 5000;
            return true;
        });
        return accepted!;
    }

    private static void WriteAll(NetworkStream stream, byte[] bytes)
    {
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush();
    }

    private static byte[] ReadPeerBytes(NetworkStream stream, int count)
    {
        byte[] buffer = new byte[count];
        int offset = 0;
        WaitUntil(() =>
        {
            if (stream.DataAvailable)
            {
                offset += stream.Read(buffer, offset, count - offset);
            }

            return offset >= count;
        });
        return buffer;
    }

    private static byte[] ReadGuestBytes(PocketSerialCard card, int count)
    {
        byte[] buffer = new byte[count];
        for (int i = 0; i < count; i++)
        {
            WaitUntil(() => (card.Acia.PeekStatus() & Acia6551.StatusRdrf) != 0);
            buffer[i] = card.Acia.ReadData(sideEffectFree: false);
            card.Acia.WriteCommand(0x0B, sideEffectFree: false);
        }

        return buffer;
    }

    private static void WriteGuestByte(PocketSerialCard card, byte value)
    {
        WaitUntil(() => (card.Acia.PeekStatus() & Acia6551.StatusTdre) != 0);
        card.Acia.WriteData(value, sideEffectFree: false);
        WaitUntil(() => (card.Acia.PeekStatus() & Acia6551.StatusTdre) != 0);
    }

    private static void AssertPeerClosed(TcpClient client)
    {
        client.ReceiveTimeout = 2000;
        try
        {
            int read = client.GetStream().ReadByte();
            Assert.That(read, Is.EqualTo(-1), "A closed peer returns EOF.");
        }
        catch (IOException ex) when (ex.InnerException is SocketException)
        {
            Assert.That(ex.InnerException, Is.InstanceOf<SocketException>());
        }
    }

    private static void WaitUntil(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return;
            }

            Thread.Sleep(10);
        }

        Assert.Fail("Timed out waiting for the Hayes condition.");
    }

    private static PocketSerialConfig HayesConfig(
        string mode = "raw",
        string? cable = null,
        bool? dtrHangup = null)
        => new()
        {
            Cable = cable ?? string.Empty,
            Transport = new PocketSerialConfig.PocketSerialTransportConfig
            {
                Kind = "hayes",
                Bind = "127.0.0.1",
                ListenPort = 0,
                Mode = mode,
                DtrHangup = dtrHangup,
            },
        };
}