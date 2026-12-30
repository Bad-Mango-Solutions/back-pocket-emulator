// <copyright file="PocketSerialHayesTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Runtime.ExceptionServices;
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

    private readonly StringBuilder pendingGuest = new();
    private PocketSerialLiveCard? live;
    private bool commandEchoEnabled = true;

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
        using PocketSerialLiveCard session = StartCard(HayesConfig(cable: "proline-ssc"));
        PocketSerialCard card = session.Card;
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
        using PocketSerialLiveCard session = StartCard(HayesConfig(cable: "straight-modem"));
        PocketSerialCard card = session.Card;
        SendAt(card, "ATE0", drainEcho: false);
        PocketSerialLiveCard.WaitUntil(() => card.ReceiveFifoCount > 0, session.Context);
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
        using PocketSerialLiveCard session = StartCard(config);
        PocketSerialCard card = session.Card;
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
        using PocketSerialLiveCard session = StartCard(HayesConfig());
        PocketSerialCard card = session.Card;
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
        PocketSerialLiveCard.WaitUntil(
            () => (card.Acia.PeekStatus() & Acia6551.StatusTdre) != 0 && !card.TransmitShifterBusy,
            session);
        session.Context.Pump();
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
        using PocketSerialLiveCard session = StartCard(HayesConfig());
        PocketSerialCard card = session.Card;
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
        using var server = PocketSerialTestHelpers.StartServer(out int port);
        using PocketSerialLiveCard session = StartCard(HayesConfig(mode: "raw"));
        PocketSerialCard card = session.Card;
        DisableEcho(card);
        SendAt(card, $"ATDT127.0.0.1:{port}");
        using TcpClient peer = PocketSerialTestHelpers.Accept(live!, server);
        Assert.That(ReadGuestText(card, "CONNECT"), Does.Contain("CONNECT"));
        PocketSerialLiveCard.WaitUntil(() => card.ModemDcdAsserted, live!);

        PocketSerialTestHelpers.WriteAll(peer.GetStream(), [0x41]);
        Assert.That(PocketSerialTestHelpers.ReadGuestBytes(live!, 1, _ => (byte)0x0B), Is.EqualTo(new byte[] { 0x41 }));
        PocketSerialTestHelpers.WriteGuestByte(live!, 0x42, pumpLive: true);
        Assert.That(PocketSerialTestHelpers.ReadPeerBytes(live!, peer.GetStream(), 1), Is.EqualTo(new byte[] { 0x42 }));
    }

    /// <summary>
    /// Verifies a named <c>dialTargets</c> entry opens the mapped host and port.
    /// </summary>
    [Test]
    public void DialTargets_NamedTarget_Connects()
    {
        using var server = PocketSerialTestHelpers.StartServer(out int port);
        PocketSerialConfig config = HayesConfig(mode: "raw");
        config.Transport.DialTargets = new Dictionary<string, string> { ["lab"] = $"127.0.0.1:{port}" };
        using PocketSerialLiveCard session = StartCard(config);
        PocketSerialCard card = session.Card;
        DisableEcho(card);
        SendAt(card, "ATDTlab");
        using TcpClient peer = PocketSerialTestHelpers.Accept(live!, server);
        Assert.That(ReadGuestText(card, "CONNECT"), Does.Contain("CONNECT"));
        Assert.That(peer.Connected, Is.True);
    }

    /// <summary>
    /// Verifies inbound RING, ATA, CONNECT, and NO CARRIER on disconnect.
    /// </summary>
    [Test]
    public void InboundCall_RingAtaConnectAndNoCarrier()
    {
        using PocketSerialLiveCard session = StartCard(HayesConfig(mode: "raw"));
        PocketSerialCard card = session.Card;
        DisableEcho(card);
        using var caller = new TcpClient { NoDelay = true, ReceiveTimeout = 5000 };
        caller.Connect("127.0.0.1", BoundPort(card));
        Assert.That(ReadGuestText(card, "RING"), Does.Contain("RING"));
        Assert.That(card.RiAsserted, Is.True);
        Assert.That(card.ModemDcdAsserted, Is.False);

        SendAt(card, "ATA");
        Assert.That(ReadGuestText(card, "CONNECT"), Does.Contain("CONNECT"));
        PocketSerialLiveCard.WaitUntil(() => card.ModemDcdAsserted, live!);

        PocketSerialTestHelpers.WriteAll(caller.GetStream(), [0x51]);
        Assert.That(PocketSerialTestHelpers.ReadGuestBytes(live!, 1, _ => (byte)0x0B), Is.EqualTo(new byte[] { 0x51 }));

        caller.Close();
        Assert.That(ReadGuestText(card, "NO CARRIER"), Does.Contain("NO CARRIER"));
        PocketSerialLiveCard.WaitUntil(() => !card.ModemDcdAsserted, live!);
        Assert.That(card.ModemCtsAsserted, Is.True);
    }

    /// <summary>
    /// Verifies Hayes command-mode RING reaches the guest while RTS stays deasserted and the gate is unarmed.
    /// </summary>
    [Test]
    public void HonorRts_UnarmedCommandMode_DeliversRingWithoutAssertingRts()
    {
        using PocketSerialLiveCard session = StartCard(HayesConfig(mode: "raw"), command: 0x01);
        PocketSerialCard card = session.Card;
        card.Acia.WriteControl(0x1E, sideEffectFree: false);
        using var caller = new TcpClient { NoDelay = true, ReceiveTimeout = 5000 };
        caller.Connect("127.0.0.1", BoundPort(card));

        var builder = new StringBuilder();
        while (!builder.ToString().Contains("RING", StringComparison.Ordinal))
        {
            byte[] next = PocketSerialTestHelpers.ReadGuestBytes(live!, 1, _ => (byte)0x01);
            builder.Append((char)next[0]);
        }

        Assert.That(builder.ToString(), Does.Contain("RING"));
        Assert.That(card.RtsAsserted, Is.False);
    }

    /// <summary>
    /// Verifies <c>ATS0=1</c> auto-answers after one ring and <c>S0=0</c> disables auto-answer.
    /// </summary>
    [Test]
    public void Ats0_AutoAnswerAfterNRings_AndZeroDisables()
    {
        using PocketSerialLiveCard session = StartCard(HayesConfig(mode: "raw"));
        PocketSerialCard card = session.Card;
        DisableEcho(card);
        SendAt(card, "ATS0=1");
        Assert.That(ReadGuestText(card, "OK"), Does.Contain("OK"));

        using (var caller = new TcpClient { NoDelay = true, ReceiveTimeout = 5000 })
        {
            caller.Connect("127.0.0.1", BoundPort(card));
            Assert.That(ReadGuestText(card, "CONNECT"), Does.Contain("CONNECT"));
            PocketSerialLiveCard.WaitUntil(() => card.ModemDcdAsserted, live!);
        }

        Assert.That(ReadGuestText(card, "NO CARRIER"), Does.Contain("NO CARRIER"));

        SendAt(card, "ATS0=0");
        Assert.That(ReadGuestText(card, "OK"), Does.Contain("OK"));
        using var second = new TcpClient { NoDelay = true, ReceiveTimeout = 5000 };
        second.Connect("127.0.0.1", BoundPort(card));
        Assert.That(ReadGuestText(card, "RING"), Does.Contain("RING"));
        session.Context.Pump();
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
        using PocketSerialLiveCard session = StartCard(HayesConfig(mode: "raw"));
        PocketSerialCard card = session.Card;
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
        using PocketSerialLiveCard session = StartCard(HayesConfig());
        PocketSerialCard card = session.Card;
        SendAt(card, "ATE0V1");
        string text = ReadGuestText(card, "OK");
        Assert.That(text.Split("OK", StringSplitOptions.None), Has.Length.EqualTo(2));
        session.Context.Pump();
        Assert.That(card.Acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(0));
    }

    /// <summary>
    /// Verifies ATH during a pending dial does not later emit CONNECT.
    /// </summary>
    [Test]
    public void DialThenAth_DoesNotConnectAfterHangup()
    {
        using PocketSerialLiveCard session = StartCard(HayesConfig(mode: "raw"));
        PocketSerialCard card = session.Card;
        DisableEcho(card);
        SendAt(card, "ATDT192.0.2.1:6502");
        SendAt(card, "ATH");
        Assert.That(ReadGuestText(card, "OK"), Does.Contain("OK"));
        Assert.That(((HayesSerialTransport)card.Transport).JoinDialThread(TimeSpan.FromSeconds(5)), Is.True);
        session.Context.Pump();
        Assert.That(((HayesSerialTransport)card.Transport).IsOnline, Is.False);
    }

    /// <summary>
    /// Verifies a ringing caller that hangs up before ATA frees the modem for the next caller.
    /// </summary>
    [Test]
    public void RingingCallerHangup_AcceptsNextCaller()
    {
        using PocketSerialLiveCard session = StartCard(HayesConfig(mode: "raw"));
        PocketSerialCard card = session.Card;
        DisableEcho(card);
        using (var first = new TcpClient { NoDelay = true, ReceiveTimeout = 5000 })
        {
            first.Connect("127.0.0.1", BoundPort(card));
            Assert.That(ReadGuestText(card, "RING"), Does.Contain("RING"));
            first.Close();
        }

        PocketSerialLiveCard.WaitUntil(() => !card.RiAsserted, live!);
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
        using var server = PocketSerialTestHelpers.StartServer(out int port);
        using PocketSerialLiveCard session = StartCard(HayesConfig(mode: "raw", dtrHangup: true));
        PocketSerialCard card = session.Card;
        DisableEcho(card);
        SendAt(card, $"ATDT127.0.0.1:{port}");
        using TcpClient peer = PocketSerialTestHelpers.Accept(live!, server);
        Assert.That(ReadGuestText(card, "CONNECT"), Does.Contain("CONNECT"));

        card.Acia.WriteCommand(0x0A, sideEffectFree: false);
        card.Acia.WriteCommand(0x0B, sideEffectFree: false);
        Assert.That(ReadGuestText(card, "NO CARRIER"), Does.Contain("NO CARRIER"));
        PocketSerialTestHelpers.AssertPeerClosed(peer);
        Assert.That(card.ModemDcdAsserted, Is.False);
        Assert.That(card.ModemCtsAsserted, Is.True);
    }

    /// <summary>
    /// Verifies telnet mode applies §10 handling on the data connection.
    /// </summary>
    [Test]
    public void TelnetMode_OnDataConnection_StripsIacAndEscapesGuestFf()
    {
        using var server = PocketSerialTestHelpers.StartServer(out int port);
        using PocketSerialLiveCard session = StartCard(HayesConfig(mode: "telnet"));
        PocketSerialCard card = session.Card;
        DisableEcho(card);
        SendAt(card, $"ATDT127.0.0.1:{port}");
        using TcpClient peer = PocketSerialTestHelpers.Accept(live!, server);
        Assert.That(ReadGuestText(card, "CONNECT"), Does.Contain("CONNECT"));
        NetworkStream stream = peer.GetStream();

        Assert.That(PocketSerialTestHelpers.ReadPeerBytes(live!, stream, 6), Is.EqualTo(TelnetTestClient.ExpectedBinaryOffer));
        PocketSerialTestHelpers.WriteAll(stream, [TelnetTestClient.TelnetIac, TelnetTestClient.TelnetDo, 0x01, 0x48]);
        Assert.That(PocketSerialTestHelpers.ReadPeerBytes(live!, stream, 3), Is.EqualTo(new byte[] { TelnetTestClient.TelnetIac, TelnetTestClient.TelnetWont, 0x01 }));
        Assert.That(PocketSerialTestHelpers.ReadGuestBytes(live!, 1, _ => (byte)0x0B), Is.EqualTo(new byte[] { 0x48 }));

        PocketSerialTestHelpers.WriteGuestByte(live!, 0xFF, pumpLive: true);
        Assert.That(PocketSerialTestHelpers.ReadPeerBytes(live!, stream, 2), Is.EqualTo(new byte[] { TelnetTestClient.TelnetIac, TelnetTestClient.TelnetIac }));
    }

    /// <summary>
    /// Verifies <c>ATH</c> hangs up an online session.
    /// </summary>
    [Test]
    public void Ath_WhileRinging_HangsUp()
    {
        using PocketSerialLiveCard session = StartCard(HayesConfig(mode: "raw"));
        PocketSerialCard card = session.Card;
        DisableEcho(card);
        using var caller = new TcpClient { NoDelay = true, ReceiveTimeout = 5000 };
        caller.Connect("127.0.0.1", BoundPort(card));
        Assert.That(ReadGuestText(card, "RING"), Does.Contain("RING"));
        SendAt(card, "ATH0");
        Assert.That(ReadGuestText(card, "OK"), Does.Contain("OK"));
        PocketSerialTestHelpers.AssertPeerClosed(caller);
        Assert.That(card.RiAsserted, Is.False);
    }

    /// <summary>
    /// Verifies guest transmit and Hayes connect/disconnect keep making progress together.
    /// </summary>
    [Test]
    public void ConcurrentGuestTransmitAndPeerReconnect_DoesNotDeadlock()
    {
        Exception? ownerError = null;
        var owner = new Thread(() =>
        {
            try
            {
                PocketSerialConfig config = HayesConfig(mode: "raw");
                config.ReceiveBufferBytes = 4;
                using PocketSerialLiveCard session = PocketSerialLiveCard.Start(config);
                session.Card.Acia.WriteCommand(0x0B, sideEffectFree: false);
                session.Context.Pump();
                Assert.That(BoundPort(session.Card), Is.GreaterThan(0));
                AssertGuestTransmitKeepsProgress(session, TimeSpan.FromSeconds(5));
            }
            catch (Exception ex)
            {
                ownerError = ex;
            }
        })
        {
            IsBackground = true,
            Name = "pocketserial-hayes-owner",
        };

        owner.Start();
        Assert.That(
            owner.Join(TimeSpan.FromSeconds(5) + TimeSpan.FromSeconds(3)),
            Is.True,
            "The Hayes owner thread did not finish.");
        if (ownerError is not null)
        {
            ExceptionDispatchInfo.Capture(ownerError).Throw();
        }
    }

    /// <summary>
    /// Verifies disposing a ringing modem does not crash the accept thread.
    /// </summary>
    [Test]
    public void Dispose_WhileRinging_DoesNotThrowOnTheAcceptThread()
    {
        PocketSerialLiveCard session = StartCard(HayesConfig(mode: "raw"));
        PocketSerialCard card = session.Card;
        DisableEcho(card);
        using var caller = new TcpClient { NoDelay = true, ReceiveTimeout = 5000 };
        caller.Connect("127.0.0.1", BoundPort(card));
        Assert.That(ReadGuestText(card, "RING"), Does.Contain("RING"));
        Assert.DoesNotThrow(session.Dispose);
    }

    /// <summary>
    /// Verifies emulated delay scheduling waits for the cycle boundary.
    /// </summary>
    [Test]
    public void ScheduleEmulatedDelay_FiresAtTwoSecondBoundary()
    {
        var context = new PocketSerialTestContext();
        using var card = new PocketSerialCard(HayesConfig());
        context.Attach(card);
        bool fired = false;
        card.ScheduleEmulatedDelay(HayesSerialTransport.RingCadenceMs, () => fired = true);
        context.RunPosted();
        context.Scheduler.DispatchDue();
        Assert.That(fired, Is.False);

        ulong cycles = (ulong)Math.Max(
            1,
            Math.Round(CpuClockHz * HayesSerialTransport.RingCadenceMs / 1000.0, MidpointRounding.AwayFromZero));
        context.Advance(cycles - 1);
        Assert.That(fired, Is.False);
        context.Advance(1);
        Assert.That(fired, Is.True);
    }

    /// <summary>
    /// Verifies the <c>Std.Hayes.Modem</c> init, busy, and reset command lines return <c>OK</c>.
    /// </summary>
    [Test]
    public void StdHayesModem_InitBusyAndResetLines_ReturnOk()
    {
        using PocketSerialLiveCard session = StartCard(HayesConfig(mode: "raw"));
        PocketSerialCard card = session.Card;
        DisableEcho(card);
        foreach (string commandLine in new[]
        {
            "ATE0V1Q0X4",
            "ATS0=0S2=43S3=13S7=255S9=6",
            "ATM0",
            "ATM0H1",
            "ATH0M1",
            "ATZ",
            "ATZ0",
        })
        {
            if (!commandEchoEnabled)
            {
                SendAt(card, commandLine);
            }
            else
            {
                DisableEcho(card);
                SendAt(card, commandLine);
            }

            Assert.That(ReadGuestText(card, "OK"), Does.Contain("OK"));
            PocketSerialTestHelpers.UpdateCommandEcho(commandLine, ref commandEchoEnabled);
            if (commandLine is "ATZ" or "ATZ0")
            {
                commandEchoEnabled = true;
            }
        }
    }

    /// <summary>
    /// Verifies out-of-range Hayes digits and malformed S-register commands return <c>ERROR</c>.
    /// </summary>
    [Test]
    public void HayesSubset_InvalidDigitsAndRegisters_ReturnError()
    {
        using PocketSerialLiveCard session = StartCard(HayesConfig(mode: "raw"));
        PocketSerialCard card = session.Card;
        DisableEcho(card);
        foreach (string commandLine in new[]
        {
            "ATX5",
            "ATM4",
            "ATH2",
            "ATS1=1",
            "ATS2=256",
            "ATS0=300",
            "ATS2",
            "ATS2=",
            "ATS2?",
            "ATO1",
            "ATZ1",
        })
        {
            SendAt(card, commandLine);
            Assert.That(ReadGuestText(card, "ERROR"), Does.Contain("ERROR"));
        }
    }

    /// <summary>
    /// Verifies <c>X0</c> and <c>X4</c> connect text, 300-baud bare <c>CONNECT</c>, and numeric <c>1</c>.
    /// </summary>
    [Test]
    public void ConnectResult_HonorsResultLevelBaudAndNumericMode()
    {
        using var server = PocketSerialTestHelpers.StartServer(out int port);
        using PocketSerialLiveCard session = StartCard(HayesConfig(mode: "raw"));
        PocketSerialCard card = session.Card;
        DisableEcho(card);

        SendAt(card, $"ATDT127.0.0.1:{port}");
        using (TcpClient peer = PocketSerialTestHelpers.Accept(live!, server))
        {
            string connect = ReadGuestText(card, "CONNECT");
            Assert.That(connect, Does.Contain("CONNECT"));
            Assert.That(connect, Does.Not.Contain("CONNECT 9600"));
        }

        Assert.That(ReadGuestText(card, "NO CARRIER"), Does.Contain("NO CARRIER"));

        SendAt(card, "ATX4");
        Assert.That(ReadGuestText(card, "OK"), Does.Contain("OK"));
        SendAt(card, $"ATDT127.0.0.1:{port}");
        using (TcpClient peer = PocketSerialTestHelpers.Accept(live!, server))
        {
            Assert.That(ReadGuestText(card, "CONNECT 9600"), Does.Contain("CONNECT 9600"));
        }

        Assert.That(ReadGuestText(card, "NO CARRIER"), Does.Contain("NO CARRIER"));

        card.Acia.WriteControl(0x16, sideEffectFree: false);
        SendAt(card, $"ATDT127.0.0.1:{port}");
        using (TcpClient peer = PocketSerialTestHelpers.Accept(live!, server))
        {
            string connect = ReadGuestText(card, "CONNECT");
            Assert.That(connect, Does.Contain("CONNECT"));
            Assert.That(connect, Does.Not.Contain("CONNECT 300"));
        }

        Assert.That(ReadGuestText(card, "NO CARRIER"), Does.Contain("NO CARRIER"));

        card.Acia.WriteControl(0x1E, sideEffectFree: false);
        SendAt(card, "ATV0");
        Assert.That(ReadGuestText(card, "0"), Does.Contain("0"));
        SendAt(card, $"ATDT127.0.0.1:{port}");
        using (TcpClient numericPeer = PocketSerialTestHelpers.Accept(live!, server))
        {
            Assert.That(ReadGuestText(card, "1"), Does.Contain("1"));
        }
    }

    /// <summary>
    /// Verifies <c>ATH1</c> rejects a new inbound caller until <c>ATH0</c>.
    /// </summary>
    [Test]
    public void Ath1_MakesModemBusyUntilAth0()
    {
        using PocketSerialLiveCard session = StartCard(HayesConfig(mode: "raw"));
        PocketSerialCard card = session.Card;
        DisableEcho(card);
        SendAt(card, "ATH1");
        Assert.That(ReadGuestText(card, "OK"), Does.Contain("OK"));

        using (var busyCaller = new TcpClient { NoDelay = true, ReceiveTimeout = 5000 })
        {
            busyCaller.Connect("127.0.0.1", BoundPort(card));
            PocketSerialTestHelpers.AssertPeerClosed(busyCaller);
        }

        SendAt(card, "ATH0");
        Assert.That(ReadGuestText(card, "OK"), Does.Contain("OK"));
        using var caller = new TcpClient { NoDelay = true, ReceiveTimeout = 5000 };
        caller.Connect("127.0.0.1", BoundPort(card));
        Assert.That(ReadGuestText(card, "RING"), Does.Contain("RING"));
    }

    /// <summary>
    /// Verifies <c>ATO</c> while not online returns <c>NO CARRIER</c>.
    /// </summary>
    [Test]
    public void Ato_WhileNotOnline_ReturnsNoCarrier()
    {
        using PocketSerialLiveCard session = StartCard(HayesConfig(mode: "raw"));
        PocketSerialCard card = session.Card;
        DisableEcho(card);
        SendAt(card, "ATO");
        Assert.That(ReadGuestText(card, "NO CARRIER"), Does.Contain("NO CARRIER"));
    }

    /// <summary>
    /// Verifies <c>ATZ</c> restores result level, escape, and off-hook defaults.
    /// </summary>
    [Test]
    public void Atz_RestoresConnectEscapeAndOffHookDefaults()
    {
        using PocketSerialLiveCard session = StartCard(HayesConfig(mode: "raw"));
        PocketSerialCard card = session.Card;
        DisableEcho(card);
        SendAt(card, "ATX4");
        Assert.That(ReadGuestText(card, "OK"), Does.Contain("OK"));
        SendAt(card, "ATS2=128");
        Assert.That(ReadGuestText(card, "OK"), Does.Contain("OK"));
        SendAt(card, "ATH1");
        Assert.That(ReadGuestText(card, "OK"), Does.Contain("OK"));
        SendAt(card, "ATZ");
        Assert.That(ReadGuestText(card, "OK"), Does.Contain("OK"));
        commandEchoEnabled = true;
        DisableEcho(card);

        using var caller = new TcpClient { NoDelay = true, ReceiveTimeout = 5000 };
        caller.Connect("127.0.0.1", BoundPort(card));
        Assert.That(ReadGuestText(card, "RING"), Does.Contain("RING"));
        SendAt(card, "ATA");
        string connect = ReadGuestText(card, "CONNECT");
        Assert.That(connect, Does.Contain("CONNECT"));
        Assert.That(connect, Does.Not.Contain("CONNECT 9600"));
    }

    /// <summary>
    /// Verifies default, zero, and long <c>S12</c> guards fire on emulated time.
    /// </summary>
    [Test]
    public void Escape_GuardTiming_UsesEmulatedS12()
    {
        AssertEscapeGuard(s12: null, quietMs: 995, fireMs: 5);
        AssertEscapeGuard(s12: 0, quietMs: 15, fireMs: 5);
        AssertEscapeGuard(s12: 100, quietMs: 1995, fireMs: 5);
    }

    /// <summary>
    /// Verifies the peer still receives the three escape bytes.
    /// </summary>
    [Test]
    public void Escape_PeerReceivesPlusBytes()
    {
        PocketSerialTestContext context = StartEscapeHarness(out PocketSerialCard card);
        using (card)
        using (TcpClient caller = GoOnlineEscape(context, card, out _))
        {
            SendEscapeText(context, card, "+++");
            Assert.That(
                PocketSerialTestHelpers.ReadPeerBytes(context, caller.GetStream(), 3),
                Is.EqualTo(new byte[] { (byte)'+', (byte)'+', (byte)'+' }));
        }
    }

    /// <summary>
    /// Verifies a non-escape byte after <c>+++</c> cancels the guard.
    /// </summary>
    [Test]
    public void Escape_PlusPlusPlusQ_CancelsGuard()
    {
        PocketSerialTestContext context = StartEscapeHarness(out PocketSerialCard card);
        using (card)
        using (TcpClient caller = GoOnlineEscape(context, card, out _))
        {
            SendEscapeText(context, card, "+++Q");
            Assert.That(ReadEscapeGuest(context, card, 2000), Does.Not.Contain("OK"));
            PocketSerialTestHelpers.WriteGuestByte(context, card, (byte)'Z', live: null);
            Assert.That(
                PocketSerialTestHelpers.ReadPeerBytes(context, caller.GetStream(), 5),
                Is.EqualTo(new byte[] { (byte)'+', (byte)'+', (byte)'+', (byte)'Q', (byte)'Z' }));
        }
    }

    /// <summary>
    /// Verifies a fourth escape byte restarts the guard and still yields <c>OK</c>.
    /// </summary>
    [Test]
    public void Escape_FourthPlus_RestartsGuardThenOk()
    {
        PocketSerialTestContext context = StartEscapeHarness(out PocketSerialCard card);
        using (card)
        using (GoOnlineEscape(context, card, out _))
        {
            SendEscapeText(context, card, "++++");
            Assert.That(ReadEscapeGuest(context, card, 995), Does.Not.Contain("OK"));
            ReadEscapeGuest(context, card, 5);
            Assert.That(ReadEscapeGuest(context, card, 20), Does.Contain("OK"));
        }
    }

    /// <summary>
    /// Verifies <c>S2=128</c> disables the escape sequence.
    /// </summary>
    [Test]
    public void Escape_S2Above127_DoesNotEnterCommandMode()
    {
        PocketSerialTestContext context = StartEscapeHarness(out PocketSerialCard card);
        using (card)
        {
            SendEscapeAt(context, card, "ATS2=128");
            Assert.That(ReadEscapeGuest(context, card, 20, "OK"), Does.Contain("OK"));
            using (GoOnlineEscape(context, card, out _))
            {
                SendEscapeText(context, card, "+++");
                Assert.That(ReadEscapeGuest(context, card, 2000), Does.Not.Contain("OK"));
            }
        }
    }

    /// <summary>
    /// Verifies <c>ATH1</c>, <c>ATA</c>, and dial return <c>ERROR</c> in online command mode.
    /// </summary>
    [Test]
    public void OnlineCommandMode_H1AnswerAndDial_ReturnErrorAndStayOnline()
    {
        PocketSerialTestContext context = StartEscapeHarness(out PocketSerialCard card);
        using (card)
        using (GoOnlineEscape(context, card, out _))
        {
            EnterOnlineCommandMode(context, card);
            foreach (string commandLine in new[] { "ATH1", "ATA", "ATDT127.0.0.1:9" })
            {
                SendEscapeAt(context, card, commandLine);
                Assert.That(ReadEscapeGuest(context, card, 20, "ERROR"), Does.Contain("ERROR"));
                Assert.That(((HayesSerialTransport)card.Transport).IsOnline, Is.True);
            }
        }
    }

    /// <summary>
    /// Verifies peer bytes queued in online command mode are delivered after <c>ATO</c>.
    /// </summary>
    [Test]
    public void OnlineCommandMode_Ato_DeliversQueuedPeerBytesAfterConnect()
    {
        PocketSerialTestContext context = StartEscapeHarness(out PocketSerialCard card);
        using (card)
        {
            SendEscapeAt(context, card, "ATX4");
            Assert.That(ReadEscapeGuest(context, card, 20, "OK"), Does.Contain("OK"));
            using TcpClient caller = GoOnlineEscape(context, card, out _);
            EnterOnlineCommandMode(context, card);
            PocketSerialTestHelpers.WriteAll(caller.GetStream(), [(byte)'A', (byte)'B', (byte)'C']);
            Assert.That(ReadEscapeGuest(context, card, 50), Does.Not.Contain("ABC"));
            SendEscapeAt(context, card, "ATO");
            string received = WaitEscapeGuest(context, card, "ABC");
            Assert.That(received, Does.Contain("CONNECT 9600"));
            Assert.That(
                received.IndexOf("ABC", StringComparison.Ordinal),
                Is.GreaterThan(received.IndexOf("CONNECT 9600", StringComparison.Ordinal)));
        }
    }

    /// <summary>
    /// Verifies <c>ATH0</c> from online command mode hangs up and closes the peer.
    /// </summary>
    [Test]
    public void OnlineCommandMode_Ath0_HangsUpAndClosesPeer()
    {
        PocketSerialTestContext context = StartEscapeHarness(out PocketSerialCard card);
        using (card)
        using (TcpClient caller = GoOnlineEscape(context, card, out _))
        {
            EnterOnlineCommandMode(context, card);
            SendEscapeAt(context, card, "ATH0");
            Assert.That(ReadEscapeGuest(context, card, 20, "OK"), Does.Contain("OK"));
            Assert.That(
                PocketSerialTestHelpers.ReadPeerBytes(context, caller.GetStream(), 3),
                Is.EqualTo(new byte[] { (byte)'+', (byte)'+', (byte)'+' }));
            PocketSerialTestHelpers.AssertPeerClosed(caller);
        }
    }

    /// <summary>
    /// Verifies a peer close in online command mode reports <c>NO CARRIER</c>.
    /// </summary>
    [Test]
    public void OnlineCommandMode_PeerClose_ReportsNoCarrier()
    {
        PocketSerialTestContext context = StartEscapeHarness(out PocketSerialCard card);
        using (card)
        {
            TcpClient caller = GoOnlineEscape(context, card, out _);
            EnterOnlineCommandMode(context, card);
            caller.Close();
            string received = string.Empty;
            PocketSerialLiveCard.WaitUntil(
                () =>
                {
                    received += ReadEscapeGuest(context, card, 40);
                    return !((HayesSerialTransport)card.Transport).IsOnline
                        && received.Contains("NO CARRIER", StringComparison.Ordinal);
                },
                context);
            Assert.That(((HayesSerialTransport)card.Transport).IsOnline, Is.False);
            Assert.That(received, Does.Contain("NO CARRIER"));
        }
    }

    /// <summary>
    /// Verifies <c>ATZ</c> restores the default escape byte after <c>S2=128</c>.
    /// </summary>
    [Test]
    public void Escape_AtzAfterS2_EscapesAgain()
    {
        PocketSerialTestContext context = StartEscapeHarness(out PocketSerialCard card);
        using (card)
        {
            SendEscapeAt(context, card, "ATS2=128");
            Assert.That(ReadEscapeGuest(context, card, 20, "OK"), Does.Contain("OK"));
            SendEscapeAt(context, card, "ATZ");
            Assert.That(ReadEscapeGuest(context, card, 20, "OK"), Does.Contain("OK"));
            SendEscapeAt(context, card, "ATE0");
            Assert.That(ReadEscapeGuest(context, card, 20, "OK"), Does.Contain("OK"));
            using (GoOnlineEscape(context, card, out _))
            {
                EnterOnlineCommandMode(context, card);
            }
        }
    }

    private void AssertEscapeGuard(int? s12, int quietMs, int fireMs)
    {
        PocketSerialTestContext context = StartEscapeHarness(out PocketSerialCard card);
        using (card)
        using (GoOnlineEscape(context, card, out _))
        {
            if (s12 is int value)
            {
                EnterOnlineCommandMode(context, card);
                SendEscapeAt(context, card, $"ATS12={value}");
                Assert.That(ReadEscapeGuest(context, card, 20, "OK"), Does.Contain("OK"));
                SendEscapeAt(context, card, "ATO");
                Assert.That(ReadEscapeGuest(context, card, 20, "CONNECT"), Does.Contain("CONNECT"));
            }

            SendEscapeText(context, card, "+++");
            Assert.That(ReadEscapeGuest(context, card, quietMs), Does.Not.Contain("OK"));
            ReadEscapeGuest(context, card, fireMs);
            Assert.That(ReadEscapeGuest(context, card, 20), Does.Contain("OK"));
        }
    }

    private PocketSerialTestContext StartEscapeHarness(out PocketSerialCard card)
    {
        var context = new PocketSerialTestContext();
        card = new PocketSerialCard(HayesConfig(mode: "raw"));
        context.Attach(card);
        card.Acia.WriteCommand(0x0B, sideEffectFree: false);
        context.Pump();
        Assert.That(((HayesSerialTransport)card.Transport).BoundListenPort, Is.GreaterThan(0));
        SendEscapeAt(context, card, "ATE0");
        Assert.That(ReadEscapeGuest(context, card, 20, "OK"), Does.Contain("OK"));
        return context;
    }

    private void SendEscapeAt(PocketSerialTestContext context, PocketSerialCard card, string commandLine)
    {
        SendEscapeText(context, card, commandLine);
        PocketSerialTestHelpers.WriteGuestByte(context, card, 0x0D, live: null);
    }

    private void SendEscapeText(PocketSerialTestContext context, PocketSerialCard card, string text)
    {
        foreach (char ch in text)
        {
            PocketSerialTestHelpers.WriteGuestByte(context, card, (byte)ch, live: null);
        }
    }

    private TcpClient GoOnlineEscape(PocketSerialTestContext context, PocketSerialCard card, out int port)
    {
        port = ((HayesSerialTransport)card.Transport).BoundListenPort;
        var caller = new TcpClient { NoDelay = true, ReceiveTimeout = 5000 };
        caller.Connect("127.0.0.1", port);
        PocketSerialLiveCard.WaitUntil(() => card.RiAsserted, context);
        Assert.That(ReadEscapeGuest(context, card, 40, "RING"), Does.Contain("RING"));
        SendEscapeAt(context, card, "ATA");
        Assert.That(ReadEscapeGuest(context, card, 40, "CONNECT"), Does.Contain("CONNECT"));
        return caller;
    }

    private void EnterOnlineCommandMode(PocketSerialTestContext context, PocketSerialCard card)
    {
        SendEscapeText(context, card, "+++");
        Assert.That(ReadEscapeGuest(context, card, 995), Does.Not.Contain("OK"));
        ReadEscapeGuest(context, card, 5);
        Assert.That(ReadEscapeGuest(context, card, 20), Does.Contain("OK"));
    }

    private string ReadEscapeGuest(
        PocketSerialTestContext context,
        PocketSerialCard card,
        double milliseconds,
        string? token = null)
    {
        var builder = new StringBuilder();
        int steps = Math.Max(1, (int)Math.Ceiling(milliseconds / 0.05));
        ulong stepCycles = EscapeStepCycles();
        for (int i = 0; i < steps; i++)
        {
            context.Advance(stepCycles);
            context.Pump();
            builder.Append(DrainEscapeGuest(context, card));
            if (token is not null && builder.ToString().Contains(token, StringComparison.Ordinal))
            {
                return builder.ToString();
            }
        }

        return builder.ToString();
    }

    private string WaitEscapeGuest(PocketSerialTestContext context, PocketSerialCard card, string token)
    {
        string received = string.Empty;
        PocketSerialLiveCard.WaitUntil(
            () =>
            {
                received += ReadEscapeGuest(context, card, 40);
                return received.Contains(token, StringComparison.Ordinal);
            },
            context);
        return received;
    }

    private string DrainEscapeGuest(PocketSerialTestContext context, PocketSerialCard card)
    {
        var builder = new StringBuilder();
        while (true)
        {
            context.Pump();
            if ((card.Acia.PeekStatus() & Acia6551.StatusRdrf) == 0)
            {
                return builder.ToString();
            }

            builder.Append((char)card.Acia.ReadData(sideEffectFree: false));
            card.Acia.WriteCommand(0x0B, sideEffectFree: false);
        }
    }

    private ulong EscapeStepCycles()
        => (ulong)Math.Max(
            1,
            Math.Round(CpuClockHz * 0.05 / 1000.0, MidpointRounding.AwayFromZero));

    private PocketSerialLiveCard StartCard(PocketSerialConfig config, byte command = 0x0B)
    {
        pendingGuest.Clear();
        commandEchoEnabled = true;
        live = PocketSerialLiveCard.Start(config);
        live.Card.Acia.WriteCommand(command, sideEffectFree: false);
        live.Context.Pump();
        Assert.That(BoundPort(live.Card), Is.GreaterThan(0));
        return live;
    }

    private void AssertGuestTransmitKeepsProgress(PocketSerialLiveCard session, TimeSpan timeout)
    {
        PocketSerialCard card = session.Card;
        int port = BoundPort(card);
        using var stop = new CancellationTokenSource();
        int iterations = 0;
        int echoes = 0;
        Thread? peer = null;

        try
        {
            peer = new Thread(() =>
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

            peer.Start();
            DateTime deadline = DateTime.UtcNow + timeout;
            DateTime lastProgress = DateTime.UtcNow;
            while (DateTime.UtcNow < deadline)
            {
                card.Acia.WriteData((byte)'A', sideEffectFree: false);
                session.Context.PumpLive(card);
                card.Acia.WriteData(0x0D, sideEffectFree: false);
                session.Context.PumpLive(card);
                DateTime drainUntil = DateTime.UtcNow + TimeSpan.FromMilliseconds(50);
                while (DateTime.UtcNow < drainUntil)
                {
                    session.Context.PumpLive(card);
                    if ((card.Acia.PeekStatus() & Acia6551.StatusRdrf) == 0)
                    {
                        TimeSpan left = drainUntil - DateTime.UtcNow;
                        if (left > TimeSpan.Zero)
                        {
                            session.Context.WaitForPostedWork(left);
                        }

                        continue;
                    }

                    card.Acia.ReadData(sideEffectFree: false);
                    echoes++;
                }

                iterations++;
                lastProgress = DateTime.UtcNow;
                if (iterations > 10 && echoes > 10)
                {
                    break;
                }
            }

            Assert.That(iterations, Is.GreaterThan(10), "The guest transmit loop stopped making progress.");
            Assert.That(echoes, Is.GreaterThan(10), "The guest stopped receiving Hayes echo bytes.");
            Assert.That(
                DateTime.UtcNow - lastProgress,
                Is.LessThan(TimeSpan.FromSeconds(2)),
                "The guest transmit loop stalled before the timeout.");
        }
        finally
        {
            stop.Cancel();
            if (peer is not null)
            {
                Assert.That(peer.Join(TimeSpan.FromSeconds(2)), Is.True, "The Hayes peer loop did not stop.");
            }
        }
    }

    private int BoundPort(PocketSerialCard card)
        => ((HayesSerialTransport)card.Transport).BoundListenPort;

    private void DisableEcho(PocketSerialCard card)
    {
        PocketSerialTestHelpers.DisableEcho(
            live!,
            () => ReadGuestText(card, "OK"),
            pumpLive: true,
            commandEchoEnabled,
            () => DrainOneEcho(card));
        PocketSerialTestHelpers.UpdateCommandEcho("ATE0", ref commandEchoEnabled);
    }

    private void SendAt(PocketSerialCard card, string command, bool? drainEcho = null)
    {
        PocketSerialTestHelpers.SendAt(
            live!,
            command,
            pumpLive: true,
            commandEchoEnabled,
            drainEcho,
            () => DrainOneEcho(card));
        PocketSerialTestHelpers.UpdateCommandEcho(command, ref commandEchoEnabled);
    }

    private void DrainOneEcho(PocketSerialCard card)
    {
        PocketSerialLiveCard.WaitUntil(
            () => (card.Acia.PeekStatus() & Acia6551.StatusRdrf) != 0,
            live!,
            TimeSpan.FromMilliseconds(250));
        pendingGuest.Append((char)card.Acia.ReadData(sideEffectFree: false));
        card.Acia.WriteCommand(0x0B, sideEffectFree: false);
    }

    private string ReadGuestText(PocketSerialCard card, string token)
    {
        var builder = new StringBuilder(pendingGuest.ToString());
        pendingGuest.Clear();
        if (builder.ToString().Contains(token, StringComparison.Ordinal))
        {
            return builder.ToString();
        }

        PocketSerialLiveCard.WaitUntil(
            () =>
            {
                DrainGuest(card, builder);
                return builder.ToString().Contains(token, StringComparison.Ordinal);
            },
            live!);
        return builder.ToString();
    }

    private string ReadAvailableGuestText(PocketSerialCard card)
    {
        var builder = new StringBuilder(pendingGuest.ToString());
        pendingGuest.Clear();
        PocketSerialLiveCard.WaitUntil(
            () =>
            {
                DrainGuest(card, builder);
                return builder.ToString().Contains("OK", StringComparison.Ordinal)
                    || builder.ToString().Contains('0');
            },
            live!);
        DrainGuest(card, builder);
        return builder.ToString();
    }

    private void DrainGuest(PocketSerialCard card, StringBuilder builder)
    {
        while (true)
        {
            live?.Context.Pump();
            if ((card.Acia.PeekStatus() & Acia6551.StatusRdrf) == 0)
            {
                if (card.ReceiveFifoCount == 0 && !card.ReceiveShifterBusy)
                {
                    return;
                }

                live?.Context.PumpLive(card);
                if ((card.Acia.PeekStatus() & Acia6551.StatusRdrf) == 0)
                {
                    return;
                }
            }

            builder.Append((char)card.Acia.ReadData(sideEffectFree: false));
            card.Acia.WriteCommand(0x0B, sideEffectFree: false);
        }
    }

    private PocketSerialConfig HayesConfig(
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