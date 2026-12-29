// <copyright file="PocketSerialGuestValidationTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Net.Sockets;

using BadMango.Emulator.Core.Signaling;
using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Guest-program validation of PocketSerial loopback, flow control, and dual-slot isolation.
/// </summary>
[TestFixture]
public sealed class PocketSerialGuestValidationTests
{
    private const int Slot = 2;
    private const ulong PulseCycles = 255_121;
    private const int PulseTolerance = 8;
    private static readonly byte[] EchoPayload = [0x00, 0x0D, 0x8D, 0xFF, 0x41, 0x00, 0x0D];

    /// <summary>
    /// Verifies polled and interrupt-driven echo in raw and telnet modes.
    /// </summary>
    /// <param name="interrupt">Whether the guest uses the interrupt-driven echo program.</param>
    /// <param name="telnet">Whether the listener runs in telnet mode.</param>
    [Test]
    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    [TestCase(true, true)]
    public void Echo_PolledAndInterrupt_RawAndTelnet(bool interrupt, bool telnet)
    {
        using PocketSerialGuestMachine machine = CreateDefault(telnet ? "telnet" : "raw", telnet ? false : null);
        LoadEcho(machine, interrupt);
        WaitSetup(machine);
        if (telnet)
        {
            using TelnetTestClient client = ConnectTelnet(machine);
            WaitArrivalPulse(machine);
            WaitTelnetOffer(machine, client);
            client.Write(EchoPayload);
            machine.WaitUntil(
                () =>
                {
                    client.Pump();
                    return client.Data.Count >= EchoPayload.Length;
                },
                "telnet echo",
                () => Describe(machine, EchoPayload, [.. client.Data]));
            Assert.That(client.Data, Is.EqualTo(EchoPayload));
            return;
        }

        using TcpClient raw = ConnectRaw(machine);
        WaitArrivalPulse(machine);
        EchoOnce(machine, raw, EchoPayload);
    }

    /// <summary>
    /// Verifies telnet NVT filtering and NUL-after-CR stripping.
    /// </summary>
    [Test]
    public void Telnet_NvtFiltering_StripsNegotiationAndNulAfterCr()
    {
        using PocketSerialGuestMachine machine = CreateDefault("telnet");
        LoadEcho(machine, interrupt: false);
        WaitSetup(machine);
        using TelnetTestClient client = ConnectTelnet(machine);
        WaitArrivalPulse(machine);
        WaitTelnetOffer(machine, client);
        byte[] payload = [0x41, 0x0D, 0x00, 0x42, 0x00, 0x0D, 0x43];
        byte[] expected = [0x41, 0x0D, 0x42, 0x00, 0x0D, 0x43];
        client.WriteRaw([TelnetTestClient.TelnetIac, TelnetTestClient.TelnetDo, 0x01]);
        client.Write(payload);
        machine.WaitUntil(
            () =>
            {
                client.Pump();
                return TelnetTestClient.ContainsWontEcho(client.Negotiation) && client.Data.Count >= expected.Length;
            },
            "telnet NVT echo",
            () => Describe(machine, payload, [.. client.Data]));
        Assert.Multiple(() =>
        {
            Assert.That(TelnetTestClient.ContainsWontEcho(client.Negotiation), Is.True);
            Assert.That(client.Data, Is.EqualTo(expected));
        });
    }

    /// <summary>
    /// Verifies the guest records TDRE, RDRF, DSR, and DCD status bits.
    /// </summary>
    [Test]
    public void StatusBits_GuestReadsTdreRdrfDsrAndDcd()
    {
        using PocketSerialGuestMachine machine = CreateDefault();
        machine.LoadPolledProgram(PocketSerialGuestPrograms.StatusRecording(Slot));
        WaitSetup(machine);
        using TcpClient client = ConnectRaw(machine);
        WaitArrivalPulse(machine);
        PocketSerialCard card = machine.Card(Slot);

        IssueStatusCommand(machine, 0x01);
        Assert.That(machine.Read(PocketSerialGuestPrograms.IdleStatusAddress) & Acia6551.StatusTdre, Is.EqualTo(Acia6551.StatusTdre));

        PocketSerialTestHelpers.WriteAll(client.GetStream(), [0x41]);
        machine.WaitUntil(
            () => (card.Acia.PeekStatus() & Acia6551.StatusRdrf) != 0,
            "RDRF after $41",
            () => Describe(machine, [0x41], []));
        IssueStatusCommand(machine, 0x02);
        Assert.Multiple(() =>
        {
            Assert.That(machine.Read(PocketSerialGuestPrograms.StatusBeforeDataAddress) & Acia6551.StatusRdrf, Is.EqualTo(Acia6551.StatusRdrf));
            Assert.That(machine.Read(PocketSerialGuestPrograms.StatusAfterDataAddress) & Acia6551.StatusRdrf, Is.EqualTo(0));
        });

        IssueStatusCommand(machine, 0x01);
        byte idle = machine.Read(PocketSerialGuestPrograms.IdleStatusAddress);
        Assert.That(idle & (Acia6551.StatusDsr | Acia6551.StatusDcd), Is.EqualTo(0));

        card.OverrideModemLine(PocketSerialModemLine.Dcd, asserted: false);
        IssueStatusCommand(machine, 0x01);
        byte dcdDropped = machine.Read(PocketSerialGuestPrograms.IdleStatusAddress);
        Assert.Multiple(() =>
        {
            Assert.That(dcdDropped & Acia6551.StatusDsr, Is.EqualTo(Acia6551.StatusDsr));
            Assert.That(dcdDropped & Acia6551.StatusDcd, Is.EqualTo(0));
        });

        card.ReleaseLineOverrides();
        card.OverrideModemLine(PocketSerialModemLine.Cts, asserted: false);
        IssueStatusCommand(machine, 0x01);
        Assert.That(machine.Read(PocketSerialGuestPrograms.IdleStatusAddress) & Acia6551.StatusDcd, Is.EqualTo(Acia6551.StatusDcd));
        card.ReleaseLineOverrides();
    }

    /// <summary>
    /// Verifies <c>pulse-carrier</c> DSR timing on connect and disconnect.
    /// </summary>
    [Test]
    public void PulseCarrier_ConnectAndDisconnect_PulsesCardDsr()
    {
        using PocketSerialGuestMachine machine = CreateDefault();
        machine.LoadPolledProgram(PocketSerialGuestPrograms.StatusRecording(Slot));
        WaitSetup(machine);
        PocketSerialCard card = machine.Card(Slot);
        Assert.That(card.CardDsrAsserted, Is.True);
        IssueStatusCommand(machine, 0x01);
        Assert.That(machine.Read(PocketSerialGuestPrograms.IdleStatusAddress) & Acia6551.StatusDsr, Is.EqualTo(0));

        using TcpClient client = ConnectRaw(machine);
        PulseSample connect = ObservePulse(machine, card, "connect pulse");
        Assert.That(connect.DroppedBit6Set, Is.True);
        Assert.That(connect.RestoredBit6Clear, Is.True);
        Assert.That(card.CardDsrAsserted, Is.True);
        AssertPulseLength(connect);

        machine.WaitUntil(() => card.CardDsrAsserted, "session DSR", () => Describe(machine, [], []));
        for (int i = 0; i < 64; i++)
        {
            machine.Machine.Step();
            Assert.That(card.CardDsrAsserted, Is.True);
        }

        client.Close();
        PulseSample disconnect = ObservePulse(machine, card, "disconnect pulse");
        Assert.That(disconnect.DroppedBit6Set, Is.True);
        Assert.That(disconnect.RestoredBit6Clear, Is.True);
        AssertPulseLength(disconnect);
    }

    /// <summary>
    /// Verifies a guest DTR drop hangs up the TCP client.
    /// </summary>
    [Test]
    public void DtrHangup_GuestClearsDtr_ClosesClient()
    {
        using PocketSerialGuestMachine machine = CreateDefault();
        machine.LoadPolledProgram(PocketSerialGuestPrograms.DtrHangup(Slot));
        WaitSetup(machine);
        using TcpClient client = ConnectRaw(machine);
        WaitArrivalPulse(machine);
        HangupWithEot(machine, client);
        Assert.That(machine.Card(Slot).DtrAsserted, Is.False);
    }

    /// <summary>
    /// Verifies reconnect after a DTR hangup and after a client disconnect.
    /// </summary>
    [Test]
    public void Reconnect_AfterDtrHangupAndClientDisconnect_AcceptsNextClient()
    {
        using (PocketSerialGuestMachine machine = CreateDefault())
        {
            machine.LoadPolledProgram(PocketSerialGuestPrograms.DtrHangup(Slot));
            WaitSetup(machine);
            using (TcpClient first = ConnectRaw(machine))
            {
                WaitArrivalPulse(machine);
                HangupWithEot(machine, first);
            }

            WaitDisconnectPulse(machine);
            using (TcpClient rejected = ConnectRaw(machine))
            {
                machine.WaitUntil(() => PocketSerialTestHelpers.IsPeerClosed(rejected), "reject while DTR low", () => Describe(machine, [], []));
            }

            machine.Write(PocketSerialGuestPrograms.HangupResumeAddress, 0x01);
            machine.WaitUntil(
                () => machine.Read(PocketSerialGuestPrograms.HangupFlagAddress) == 0,
                "guest restore DTR",
                () => Describe(machine, [], []));
            using TcpClient second = ConnectRaw(machine);
            WaitArrivalPulse(machine);
            EchoOnce(machine, second, [0x42]);
        }

        using (PocketSerialGuestMachine machine = CreateDefault())
        {
            machine.LoadPolledProgram(PocketSerialGuestPrograms.DtrHangup(Slot));
            WaitSetup(machine);
            using (TcpClient first = ConnectRaw(machine))
            {
                WaitArrivalPulse(machine);
            }

            WaitDisconnectPulse(machine);
            using TcpClient second = ConnectRaw(machine);
            WaitArrivalPulse(machine);
            EchoOnce(machine, second, [0x42]);
        }
    }

    /// <summary>
    /// Verifies RTS flow control lowers RTS and still echoes a 1024-byte burst.
    /// </summary>
    [Test]
    public void RtsFlowControl_Burst_LowersRtsAndEchoesInOrder()
    {
        using PocketSerialGuestMachine machine = CreateDefault();
        machine.LoadInterruptProgram(PocketSerialGuestPrograms.InterruptEcho(Slot, slow: true, rtsFlow: true), Slot);
        WaitSetup(machine);
        using TcpClient client = ConnectRaw(machine);
        WaitArrivalPulse(machine);
        byte[] payload = BurstPayload();
        PocketSerialTestHelpers.WriteAll(client.GetStream(), payload);
        var received = new List<byte>();
        bool rtsDropped = false;
        machine.WaitUntil(
            () =>
            {
                PocketSerialTestHelpers.ReadAvailable(client, received.Add);
                if (!machine.Card(Slot).RtsAsserted)
                {
                    rtsDropped = true;
                }

                return received.Count >= payload.Length;
            },
            "RTS flow echo",
            () => Describe(machine, payload, received));
        Assert.Multiple(() =>
        {
            Assert.That(received, Is.EqualTo(payload));
            Assert.That(rtsDropped, Is.True);
        });
    }

    /// <summary>
    /// Verifies XON/XOFF flow control emits <c>$13</c> then <c>$11</c> and echoes payload in order.
    /// </summary>
    [Test]
    public void XonXoff_Burst_PausesOnXoffAndEchoesPayload()
    {
        using PocketSerialGuestMachine machine = CreateDefault();
        machine.LoadInterruptProgram(PocketSerialGuestPrograms.InterruptEcho(Slot, slow: true, xonFlow: true), Slot);
        WaitSetup(machine);
        using TcpClient client = ConnectRaw(machine);
        WaitArrivalPulse(machine);
        byte[] payload = BurstPayload();
        var received = new List<byte>();
        var echoed = new List<byte>();
        int sent = 0;
        bool paused = false;
        bool sawXoff = false;
        bool sawXonAfterXoff = false;
        machine.WaitUntil(
            () =>
            {
                PocketSerialTestHelpers.ReadAvailable(client, received.Add);
                foreach (byte value in received)
                {
                    if (value == 0x13)
                    {
                        paused = true;
                        sawXoff = true;
                        continue;
                    }

                    if (value == 0x11)
                    {
                        paused = false;
                        if (sawXoff)
                        {
                            sawXonAfterXoff = true;
                        }

                        continue;
                    }

                    echoed.Add(value);
                }

                received.Clear();
                if (!paused && sent < payload.Length && (sent - echoed.Count) < 240)
                {
                    PocketSerialTestHelpers.WriteAll(client.GetStream(), [payload[sent]]);
                    sent++;
                }

                return echoed.Count >= payload.Length && sawXonAfterXoff;
            },
            "XON/XOFF echo",
            () => Describe(machine, payload[..sent], echoed));
        Assert.Multiple(() =>
        {
            Assert.That(echoed, Is.EqualTo(payload));
            Assert.That(sawXoff, Is.True);
            Assert.That(sawXonAfterXoff, Is.True);
        });
    }

    /// <summary>
    /// Verifies two PocketSerial cards keep registers, DIP, IRQ, and guest traffic isolated.
    /// </summary>
    [Test]
    public void DualSlot_IndependentRegistersDipIrqAndGuestTraffic()
    {
        using PocketSerialGuestMachine machine = PocketSerialGuestMachine.Create(
        [
            PocketSerialGuestMachine.LoopbackCard(1, interruptsEnabled: false, stopBits: 2),
            PocketSerialGuestMachine.DefaultTcpListenerCard(2),
        ]);

        machine.IoWrite(PocketSerialGuestPrograms.ControlAddress(1), 0x1E);
        machine.IoWrite(PocketSerialGuestPrograms.CommandAddress(1), 0x0B);
        machine.IoWrite(PocketSerialGuestPrograms.ControlAddress(2), 0x16);
        machine.IoWrite(PocketSerialGuestPrograms.CommandAddress(2), 0x09);
        Assert.Multiple(() =>
        {
            Assert.That(machine.IoRead(PocketSerialGuestPrograms.ControlAddress(1)), Is.EqualTo(0x1E));
            Assert.That(machine.IoRead(PocketSerialGuestPrograms.CommandAddress(1)), Is.EqualTo(0x0B));
            Assert.That(machine.IoRead(PocketSerialGuestPrograms.ControlAddress(2)), Is.EqualTo(0x16));
            Assert.That(machine.IoRead(PocketSerialGuestPrograms.CommandAddress(2)), Is.EqualTo(0x09));
        });

        machine.IoWrite(PocketSerialGuestPrograms.ControlAddress(1), 0x1A);
        Assert.That(machine.IoRead(PocketSerialGuestPrograms.ControlAddress(2)), Is.EqualTo(0x16));
        machine.IoWrite(PocketSerialGuestPrograms.CommandAddress(2), 0x0B);
        Assert.That(machine.IoRead(PocketSerialGuestPrograms.CommandAddress(1)), Is.EqualTo(0x0B));

        Assert.That(machine.IoRead(PocketSerialGuestPrograms.DipSw2Address(1)), Is.EqualTo(0xAA));
        Assert.That(machine.IoRead(PocketSerialGuestPrograms.DipSw2Address(2)), Is.EqualTo(0x2A));

        int slot1Id = machine.DeviceId(1);
        int slot2Id = machine.DeviceId(2);
        Assert.That(slot1Id, Is.Not.EqualTo(slot2Id));

        var assertedIds = new List<int>();
        machine.Machine.Signals.SignalChanged += (line, asserted, id, _) =>
        {
            if (line == SignalLine.IRQ && asserted)
            {
                assertedIds.Add(id);
            }
        };

        machine.IoWrite(PocketSerialGuestPrograms.ControlAddress(1), 0x1E);
        machine.IoWrite(PocketSerialGuestPrograms.CommandAddress(1), 0x09);
        machine.IoWrite(PocketSerialGuestPrograms.ControlAddress(2), 0x1E);
        machine.IoWrite(PocketSerialGuestPrograms.CommandAddress(2), 0x09);
        Assert.That(machine.Card(1).InjectReceivedByte(0x11), Is.True);
        Assert.That(machine.Card(2).InjectReceivedByte(0x22), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(machine.Card(1).Acia.PeekStatus() & Acia6551.StatusIrq, Is.EqualTo(Acia6551.StatusIrq));
            Assert.That(machine.Card(1).InterruptsEnabled, Is.False);
            Assert.That(assertedIds, Does.Contain(slot2Id));
            Assert.That(assertedIds, Does.Not.Contain(slot1Id));
            Assert.That(machine.Machine.Signals.IsAsserted(SignalLine.IRQ), Is.True);
        });

        machine.Card(1).Acia.ReadStatus(sideEffectFree: false);
        Assert.That(machine.Machine.Signals.IsAsserted(SignalLine.IRQ), Is.True);
        machine.Card(2).Acia.ReadStatus(sideEffectFree: false);
        Assert.That(machine.Machine.Signals.IsAsserted(SignalLine.IRQ), Is.False);
        machine.Card(1).Acia.ReadData(sideEffectFree: false);
        machine.Card(2).Acia.ReadData(sideEffectFree: false);

        machine.LoadInterruptProgram(PocketSerialGuestPrograms.DualSlot(), slot: 2);
        WaitSetup(machine);
        using TcpClient client = ConnectRaw(machine);
        WaitArrivalPulse(machine);
        PocketSerialTestHelpers.WriteAll(client.GetStream(), [0x51, 0x52, 0x53]);
        var echoed = new List<byte>();
        machine.WaitUntil(
            () =>
            {
                PocketSerialTestHelpers.ReadAvailable(client, echoed.Add);
                return machine.Read(PocketSerialGuestPrograms.Slot1StoreAddress) == 0xA1
                    && machine.Read((ushort)(PocketSerialGuestPrograms.Slot1StoreAddress + 1)) == 0xA2
                    && machine.Read((ushort)(PocketSerialGuestPrograms.Slot1StoreAddress + 2)) == 0xA3
                    && echoed.Count >= 3;
            },
            "dual-slot guest traffic",
            () => Describe(machine, [0x51, 0x52, 0x53], echoed));
        Assert.That(echoed, Is.EqualTo(new byte[] { 0x51, 0x52, 0x53 }));

        machine.IoWrite(PocketSerialGuestPrograms.CommandAddress(2), 0x09);
        Assert.That(machine.Card(2).InjectReceivedByte(0x33), Is.True);
        Assert.That(machine.Machine.Signals.IsAsserted(SignalLine.IRQ), Is.True);
        machine.Machine.Reset();
        Assert.That(machine.Machine.Signals.IsAsserted(SignalLine.IRQ), Is.False);

        machine.IoWrite(PocketSerialGuestPrograms.CommandAddress(2), 0x09);
        Assert.That(machine.Card(2).InjectReceivedByte(0x44), Is.True);
        Assert.That(machine.Machine.Signals.IsAsserted(SignalLine.IRQ), Is.True);
        var signals = machine.Machine.Signals;
        machine.Dispose();
        Assert.That(signals.IsAsserted(SignalLine.IRQ), Is.False);
    }

    /// <summary>
    /// Verifies slot 1 and slot 2 exchange bytes through a cross-wired pair.
    /// </summary>
    /// <param name="interrupt">Whether both slots receive through interrupt rings.</param>
    [Test]
    [TestCase(false)]
    [TestCase(true)]
    public void CrossWired_Slot1AndSlot2_ExchangeBytes(bool interrupt)
    {
        var factory = new CrossWiredSerialTransportFactory();
        object config = new
        {
            firmware = "stub",
            transport = new { kind = "loopback" },
            loopback = new { crossLines = false },
        };
        using PocketSerialGuestMachine machine = PocketSerialGuestMachine.Create(
            [],
            built =>
            {
                built.InsertSlotCard(
                    1,
                    PocketSerialCard.FromProfileConfig(
                        PocketSerialGuestMachine.ConfigElement(config),
                        logger: null,
                        factory,
                        cpuClockHz: PocketSerialGuestMachine.CpuClockHz));
                built.InsertSlotCard(
                    2,
                    PocketSerialCard.FromProfileConfig(
                        PocketSerialGuestMachine.ConfigElement(config),
                        logger: null,
                        factory,
                        cpuClockHz: PocketSerialGuestMachine.CpuClockHz));
            });

        LoadCrossWired(machine, interrupt);
        machine.Machine.Cpu.Reset();
        WaitSetup(machine);
        machine.WaitUntil(
            () => machine.Read(PocketSerialGuestPrograms.Slot1StoreAddress) == 0xB1
                && machine.Read((ushort)(PocketSerialGuestPrograms.Slot1StoreAddress + 1)) == 0xB2
                && machine.Read((ushort)(PocketSerialGuestPrograms.Slot1StoreAddress + 2)) == 0xB3
                && machine.Read(PocketSerialGuestPrograms.Slot2StoreAddress) == 0xA1
                && machine.Read((ushort)(PocketSerialGuestPrograms.Slot2StoreAddress + 1)) == 0xA2
                && machine.Read((ushort)(PocketSerialGuestPrograms.Slot2StoreAddress + 2)) == 0xA3,
            "cross-wired stores",
            () => Describe(machine, [0xA1, 0xA2, 0xA3, 0xB1, 0xB2, 0xB3], []));
    }

    private static PocketSerialGuestMachine CreateDefault(string mode = "raw", bool? stripNullAfterCr = null)
        => PocketSerialGuestMachine.Create([PocketSerialGuestMachine.DefaultTcpListenerCard(Slot, mode, stripNullAfterCr)]);

    private static void LoadEcho(PocketSerialGuestMachine machine, bool interrupt)
    {
        if (interrupt)
        {
            machine.LoadInterruptProgram(PocketSerialGuestPrograms.InterruptEcho(Slot), Slot);
            return;
        }

        machine.LoadPolledProgram(PocketSerialGuestPrograms.PolledEcho(Slot));
    }

    private static void LoadCrossWired(PocketSerialGuestMachine machine, bool interrupt)
    {
        if (interrupt)
        {
            machine.LoadInterruptVectors(PocketSerialGuestPrograms.HandlerChainAddress);
            machine.WriteBytes(PocketSerialGuestPrograms.HandlerAddress, PocketSerialGuestPrograms.Handler(1));
            machine.WriteBytes(
                PocketSerialGuestPrograms.Slot2HandlerAddress,
                PocketSerialGuestPrograms.Handler(2, PocketSerialGuestPrograms.SecondRingHeadAddress, 0x05));
            machine.WriteBytes(PocketSerialGuestPrograms.HandlerChainAddress, PocketSerialGuestPrograms.HandlerChain());
        }
        else
        {
            machine.WriteIrqAndResetVectors();
        }

        machine.WriteBytes(PocketSerialGuestPrograms.ProgramAddress, PocketSerialGuestPrograms.CrossWired(interrupt));
    }

    private static void WaitSetup(PocketSerialGuestMachine machine)
        => machine.WaitUntil(
            () => machine.Read(PocketSerialGuestPrograms.SetupFlagAddress) == PocketSerialGuestPrograms.SetupDone,
            "guest setup",
            () => Describe(machine, [], []));

    private static TcpClient ConnectRaw(PocketSerialGuestMachine machine)
        => PocketSerialTestHelpers.ConnectLoopback(((TcpListenerSerialTransport)machine.Card(Slot).Transport).BoundPort);

    private static TelnetTestClient ConnectTelnet(PocketSerialGuestMachine machine)
        => TelnetTestClient.Connect(((TcpListenerSerialTransport)machine.Card(Slot).Transport).BoundPort, answerBinary: false);

    private static void WaitTelnetOffer(PocketSerialGuestMachine machine, TelnetTestClient client)
        => machine.WaitUntil(
            () =>
            {
                client.Pump();
                return client.BinaryOffer.Count >= 6;
            },
            "telnet binary offer",
            () => Describe(machine, [], [.. client.Data]));

    private static void WaitDisconnectPulse(PocketSerialGuestMachine machine)
    {
        machine.WaitUntil(() => !machine.Card(Slot).CardDsrAsserted, "disconnect drop", () => Describe(machine, [], []));
        machine.WaitUntil(() => machine.Card(Slot).CardDsrAsserted, "disconnect restore", () => Describe(machine, [], []));
    }

    private static void WaitArrivalPulse(PocketSerialGuestMachine machine)
    {
        bool dropped = false;
        machine.WaitUntil(
            () =>
            {
                if (!((TcpListenerSerialTransport)machine.Card(Slot).Transport).HasClient)
                {
                    return false;
                }

                if (!machine.Card(Slot).CardDsrAsserted)
                {
                    dropped = true;
                }

                return dropped && machine.Card(Slot).CardDsrAsserted;
            },
            "arrival pulse",
            () => Describe(machine, [], []));
    }

    private static PulseSample ObservePulse(PocketSerialGuestMachine machine, PocketSerialCard card, string wait)
    {
        machine.WaitUntil(
            () => ((TcpListenerSerialTransport)card.Transport).HasClient || !card.CardDsrAsserted,
            $"{wait} start",
            () => Describe(machine, [], []));
        machine.WaitUntil(() => !card.CardDsrAsserted, $"{wait} drop", () => Describe(machine, [], []));
        ulong dropAt = (ulong)machine.Machine.Scheduler.Now;
        ulong restoreAt = 0;
        machine.Write(PocketSerialGuestPrograms.StatusAckAddress, 0);
        machine.Write(PocketSerialGuestPrograms.StatusCommandAddress, 0x01);
        machine.WaitUntil(
            () =>
            {
                if (card.CardDsrAsserted && restoreAt == 0)
                {
                    restoreAt = (ulong)machine.Machine.Scheduler.Now;
                }

                return machine.Read(PocketSerialGuestPrograms.StatusAckAddress) == 0x01;
            },
            $"{wait} dropped status",
            () => Describe(machine, [], []));
        bool droppedBit6Set = (machine.Read(PocketSerialGuestPrograms.IdleStatusAddress) & Acia6551.StatusDsr) != 0;
        machine.WaitUntil(
            () =>
            {
                if (card.CardDsrAsserted && restoreAt == 0)
                {
                    restoreAt = (ulong)machine.Machine.Scheduler.Now;
                }

                return card.CardDsrAsserted;
            },
            $"{wait} restore",
            () => Describe(machine, [], []));
        IssueStatusCommand(machine, 0x01);
        bool restoredBit6Clear = (machine.Read(PocketSerialGuestPrograms.IdleStatusAddress) & Acia6551.StatusDsr) == 0;
        return new PulseSample(dropAt, restoreAt, droppedBit6Set, restoredBit6Clear);
    }

    private static void AssertPulseLength(PulseSample sample)
    {
        ulong length = sample.RestoreAt - sample.DropAt;
        Assert.That(length, Is.EqualTo(PulseCycles).Within(PulseTolerance));
    }

    private static void IssueStatusCommand(PocketSerialGuestMachine machine, byte command)
    {
        machine.Write(PocketSerialGuestPrograms.StatusAckAddress, 0);
        machine.Write(PocketSerialGuestPrograms.StatusCommandAddress, command);
        machine.WaitUntil(
            () => machine.Read(PocketSerialGuestPrograms.StatusAckAddress) == command,
            $"status command ${command:X2}",
            () => Describe(machine, [], []));
    }

    private static void EchoOnce(PocketSerialGuestMachine machine, TcpClient client, byte[] payload)
    {
        var received = new List<byte>();
        PocketSerialTestHelpers.WriteAll(client.GetStream(), payload);
        machine.WaitUntil(
            () =>
            {
                PocketSerialTestHelpers.ReadAvailable(client, received.Add);
                return received.Count >= payload.Length;
            },
            "echo payload",
            () => Describe(machine, payload, received));
        Assert.That(received, Is.EqualTo(payload));
    }

    private static void HangupWithEot(PocketSerialGuestMachine machine, TcpClient client)
    {
        EchoOnce(machine, client, [0x41]);
        PocketSerialTestHelpers.WriteAll(client.GetStream(), [0x04]);
        machine.WaitUntil(
            () => PocketSerialTestHelpers.IsPeerClosed(client),
            "DTR hangup close",
            () => Describe(machine, [0x04], []));
    }

    private static byte[] BurstPayload()
    {
        byte[] payload = new byte[1024];
        for (int i = 0; i < payload.Length; i++)
        {
            payload[i] = (byte)(0x41 + (i % 26));
        }

        return payload;
    }

    private static string Describe(PocketSerialGuestMachine machine, IReadOnlyList<byte> sent, IReadOnlyList<byte> received)
    {
        PocketSerialCard card = machine.Card(Slot);
        return $"sent={Format(sent)} received={Format(received)} status=${card.Acia.PeekStatus():X2} dsr={card.CardDsrAsserted} rts={card.RtsAsserted} dtr={card.DtrAsserted} head=${machine.Read(PocketSerialGuestPrograms.RingHeadAddress):X2} tail=${machine.Read(PocketSerialGuestPrograms.RingTailAddress):X2}";
    }

    private static string Format(IReadOnlyList<byte> bytes)
    {
        if (bytes.Count == 0)
        {
            return "[]";
        }

        int take = Math.Min(bytes.Count, 24);
        string body = string.Join(" ", bytes.Take(take).Select(value => $"${value:X2}"));
        return bytes.Count > take ? $"[{body} ... {bytes.Count} bytes]" : $"[{body}]";
    }

    private readonly record struct PulseSample(ulong DropAt, ulong RestoreAt, bool DroppedBit6Set, bool RestoredBit6Clear);
}