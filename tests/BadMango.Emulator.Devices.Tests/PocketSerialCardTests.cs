// <copyright file="PocketSerialCardTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Text.Json;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Cpu;
using BadMango.Emulator.Core.Interfaces.Cpu;
using BadMango.Emulator.Devices.Interfaces;

using Moq;

using Serilog;
using Serilog.Core;
using Serilog.Events;

/// <summary>
/// Unit tests for <see cref="PocketSerialCard"/> I/O decode, configuration, and isolation.
/// </summary>
[TestFixture]
public sealed class PocketSerialCardTests
{
    /// <summary>
    /// Verifies the card is discovered as pocketserial and never as superserial.
    /// </summary>
    [Test]
    public void DeviceType_IsPocketSerial_NotSuperSerial()
    {
        DeviceFactoryRegistry.EnsureInitialized();
        var attribute = typeof(PocketSerialCard).GetCustomAttributes(typeof(DeviceTypeAttribute), false)
            .OfType<DeviceTypeAttribute>()
            .Single();

        Assert.Multiple(() =>
        {
            Assert.That(attribute.DeviceTypeId, Is.EqualTo("pocketserial"));
            Assert.That(DeviceFactoryRegistry.SlotCardFactories, Does.ContainKey("pocketserial"));
            Assert.That(DeviceFactoryRegistry.SlotCardFactories, Does.Not.ContainKey("superserial"));
        });
    }

    /// <summary>
    /// Verifies a profile card in slot 2 drives every offset $C0A0–$C0AF.
    /// </summary>
    [Test]
    public void FromProfile_Slot2_DrivesEveryIoOffset()
    {
        var cpu = new Mock<ICpu>();
        cpu.Setup(core => core.Halted).Returns(false);
        cpu.Setup(core => core.IsStopRequested).Returns(false);
        cpu.Setup(core => core.Step()).Returns(new CpuStepResult(CpuRunState.Running, 1));

        var dispatcher = new IOPageDispatcher();
        var slotManager = new SlotManager(dispatcher);
        MachineProfile profile = new MachineProfileSerializer().Deserialize(
            """
            {
              "name": "pocketserial-slot2",
              "displayName": "PocketSerial Slot 2",
              "addressSpace": 16,
              "cpu": { "type": "65C02", "clockSpeed": 1000000 },
              "memory": {
                "regions": [
                  {
                    "name": "main-ram",
                    "type": "composite",
                    "start": "0x0000",
                    "size": "0x10000",
                    "permissions": "rwx"
                  }
                ]
              },
              "devices": {
                "slots": {
                  "enabled": true,
                  "cards": [
                    { "slot": 2, "type": "pocketserial" }
                  ]
                }
              }
            }
            """);

        using IMachine machine = new MachineBuilder()
            .WithCpuFactory(_ => cpu.Object)
            .AddComponent(slotManager)
            .RegisterStandardDeviceFactories()
            .FromProfile(profile)
            .Build();

        ISlotCard? card = slotManager.Slots[2];
        Assert.That(card, Is.InstanceOf<PocketSerialCard>());

        Assert.Multiple(() =>
        {
            for (byte offset = 0; offset < 0x10; offset++)
            {
                byte pageOffset = (byte)(0xA0 + offset);
                Assert.That(dispatcher.GetReadHandler(pageOffset), Is.Not.Null, $"read $C0{pageOffset:X2}");
                Assert.That(dispatcher.GetWriteHandler(pageOffset), Is.Not.Null, $"write $C0{pageOffset:X2}");
            }

            Assert.That(dispatcher.Read(0xA0, DataRead(0xC0A0)), Is.EqualTo(0x00));
            Assert.That(dispatcher.Read(0xA3, DataRead(0xC0A3)), Is.EqualTo(0x00));
            Assert.That(dispatcher.Read(0xAF, DataRead(0xC0AF)), Is.EqualTo(0x00));
            Assert.That(dispatcher.Read(0xA1, DataRead(0xC0A1)), Is.EqualTo(0xE0));
            Assert.That(dispatcher.Read(0xA2, DataRead(0xC0A2)), Is.EqualTo(0x2A));
        });
    }

    /// <summary>
    /// Verifies unused offsets ignore writes and DIP reads include CTS.
    /// </summary>
    [Test]
    public void IoDecode_UnusedOffsetsAndDipCts_MatchSpecification()
    {
        using var harness = CardHarness.Install(2);
        harness.Write(0x00, 0xFF);
        harness.Write(0x03, 0xFF);
        harness.Card.SetLineInputs(cts: false, dsr: true, dcd: true);

        Assert.Multiple(() =>
        {
            Assert.That(harness.Read(0x00), Is.EqualTo(0x00));
            Assert.That(harness.Read(0x07), Is.EqualTo(0x00));
            Assert.That(harness.Read(0x0C), Is.EqualTo(0x00));
            Assert.That(harness.Read(0x02) & 0x01, Is.EqualTo(0x01));
        });
    }

    /// <summary>
    /// Verifies debug peeks and pokes leave RDRF, IRQ, TX, and programmed-reset state unchanged.
    /// </summary>
    [Test]
    public void DebugAccess_HasNoRegisterSideEffects()
    {
        using var harness = CardHarness.Install(2);
        harness.Write(0x0A, 0x09);
        Assert.That(harness.Card.InjectReceivedByte(0x61), Is.True);

        byte peekedStatus = harness.Read(0x09, debug: true);
        byte peekedData = harness.Read(0x08, debug: true);
        harness.Write(0x08, 0x22, debug: true);
        harness.Write(0x09, 0x00, debug: true);

        Assert.Multiple(() =>
        {
            Assert.That(peekedStatus & Acia6551.StatusIrq, Is.EqualTo(Acia6551.StatusIrq));
            Assert.That(peekedData, Is.EqualTo(0x61));
            Assert.That(harness.Card.Acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(Acia6551.StatusRdrf));
            Assert.That(harness.Card.Acia.PeekStatus() & Acia6551.StatusIrq, Is.EqualTo(Acia6551.StatusIrq));
            Assert.That(harness.Card.Acia.PeekStatus() & Acia6551.StatusTdre, Is.EqualTo(Acia6551.StatusTdre));
            Assert.That(harness.Read(0x0A), Is.EqualTo(0x09));
            Assert.That(harness.Card.TransmittedBytes, Is.Empty);
        });
    }

    /// <summary>
    /// Verifies two pocketserial cards in slots 1 and 2 keep independent register state.
    /// </summary>
    [Test]
    public void TwoCards_Slots1And2_KeepIndependentState()
    {
        var dispatcher = new IOPageDispatcher();
        var slots = new SlotManager(dispatcher);
        var shared = new PocketSerialConfig();
        using var slot1 = new PocketSerialCard(shared);
        using var slot2 = new PocketSerialCard(shared);
        slot1.Config.Dip.Sw1.Baud = 1200;
        slots.Install(1, slot1);
        slots.Install(2, slot2);

        dispatcher.Write(0x9A, 0x09, DataWrite(0xC09A, 0x09));
        dispatcher.Write(0x9B, 0x1E, DataWrite(0xC09B, 0x1E));
        slot1.InjectReceivedByte(0x11);

        Assert.Multiple(() =>
        {
            Assert.That(dispatcher.Read(0x9A, DataRead(0xC09A)), Is.EqualTo(0x09));
            Assert.That(dispatcher.Read(0xAA, DataRead(0xC0AA)), Is.EqualTo(0x00));
            Assert.That(dispatcher.Read(0x9B, DataRead(0xC09B)), Is.EqualTo(0x1E));
            Assert.That(dispatcher.Read(0xAB, DataRead(0xC0AB)), Is.EqualTo(0x00));
            Assert.That(slot1.Acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(Acia6551.StatusRdrf));
            Assert.That(slot2.Acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(0));
            Assert.That(slot1.Acia, Is.Not.SameAs(slot2.Acia));
            Assert.That(slot1.Config, Is.Not.SameAs(slot2.Config));
            Assert.That(slot1.Config.Dip.Sw1.Baud, Is.EqualTo(1200));
            Assert.That(slot2.Config.Dip.Sw1.Baud, Is.EqualTo(9600));
            Assert.That(dispatcher.Read(0x91, DataRead(0xC091)), Is.Not.EqualTo(dispatcher.Read(0xA1, DataRead(0xC0A1))));
        });
    }

    /// <summary>
    /// Verifies FromProfileConfig parses §11 keys and keeps defaults for a missing config.
    /// </summary>
    [Test]
    public void FromProfileConfig_ParsesSection11KeysAndDefaults()
    {
        using var document = JsonDocument.Parse(
            """
            {
              "firmware": "traps",
              "rom": "user-slot",
              "expansionRom": "user-exp",
              "jumper": "terminal",
              "cable": "proline-ssc",
              "externalBaud": 19200,
              "receiveBufferBytes": 512,
              "linePolicy": "hold-carrier",
              "dip": {
                "sw1": { "baud": 1200, "mode": "printer", "dcdSource": "scts" },
                "sw2": { "stopBits": 2, "delayAfterCr": true, "lineWidth": 40, "lfAfterCr": true, "interrupts": false, "sctsForDcd": true }
              },
              "transport": { "kind": "loopback", "port": 6502 },
              "loopback": { "crossLines": false }
            }
            """);

        using var parsed = PocketSerialCard.FromProfileConfig(document.RootElement);
        using var missing = PocketSerialCard.FromProfileConfig(null);

        Assert.Multiple(() =>
        {
            Assert.That(parsed.Config.Firmware, Is.EqualTo("traps"));
            Assert.That(parsed.Config.Rom, Is.EqualTo("user-slot"));
            Assert.That(parsed.Config.ExpansionRom, Is.EqualTo("user-exp"));
            Assert.That(parsed.Config.Jumper, Is.EqualTo("terminal"));
            Assert.That(parsed.Config.Cable, Is.EqualTo("proline-ssc"));
            Assert.That(parsed.Config.ExternalBaud, Is.EqualTo(19200));
            Assert.That(parsed.Config.ReceiveBufferBytes, Is.EqualTo(512));
            Assert.That(parsed.Config.LinePolicy, Is.EqualTo("hold-carrier"));
            Assert.That(parsed.Config.Dip.Sw1.Baud, Is.EqualTo(1200));
            Assert.That(parsed.Config.Dip.Sw2.Interrupts, Is.False);
            Assert.That(parsed.Config.Transport.Kind, Is.EqualTo("loopback"));
            Assert.That(parsed.Config.Loopback.CrossLines, Is.False);
            Assert.That(parsed.Acia.TransmitBaud, Is.EqualTo(19200));
            Assert.That(missing.Config.Firmware, Is.EqualTo("stub"));
            Assert.That(missing.Config.Transport.Kind, Is.EqualTo("local-ready"));
            Assert.That(missing.Config.ExternalBaud, Is.EqualTo(9600));
            Assert.That(missing.UsesDisconnectedPath, Is.True);
        });
    }

    /// <summary>
    /// Verifies a null, non-object, or unreadable config keeps defaults and logs a warning when possible.
    /// </summary>
    [Test]
    public void FromProfileConfig_UnreadableConfig_KeepsDefaultsAndWarns()
    {
        using var notObject = JsonDocument.Parse("\"local-ready\"");
        using var wrongType = JsonDocument.Parse("""{"externalBaud":"fast"}""");
        var events = new List<LogEvent>();
        var logger = new LoggerConfiguration().WriteTo.Sink(new ListSink(events)).CreateLogger();

        using var missing = PocketSerialCard.FromProfileConfig(null, logger);
        using var nonObject = PocketSerialCard.FromProfileConfig(notObject.RootElement, logger);
        using var unreadable = PocketSerialCard.FromProfileConfig(wrongType.RootElement, logger);

        Assert.Multiple(() =>
        {
            Assert.That(missing.Config.Cable, Is.EqualTo("straight-modem"));
            Assert.That(nonObject.Config.Jumper, Is.EqualTo("modem"));
            Assert.That(unreadable.Config.ExternalBaud, Is.EqualTo(9600));
            Assert.That(events, Has.Count.EqualTo(1));
            Assert.That(events[0].Level, Is.EqualTo(LogEventLevel.Warning));
        });
    }

    /// <summary>
    /// Verifies an unknown transport kind falls back to the disconnected path with a warning.
    /// </summary>
    [Test]
    public void FromProfileConfig_UnknownTransport_WarnsAndUsesDisconnectedPath()
    {
        using var document = JsonDocument.Parse("""{"transport":{"kind":"carrier-pigeon"}}""");
        var events = new List<LogEvent>();
        var logger = new LoggerConfiguration().WriteTo.Sink(new ListSink(events)).CreateLogger();

        using var card = PocketSerialCard.FromProfileConfig(document.RootElement, logger);

        Assert.Multiple(() =>
        {
            Assert.That(card.UsesDisconnectedPath, Is.True);
            Assert.That(card.Config.Transport.Kind, Is.EqualTo("carrier-pigeon"));
            Assert.That(events, Has.Count.EqualTo(1));
            Assert.That(events[0].Level, Is.EqualTo(LogEventLevel.Warning));
        });
    }

    /// <summary>
    /// Verifies hardware reset through IResetReceiver restores ACIA registers.
    /// </summary>
    [Test]
    public void OnResetAsserted_RestoresHardwareResetRegisters()
    {
        using var harness = CardHarness.Install(2);
        harness.Write(0x0A, 0x09);
        harness.Write(0x0B, 0x1E);
        harness.Card.OnResetAsserted(new Cycle(0));

        Assert.Multiple(() =>
        {
            Assert.That(harness.Read(0x0A), Is.EqualTo(0x00));
            Assert.That(harness.Read(0x0B), Is.EqualTo(0x00));
            Assert.That(harness.Read(0x09), Is.EqualTo(Acia6551.StatusTdre));
        });
    }

    /// <summary>
    /// Verifies the IRQ-state callback fires when status bit 7 changes.
    /// </summary>
    [Test]
    public void IrqStateChanged_FiresWhenAciaIrqChanges()
    {
        using var card = new PocketSerialCard();
        var states = new List<bool>();
        card.IrqStateChanged += states.Add;
        card.Acia.WriteCommand(0x09, sideEffectFree: false);
        card.InjectReceivedByte(0x01);
        card.Acia.ReadStatus(sideEffectFree: false);

        Assert.That(states, Is.EqualTo(new[] { true, false }));
    }

    /// <summary>
    /// Verifies card IRQ state matches the ACIA after concurrent receive and status reads.
    /// </summary>
    [Test]
    public void SequentialIrqTraffic_LeavesCardIrqPendingMatchedToAcia()
    {
        using var card = new PocketSerialCard();
        card.Acia.WriteCommand(0x09, sideEffectFree: false);
        card.Acia.ReceiveByte(0x41);
        Assert.That(card.IrqPending, Is.EqualTo(card.Acia.IrqPending));
        card.Acia.ReadStatus(sideEffectFree: false);
        card.SetLineInputs(cts: true, dsr: true, dcd: true);
        card.Acia.ReadData(sideEffectFree: false);
        Assert.That(card.IrqPending, Is.EqualTo(card.Acia.IrqPending));
    }

    /// <summary>
    /// Verifies queued echoes on a scheduler-less card are transmitted once and in order.
    /// </summary>
    [Test]
    public void EchoQueue_WithoutScheduler_TransmitsEachEchoOnceInOrder()
    {
        var factory = new HoldTransmitFactory();
        using var card = new PocketSerialCard(new PocketSerialConfig(), logger: null, factory)
        {
            CaptureTransmittedBytes = true,
        };
        card.SetLineInputs(cts: true, dsr: true, dcd: true);
        card.Acia.WriteCommand(0x11, sideEffectFree: false);
        Assert.That(card.InjectReceivedByte(0x40), Is.True);
        card.Acia.ReadData(sideEffectFree: false);
        Assert.That(card.InjectReceivedByte(0x41), Is.True);
        card.Acia.ReadData(sideEffectFree: false);
        Assert.That(card.InjectReceivedByte(0x42), Is.True);

        factory.Accept = true;
        Assert.That(card.Acia.CompleteTransmit(), Is.True);
        card.SetLineInputs(cts: true, dsr: true, dcd: true);

        Assert.That(card.TransmittedBytes, Is.EqualTo(new byte[] { 0x40, 0x41, 0x42 }));
    }

    /// <summary>
    /// Verifies Initialize rejects a context that has no machine dispatcher.
    /// </summary>
    [Test]
    public void Initialize_WithoutDispatcher_ThrowsArgumentException()
    {
        using var card = new PocketSerialCard();
        var context = new Mock<IEventContext>();
        ArgumentException? ex = Assert.Throws<ArgumentException>(() => card.Initialize(context.Object));
        Assert.That(ex!.ParamName, Is.EqualTo("context"));
    }

    /// <summary>
    /// Verifies construction leaves a TCP listener unbound until Initialize starts the transport.
    /// </summary>
    [Test]
    public void Constructor_DoesNotStartTransport()
    {
        PocketSerialConfig config = new()
        {
            Transport = new PocketSerialConfig.PocketSerialTransportConfig
            {
                Kind = "tcp-listener",
                Bind = "127.0.0.1",
                Port = 0,
                Mode = "raw",
            },
        };
        using var card = new PocketSerialCard(config);
        Assert.That(((TcpListenerSerialTransport)card.Transport).BoundPort, Is.EqualTo(0));

        var context = new PocketSerialTestContext();
        context.Attach(card);
        Assert.That(((TcpListenerSerialTransport)card.Transport).BoundPort, Is.GreaterThan(0));
    }

    /// <summary>
    /// Verifies emulated delays throw before Initialize.
    /// </summary>
    [Test]
    public void ScheduleEmulatedDelay_BeforeInitialize_ThrowsInvalidOperationException()
    {
        using var card = new PocketSerialCard();
        Assert.Throws<InvalidOperationException>(() => card.ScheduleEmulatedDelay(1, () => { }));
    }

    private static BusAccess DataRead(Addr address)
        => new(
            Address: address,
            Value: 0,
            WidthBits: 8,
            Mode: BusAccessMode.Decomposed,
            EmulationFlag: true,
            Intent: AccessIntent.DataRead,
            SourceId: 0,
            Cycle: 0,
            Flags: AccessFlags.None);

    private static BusAccess DataWrite(Addr address, byte value)
        => new(
            Address: address,
            Value: value,
            WidthBits: 8,
            Mode: BusAccessMode.Decomposed,
            EmulationFlag: true,
            Intent: AccessIntent.DataWrite,
            SourceId: 0,
            Cycle: 0,
            Flags: AccessFlags.None);

    private static BusAccess DebugRead(Addr address)
        => new(
            Address: address,
            Value: 0,
            WidthBits: 8,
            Mode: BusAccessMode.Decomposed,
            EmulationFlag: true,
            Intent: AccessIntent.DebugRead,
            SourceId: 0,
            Cycle: 0,
            Flags: AccessFlags.NoSideEffects);

    private static BusAccess DebugWrite(Addr address, byte value)
        => new(
            Address: address,
            Value: value,
            WidthBits: 8,
            Mode: BusAccessMode.Decomposed,
            EmulationFlag: true,
            Intent: AccessIntent.DebugWrite,
            SourceId: 0,
            Cycle: 0,
            Flags: AccessFlags.NoSideEffects);

    private sealed class CardHarness : IDisposable
    {
        private readonly IOPageDispatcher dispatcher;
        private readonly byte pageBase;

        private CardHarness(PocketSerialCard card, IOPageDispatcher dispatcher, int slot)
        {
            Card = card;
            this.dispatcher = dispatcher;
            pageBase = (byte)(0x80 + (slot << 4));
        }

        public PocketSerialCard Card { get; }

        public static CardHarness Install(int slot)
        {
            var dispatcher = new IOPageDispatcher();
            var slots = new SlotManager(dispatcher);
            var card = new PocketSerialCard { CaptureTransmittedBytes = true };
            slots.Install(slot, card);
            return new CardHarness(card, dispatcher, slot);
        }

        public byte Read(byte offset, bool debug = false)
        {
            byte pageOffset = (byte)(pageBase + offset);
            Addr address = 0xC000u + pageOffset;
            return dispatcher.Read(pageOffset, debug ? DebugRead(address) : DataRead(address));
        }

        public void Write(byte offset, byte value, bool debug = false)
        {
            byte pageOffset = (byte)(pageBase + offset);
            Addr address = 0xC000u + pageOffset;
            dispatcher.Write(pageOffset, value, debug ? DebugWrite(address, value) : DataWrite(address, value));
        }

        public void Dispose() => Card.Dispose();
    }

    private sealed class ListSink(List<LogEvent> events) : ILogEventSink
    {
        public void Emit(LogEvent logEvent) => events.Add(logEvent);
    }

    private sealed class HoldTransmitFactory : ISerialTransportFactory
    {
        public bool Accept { get; set; }

        public bool CanCreate(string kind) => true;

        public ISerialTransport Create(PocketSerialConfig config) => new HoldTransmitTransport(this);
    }

    private sealed class HoldTransmitTransport(HoldTransmitFactory factory) : ISerialTransport
    {
        public string Kind => "local-ready";

        public void Start(ISerialTransportHost host)
        {
        }

        public void Stop()
        {
        }

        public void ApplyIdleLines()
        {
        }

        public bool TryEnqueueTransmit(byte value) => factory.Accept;

        public void SetDtr(bool asserted)
        {
        }

        public void SetRts(bool asserted)
        {
        }

        public void SetBreak(bool asserted)
        {
        }

        public void Dispose()
        {
        }
    }
}