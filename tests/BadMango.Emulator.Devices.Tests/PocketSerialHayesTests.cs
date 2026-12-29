// <copyright file="PocketSerialHayesTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Interfaces.Signaling;
using BadMango.Emulator.Core.Signaling;
using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Synthetic tests for the PocketSerial <c>hayes</c> virtual modem.
/// </summary>
[TestFixture]
public sealed class PocketSerialHayesTests
{
    private const double CpuClockHz = 1_020_484;
    private const byte TelnetIac = 255;
    private const byte TelnetWill = 251;
    private const byte TelnetDo = 253;
    private const byte TelnetWont = 252;
    private static readonly byte[] BinaryOffer =
    [
        TelnetIac, TelnetWill, 0x00,
        TelnetIac, TelnetDo, 0x00,
    ];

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
    /// Verifies a one-byte receive buffer echoes each command character once and in order.
    /// </summary>
    [Test]
    public void Echo_OneByteReceiveBuffer_DeliversEachByteOnce()
    {
        PocketSerialConfig config = HayesConfig();
        config.ReceiveBufferBytes = 1;
        using PocketSerialCard card = StartCard(config);
        SendAt(card, "ATI0");
        string text = ReadGuestText(card, "ERROR");
        Assert.That(text, Does.StartWith("ATI0"));
        Assert.That(text, Does.Not.Contain("AATT"));
        Assert.That(text, Does.Not.Contain("II"));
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
    /// Verifies concatenated AT flags emit a single OK for the command line.
    /// </summary>
    [Test]
    public void Ate0V1_EmitsOneOkForTheCommandLine()
    {
        using PocketSerialCard card = StartCard(HayesConfig());
        SendAt(card, "ATE0V1");
        string text = ReadGuestText(card, "OK");
        Assert.That(text.Split("OK", StringSplitOptions.None), Has.Length.EqualTo(2));
        Thread.Sleep(50);
        Assert.That(card.Acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(0));
    }

    /// <summary>
    /// Verifies ATH during a pending dial does not later emit CONNECT.
    /// </summary>
    [Test]
    public void DialThenAth_DoesNotConnectAfterHangup()
    {
        using PocketSerialCard card = StartCard(HayesConfig(mode: "raw"));
        DisableEcho(card);
        SendAt(card, "ATDT192.0.2.1:6502");
        SendAt(card, "ATH");
        Assert.That(ReadGuestText(card, "OK"), Does.Contain("OK"));
        Thread.Sleep(200);
        Assert.That(((HayesSerialTransport)card.Transport).IsOnline, Is.False);
    }

    /// <summary>
    /// Verifies a ringing caller that hangs up before ATA frees the modem for the next caller.
    /// </summary>
    [Test]
    public void RingingCallerHangup_AcceptsNextCaller()
    {
        using PocketSerialCard card = StartCard(HayesConfig(mode: "raw"));
        DisableEcho(card);
        using (var first = new TcpClient { NoDelay = true, ReceiveTimeout = 5000 })
        {
            first.Connect("127.0.0.1", BoundPort(card));
            Assert.That(ReadGuestText(card, "RING"), Does.Contain("RING"));
            first.Close();
        }

        WaitUntil(() => !card.RiAsserted);
        using var second = new TcpClient { NoDelay = true, ReceiveTimeout = 5000 };
        second.Connect("127.0.0.1", BoundPort(card));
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

        Assert.That(ReadPeerBytes(stream, 6), Is.EqualTo(BinaryOffer));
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

    /// <summary>
    /// Verifies guest transmit and Hayes connect/disconnect keep making progress together.
    /// </summary>
    [Test]
    public void ConcurrentGuestTransmitAndPeerReconnect_DoesNotDeadlock()
    {
        PocketSerialConfig config = HayesConfig(mode: "raw");
        config.ReceiveBufferBytes = 4;
        using PocketSerialCard card = StartCard(config);
        AssertGuestTransmitKeepsProgress(card, TimeSpan.FromSeconds(5), pump: null);
    }

    /// <summary>
    /// Verifies the same guest and peer traffic keeps moving when a scheduler owns pacing.
    /// </summary>
    [Test]
    public void ConcurrentGuestTransmitAndPeerReconnect_WithScheduler_DoesNotDeadlock()
    {
        PocketSerialConfig config = HayesConfig(mode: "raw");
        config.ReceiveBufferBytes = 4;
        var scheduler = new ManualScheduler();
        var dispatcher = new QueueDispatcher();
        using var card = new PocketSerialCard(config);
        card.Initialize(new DispatchingContext(new FakeEventContext(scheduler), dispatcher));
        card.Acia.WriteCommand(0x0B, sideEffectFree: false);
        Assert.That(BoundPort(card), Is.GreaterThan(0));
        AssertGuestTransmitKeepsProgress(
            card,
            TimeSpan.FromSeconds(5),
            () =>
            {
                dispatcher.Run();
                scheduler.Advance((ulong)Math.Max(card.TransmitCyclesPerFrame, card.ReceiveCyclesPerFrame) * 4);
                dispatcher.Run();
                scheduler.DispatchDue();
            });
    }

    /// <summary>
    /// Verifies disposing a ringing modem does not crash the accept thread.
    /// </summary>
    [Test]
    public void Dispose_WhileRinging_DoesNotThrowOnTheAcceptThread()
    {
        PocketSerialCard card = StartCard(HayesConfig(mode: "raw"));
        DisableEcho(card);
        using var caller = new TcpClient { NoDelay = true, ReceiveTimeout = 5000 };
        caller.Connect("127.0.0.1", BoundPort(card));
        Assert.That(ReadGuestText(card, "RING"), Does.Contain("RING"));
        Assert.DoesNotThrow(card.Dispose);
        Thread.Sleep(100);
    }

    /// <summary>
    /// Verifies emulated delay scheduling waits for the cycle boundary.
    /// </summary>
    [Test]
    public void ScheduleEmulatedDelay_FiresAtTwoSecondBoundary()
    {
        var scheduler = new ManualScheduler();
        var dispatcher = new QueueDispatcher();
        using var card = new PocketSerialCard(HayesConfig());
        card.Initialize(new DispatchingContext(new FakeEventContext(scheduler), dispatcher));
        bool fired = false;
        card.ScheduleEmulatedDelay(HayesSerialTransport.RingCadenceMs, () => fired = true);
        dispatcher.Run();
        scheduler.DispatchDue();
        Assert.That(fired, Is.False);

        ulong cycles = (ulong)Math.Max(
            1,
            Math.Round(CpuClockHz * HayesSerialTransport.RingCadenceMs / 1000.0, MidpointRounding.AwayFromZero));
        scheduler.Advance(cycles - 1);
        Assert.That(fired, Is.False);
        scheduler.Advance(1);
        Assert.That(fired, Is.True);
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

    private static void AssertGuestTransmitKeepsProgress(PocketSerialCard card, TimeSpan timeout, Action? pump)
    {
        int port = BoundPort(card);
        using var stop = new CancellationTokenSource();
        int iterations = 0;
        int echoes = 0;
        Exception? guestError = null;
        var guest = new Thread(() =>
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    card.Acia.WriteData((byte)'A', sideEffectFree: false);
                    pump?.Invoke();
                    card.Acia.WriteData(0x0D, sideEffectFree: false);
                    pump?.Invoke();
                    DateTime drainUntil = DateTime.UtcNow + TimeSpan.FromMilliseconds(50);
                    while (DateTime.UtcNow < drainUntil)
                    {
                        pump?.Invoke();
                        if ((card.Acia.PeekStatus() & Acia6551.StatusRdrf) == 0)
                        {
                            Thread.Sleep(1);
                            continue;
                        }

                        card.Acia.ReadData(sideEffectFree: false);
                        Interlocked.Increment(ref echoes);
                    }

                    Interlocked.Increment(ref iterations);
                }
            }
            catch (Exception ex)
            {
                guestError = ex;
            }
        })
        {
            IsBackground = true,
            Name = "pocketserial-guest-tx",
        };

        var peer = new Thread(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    using var client = new TcpClient { NoDelay = true };
                    using var connect = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                    connect.CancelAfter(TimeSpan.FromMilliseconds(250));
                    client.ConnectAsync(IPAddress.Loopback, port, connect.Token).GetAwaiter().GetResult();
                }
                catch (Exception ex) when (ex is SocketException or OperationCanceledException or ObjectDisposedException)
                {
                    // The listener can refuse or delay a reconnect while the previous caller is tearing down.
                }
            }
        })
        {
            IsBackground = true,
            Name = "pocketserial-hayes-peer",
        };

        guest.Start();
        peer.Start();
        DateTime deadline = DateTime.UtcNow + timeout;
        int last = 0;
        DateTime lastProgress = DateTime.UtcNow;
        while (DateTime.UtcNow < deadline)
        {
            int current = Volatile.Read(ref iterations);
            if (current > last)
            {
                last = current;
                lastProgress = DateTime.UtcNow;
            }
            else if (DateTime.UtcNow - lastProgress > TimeSpan.FromSeconds(2) && last > 0)
            {
                break;
            }

            Thread.Sleep(20);
        }

        stop.Cancel();
        Assert.That(guest.Join(TimeSpan.FromSeconds(2)), Is.True, "The guest transmit loop did not stop.");
        Assert.That(peer.Join(TimeSpan.FromSeconds(2)), Is.True, "The Hayes peer loop did not stop.");
        Assert.That(guestError, Is.Null);
        Assert.That(last, Is.GreaterThan(10), "The guest transmit loop stopped making progress.");
        Assert.That(Volatile.Read(ref echoes), Is.GreaterThan(10), "The guest stopped receiving Hayes echo bytes.");
        Assert.That(
            DateTime.UtcNow - lastProgress,
            Is.LessThan(TimeSpan.FromSeconds(2)),
            "The guest transmit loop stalled before the timeout.");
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

    private sealed class QueueDispatcher : IMachineDispatcher
    {
        private readonly ConcurrentQueue<Action> actions = new();

        public bool IsOnMachineThread => false;

        public void Post(Action action) => actions.Enqueue(action);

        public void Run()
        {
            while (actions.TryDequeue(out Action? action))
            {
                action();
            }
        }
    }

    private sealed class DispatchingContext(FakeEventContext inner, IMachineDispatcher dispatcher) : IEventContext, IMachineDispatcher
    {
        public Cycle Now => inner.Now;

        public IScheduler Scheduler => inner.Scheduler;

        public ISignalBus Signals => inner.Signals;

        public IMemoryBus Bus => throw new NotSupportedException();

        public bool IsOnMachineThread => dispatcher.IsOnMachineThread;

        public T? GetComponent<T>()
            where T : class
            => inner.GetComponent<T>();

        public IEnumerable<T> GetComponents<T>()
            where T : class
            => inner.GetComponents<T>();

        public bool HasComponent<T>()
            where T : class
            => inner.HasComponent<T>();

        public void AddComponent<T>(T component)
            where T : class
            => inner.AddComponent(component);

        public void Post(Action action) => dispatcher.Post(action);
    }

    private sealed class FakeEventContext : IEventContext
    {
        public FakeEventContext(IScheduler scheduler)
        {
            Scheduler = scheduler;
        }

        public Cycle Now => Scheduler.Now;

        public IScheduler Scheduler { get; }

        public ISignalBus Signals { get; } = new SignalBus();

        public IMemoryBus Bus => throw new NotSupportedException();

        public T? GetComponent<T>()
            where T : class
            => null;

        public IEnumerable<T> GetComponents<T>()
            where T : class
            => [];

        public bool HasComponent<T>()
            where T : class
            => false;

        public void AddComponent<T>(T component)
            where T : class
        {
        }
    }

    private sealed class ManualScheduler : IScheduler
    {
        private readonly List<Scheduled> events = [];
        private ulong now;
        private ulong nextId = 1;

        public Cycle Now => now;

        public int PendingEventCount => events.Count(evt => !evt.Consumed);

        public EventHandle ScheduleAt(Cycle due, ScheduledEventKind kind, int priority, Action<IEventContext> callback, object? tag = null)
        {
            ArgumentNullException.ThrowIfNull(callback);
            var handle = new EventHandle(nextId++);
            events.Add(new Scheduled(handle, due, kind, priority, callback));
            return handle;
        }

        public EventHandle ScheduleAfter(Cycle delta, ScheduledEventKind kind, int priority, Action<IEventContext> callback, object? tag = null)
            => ScheduleAt(now + delta, kind, priority, callback, tag);

        public bool Cancel(EventHandle handle)
        {
            Scheduled? match = events.FirstOrDefault(evt => evt.Handle == handle && !evt.Consumed);
            if (match is null)
            {
                return false;
            }

            match.Consumed = true;
            return true;
        }

        public void Advance(Cycle delta)
        {
            if (delta == 0)
            {
                return;
            }

            ulong target = now + delta;
            DispatchUntil(target);
            now = target;
        }

        public void DispatchDue() => DispatchUntil(now);

        public Cycle? PeekNextDue()
        {
            Scheduled? next = FindNext(ulong.MaxValue);
            return next is null ? null : next.Due;
        }

        public bool JumpToNextEventAndDispatch()
        {
            Scheduled? next = FindNext(ulong.MaxValue);
            if (next is null)
            {
                return false;
            }

            if (next.Due > now)
            {
                now = next.Due;
            }

            DispatchUntil(now);
            return true;
        }

        public void FlushPending(bool keepDeferredWork = true)
        {
            foreach (Scheduled evt in events.Where(evt => !evt.Consumed && (!keepDeferredWork || evt.Kind != ScheduledEventKind.DeferredWork)))
            {
                evt.Consumed = true;
            }
        }

        public void Reset()
        {
            events.Clear();
            now = 0;
        }

        private void DispatchUntil(ulong target)
        {
            while (FindNext(target) is Scheduled next)
            {
                next.Consumed = true;
                if (next.Due > now)
                {
                    now = next.Due;
                }

                next.Callback(null!);
            }
        }

        private Scheduled? FindNext(ulong target)
        {
            Scheduled? next = null;
            foreach (Scheduled evt in events)
            {
                if (evt.Consumed || evt.Due > target)
                {
                    continue;
                }

                if (next is null
                    || evt.Due < next.Due
                    || (evt.Due == next.Due && evt.Priority < next.Priority)
                    || (evt.Due == next.Due && evt.Priority == next.Priority && evt.Handle.Id < next.Handle.Id))
                {
                    next = evt;
                }
            }

            return next;
        }

        private sealed class Scheduled(EventHandle handle, ulong due, ScheduledEventKind kind, int priority, Action<IEventContext> callback)
        {
            public EventHandle Handle { get; } = handle;

            public ulong Due { get; } = due;

            public ScheduledEventKind Kind { get; } = kind;

            public int Priority { get; } = priority;

            public Action<IEventContext> Callback { get; } = callback;

            public bool Consumed { get; set; }
        }
    }
}