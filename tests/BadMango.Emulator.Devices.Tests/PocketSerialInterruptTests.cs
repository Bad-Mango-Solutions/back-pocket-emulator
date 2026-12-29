// <copyright file="PocketSerialInterruptTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Cpu;
using BadMango.Emulator.Core.Signaling;

/// <summary>
/// Synthetic tests for PocketSerial interrupt delivery through <see cref="SignalLine.IRQ"/>.
/// </summary>
[TestFixture]
public sealed class PocketSerialInterruptTests
{
    private const int OtherIrqSourceId = 0x51FE;
    private const ushort ProgramAddress = 0x0800;
    private const ushort DispatcherAddress = 0x0300;
    private const ushort HandlerAddress = 0x0320;
    private const ushort RingIndexAddress = 0x0200;
    private const ushort HandlerStatusAddress = 0x0202;
    private const ushort RingAddress = 0x0400;
    private const int MaxGuestSteps = 20_000;
    private int cliOffset;

    /// <summary>
    /// Verifies receive, transmit, and DSR/DCD conditions assert <see cref="SignalLine.IRQ"/>
    /// with the card device id when SW2-6 is ON, and release per §7.2.
    /// </summary>
    [Test]
    public void Section71Conditions_Sw26On_AssertAndReleaseCardIrq()
    {
        using PocketSerialGuestMachine machine = CreateIrqMachine(slot: 2);
        int deviceId = machine.DeviceId(2);
        var assertedIds = new List<int>();
        machine.Machine.Signals.SignalChanged += (line, asserted, id, _) =>
        {
            if (line == SignalLine.IRQ && asserted)
            {
                assertedIds.Add(id);
            }
        };

        machine.EnableReceiveIrq(2);
        Assert.That(machine.Card(2).InjectReceivedByte(0x41), Is.True);
        AssertCardIrq(machine, 2, pending: true);
        Assert.That(assertedIds, Does.Contain(deviceId));
        machine.Card(2).Acia.ReadStatus(sideEffectFree: false);
        AssertCardIrq(machine, 2, pending: false);
        machine.Card(2).Acia.ReadData(sideEffectFree: false);

        machine.WriteCommand(2, 0x05);
        AssertCardIrq(machine, 2, pending: true);
        machine.WriteCommand(2, 0x09);
        AssertCardIrq(machine, 2, pending: false);

        machine.WriteCommand(2, 0x0B);
        machine.Card(2).SetLineInputs(cts: true, dsr: false, dcd: true);
        AssertCardIrq(machine, 2, pending: true);
        machine.Card(2).Acia.ReadStatus(sideEffectFree: false);
        AssertCardIrq(machine, 2, pending: false);

        machine.EnableReceiveIrq(2);
        Assert.That(machine.Card(2).InjectReceivedByte(0x42), Is.True);
        machine.WriteCommand(2, 0x08);
        AssertCardIrq(machine, 2, pending: false);

        machine.EnableReceiveIrq(2);
        Assert.That(machine.Card(2).InjectReceivedByte(0x43), Is.True);
        machine.Card(2).Acia.ProgrammedReset(sideEffectFree: false);
        AssertCardIrq(machine, 2, pending: false);

        machine.EnableReceiveIrq(2);
        Assert.That(machine.Card(2).InjectReceivedByte(0x44), Is.True);
        machine.Card(2).OnResetAsserted(machine.Machine.Now);
        Assert.That(machine.Machine.Signals.IsAsserted(SignalLine.IRQ), Is.False);
        Assert.That(machine.Card(2).Acia.IrqPending, Is.False);
    }

    /// <summary>
    /// Verifies SW2-6 OFF never asserts <see cref="SignalLine.IRQ"/> while status bit 7 still reports the pending IRQ.
    /// </summary>
    [Test]
    public void Sw26Off_NeverAssertsBusIrq_StatusBit7StillReportsPending()
    {
        using PocketSerialGuestMachine machine = CreateIrqMachine(slot: 2, interruptsEnabled: false);
        machine.EnableReceiveIrq(2);
        Assert.That(machine.Card(2).InjectReceivedByte(0x55), Is.True);

        Assert.Multiple(() =>
        {
            Assert.That(machine.Card(2).InterruptsEnabled, Is.False);
            Assert.That(machine.Card(2).Acia.PeekStatus() & Acia6551.StatusIrq, Is.EqualTo(Acia6551.StatusIrq));
            Assert.That(machine.Card(2).IrqPending, Is.True);
            Assert.That(machine.Machine.Signals.IsAsserted(SignalLine.IRQ), Is.False);
        });
    }

    /// <summary>
    /// Verifies DSR and DCD transitions raise IRQ when DTR is on, even with receive IRQ disabled.
    /// </summary>
    [Test]
    public void DsrDcdTransition_RaisesIrqWhenDtrOn_EvenWithReceiveIrqDisabled()
    {
        using PocketSerialGuestMachine machine = CreateIrqMachine(slot: 2);
        machine.WriteCommand(2, 0x0B);

        machine.Card(2).SetLineInputs(cts: true, dsr: false, dcd: true);
        AssertCardIrq(machine, 2, pending: true);
        machine.Card(2).Acia.ReadStatus(sideEffectFree: false);
        machine.Card(2).SetLineInputs(cts: true, dsr: false, dcd: true);

        machine.Card(2).SetLineInputs(cts: true, dsr: false, dcd: false);
        AssertCardIrq(machine, 2, pending: true);
        Assert.That(machine.Card(2).Acia.PeekStatus() & Acia6551.StatusIrq, Is.EqualTo(Acia6551.StatusIrq));
    }

    /// <summary>
    /// Verifies parity, framing, and overrun do not assert the bus IRQ when receive IRQ is disabled.
    /// </summary>
    [Test]
    public void ErrorBits_DoNotAssertIrqWhenReceiveIrqDisabled()
    {
        using PocketSerialGuestMachine machine = CreateIrqMachine(slot: 2);
        machine.WriteCommand(2, 0x0B);
        Assert.That(machine.Card(2).InjectReceivedByte(0x61, parityError: true, framingError: true), Is.True);
        Assert.That(machine.Card(2).InjectReceivedByte(0x62), Is.True);

        Assert.Multiple(() =>
        {
            Assert.That(machine.Card(2).Acia.IrqPending, Is.False);
            Assert.That(machine.Machine.Signals.IsAsserted(SignalLine.IRQ), Is.False);
            Assert.That(machine.Card(2).Acia.PeekStatus() & Acia6551.StatusOvrn, Is.EqualTo(Acia6551.StatusOvrn));
        });
    }

    /// <summary>
    /// Verifies a masked CPU leaves the line asserted, polling still sees RDRF, and the handler runs after CLI.
    /// </summary>
    [Test]
    public void MaskedCpu_HoldsIrqUntilCli_PolledStatusStillSeesRdrf()
    {
        using PocketSerialGuestMachine machine = CreateIrqMachine(slot: 2);
        LoadGuestProgram(machine, waitCount: 1, enableCli: false);
        machine.Machine.Cpu.Reset();
        RunUntil(machine, () => machine.Read(0x0203) == 0xA5, "guest setup");

        Assert.That(machine.Card(2).InjectReceivedByte(0x71), Is.True);
        for (int i = 0; i < 16; i++)
        {
            machine.Machine.Step();
        }

        Assert.Multiple(() =>
        {
            Assert.That(machine.Machine.Signals.IsAsserted(SignalLine.IRQ), Is.True);
            Assert.That(machine.Card(2).Acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(Acia6551.StatusRdrf));
            Assert.That(machine.Read(RingIndexAddress), Is.EqualTo(0));
            Assert.That(machine.Machine.Cpu.Registers.P.IsInterruptDisabled(), Is.True);
        });

        machine.Write((ushort)(ProgramAddress + cliOffset), 0x58);
        machine.Machine.Cpu.Registers.PC.SetAddr(ProgramAddress);
        RunUntil(machine, () => machine.Machine.Cpu.Halted, "handler after CLI");

        Assert.Multiple(() =>
        {
            Assert.That(machine.Read(RingIndexAddress), Is.EqualTo(1));
            Assert.That(machine.Read(RingAddress), Is.EqualTo(0x71));
            Assert.That(machine.Machine.Signals.IsAsserted(SignalLine.IRQ), Is.False);
        });
    }

    /// <summary>
    /// Verifies a ProDOS-style <c>$03FE</c> handler receives bytes through the interrupt path into a 256-byte ring.
    /// </summary>
    [Test]
    public void GuestHandler_ReceivesBytesInto256ByteRing()
    {
        using PocketSerialGuestMachine machine = CreateIrqMachine(slot: 2);
        LoadGuestProgram(machine, waitCount: 4, enableCli: true);
        machine.Machine.Cpu.Reset();
        RunUntil(machine, () => machine.Read(0x0203) == 0xA5, "guest setup");

        byte[] payload = [0x10, 0x20, 0x30, 0x40];
        foreach (byte value in payload)
        {
            Assert.That(machine.Card(2).InjectReceivedByte(value), Is.True);
            byte expected = (byte)(machine.Read(RingIndexAddress) + 1);
            RunUntil(machine, () => machine.Read(RingIndexAddress) >= expected, $"ring byte ${value:X2}");
        }

        RunUntil(machine, () => machine.Machine.Cpu.Halted, "guest STP");

        Assert.Multiple(() =>
        {
            Assert.That(machine.Machine.Cpu.HaltReason, Is.EqualTo(HaltState.Stp));
            Assert.That(machine.Read(RingIndexAddress), Is.EqualTo(4));
            Assert.That(
                new[]
                {
                    machine.Read(RingAddress),
                    machine.Read((ushort)(RingAddress + 1)),
                    machine.Read((ushort)(RingAddress + 2)),
                    machine.Read((ushort)(RingAddress + 3)),
                },
                Is.EqualTo(payload));
            Assert.That(machine.Read(HandlerStatusAddress) & 0x01, Is.EqualTo(0));
        });
    }

    /// <summary>
    /// Verifies the ProDOS-style handler returns with carry set when status bit 7 is clear.
    /// </summary>
    [Test]
    public void GuestHandler_ForeignIrq_ReturnsCarrySet()
    {
        using PocketSerialGuestMachine machine = CreateIrqMachine(slot: 2);
        LoadGuestProgram(machine, waitCount: 1, enableCli: true);
        machine.Machine.Cpu.Reset();
        RunUntil(machine, () => machine.Read(0x0203) == 0xA5, "guest setup");

        machine.Machine.Signals.Assert(SignalLine.IRQ, OtherIrqSourceId, machine.Machine.Now);
        RunUntil(machine, () => machine.Read(HandlerStatusAddress) != 0, "foreign IRQ handler");
        machine.Machine.Signals.Deassert(SignalLine.IRQ, OtherIrqSourceId, machine.Machine.Now);

        Assert.That(machine.Read(HandlerStatusAddress) & 0x01, Is.EqualTo(0x01));
        Assert.That(machine.Read(RingIndexAddress), Is.EqualTo(0));
    }

    /// <summary>
    /// Verifies two cards in different slots assert and release IRQ independently.
    /// </summary>
    [Test]
    public void TwoCards_AssertAndReleaseIrqIndependently()
    {
        using PocketSerialGuestMachine machine = CreateIrqMachine(slot: 1, secondSlot: 2);
        int slot1Id = machine.DeviceId(1);
        int slot2Id = machine.DeviceId(2);
        Assert.That(slot1Id, Is.Not.EqualTo(slot2Id));

        machine.EnableReceiveIrq(1);
        machine.EnableReceiveIrq(2);
        Assert.That(machine.Card(1).InjectReceivedByte(0xA1), Is.True);
        Assert.That(machine.Card(2).InjectReceivedByte(0xA2), Is.True);
        Assert.That(machine.Machine.Signals.IsAsserted(SignalLine.IRQ), Is.True);

        machine.Card(1).Acia.ReadStatus(sideEffectFree: false);
        Assert.Multiple(() =>
        {
            Assert.That(machine.Card(1).Acia.IrqPending, Is.False);
            Assert.That(machine.Card(2).Acia.IrqPending, Is.True);
            Assert.That(machine.Machine.Signals.IsAsserted(SignalLine.IRQ), Is.True);
        });

        machine.Machine.Signals.Assert(SignalLine.IRQ, OtherIrqSourceId, machine.Machine.Now);
        machine.Card(2).Acia.ReadStatus(sideEffectFree: false);
        Assert.That(machine.Machine.Signals.IsAsserted(SignalLine.IRQ), Is.True);

        machine.Machine.Signals.Deassert(SignalLine.IRQ, OtherIrqSourceId, machine.Machine.Now);
        Assert.That(machine.Machine.Signals.IsAsserted(SignalLine.IRQ), Is.False);
    }

    /// <summary>
    /// Verifies disposing a card deasserts only that card's IRQ source.
    /// </summary>
    [Test]
    public void Dispose_DeassertsOnlyThatCardIrqSource()
    {
        using PocketSerialGuestMachine machine = CreateIrqMachine(slot: 1, secondSlot: 2);
        machine.EnableReceiveIrq(1);
        machine.EnableReceiveIrq(2);
        Assert.That(machine.Card(1).InjectReceivedByte(0xB1), Is.True);
        Assert.That(machine.Card(2).InjectReceivedByte(0xB2), Is.True);

        machine.Card(1).Dispose();
        Assert.That(machine.Machine.Signals.IsAsserted(SignalLine.IRQ), Is.True);
        machine.Card(2).Acia.ReadStatus(sideEffectFree: false);
        Assert.That(machine.Machine.Signals.IsAsserted(SignalLine.IRQ), Is.False);
    }

    /// <summary>
    /// Verifies a status read during the IRQ assertion callback releases the bus source.
    /// </summary>
    [Test]
    public void SignalChanged_StatusReadOnAssert_ReleasesBusIrq()
    {
        using PocketSerialGuestMachine machine = CreateIrqMachine(slot: 2);
        machine.Machine.Signals.SignalChanged += (line, asserted, _, _) =>
        {
            if (line == SignalLine.IRQ && asserted)
            {
                machine.Card(2).Acia.ReadStatus(sideEffectFree: false);
            }
        };

        machine.EnableReceiveIrq(2);
        Assert.That(machine.Card(2).InjectReceivedByte(0x5A), Is.True);

        Assert.Multiple(() =>
        {
            Assert.That(machine.Card(2).Acia.IrqPending, Is.False);
            Assert.That(machine.Machine.Signals.IsAsserted(SignalLine.IRQ), Is.False);
        });
    }

    /// <summary>
    /// Verifies a new receive during the IRQ release callback asserts the bus source again.
    /// </summary>
    [Test]
    public void SignalChanged_ReceiveOnDeassert_ReassertsBusIrq()
    {
        using PocketSerialGuestMachine machine = CreateIrqMachine(slot: 2);
        machine.EnableReceiveIrq(2);
        Assert.That(machine.Card(2).InjectReceivedByte(0x11), Is.True);
        machine.Card(2).Acia.ReadData(sideEffectFree: false);

        machine.Machine.Signals.SignalChanged += (line, asserted, _, _) =>
        {
            if (line == SignalLine.IRQ && !asserted)
            {
                machine.Card(2).InjectReceivedByte(0x22);
            }
        };

        machine.Card(2).Acia.ReadStatus(sideEffectFree: false);

        Assert.Multiple(() =>
        {
            Assert.That(machine.Card(2).Acia.IrqPending, Is.True);
            Assert.That(machine.Card(2).Acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(Acia6551.StatusRdrf));
            Assert.That(machine.Machine.Signals.IsAsserted(SignalLine.IRQ), Is.True);
        });
    }

    private static PocketSerialGuestMachine CreateIrqMachine(int slot, int? secondSlot = null, bool interruptsEnabled = true)
    {
        var cards = new List<SlotCardProfile>
        {
            PocketSerialGuestMachine.LocalReadyCard(slot, interruptsEnabled),
        };
        if (secondSlot is int other)
        {
            cards.Add(PocketSerialGuestMachine.LocalReadyCard(other));
        }

        return PocketSerialGuestMachine.Create(cards);
    }

    private static void AssertCardIrq(PocketSerialGuestMachine machine, int slot, bool pending)
    {
        Assert.Multiple(() =>
        {
            Assert.That(machine.Card(slot).Acia.IrqPending, Is.EqualTo(pending));
            Assert.That(machine.Machine.Signals.IsAsserted(SignalLine.IRQ), Is.EqualTo(pending));
        });
    }

    private static void RunUntil(PocketSerialGuestMachine machine, Func<bool> done, string reason)
    {
        for (int step = 0; step < MaxGuestSteps; step++)
        {
            if (done())
            {
                return;
            }

            machine.Machine.Step();
        }

        Assert.Fail($"Guest program did not reach {reason} within {MaxGuestSteps} steps.");
    }

    private static byte[] BuildMainProgram(byte waitCount, bool enableCli, out int cliOffset)
    {
        var bytes = new List<byte>
        {
            0x78,                         // SEI
            0xA9, 0x1E,                   // LDA #$1E
            0x8D, 0xAB, 0xC0,             // STA $C0AB
            0xA9, 0x09,                   // LDA #$09
            0x8D, 0xAA, 0xC0,             // STA $C0AA
            0xA9, 0xA5,                   // LDA #$A5
            0x8D, 0x03, 0x02,             // STA $0203
        };
        cliOffset = bytes.Count;
        bytes.Add(enableCli ? (byte)0x58 : (byte)0xEA); // CLI or NOP
        bytes.AddRange(
        [
            0xAD, 0x00, 0x02,             // LDA $0200
            0xC9, waitCount,              // CMP #waitCount
            0x90, 0xF9,                   // BCC loop
            0xDB,                         // STP
        ]);
        return [.. bytes];
    }

    private void LoadGuestProgram(PocketSerialGuestMachine machine, byte waitCount, bool enableCli)
    {
        machine.LoadInterruptVectors();
        machine.WriteBytes(HandlerAddress, PocketSerialGuestPrograms.Handler(slot: 2));
        byte[] program = BuildMainProgram(waitCount, enableCli, out int builtCliOffset);
        cliOffset = builtCliOffset;
        machine.WriteBytes(ProgramAddress, program);
        machine.Write(RingIndexAddress, 0);
        machine.Write(HandlerStatusAddress, 0);
        machine.Write(0x0203, 0);
    }
}