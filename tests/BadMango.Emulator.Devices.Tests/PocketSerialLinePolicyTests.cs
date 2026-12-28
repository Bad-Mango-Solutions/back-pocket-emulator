// <copyright file="PocketSerialLinePolicyTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Interfaces.Signaling;
using BadMango.Emulator.Core.Signaling;

/// <summary>
/// Synthetic tests for PocketSerial modem-side line-state policies.
/// </summary>
[TestFixture]
public sealed class PocketSerialLinePolicyTests
{
    private const double CpuClockHz = 1_020_484;

    /// <summary>
    /// Verifies <c>transport-default</c> maps each transport kind onto the §9.3 policy.
    /// </summary>
    /// <param name="kind">The transport kind.</param>
    /// <param name="expected">The resolved policy name.</param>
    [TestCase("null", "null")]
    [TestCase("local-ready", "hold-carrier")]
    [TestCase("loopback", "hold-carrier")]
    [TestCase("printer-sink", "hold-carrier")]
    [TestCase("tcp-listener", "pulse-carrier")]
    [TestCase("tcp-client", "follow-session")]
    [TestCase("hayes", "follow-session")]
    [TestCase("host-serial", "follow-session")]
    public void TransportDefault_MapsKindToSection93Policy(string kind, string expected)
    {
        using var card = new PocketSerialCard(Config(kind));
        Assert.That(card.ResolvedLinePolicy, Is.EqualTo(expected));
    }

    /// <summary>
    /// Verifies an explicit <c>linePolicy</c> overrides the transport default.
    /// </summary>
    [Test]
    public void ExplicitLinePolicy_OverridesTransportDefault()
    {
        var config = Config("tcp-listener");
        config.LinePolicy = "follow-session";
        using var card = new PocketSerialCard(config);
        Assert.That(card.ResolvedLinePolicy, Is.EqualTo("follow-session"));
    }

    /// <summary>
    /// Verifies each policy produces the §9.3 modem-side lines for idle, arrival, session, and disconnect.
    /// </summary>
    /// <param name="policy">The line policy.</param>
    /// <param name="idleDsr">Idle modem DSR.</param>
    /// <param name="arrivalDsr">Arrival modem DSR after the pulse, or during arrival when no pulse drops carrier.</param>
    /// <param name="sessionDsr">Session modem DSR.</param>
    /// <param name="disconnectDsr">Disconnect modem DSR before any restore pulse.</param>
    [TestCase("hold-carrier", true, true, true, true)]
    [TestCase("follow-session", false, true, true, false)]
    [TestCase("pulse-carrier", true, true, true, false)]
    public void Policy_IdleArrivalSessionDisconnect_MatchSection93(
        string policy,
        bool idleDsr,
        bool arrivalDsr,
        bool sessionDsr,
        bool disconnectDsr)
    {
        using var harness = PolicyHarness.Create(policy);
        AssertModemLines(harness.Card, idleDsr, idleDsr, policy != "null", ri: false);

        harness.Card.NotifyInboundArrival();
        harness.Pump();
        if (policy == "pulse-carrier")
        {
            Assert.Multiple(() =>
            {
                Assert.That(harness.Card.ModemDsrAsserted, Is.False);
                Assert.That(harness.Card.ModemDcdAsserted, Is.False);
                Assert.That(harness.Card.ModemCtsAsserted, Is.True);
                Assert.That(harness.Card.RiAsserted, Is.True);
            });
            harness.AdvancePulse();
        }

        Assert.That(harness.Card.ModemDsrAsserted, Is.EqualTo(arrivalDsr));
        Assert.That(harness.Card.ModemDcdAsserted, Is.EqualTo(arrivalDsr));
        Assert.That(harness.Card.ModemCtsAsserted, Is.True);

        harness.Card.NotifySessionUp();
        harness.Pump();
        AssertModemLines(harness.Card, sessionDsr, sessionDsr, cts: true, ri: false);

        harness.Card.NotifyRemoteDisconnect();
        harness.Pump();
        Assert.That(harness.Card.ModemDsrAsserted, Is.EqualTo(disconnectDsr));
        Assert.That(harness.Card.ModemDcdAsserted, Is.EqualTo(disconnectDsr));
        Assert.That(harness.Card.ModemCtsAsserted, Is.True);
        Assert.That(harness.Card.RiAsserted, Is.False);
    }

    /// <summary>
    /// Verifies the null transport default leaves every modem-side line down, including CTS.
    /// </summary>
    [Test]
    public void NullTransport_LeavesAllModemLinesDown()
    {
        using var card = new PocketSerialCard(Config("null"));
        Assert.Multiple(() =>
        {
            Assert.That(card.ResolvedLinePolicy, Is.EqualTo("null"));
            Assert.That(card.ModemDsrAsserted, Is.False);
            Assert.That(card.ModemDcdAsserted, Is.False);
            Assert.That(card.ModemCtsAsserted, Is.False);
            Assert.That(card.RiAsserted, Is.False);
        });
    }

    /// <summary>
    /// Verifies modem CTS stays asserted for every policy except <c>null</c>.
    /// </summary>
    /// <param name="kind">The transport kind.</param>
    [TestCase("local-ready")]
    [TestCase("loopback")]
    [TestCase("tcp-listener")]
    [TestCase("tcp-client")]
    [TestCase("hayes")]
    [TestCase("host-serial")]
    [TestCase("printer-sink")]
    public void ModemCts_StaysAsserted_ExceptNull(string kind)
    {
        using var harness = PolicyHarness.Create(Config(kind));
        Assert.That(harness.Card.ModemCtsAsserted, Is.True);
        harness.Card.NotifyInboundArrival();
        harness.Pump();
        harness.AdvancePulse();
        harness.Card.NotifySessionUp();
        harness.Pump();
        harness.Card.NotifyRemoteDisconnect();
        harness.Pump();
        Assert.That(harness.Card.ModemCtsAsserted, Is.True);
    }

    /// <summary>
    /// Verifies <c>local-ready</c> with <c>proline-ssc</c> keeps card DSR asserted and status bits 5 and 6 clear.
    /// </summary>
    [Test]
    public void LocalReady_ProlineSsc_KeepsCardDsrAndDcdAsserted()
    {
        var config = Config("local-ready");
        config.Cable = "proline-ssc";
        using var card = new PocketSerialCard(config);
        byte status = card.Acia.PeekStatus();
        Assert.Multiple(() =>
        {
            Assert.That(card.CardDsrAsserted, Is.True);
            Assert.That(card.CardDcdAsserted, Is.True);
            Assert.That(status & Acia6551.StatusDsr, Is.EqualTo(0));
            Assert.That(status & Acia6551.StatusDcd, Is.EqualTo(0));
            Assert.That(card.ModemCtsAsserted, Is.True);
        });
    }

    /// <summary>
    /// Verifies idle <c>tcp-listener</c> with <c>pulse-carrier</c> and <c>proline-ssc</c> keeps card DSR asserted.
    /// </summary>
    [Test]
    public void TcpListenerIdle_PulseCarrierProlineSsc_KeepsCardDsrAndDcdAsserted()
    {
        var config = Config("tcp-listener");
        config.Cable = "proline-ssc";
        using var card = new PocketSerialCard(config);
        byte status = card.Acia.PeekStatus();
        Assert.Multiple(() =>
        {
            Assert.That(card.ResolvedLinePolicy, Is.EqualTo("pulse-carrier"));
            Assert.That(card.CardDsrAsserted, Is.True);
            Assert.That(card.CardDcdAsserted, Is.True);
            Assert.That(status & Acia6551.StatusDsr, Is.EqualTo(0));
            Assert.That(status & Acia6551.StatusDcd, Is.EqualTo(0));
            Assert.That(card.ModemCtsAsserted, Is.True);
        });
    }

    /// <summary>
    /// Verifies inbound arrival under <c>pulse-carrier</c> pulses card DSR for <c>ringPulseMs</c> of emulated time.
    /// </summary>
    [Test]
    public void PulseCarrier_InboundArrival_PulsesCardDsrForRingPulseMs()
    {
        var config = Config("tcp-listener");
        config.Cable = "proline-ssc";
        config.RingPulseMs = 10;
        using var harness = PolicyHarness.Create(config);
        harness.Card.Acia.WriteCommand(0x01, sideEffectFree: false);
        var irq = new List<bool>();
        harness.Card.IrqStateChanged += irq.Add;

        harness.Card.NotifyInboundArrival();
        harness.Pump();
        Assert.Multiple(() =>
        {
            Assert.That(harness.Card.ModemDcdAsserted, Is.False);
            Assert.That(harness.Card.CardDsrAsserted, Is.False);
            Assert.That(harness.Card.RiAsserted, Is.True);
            Assert.That(harness.Card.Acia.PeekStatus() & Acia6551.StatusDsr, Is.EqualTo(Acia6551.StatusDsr));
            Assert.That(irq, Does.Contain(true));
        });

        ulong pulseCycles = PulseCycles(config.RingPulseMs);
        harness.Scheduler.Advance(pulseCycles - 1);
        Assert.That(harness.Card.CardDsrAsserted, Is.False);

        harness.Scheduler.Advance(1);
        Assert.Multiple(() =>
        {
            Assert.That(harness.Card.ModemDcdAsserted, Is.True);
            Assert.That(harness.Card.CardDsrAsserted, Is.True);
            Assert.That(harness.Card.RiAsserted, Is.False);
            Assert.That(harness.Card.Acia.PeekStatus() & Acia6551.StatusDsr, Is.EqualTo(0));
        });
    }

    /// <summary>
    /// Verifies disconnect under <c>pulse-carrier</c> drops card DSR, then idle restores it after one pulse.
    /// </summary>
    [Test]
    public void PulseCarrier_Disconnect_DropsCardDsrThenIdleRestoresIt()
    {
        var config = Config("tcp-listener");
        config.Cable = "proline-ssc";
        config.RingPulseMs = 10;
        using var harness = PolicyHarness.Create(config);
        harness.Card.NotifySessionUp();
        harness.Pump();
        Assert.That(harness.Card.CardDsrAsserted, Is.True);

        harness.Card.NotifyRemoteDisconnect();
        harness.Pump();
        Assert.Multiple(() =>
        {
            Assert.That(harness.Card.ModemDcdAsserted, Is.False);
            Assert.That(harness.Card.CardDsrAsserted, Is.False);
        });

        harness.AdvancePulse();
        Assert.Multiple(() =>
        {
            Assert.That(harness.Card.ModemDcdAsserted, Is.True);
            Assert.That(harness.Card.CardDsrAsserted, Is.True);
            Assert.That(harness.Card.Acia.PeekStatus() & Acia6551.StatusDsr, Is.EqualTo(0));
        });
    }

    /// <summary>
    /// Verifies unread FIFO bytes are discarded on modem-side DCD loss under <c>follow-session</c>.
    /// </summary>
    [Test]
    public void FollowSession_DcdLoss_DiscardsUnreadFifoBytes()
    {
        using var harness = PolicyHarness.Create("follow-session");
        harness.Card.NotifySessionUp();
        harness.Pump();
        harness.Card.PostReceive(0x41);
        harness.Pump();
        Assert.That(harness.Card.ReceiveFifoCount, Is.EqualTo(1));

        harness.Card.NotifyRemoteDisconnect();
        harness.Pump();
        Assert.That(harness.Card.ReceiveFifoCount, Is.EqualTo(0));
    }

    /// <summary>
    /// Verifies unread FIFO bytes are discarded on modem-side DCD loss under <c>pulse-carrier</c>.
    /// </summary>
    [Test]
    public void PulseCarrier_DcdLoss_DiscardsUnreadFifoBytes()
    {
        using var harness = PolicyHarness.Create("pulse-carrier");
        harness.Card.NotifySessionUp();
        harness.Pump();
        harness.Card.PostReceive(0x42);
        harness.Pump();
        Assert.That(harness.Card.ReceiveFifoCount, Is.EqualTo(1));

        harness.Card.NotifyRemoteDisconnect();
        harness.Pump();
        Assert.That(harness.Card.ReceiveFifoCount, Is.EqualTo(0));
    }

    /// <summary>
    /// Verifies Hayes command-mode protection keeps FIFO bytes when modem-side DCD is down.
    /// </summary>
    [Test]
    public void HayesCommandModeProtection_DoesNotDiscardFifoOnDcdLoss()
    {
        using var harness = PolicyHarness.Create("follow-session");
        harness.Card.NotifySessionUp();
        harness.Pump();
        harness.Card.SetCommandModeProtection(true);
        harness.Card.PostReceive(0x4F);
        harness.Pump();
        Assert.That(harness.Card.ReceiveFifoCount, Is.EqualTo(1));

        harness.Card.NotifyRemoteDisconnect();
        harness.Pump();
        Assert.Multiple(() =>
        {
            Assert.That(harness.Card.ModemDcdAsserted, Is.False);
            Assert.That(harness.Card.ReceiveFifoCount, Is.EqualTo(1));
            Assert.That(harness.Card.CommandModeProtection, Is.True);
        });
    }

    /// <summary>
    /// Verifies policy state and pulse timers are per card.
    /// </summary>
    [Test]
    public void PolicyStateAndPulseTimers_ArePerCard()
    {
        var firstConfig = Config("tcp-listener");
        firstConfig.RingPulseMs = 10;
        var secondConfig = Config("tcp-listener");
        secondConfig.RingPulseMs = 10;
        using var first = PolicyHarness.Create(firstConfig);
        using var second = PolicyHarness.Create(secondConfig);

        first.Card.NotifyInboundArrival();
        first.Pump();
        Assert.Multiple(() =>
        {
            Assert.That(first.Card.ModemDcdAsserted, Is.False);
            Assert.That(first.Card.RiAsserted, Is.True);
            Assert.That(second.Card.ModemDcdAsserted, Is.True);
            Assert.That(second.Card.RiAsserted, Is.False);
        });

        first.AdvancePulse();
        Assert.Multiple(() =>
        {
            Assert.That(first.Card.ModemDcdAsserted, Is.True);
            Assert.That(second.Card.ModemDcdAsserted, Is.True);
        });
    }

    /// <summary>
    /// Verifies debug line override and release restore policy lines through the cable mapping.
    /// </summary>
    [Test]
    public void OverrideAndRelease_ForceThenRestorePolicyLines()
    {
        using var card = new PocketSerialCard(Config("local-ready"));
        card.OverrideModemLine(PocketSerialModemLine.Cts, asserted: false);
        Assert.That(card.ModemCtsAsserted, Is.False);

        card.ReleaseLineOverrides();
        Assert.That(card.ModemCtsAsserted, Is.True);
        Assert.That(card.ModemDcdAsserted, Is.True);
    }

    /// <summary>
    /// Verifies session-up during a pulse-carrier arrival keeps the carrier drop until the pulse expires.
    /// </summary>
    [Test]
    public void PulseCarrier_SessionUpDuringArrival_KeepsPulseUntilTimer()
    {
        var config = Config("tcp-listener");
        config.RingPulseMs = 10;
        using var harness = PolicyHarness.Create(config);
        harness.Card.NotifyInboundArrival();
        harness.Card.NotifySessionUp();
        harness.Pump();
        Assert.That(harness.Card.ModemDcdAsserted, Is.False);

        harness.AdvancePulse();
        Assert.That(harness.Card.ModemDcdAsserted, Is.True);
    }

    /// <summary>
    /// Verifies a caller byte posted after arrival in the same drain is kept.
    /// </summary>
    [Test]
    public void PulseCarrier_ArrivalThenReceive_KeepsCallerByte()
    {
        using var harness = PolicyHarness.Create("pulse-carrier");
        harness.Card.NotifyInboundArrival();
        harness.Card.PostReceive(0x41);
        harness.Pump();
        Assert.That(harness.Card.ReceiveFifoCount, Is.EqualTo(1));
    }

    /// <summary>
    /// Verifies <c>proline-ssc</c> carrier loss discards FIFO bytes before the receive shifter can take them.
    /// </summary>
    [Test]
    public void FollowSession_ProlineSsc_DcdLoss_DoesNotDeliverStaleFifoByte()
    {
        var config = Config("local-ready");
        config.LinePolicy = "follow-session";
        config.Cable = "proline-ssc";
        using var harness = PolicyHarness.Create(config);
        harness.Card.Acia.WriteCommand(0x0B, sideEffectFree: false);
        harness.Card.NotifySessionUp();
        harness.Pump();
        harness.Card.PostReceive(0x55);
        harness.Card.NotifyRemoteDisconnect();
        harness.Pump();
        harness.AdvanceReceive();
        Assert.Multiple(() =>
        {
            Assert.That(harness.Card.ReceiveFifoCount, Is.EqualTo(0));
            Assert.That(harness.Card.Acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(0));
        });
    }

    /// <summary>
    /// Verifies a debug override survives a later transport line post until release.
    /// </summary>
    [Test]
    public void OverrideModemLine_SurvivesPostLinesUntilRelease()
    {
        using var card = new PocketSerialCard(Config("local-ready"));
        card.OverrideModemLine(PocketSerialModemLine.Cts, asserted: false);
        card.PostLines(SerialLineState.HoldCarrier);
        Assert.That(card.ModemCtsAsserted, Is.False);

        card.ReleaseLineOverrides();
        Assert.That(card.ModemCtsAsserted, Is.True);
    }

    /// <summary>
    /// Verifies a policy DSR transition raises the ACIA transition interrupt when DTR is on.
    /// </summary>
    [Test]
    public void PolicyDsrTransition_RaisesAciaTransitionInterrupt()
    {
        using var harness = PolicyHarness.Create("follow-session");
        harness.Card.Acia.WriteCommand(0x01, sideEffectFree: false);
        var irq = new List<bool>();
        harness.Card.IrqStateChanged += irq.Add;

        harness.Card.NotifySessionUp();
        harness.Pump();

        Assert.Multiple(() =>
        {
            Assert.That(harness.Card.DsrAsserted, Is.True);
            Assert.That(irq, Does.Contain(true));
            Assert.That(harness.Card.Acia.PeekStatus() & Acia6551.StatusIrq, Is.EqualTo(Acia6551.StatusIrq));
        });
    }

    private static void AssertModemLines(PocketSerialCard card, bool dsr, bool dcd, bool cts, bool ri)
    {
        Assert.Multiple(() =>
        {
            Assert.That(card.ModemDsrAsserted, Is.EqualTo(dsr));
            Assert.That(card.ModemDcdAsserted, Is.EqualTo(dcd));
            Assert.That(card.ModemCtsAsserted, Is.EqualTo(cts));
            Assert.That(card.RiAsserted, Is.EqualTo(ri));
        });
    }

    private static ulong PulseCycles(int ringPulseMs)
        => (ulong)Math.Max(1, Math.Round(CpuClockHz * ringPulseMs / 1000.0, MidpointRounding.AwayFromZero));

    private static PocketSerialConfig Config(string kind)
        => new()
        {
            Transport = new PocketSerialConfig.PocketSerialTransportConfig
            {
                Kind = kind,
                Port = string.Equals(kind, "tcp-listener", StringComparison.OrdinalIgnoreCase) ? 0 : null,
            },
        };

    private sealed class PolicyHarness : IDisposable
    {
        private PolicyHarness(PocketSerialCard card, ManualScheduler scheduler)
        {
            Card = card;
            Scheduler = scheduler;
        }

        public PocketSerialCard Card { get; }

        public ManualScheduler Scheduler { get; }

        public static PolicyHarness Create(string policy)
        {
            var config = Config("local-ready");
            config.LinePolicy = policy;
            config.RingPulseMs = 10;
            return Create(config);
        }

        public static PolicyHarness Create(PocketSerialConfig config)
        {
            var scheduler = new ManualScheduler();
            var card = new PocketSerialCard(config, logger: null, factory: null, CpuClockHz);
            card.Initialize(new FakeEventContext(scheduler));
            scheduler.DispatchDue();
            return new PolicyHarness(card, scheduler);
        }

        public void Pump() => Scheduler.DispatchDue();

        public void AdvancePulse()
            => Scheduler.Advance(PulseCycles(Card.Config.RingPulseMs));

        public void AdvanceReceive()
            => Scheduler.Advance((ulong)Card.ReceiveCyclesPerFrame);

        public void Dispose() => Card.Dispose();
    }

    private sealed class FakeEventContext(IScheduler scheduler) : IEventContext
    {
        public Cycle Now => Scheduler.Now;

        public IScheduler Scheduler { get; } = scheduler;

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
            foreach (Scheduled evt in events)
            {
                if (!evt.Consumed && (!keepDeferredWork || evt.Kind != ScheduledEventKind.DeferredWork))
                {
                    evt.Consumed = true;
                }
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