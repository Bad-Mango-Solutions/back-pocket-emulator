// <copyright file="PocketSerialTransportTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Cpu;
using BadMango.Emulator.Core.Interfaces.Cpu;
using BadMango.Emulator.Core.Interfaces.Signaling;
using BadMango.Emulator.Core.Signaling;
using BadMango.Emulator.Devices.Interfaces;

using Moq;

/// <summary>
/// Unit tests for the PocketSerial transport host-service seam.
/// </summary>
[TestFixture]
public sealed class PocketSerialTransportTests
{
    /// <summary>
    /// Verifies the §9.1 transport interfaces exist and the built-in factory creates each kind.
    /// </summary>
    [Test]
    public void Factory_CreatesBuiltInTransportsFromConfig()
    {
        ISerialTransportFactory factory = SerialTransportFactory.BuiltIn;
        using ISerialTransport nullTransport = factory.Create(Config("null"));
        using ISerialTransport localReady = factory.Create(Config("local-ready"));
        using ISerialTransport loopback = factory.Create(Config("loopback"));
        PocketSerialConfig listenerConfig = Config("tcp-listener");
        listenerConfig.Transport.Port = 0;
        using ISerialTransport listener = factory.Create(listenerConfig);
        PocketSerialConfig clientConfig = Config("tcp-client");
        clientConfig.Transport.Host = "127.0.0.1";
        clientConfig.Transport.Port = 6502;
        using ISerialTransport client = factory.Create(clientConfig);
        PocketSerialConfig hayesConfig = Config("hayes");
        hayesConfig.Transport.ListenPort = 0;
        using ISerialTransport hayes = factory.Create(hayesConfig);

        Assert.Multiple(() =>
        {
            Assert.That(typeof(ISerialTransport).IsInterface, Is.True);
            Assert.That(typeof(ISerialTransportHost).IsInterface, Is.True);
            Assert.That(typeof(ISerialTransportFactory).IsInterface, Is.True);
            Assert.That(factory.CanCreate("null"), Is.True);
            Assert.That(factory.CanCreate("local-ready"), Is.True);
            Assert.That(factory.CanCreate("loopback"), Is.True);
            Assert.That(factory.CanCreate("tcp-listener"), Is.True);
            Assert.That(factory.CanCreate("tcp-client"), Is.True);
            Assert.That(factory.CanCreate("hayes"), Is.True);
            Assert.That(factory.CanCreate("host-serial"), Is.True);
            Assert.That(nullTransport.Kind, Is.EqualTo("null"));
            Assert.That(localReady.Kind, Is.EqualTo("local-ready"));
            Assert.That(loopback.Kind, Is.EqualTo("loopback"));
            Assert.That(listener.Kind, Is.EqualTo("tcp-listener"));
            Assert.That(client.Kind, Is.EqualTo("tcp-client"));
            Assert.That(hayes.Kind, Is.EqualTo("hayes"));
            Assert.That(loopback, Is.InstanceOf<LoopbackSerialTransport>());
            Assert.That(listener, Is.InstanceOf<TcpListenerSerialTransport>());
            Assert.That(client, Is.InstanceOf<TcpClientSerialTransport>());
            Assert.That(hayes, Is.InstanceOf<HayesSerialTransport>());
            Assert.That(((LoopbackSerialTransport)loopback).CrossLines, Is.True);
        });
    }

    /// <summary>
    /// Verifies tests can inject a factory and the card uses the transport it creates.
    /// </summary>
    [Test]
    public void Card_InjectedFactory_CreatesOwnedTransport()
    {
        var factory = new RecordingFactory();
        using var card = new PocketSerialCard(Config("loopback"), logger: null, factory);

        Assert.Multiple(() =>
        {
            Assert.That(factory.Created, Has.Count.EqualTo(1));
            Assert.That(card.Transport, Is.SameAs(factory.Created[0]));
            Assert.That(card.Transport.Kind, Is.EqualTo("loopback"));
            Assert.That(card.UsesDisconnectedPath, Is.False);
        });
    }

    /// <summary>
    /// Verifies the null transport leaves modem-side lines down and discards TX.
    /// </summary>
    [Test]
    public void NullTransport_LeavesLinesDownAndDiscardsTransmit()
    {
        using var card = new PocketSerialCard(Config("null")) { CaptureTransmittedBytes = true };
        card.Acia.WriteCommand(0x0B, sideEffectFree: false);
        card.Acia.WriteData(0x41, sideEffectFree: false);

        Assert.Multiple(() =>
        {
            Assert.That(card.Transport.Kind, Is.EqualTo("null"));
            Assert.That(card.DsrAsserted, Is.False);
            Assert.That(card.DcdAsserted, Is.False);
            Assert.That(card.CtsAsserted, Is.False);
            Assert.That(card.RiAsserted, Is.False);
            Assert.That(card.Acia.PeekStatus() & Acia6551.StatusDsr, Is.EqualTo(Acia6551.StatusDsr));
            Assert.That(card.Acia.PeekStatus() & Acia6551.StatusDcd, Is.EqualTo(Acia6551.StatusDcd));
            Assert.That(card.Acia.PeekStatus() & Acia6551.StatusTdre, Is.EqualTo(0));
            Assert.That(card.TransmittedBytes, Is.Empty);
            Assert.That(card.Acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(0));
        });
    }

    /// <summary>
    /// Verifies local-ready holds carrier, discards TX, and accepts debug injection.
    /// </summary>
    [Test]
    public void LocalReady_HoldsCarrierAndReceivesOnlyThroughInjection()
    {
        using var card = new PocketSerialCard(Config("local-ready")) { CaptureTransmittedBytes = true };
        card.Acia.WriteCommand(0x0B, sideEffectFree: false);
        card.Acia.WriteData(0x42, sideEffectFree: false);
        Assert.That(card.Acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(0));

        Assert.That(card.InjectReceivedByte(0x5A), Is.True);

        Assert.Multiple(() =>
        {
            Assert.That(card.Transport.Kind, Is.EqualTo("local-ready"));
            Assert.That(card.DsrAsserted, Is.True);
            Assert.That(card.DcdAsserted, Is.True);
            Assert.That(card.CtsAsserted, Is.True);
            Assert.That(card.RiAsserted, Is.False);
            Assert.That(card.Acia.PeekStatus() & Acia6551.StatusDsr, Is.EqualTo(0));
            Assert.That(card.Acia.PeekStatus() & Acia6551.StatusDcd, Is.EqualTo(0));
            Assert.That(card.TransmittedBytes, Is.EqualTo(new byte[] { 0x42 }));
            Assert.That(card.Acia.ReadData(sideEffectFree: false), Is.EqualTo(0x5A));
        });
    }

    /// <summary>
    /// Verifies loopback returns transmitted bytes and, with crossLines, ties RTS to CTS and DTR to DSR and DCD.
    /// </summary>
    [Test]
    public void Loopback_CrossLines_ReturnsBytesAndTiesControlLines()
    {
        using PocketSerialLiveCard session = PocketSerialLiveCard.Start(Config("loopback", crossLines: true));
        PocketSerialCard card = session.Card;
        Assert.Multiple(() =>
        {
            Assert.That(card.DtrAsserted, Is.False);
            Assert.That(card.RtsAsserted, Is.False);
            Assert.That(card.CtsAsserted, Is.False);
            Assert.That(card.DsrAsserted, Is.False);
            Assert.That(card.DcdAsserted, Is.False);
        });

        card.Acia.WriteCommand(0x0B, sideEffectFree: false);
        session.Context.Pump();
        Assert.Multiple(() =>
        {
            Assert.That(card.DtrAsserted, Is.True);
            Assert.That(card.RtsAsserted, Is.True);
            Assert.That(card.CtsAsserted, Is.True);
            Assert.That(card.DsrAsserted, Is.True);
            Assert.That(card.DcdAsserted, Is.True);
        });

        card.Acia.WriteData(0x33, sideEffectFree: false);
        session.Context.Pump();
        session.Context.AdvanceTransmit(card);
        session.Context.Pump();
        session.Context.AdvanceReceive(card);
        session.Context.Pump();
        Assert.That(card.Acia.ReadData(sideEffectFree: false), Is.EqualTo(0x33));

        card.Acia.WriteCommand(0x00, sideEffectFree: false);
        session.Context.Pump();
        Assert.Multiple(() =>
        {
            Assert.That(card.CtsAsserted, Is.False);
            Assert.That(card.DsrAsserted, Is.False);
            Assert.That(card.DcdAsserted, Is.False);
        });
    }

    /// <summary>
    /// Verifies loopback without crossLines keeps hold-carrier lines and still returns TX bytes.
    /// </summary>
    [Test]
    public void Loopback_WithoutCrossLines_HoldsCarrierAndReturnsBytes()
    {
        using PocketSerialLiveCard session = PocketSerialLiveCard.Start(Config("loopback", crossLines: false));
        PocketSerialCard card = session.Card;
        card.Acia.WriteCommand(0x0B, sideEffectFree: false);
        card.Acia.WriteData(0x44, sideEffectFree: false);
        session.Context.Pump();
        session.Context.AdvanceTransmit(card);
        session.Context.Pump();
        session.Context.AdvanceReceive(card);
        session.Context.Pump();

        Assert.Multiple(() =>
        {
            Assert.That(card.CtsAsserted, Is.True);
            Assert.That(card.DsrAsserted, Is.True);
            Assert.That(card.DcdAsserted, Is.True);
            Assert.That(card.Acia.ReadData(sideEffectFree: false), Is.EqualTo(0x44));
        });

        card.Acia.WriteCommand(0x01, sideEffectFree: false);
        Assert.Multiple(() =>
        {
            Assert.That(card.RtsAsserted, Is.False);
            Assert.That(card.CtsAsserted, Is.True);
            Assert.That(card.DsrAsserted, Is.True);
            Assert.That(card.DcdAsserted, Is.True);
        });
    }

    /// <summary>
    /// Verifies host-thread posts apply only on the machine thread through the dispatcher and DeferredWork.
    /// </summary>
    [Test]
    public void HostThreadPosts_ApplyOnlyOnMachineThreadThroughDeferredWork()
    {
        var harness = TransportHarness.Create(Config("local-ready"));
        using PocketSerialCard card = harness.Card;
        card.Acia.WriteCommand(0x0B, sideEffectFree: false);
        int backgroundThread = 0;

        var worker = new Thread(() =>
        {
            backgroundThread = Environment.CurrentManagedThreadId;
            card.PostReceive(0x61);
            card.PostLines(new SerialLineState(Dsr: false, Dcd: true, Cts: true, Ri: true));
        });
        worker.Start();
        Assert.That(worker.Join(TimeSpan.FromSeconds(5)), Is.True);

        Assert.Multiple(() =>
        {
            Assert.That(card.Acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(0));
            Assert.That(card.DsrAsserted, Is.True);
            Assert.That(card.RiAsserted, Is.False);
            Assert.That(harness.ApplyThreadIds, Is.Empty);
        });

        harness.Dispatcher.RunPosted();
        Assert.That(card.Acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(0), "The drain only schedules DeferredWork");

        harness.Scheduler.DispatchDue();
        Assert.That(card.Acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(0), "Receive pacing waits for the frame clock");
        harness.AdvanceReceive();

        Assert.Multiple(() =>
        {
            Assert.That(card.Acia.ReadData(sideEffectFree: false), Is.EqualTo(0x61));
            Assert.That(card.DsrAsserted, Is.False);
            Assert.That(card.RiAsserted, Is.True);
            Assert.That(harness.ApplyThreadIds, Is.Not.Empty);
            Assert.That(harness.ApplyThreadIds.All(id => id == harness.Dispatcher.DispatcherThreadId), Is.True);
            Assert.That(harness.ApplyThreadIds.All(id => id != backgroundThread), Is.True);
        });
    }

    /// <summary>
    /// Verifies RESET keeps already-posted host bytes and power-off flushes them.
    /// </summary>
    [Test]
    public void Reset_KeepsPostedBytes_PowerOffFlushesThem()
    {
        var harness = TransportHarness.Create(Config("local-ready"));
        using PocketSerialCard card = harness.Card;
        card.Acia.WriteCommand(0x0B, sideEffectFree: false);
        card.PostReceive(0x71);
        harness.Pump();
        harness.AdvanceReceive();
        Assert.That(card.Acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(Acia6551.StatusRdrf));

        card.Acia.ReadData(sideEffectFree: false);
        card.PostReceive(0x72);
        harness.Dispatcher.RunPosted();
        harness.Scheduler.FlushPending(keepDeferredWork: true);
        card.OnResetAsserted(new Cycle(0));
        card.Acia.WriteCommand(0x0B, sideEffectFree: false);
        harness.Pump();
        harness.AdvanceReceive();

        Assert.That(card.Acia.ReadData(sideEffectFree: false), Is.EqualTo(0x72), "RESET keeps DeferredWork host bytes");

        card.PostReceive(0x73);
        harness.Dispatcher.RunPosted();
        card.PowerOnReset();
        harness.Scheduler.FlushPending(keepDeferredWork: false);
        card.Reset();
        card.Acia.WriteCommand(0x0B, sideEffectFree: false);
        harness.Pump();

        Assert.Multiple(() =>
        {
            Assert.That(card.ReceiveFifoCount, Is.EqualTo(0));
            Assert.That(card.Acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(0));
        });
    }

    /// <summary>
    /// Verifies Stop runs when the card is disposed on teardown.
    /// </summary>
    [Test]
    public void Dispose_StopsTransport()
    {
        var factory = new RecordingFactory();
        using PocketSerialLiveCard session = PocketSerialLiveCard.Start(Config("null"), factory);
        var card = session.Card;
        var transport = (RecordingTransport)card.Transport;

        card.Dispose();
        card.Dispose();

        Assert.Multiple(() =>
        {
            Assert.That(transport.StopCount, Is.EqualTo(1));
            Assert.That(transport.DisposeCount, Is.EqualTo(1));
        });
    }

    /// <summary>
    /// Verifies machine teardown stops and disposes the card transport.
    /// </summary>
    [Test]
    public void MachineDispose_StopsCardTransport()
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
              "name": "pocketserial-teardown",
              "displayName": "PocketSerial Teardown",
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
                    { "slot": 2, "type": "pocketserial", "config": { "transport": { "kind": "loopback" } } }
                  ]
                }
              }
            }
            """);

        IMachine machine = new MachineBuilder()
            .WithCpuFactory(_ => cpu.Object)
            .AddComponent(slotManager)
            .RegisterStandardDeviceFactories(new DeviceFactoryRegistry())
            .FromProfile(profile)
            .Build();

        var card = (PocketSerialCard)slotManager.Slots[2]!;
        ISerialTransport transport = card.Transport;
        machine.Dispose();

        Assert.Throws<ObjectDisposedException>(() => transport.TryEnqueueTransmit(0x00));
    }

    /// <summary>
    /// Verifies echo plus loopback does not recurse the inline drain.
    /// </summary>
    [Test]
    public void Loopback_EchoMode_DoesNotRecurseInlineDrain()
    {
        PocketSerialConfig config = Config("loopback", crossLines: false);
        config.Transport.HonorRts = false;
        using PocketSerialLiveCard session = PocketSerialLiveCard.Start(config);
        PocketSerialCard card = session.Card;
        card.Acia.WriteCommand(0x11, sideEffectFree: false);
        card.PostReceive(0x41);
        session.Context.Pump();
        session.Context.AdvanceReceive(card);
        session.Context.AdvanceTransmit(card);
        session.Context.Pump();

        Assert.Multiple(() =>
        {
            Assert.That(card.Acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(Acia6551.StatusRdrf));
            Assert.That(card.Acia.ReadData(sideEffectFree: false), Is.EqualTo(0x41));
        });
    }

    /// <summary>
    /// Verifies successive modem-side line posts keep intermediate transitions.
    /// </summary>
    [Test]
    public void PostLines_PreservesIntermediateDsrTransition()
    {
        var harness = TransportHarness.Create(Config("local-ready"));
        using PocketSerialCard card = harness.Card;
        card.Acia.WriteCommand(0x01, sideEffectFree: false);
        var irq = new List<bool>();
        card.IrqStateChanged += irq.Add;

        card.PostLines(new SerialLineState(Dsr: false, Dcd: true, Cts: true, Ri: false));
        card.PostLines(SerialLineState.HoldCarrier);
        harness.Pump();

        Assert.Multiple(() =>
        {
            Assert.That(card.DsrAsserted, Is.True);
            Assert.That(irq, Does.Contain(true));
        });
    }

    /// <summary>
    /// Verifies a transport that rejects once keeps the byte and delivers it on retry.
    /// </summary>
    [Test]
    public void Transmit_RejectedOnce_RetriesAndDelivers()
    {
        var factory = new RejectOnceFactory();
        var harness = TransportHarness.Create(Config("loopback", crossLines: false), factory);
        using PocketSerialCard card = harness.Card;
        card.Acia.WriteCommand(0x0B, sideEffectFree: false);
        card.Acia.WriteData(0x5C, sideEffectFree: false);
        Assert.That(card.Acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(0));

        harness.AdvanceTransmit();
        harness.AdvanceTransmit();
        harness.Pump();
        harness.AdvanceReceive();

        Assert.That(card.Acia.ReadData(sideEffectFree: false), Is.EqualTo(0x5C));
    }

    /// <summary>
    /// Verifies a machine-registered factory still accepts host posts after build-time flush.
    /// </summary>
    [Test]
    public void MachineFactory_AfterBuildFlush_StillDrainsHostPosts()
    {
        var cpu = new Mock<ICpu>();
        cpu.Setup(core => core.Halted).Returns(false);
        cpu.Setup(core => core.IsStopRequested).Returns(false);
        cpu.Setup(core => core.Step()).Returns(new CpuStepResult(CpuRunState.Running, 1));

        var dispatcher = new IOPageDispatcher();
        var slotManager = new SlotManager(dispatcher);
        using IMachine machine = new MachineBuilder()
            .WithCpuFactory(_ => cpu.Object)
            .AddComponent(slotManager)
            .AddComponent(new SerialTransportFactory())
            .RegisterStandardDeviceFactories(new DeviceFactoryRegistry())
            .FromProfile(Profile("local-ready"))
            .Build();

        machine.PowerOnAsync().GetAwaiter().GetResult();
        var card = (PocketSerialCard)slotManager.Slots[2]!;
        card.Acia.WriteCommand(0x0B, sideEffectFree: false);
        card.PostReceive(0x66);
        machine.Scheduler.DispatchDue();
        machine.Scheduler.JumpToNextEventAndDispatch();
        machine.Scheduler.JumpToNextEventAndDispatch();

        Assert.That(card.Acia.ReadData(sideEffectFree: true), Is.EqualTo(0x66));
    }

    /// <summary>
    /// Verifies machine power-off flushes posted host bytes.
    /// </summary>
    [Test]
    public void MachinePowerOff_FlushesPostedHostBytes()
    {
        var cpu = new Mock<ICpu>();
        cpu.Setup(core => core.Halted).Returns(false);
        cpu.Setup(core => core.IsStopRequested).Returns(false);
        cpu.Setup(core => core.Step()).Returns(new CpuStepResult(CpuRunState.Running, 1));

        var dispatcher = new IOPageDispatcher();
        var slotManager = new SlotManager(dispatcher);
        using IMachine machine = new MachineBuilder()
            .WithCpuFactory(_ => cpu.Object)
            .AddComponent(slotManager)
            .RegisterStandardDeviceFactories(new DeviceFactoryRegistry())
            .FromProfile(Profile("local-ready"))
            .Build();

        machine.PowerOnAsync().GetAwaiter().GetResult();
        var card = (PocketSerialCard)slotManager.Slots[2]!;
        card.Acia.WriteCommand(0x0B, sideEffectFree: false);
        card.PostReceive(0x77);
        machine.PowerOffAsync().GetAwaiter().GetResult();

        Assert.That(card.ReceiveFifoCount, Is.EqualTo(0));
    }

    /// <summary>
    /// Verifies loopback crossLines drives card lines through the default null-modem cable.
    /// </summary>
    [Test]
    public void Loopback_CrossLines_MapsFarEndLinesThroughNullModem()
    {
        using PocketSerialLiveCard session = PocketSerialLiveCard.Start(Config("loopback", crossLines: true));
        PocketSerialCard card = session.Card;
        Assert.That(card.Cable, Is.EqualTo("null-modem"));

        card.Acia.WriteCommand(0x0B, sideEffectFree: false);
        session.Context.Pump();
        Assert.Multiple(() =>
        {
            Assert.That(card.CardCtsAsserted, Is.True);
            Assert.That(card.CardDsrAsserted, Is.True);
            Assert.That(card.CardDcdAsserted, Is.True);
            Assert.That(card.CtsAsserted, Is.True);
            Assert.That(card.DsrAsserted, Is.True);
            Assert.That(card.DcdAsserted, Is.True);
        });

        card.Acia.WriteCommand(0x01, sideEffectFree: false);
        session.Context.Pump();
        Assert.Multiple(() =>
        {
            Assert.That(card.RtsAsserted, Is.False);
            Assert.That(card.DtrAsserted, Is.True);
            Assert.That(card.CardCtsAsserted, Is.False);
            Assert.That(card.CtsAsserted, Is.False);
            Assert.That(card.CardDsrAsserted, Is.True);
            Assert.That(card.DsrAsserted, Is.True);
        });
    }

    /// <summary>
    /// Verifies posted modem-side lines on <c>proline-ssc</c> map through the cable onto the 6551.
    /// </summary>
    [Test]
    public void PostLines_ProlineSsc_MapsModemCtsAndDcdThroughCable()
    {
        var config = Config("local-ready");
        config.Cable = "proline-ssc";
        using var card = new PocketSerialCard(config);
        card.Acia.WriteCommand(0x0B, sideEffectFree: false);

        card.PostLines(new SerialLineState(Dsr: false, Dcd: false, Cts: true, Ri: false));
        Assert.Multiple(() =>
        {
            Assert.That(card.Cable, Is.EqualTo("proline-ssc"));
            Assert.That(card.ModemCtsAsserted, Is.True);
            Assert.That(card.ModemDcdAsserted, Is.False);
            Assert.That(card.CardCtsAsserted, Is.True);
            Assert.That(card.CardDcdAsserted, Is.True);
            Assert.That(card.CardDsrAsserted, Is.False);
            Assert.That(card.DcdAsserted, Is.True);
            Assert.That(card.DsrAsserted, Is.False);
            Assert.That(card.Acia.PeekStatus() & Acia6551.StatusDsr, Is.EqualTo(Acia6551.StatusDsr));
            Assert.That(card.InjectReceivedByte(0x42), Is.True);
        });

        card.Acia.ReadData(sideEffectFree: false);
        card.PostLines(new SerialLineState(Dsr: true, Dcd: true, Cts: false, Ri: false));
        Assert.Multiple(() =>
        {
            Assert.That(card.CardCtsAsserted, Is.False);
            Assert.That(card.CardDcdAsserted, Is.False);
            Assert.That(card.DcdAsserted, Is.False);
            Assert.That(card.CtsAsserted, Is.False);
            Assert.That(card.InjectReceivedByte(0x43), Is.False);
        });
    }

    /// <summary>
    /// Verifies two cards in different slots each own a separate transport.
    /// </summary>
    [Test]
    public void TwoCards_DifferentSlots_OwnSeparateTransports()
    {
        var dispatcher = new IOPageDispatcher();
        var slots = new SlotManager(dispatcher);
        using PocketSerialLiveCard live1 = PocketSerialLiveCard.Start(Config("loopback", crossLines: false));
        using PocketSerialLiveCard live2 = PocketSerialLiveCard.Start(Config("local-ready"));
        PocketSerialCard slot1 = live1.Card;
        PocketSerialCard slot2 = live2.Card;
        slots.Install(1, slot1);
        slots.Install(2, slot2);

        slot1.Acia.WriteCommand(0x0B, sideEffectFree: false);
        slot2.Acia.WriteCommand(0x0B, sideEffectFree: false);
        slot1.Acia.WriteData(0x81, sideEffectFree: false);
        slot2.Acia.WriteData(0x82, sideEffectFree: false);
        live1.Context.Pump();
        live1.Context.AdvanceTransmit(slot1);
        live1.Context.Pump();
        live1.Context.AdvanceReceive(slot1);
        live1.Context.Pump();
        live2.Context.Pump();
        live2.Context.AdvanceTransmit(slot2);

        Assert.Multiple(() =>
        {
            Assert.That(slot1.Transport, Is.Not.SameAs(slot2.Transport));
            Assert.That(slot1.Transport.Kind, Is.EqualTo("loopback"));
            Assert.That(slot2.Transport.Kind, Is.EqualTo("local-ready"));
            Assert.That(slot1.Acia.ReadData(sideEffectFree: false), Is.EqualTo(0x81));
            Assert.That(slot2.Acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(0));
        });
    }

    private static PocketSerialConfig Config(string kind, bool crossLines = true)
        => new()
        {
            Transport = new PocketSerialConfig.PocketSerialTransportConfig { Kind = kind },
            Loopback = new PocketSerialConfig.PocketSerialLoopbackConfig { CrossLines = crossLines },
        };

    private static MachineProfile Profile(string kind)
        => new MachineProfileSerializer().Deserialize(
            $$"""
            {
              "name": "pocketserial-{{kind}}",
              "displayName": "PocketSerial {{kind}}",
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
                    { "slot": 2, "type": "pocketserial", "config": { "transport": { "kind": "{{kind}}" } } }
                  ]
                }
              }
            }
            """);

    private sealed class RejectOnceFactory : ISerialTransportFactory
    {
        public bool CanCreate(string kind) => SerialTransportFactory.BuiltIn.CanCreate(kind);

        public ISerialTransport Create(PocketSerialConfig config)
            => new RejectOnceTransport(SerialTransportFactory.BuiltIn.Create(config));
    }

    private sealed class RejectOnceTransport(ISerialTransport inner) : ISerialTransport
    {
        private bool rejected;

        public string Kind => inner.Kind;

        public void Start(ISerialTransportHost host) => inner.Start(host);

        public void Stop() => inner.Stop();

        public void ApplyIdleLines() => inner.ApplyIdleLines();

        public bool TryEnqueueTransmit(byte value)
        {
            if (!rejected)
            {
                rejected = true;
                return false;
            }

            return inner.TryEnqueueTransmit(value);
        }

        public void SetDtr(bool asserted) => inner.SetDtr(asserted);

        public void SetRts(bool asserted) => inner.SetRts(asserted);

        public void SetBreak(bool asserted) => inner.SetBreak(asserted);

        public void Dispose() => inner.Dispose();
    }

    private sealed class RecordingFactory : ISerialTransportFactory
    {
        public List<ISerialTransport> Created { get; } = [];

        public bool CanCreate(string kind) => SerialTransportFactory.BuiltIn.CanCreate(kind) || kind == "record";

        public ISerialTransport Create(PocketSerialConfig config)
        {
            ISerialTransport inner = SerialTransportFactory.BuiltIn.CanCreate(config.Transport.Kind)
                ? SerialTransportFactory.BuiltIn.Create(config)
                : new NullSerialTransport();
            var wrapped = new RecordingTransport(inner);
            Created.Add(wrapped);
            return wrapped;
        }
    }

    private sealed class RecordingTransport(ISerialTransport inner) : ISerialTransport
    {
        public int StopCount { get; private set; }

        public int DisposeCount { get; private set; }

        public string Kind => inner.Kind;

        public void Start(ISerialTransportHost host) => inner.Start(host);

        public void Stop()
        {
            StopCount++;
            inner.Stop();
        }

        public void ApplyIdleLines() => inner.ApplyIdleLines();

        public bool TryEnqueueTransmit(byte value) => inner.TryEnqueueTransmit(value);

        public void SetDtr(bool asserted) => inner.SetDtr(asserted);

        public void SetRts(bool asserted) => inner.SetRts(asserted);

        public void SetBreak(bool asserted) => inner.SetBreak(asserted);

        public void Dispose()
        {
            DisposeCount++;
            inner.Dispose();
        }
    }

    private sealed class TransportHarness
    {
        private TransportHarness(PocketSerialCard card, PocketSerialTestContext context)
        {
            Card = card;
            Context = context;
        }

        public PocketSerialCard Card { get; }

        public PocketSerialTestContext Context { get; }

        public IScheduler Scheduler => Context.Scheduler;

        public PocketSerialTestContext Dispatcher => Context;

        public List<int> ApplyThreadIds => Context.ApplyThreadIds;

        public static TransportHarness Create(PocketSerialConfig config, ISerialTransportFactory? factory = null)
        {
            var context = new PocketSerialTestContext();
            var card = new PocketSerialCard(config, logger: null, factory);
            card.Initialize(context);
            context.Pump();
            context.ApplyThreadIds.Clear();
            return new TransportHarness(card, context);
        }

        public void Pump() => Context.Pump();

        public void AdvanceTransmit()
            => Context.AdvanceTransmit(Card);

        public void AdvanceReceive()
            => Context.AdvanceReceive(Card);
    }
}