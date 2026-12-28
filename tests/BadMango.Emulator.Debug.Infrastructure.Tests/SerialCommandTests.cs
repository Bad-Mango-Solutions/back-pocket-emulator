// <copyright file="SerialCommandTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Tests;

using System.Text.Json;

using Autofac;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Debug.Infrastructure.Commands;
using BadMango.Emulator.Debug.Infrastructure.Commands.DeviceCommands;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Synthetic tests for the <c>serial</c> debug commands.
/// </summary>
[TestFixture]
public sealed class SerialCommandTests
{
    /// <summary>
    /// Verifies the module registers the serial command.
    /// </summary>
    [Test]
    public void Module_RegistersSerialCommand()
    {
        var builder = new ContainerBuilder();
        builder.RegisterModule<DeviceDebugCommandsModule>();
        using var container = builder.Build();
        var handlers = container.Resolve<IEnumerable<ICommandHandler>>().ToList();
        Assert.That(handlers.Select(handler => handler.Name), Does.Contain("serial"));
    }

    /// <summary>
    /// Verifies <c>serial status</c> reports ACIA registers, framing, and card identity.
    /// </summary>
    [Test]
    public void Status_ReportsRegistersFramingAndCardIdentity()
    {
        using var harness = SerialHarness.Create(slots: [2]);
        harness.EnablePort(2);

        CommandResult result = harness.Execute(["status", "2"]);
        string output = harness.Output;

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(output, Does.Contain("PocketSerial slot 2"));
            Assert.That(output, Does.Contain("Command:  $0B"));
            Assert.That(output, Does.Contain("Control:  $1E"));
            Assert.That(output, Does.Contain("Baud:"));
            Assert.That(output, Does.Contain("Framing:"));
            Assert.That(output, Does.Contain("SW1:"));
            Assert.That(output, Does.Contain("Cable:"));
            Assert.That(output, Does.Contain("Transport:"));
            Assert.That(output, Does.Contain("Policy:"));
        });
    }

    /// <summary>
    /// Verifies inspection commands leave RDRF and IRQ set.
    /// </summary>
    [Test]
    public void Inspection_IsSideEffectFree()
    {
        using var harness = SerialHarness.Create(slots: [2]);
        PocketSerialCard card = harness.Card(2);
        card.Acia.WriteCommand(0x09, sideEffectFree: false);
        Assert.That(card.InjectReceivedByte(0x61), Is.True);

        Assert.That(harness.Execute(["status"]).Success, Is.True);
        Assert.That(harness.Execute(["lines"]).Success, Is.True);
        Assert.That(harness.Execute(["buffers"]).Success, Is.True);
        Assert.That(harness.Execute(["trace", "show"]).Success, Is.True);

        Assert.Multiple(() =>
        {
            Assert.That(card.PeekData(), Is.EqualTo(0x61));
            Assert.That(card.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(Acia6551.StatusRdrf));
            Assert.That(card.PeekStatus() & Acia6551.StatusIrq, Is.EqualTo(Acia6551.StatusIrq));
            Assert.That(card.IrqPending, Is.True);
        });
    }

    /// <summary>
    /// Verifies <c>serial lines</c> reports modem, card, 6551, and active-low status bits.
    /// </summary>
    [Test]
    public void Lines_ReportsModemCardAciaAndActiveLowStatusBits()
    {
        using var harness = SerialHarness.Create(slots: [2]);
        CommandResult result = harness.Execute(["lines", "2"]);

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(harness.Output, Does.Contain("Modem:"));
            Assert.That(harness.Output, Does.Contain("Card:"));
            Assert.That(harness.Output, Does.Contain("6551:"));
            Assert.That(harness.Output, Does.Contain("Status bits:"));
            Assert.That(harness.Output, Does.Contain("active low"));
        });
    }

    /// <summary>
    /// Verifies <c>serial inject</c> uses the FIFO and baud pacing, including overrun.
    /// </summary>
    [Test]
    public void Inject_UsesFifoPacingAndOverrun()
    {
        using var harness = SerialHarness.Create(slots: [2]);
        harness.EnablePort(2);
        PocketSerialCard card = harness.Card(2);

        Assert.That(harness.Execute(["inject", "2", "17"]).Success, Is.False);
        Assert.That(harness.Execute(["inject", "2", "$11", "$22"]).Success, Is.True);
        harness.Pump();
        Assert.Multiple(() =>
        {
            Assert.That(card.ReceiveShifterBusy, Is.True);
            Assert.That(card.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(0));
        });

        harness.AdvanceReceive(2);
        Assert.That(harness.Execute(["buffers", "2"]).Success, Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(card.OverrunCount, Is.EqualTo(1));
            Assert.That(card.PeekData(), Is.EqualTo(0x11));
            Assert.That(harness.Output, Does.Contain("Overruns: 1"));
        });
    }

    /// <summary>
    /// Verifies set-line, pulse, and release-lines go through the cable mapping.
    /// </summary>
    [Test]
    public void LineCommands_ForcePulseAndReleaseThroughCable()
    {
        var config = new PocketSerialConfig { Cable = "proline-ssc" };
        using var harness = SerialHarness.Create(slots: [2], config);
        PocketSerialCard card = harness.Card(2);

        Assert.That(harness.Execute(["set-line", "2", "cts", "off", "dcd", "off"]).Success, Is.False);
        Assert.That(card.ModemCtsAsserted, Is.True);
        Assert.That(harness.Execute(["pulse", "2", "ri", "5", "50"]).Success, Is.False);
        Assert.That(card.RiAsserted, Is.False);
        Assert.That(harness.Execute(["set-line", "2", "dcd", "off"]).Success, Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(card.ModemDcdAsserted, Is.False);
            Assert.That(card.CardDsrAsserted, Is.False);
        });

        Assert.That(harness.Execute(["release-lines", "2"]).Success, Is.True);
        Assert.That(card.ModemDcdAsserted, Is.True);
        Assert.That(card.CardDsrAsserted, Is.True);

        Assert.That(harness.Execute(["pulse", "2", "ri", "5"]).Success, Is.True);
        Assert.That(card.RiAsserted, Is.True);
        harness.AdvanceMilliseconds(5);
        Assert.That(card.RiAsserted, Is.False);
    }

    /// <summary>
    /// Verifies two cards are listed and addressed independently.
    /// </summary>
    [Test]
    public void DualSlot_ListsAndTargetsEachCard()
    {
        using var harness = SerialHarness.Create(slots: [2, 4]);
        harness.EnablePort(2);
        harness.EnablePort(4);

        Assert.That(harness.Execute(["status"]).Success, Is.True);
        Assert.That(harness.Output, Does.Contain("slot 2"));
        Assert.That(harness.Output, Does.Contain("slot 4"));

        Assert.That(harness.Execute(["inject", "$41"]).Success, Is.False);
        Assert.That(harness.Execute(["inject", "2", "$41"]).Success, Is.True);
        Assert.That(harness.Execute(["inject", "4", "$42"]).Success, Is.True);
        harness.Pump();

        Assert.Multiple(() =>
        {
            Assert.That(harness.Card(2).ReceiveShifterBusy, Is.True);
            Assert.That(harness.Card(4).ReceiveShifterBusy, Is.True);
        });

        Assert.That(harness.Execute(["set-line", "2", "cts", "off"]).Success, Is.True);
        Assert.That(harness.Card(2).ModemCtsAsserted, Is.False);
        Assert.That(harness.Card(4).ModemCtsAsserted, Is.True);
    }

    /// <summary>
    /// Verifies trace toggles, shows, and stays per card.
    /// </summary>
    [Test]
    public void Trace_TogglesShowsAndCapsPerCard()
    {
        using var harness = SerialHarness.Create(slots: [2, 4]);
        Assert.That(harness.Execute(["trace", "2", "on"]).Success, Is.True);
        harness.GuestWrite(2, 0x0A, 0x0B);
        harness.GuestRead(2, 0x09);
        Assert.That(harness.Execute(["trace", "2", "show"]).Success, Is.True);
        Assert.That(harness.Output, Does.Contain("trace: on"));
        Assert.That(harness.Output, Does.Contain("$C0AA"));

        Assert.That(harness.Execute(["trace", "4", "show"]).Success, Is.True);
        Assert.That(harness.Output, Does.Contain("trace: off"));

        Assert.That(harness.Execute(["trace", "2", "off"]).Success, Is.True);
        int before = harness.Card(2).SnapshotTrace().Length;
        harness.GuestRead(2, 0x0B);
        Assert.That(harness.Card(2).SnapshotTrace(), Has.Length.EqualTo(before));
    }

    /// <summary>
    /// Verifies <c>--json</c> writes an <c>emudbg/v1</c> envelope.
    /// </summary>
    [Test]
    public void Json_UsesEmudbgV1Envelope()
    {
        using var harness = SerialHarness.Create(slots: [2]);
        CommandResult result = harness.Execute(["status", "2", "--json"]);
        Assert.That(result.Success, Is.True, result.Message);

        using JsonDocument json = JsonDocument.Parse(harness.Output);
        JsonElement root = json.RootElement;
        Assert.Multiple(() =>
        {
            Assert.That(root.GetProperty("schema").GetString(), Is.EqualTo("emudbg/v1"));
            Assert.That(root.GetProperty("payload").GetProperty("subcommand").GetString(), Is.EqualTo("status"));
            Assert.That(root.GetProperty("payload").GetProperty("status")[0].GetProperty("slot").GetInt32(), Is.EqualTo(2));
            Assert.That(root.GetProperty("payload").GetProperty("status")[0].TryGetProperty("control", out _), Is.True);
        });
    }

    private sealed class SerialHarness : IDisposable
    {
        private readonly StringWriter outputWriter;
        private readonly StringWriter errorWriter;
        private readonly DebugContext debugContext;
        private readonly IMachine machine;
        private readonly IOPageDispatcher dispatcher;
        private readonly Dictionary<int, PocketSerialCard> cards = [];

        private SerialHarness(
            IMachine machine,
            IOPageDispatcher dispatcher,
            DebugContext debugContext,
            StringWriter outputWriter,
            StringWriter errorWriter)
        {
            this.machine = machine;
            this.dispatcher = dispatcher;
            this.debugContext = debugContext;
            this.outputWriter = outputWriter;
            this.errorWriter = errorWriter;
        }

        public string Output => outputWriter.ToString();

        public static SerialHarness Create(int[] slots, PocketSerialConfig? config = null)
        {
            var dispatcher = new IOPageDispatcher();
            var slotManager = new SlotManager(dispatcher);
            var machine = new MachineBuilder()
                .WithAddressSpace(16)
                .WithCpuFactory(ctx => new Cpu65C02(ctx))
                .MapRegion(
                    0x0000,
                    64 * 1024,
                    new RamTarget(new PhysicalMemory(64 * 1024, "serial-ram").Slice(0, 64 * 1024)),
                    RegionTag.Ram,
                    PagePerms.All)
                .AddComponent(dispatcher)
                .AddComponent(slotManager)
                .Build();

            var cards = new Dictionary<int, PocketSerialCard>();
            foreach (int slot in slots)
            {
                var card = new PocketSerialCard(config?.Clone() ?? new PocketSerialConfig());
                machine.InsertSlotCard(slot, card);
                cards[slot] = card;
            }

            machine.PowerOnAsync().GetAwaiter().GetResult();
            var outputWriter = new StringWriter();
            var errorWriter = new StringWriter();
            var debugContext = new DebugContext(new CommandDispatcher(), outputWriter, errorWriter);
            debugContext.AttachMachine(machine);
            var harness = new SerialHarness(machine, dispatcher, debugContext, outputWriter, errorWriter);
            foreach ((int slot, PocketSerialCard card) in cards)
            {
                harness.cards[slot] = card;
            }

            return harness;
        }

        public PocketSerialCard Card(int slot) => cards[slot];

        public CommandResult Execute(string[] args)
        {
            outputWriter.GetStringBuilder().Clear();
            return new SerialCommand().Execute(debugContext, args);
        }

        public void EnablePort(int slot)
        {
            cards[slot].Acia.WriteControl(0x1E, sideEffectFree: false);
            cards[slot].Acia.WriteCommand(0x0B, sideEffectFree: false);
        }

        public void Pump() => machine.Scheduler.DispatchDue();

        public void AdvanceReceive(int frames)
        {
            for (int i = 0; i < frames; i++)
            {
                machine.Scheduler.Advance((ulong)cards.Values.First().ReceiveCyclesPerFrame);
            }
        }

        public void AdvanceMilliseconds(int milliseconds)
        {
            ulong cycles = (ulong)Math.Max(
                1,
                Math.Round(PocketSerialCard.DefaultCpuClockHz * milliseconds / 1000.0, MidpointRounding.AwayFromZero));
            machine.Scheduler.Advance(cycles);
        }

        public byte GuestRead(int slot, byte offset)
        {
            byte pageOffset = (byte)(0x80 + (slot << 4) + offset);
            Addr address = 0xC000u + pageOffset;
            return dispatcher.Read(pageOffset, DataRead(address));
        }

        public void GuestWrite(int slot, byte offset, byte value)
        {
            byte pageOffset = (byte)(0x80 + (slot << 4) + offset);
            Addr address = 0xC000u + pageOffset;
            dispatcher.Write(pageOffset, value, DataWrite(address, value));
        }

        public void Dispose()
        {
            machine.Dispose();
            outputWriter.Dispose();
            errorWriter.Dispose();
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
                Cycle: 1,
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
                Cycle: 1,
                Flags: AccessFlags.None);
    }
}