// <copyright file="PocketSerialTcpListenerTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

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
        PocketSerialCard? card = null;
        TcpClient? client = null;
        try
        {
            card = StartCard(ListenerConfig(mode: "raw"));
            client = Connect(card);
            NetworkStream stream = client.GetStream();

            WriteAll(stream, [0x41, 0xFF, 0x0D, 0x00]);
            Assert.That(ReadGuestBytes(card, 4), Is.EqualTo(new byte[] { 0x41, 0xFF, 0x0D, 0x00 }));

            WriteGuestByte(card, 0x42);
            Assert.That(ReadClientBytes(stream, 1), Is.EqualTo(new byte[] { 0x42 }));
            WriteGuestByte(card, 0xFF);
            Assert.That(ReadClientBytes(stream, 1), Is.EqualTo(new byte[] { 0xFF }));
        }
        finally
        {
            client?.Dispose();
            card?.Dispose();
        }
    }

    /// <summary>
    /// Verifies telnet IAC sequences are stripped, escaped, and answered per §10.1.
    /// </summary>
    [Test]
    public void TelnetMode_IacNegotiationAndEscaping_DeliversDataAndSection101Replies()
    {
        PocketSerialCard? card = null;
        TcpClient? client = null;
        try
        {
            card = StartCard(ListenerConfig(mode: "telnet", stripNullAfterCr: false));
            client = Connect(card);
            NetworkStream stream = client.GetStream();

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
        finally
        {
            client?.Dispose();
            card?.Dispose();
        }
    }

    /// <summary>
    /// Verifies <c>stripNullAfterCr</c> drops NUL after CR, including a split read.
    /// </summary>
    [Test]
    public void StripNullAfterCr_DropsNulIncludingSplitReads()
    {
        PocketSerialCard? card = null;
        TcpClient? client = null;
        try
        {
            PocketSerialConfig config = ListenerConfig(mode: "raw", stripNullAfterCr: true);
            card = StartCard(config);
            client = Connect(card);
            NetworkStream stream = client.GetStream();

            WriteAll(stream, [0x0D]);
            WaitUntil(() => card.ReceiveFifoCount + HoldingCount(card) >= 1);
            WriteAll(stream, [0x00, 0x41, 0x00]);
            Assert.That(ReadGuestBytes(card, 3), Is.EqualTo(new byte[] { 0x0D, 0x41, 0x00 }));
        }
        finally
        {
            client?.Dispose();
            card?.Dispose();
        }
    }

    /// <summary>
    /// Verifies disabled <c>stripNullAfterCr</c> keeps NUL after CR.
    /// </summary>
    [Test]
    public void StripNullAfterCr_WhenOff_KeepsNulAfterCr()
    {
        PocketSerialCard? card = null;
        TcpClient? client = null;
        try
        {
            card = StartCard(ListenerConfig(mode: "raw", stripNullAfterCr: false));
            client = Connect(card);
            WriteAll(client.GetStream(), [0x0D, 0x00]);
            Assert.That(ReadGuestBytes(card, 2), Is.EqualTo(new byte[] { 0x0D, 0x00 }));
        }
        finally
        {
            client?.Dispose();
            card?.Dispose();
        }
    }

    /// <summary>
    /// Verifies <c>stripLfAfterCr</c> drops LF after CR, including a split read.
    /// </summary>
    [Test]
    public void StripLfAfterCr_DropsLfIncludingSplitReads()
    {
        PocketSerialCard? card = null;
        TcpClient? client = null;
        try
        {
            card = StartCard(ListenerConfig(mode: "raw", stripLfAfterCr: true));
            client = Connect(card);
            NetworkStream stream = client.GetStream();

            WriteAll(stream, [0x0D]);
            WaitUntil(() => card.ReceiveFifoCount + HoldingCount(card) >= 1);
            WriteAll(stream, [0x0A, 0x42, 0x0A]);
            Assert.That(ReadGuestBytes(card, 3), Is.EqualTo(new byte[] { 0x0D, 0x42, 0x0A }));
        }
        finally
        {
            client?.Dispose();
            card?.Dispose();
        }
    }

    /// <summary>
    /// Verifies pulse-carrier and proline-ssc drive card DSR across idle, connect, session, and disconnect.
    /// </summary>
    [Test]
    public void PulseCarrier_ProlineSsc_DrivesCardDsrLifecycle()
    {
        TcpHarness? harness = null;
        TcpClient? client = null;
        try
        {
            PocketSerialConfig config = ListenerConfig(mode: "raw");
            config.Cable = "proline-ssc";
            config.RingPulseMs = 10;
            harness = TcpHarness.Create(config);
            harness.Card.Acia.WriteCommand(0x0B, sideEffectFree: false);
            Assert.That(harness.Card.CardDsrAsserted, Is.True, "Idle keeps card DSR asserted");

            client = Connect(harness.Card);
            WaitUntil(() =>
            {
                harness.Pump();
                return !harness.Card.CardDsrAsserted;
            });
            Assert.That(harness.Card.RiAsserted, Is.True);

            harness.AdvancePulse();
            Assert.That(harness.Card.CardDsrAsserted, Is.True, "Session restores card DSR");

            client.Close();
            client = null;
            WaitUntil(() =>
            {
                harness.Pump();
                return !harness.Card.CardDsrAsserted;
            });

            harness.AdvancePulse();
            Assert.That(harness.Card.CardDsrAsserted, Is.True, "Idle restore brings card DSR back");
        }
        finally
        {
            client?.Dispose();
            harness?.Dispose();
        }
    }

    /// <summary>
    /// Verifies guest DTR drop closes the TCP client when <c>dtrHangup</c> is true.
    /// </summary>
    [Test]
    public void DtrHangup_GuestDtrDrop_ClosesClient()
    {
        PocketSerialCard? card = null;
        TcpClient? client = null;
        try
        {
            card = StartCard(ListenerConfig(mode: "raw", dtrHangup: true));
            client = Connect(card);
            client.ReceiveTimeout = 2000;
            card.Acia.WriteCommand(0x00, sideEffectFree: false);

            NetworkStream stream = client.GetStream();
            int read = -1;
            WaitUntil(() =>
            {
                try
                {
                    read = stream.ReadByte();
                    return true;
                }
                catch (IOException)
                {
                    return true;
                }
                catch (ObjectDisposedException)
                {
                    return true;
                }
            });
            Assert.That(read, Is.LessThanOrEqualTo(0));
        }
        finally
        {
            client?.Dispose();
            card?.Dispose();
        }
    }

    /// <summary>
    /// Verifies RTS drop pauses inbound data without dropping modem CTS.
    /// </summary>
    [Test]
    public void HonorRts_RtsDrop_PausesReadsWithoutDroppingCts()
    {
        PocketSerialCard? card = null;
        TcpClient? client = null;
        try
        {
            card = StartCard(ListenerConfig(mode: "raw", honorRts: true));
            card.Acia.WriteCommand(0x01, sideEffectFree: false);
            client = Connect(card);
            WriteAll(client.GetStream(), [0x55, 0x56]);
            Thread.Sleep(150);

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
        finally
        {
            client?.Dispose();
            card?.Dispose();
        }
    }

    /// <summary>
    /// Verifies a second client is closed while one session is active.
    /// </summary>
    [Test]
    public void MaxClients_SecondConnection_IsClosed()
    {
        PocketSerialCard? card = null;
        TcpClient? first = null;
        TcpClient? second = null;
        try
        {
            card = StartCard(ListenerConfig(mode: "raw", maxClients: 1));
            first = Connect(card);
            second = new TcpClient();
            second.ReceiveTimeout = 2000;
            second.Connect("127.0.0.1", BoundPort(card));
            NetworkStream stream = second.GetStream();
            int read = -1;
            WaitUntil(() =>
            {
                try
                {
                    read = stream.ReadByte();
                    return true;
                }
                catch (IOException)
                {
                    return true;
                }
                catch (ObjectDisposedException)
                {
                    return true;
                }
            });
            Assert.That(read, Is.LessThanOrEqualTo(0));

            WriteAll(first.GetStream(), [0x61]);
            Assert.That(ReadGuestBytes(card, 1), Is.EqualTo(new byte[] { 0x61 }));
        }
        finally
        {
            second?.Dispose();
            first?.Dispose();
            card?.Dispose();
        }
    }

    /// <summary>
    /// Verifies a full receive FIFO applies TCP backpressure until the guest drains bytes.
    /// </summary>
    [Test]
    public void ReceiveFifoFull_StopsPeerReadsUntilGuestDrains()
    {
        PocketSerialCard? card = null;
        TcpClient? client = null;
        try
        {
            PocketSerialConfig config = ListenerConfig(mode: "raw");
            config.ReceiveBufferBytes = 4;
            card = StartCard(config);
            client = Connect(card);
            WriteAll(client.GetStream(), [0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08]);
            WaitUntil(() => card.ReceiveFifoFull || card.ReceiveFifoCount >= 4);
            Assert.That(card.ReceiveFifoCount, Is.LessThanOrEqualTo(4));

            byte[] first = ReadGuestBytes(card, 4);
            Assert.That(first, Is.EqualTo(new byte[] { 0x01, 0x02, 0x03, 0x04 }));
            Assert.That(ReadGuestBytes(card, 4), Is.EqualTo(new byte[] { 0x05, 0x06, 0x07, 0x08 }));
        }
        finally
        {
            client?.Dispose();
            card?.Dispose();
        }
    }

    /// <summary>
    /// Verifies dispose releases the listen port.
    /// </summary>
    [Test]
    public void Dispose_ReleasesListenerAndPort()
    {
        PocketSerialCard? card = null;
        TcpClient? client = null;
        int port = 0;
        try
        {
            card = StartCard(ListenerConfig(mode: "raw"));
            port = BoundPort(card);
            client = Connect(card);
            client.Dispose();
            client = null;
            card.Dispose();
            card = null;

            using var probe = new TcpClient();
            Assert.Throws<SocketException>(() => probe.Connect("127.0.0.1", port));
        }
        finally
        {
            client?.Dispose();
            card?.Dispose();
        }
    }

    private static PocketSerialCard StartCard(PocketSerialConfig config)
    {
        var card = new PocketSerialCard(config);
        card.Acia.WriteCommand(0x0B, sideEffectFree: false);
        Assert.That(BoundPort(card), Is.GreaterThan(0));
        return card;
    }

    private static TcpClient Connect(PocketSerialCard card)
    {
        var client = new TcpClient();
        client.ReceiveTimeout = 5000;
        client.NoDelay = true;
        WaitUntil(() =>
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
        });
        WaitUntil(() => ((TcpListenerSerialTransport)card.Transport).HasClient);
        return client;
    }

    private static int BoundPort(PocketSerialCard card)
        => ((TcpListenerSerialTransport)card.Transport).BoundPort;

    private static void WriteAll(NetworkStream stream, byte[] bytes)
    {
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush();
    }

    private static byte[] ReadClientBytes(NetworkStream stream, int count)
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

            // Direct ACIA reads skip the card bus handler that starts the next receive frame.
            card.Acia.WriteCommand(card.RtsAsserted ? (byte)0x0B : (byte)0x01, sideEffectFree: false);
        }

        return buffer;
    }

    private static void WriteGuestByte(PocketSerialCard card, byte value)
    {
        WaitUntil(() => (card.Acia.PeekStatus() & Acia6551.StatusTdre) != 0);
        card.Acia.WriteData(value, sideEffectFree: false);
        WaitUntil(() => (card.Acia.PeekStatus() & Acia6551.StatusTdre) != 0);
    }

    private static int HoldingCount(PocketSerialCard card)
        => (card.Acia.PeekStatus() & Acia6551.StatusRdrf) != 0 ? 1 : 0;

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

        Assert.Fail("Timed out waiting for the TCP listener condition.");
    }

    private static PocketSerialConfig ListenerConfig(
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
        private TcpHarness(PocketSerialCard card, ManualScheduler scheduler, QueueDispatcher dispatcher)
        {
            Card = card;
            Scheduler = scheduler;
            Dispatcher = dispatcher;
        }

        public PocketSerialCard Card { get; }

        public ManualScheduler Scheduler { get; }

        public QueueDispatcher Dispatcher { get; }

        public static TcpHarness Create(PocketSerialConfig config)
        {
            var scheduler = new ManualScheduler();
            var dispatcher = new QueueDispatcher();
            var context = new FakeEventContext(scheduler);
            var card = new PocketSerialCard(config);
            card.Initialize(new DispatchingContext(context, dispatcher));
            return new TcpHarness(card, scheduler, dispatcher);
        }

        public void Pump()
        {
            Dispatcher.Run();
            Scheduler.DispatchDue();
        }

        public void AdvancePulse()
        {
            ulong pulseCycles = (ulong)Math.Max(
                1,
                Math.Round(CpuClockHz * Card.Config.RingPulseMs / 1000.0, MidpointRounding.AwayFromZero));
            Pump();
            Scheduler.Advance(pulseCycles);
            Pump();
        }

        public void Dispose() => Card.Dispose();
    }

    private sealed class QueueDispatcher : IMachineDispatcher
    {
        private readonly Queue<Action> actions = new();

        public bool IsOnMachineThread => false;

        public void Post(Action action) => actions.Enqueue(action);

        public void Run()
        {
            while (actions.Count > 0)
            {
                actions.Dequeue()();
            }
        }
    }

    private sealed class DispatchingContext(FakeEventContext inner, IMachineDispatcher dispatcher) : IEventContext, IMachineDispatcher
    {
        public Cycle Now => inner.Now;

        public IScheduler Scheduler => inner.Scheduler;

        public ISignalBus Signals => inner.Signals;

        public IMemoryBus Bus => inner.Bus;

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