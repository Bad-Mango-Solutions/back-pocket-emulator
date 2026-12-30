// <copyright file="Acia6551Tests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

/// <summary>
/// Synthetic register-level tests for <see cref="Acia6551"/>.
/// </summary>
[TestFixture]
public sealed class Acia6551Tests
{
    /// <summary>
    /// Verifies power-on status, command, and control match the hardware-reset values.
    /// </summary>
    [Test]
    public void HardwareReset_PowerOn_MatchesSpecifiedRegisters()
    {
        var acia = new Acia6551();

        Assert.Multiple(() =>
        {
            Assert.That(acia.Command, Is.EqualTo(0x00));
            Assert.That(acia.Control, Is.EqualTo(0x00));
            Assert.That(acia.PeekStatus(), Is.EqualTo(Acia6551.StatusTdre));
            Assert.That(acia.ReadData(sideEffectFree: true), Is.EqualTo(0x00));
            Assert.That(acia.IrqPending, Is.False);
            Assert.That(acia.DtrAsserted, Is.False);
            Assert.That(acia.RtsAsserted, Is.False);
        });
    }

    /// <summary>
    /// Verifies an empty data read returns the last received byte, or $00 after reset.
    /// </summary>
    [Test]
    public void ReadData_EmptyHolding_ReturnsLastReceivedOrZero()
    {
        var acia = EnabledAcia();
        Assert.That(acia.ReceiveByte(0x41), Is.True);
        Assert.That(acia.ReadData(sideEffectFree: false), Is.EqualTo(0x41));

        Assert.Multiple(() =>
        {
            Assert.That(acia.ReadData(sideEffectFree: false), Is.EqualTo(0x41));
            Assert.That(acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(0));
        });

        acia.HardwareReset();
        Assert.That(acia.ReadData(sideEffectFree: false), Is.EqualTo(0x00));
    }

    /// <summary>
    /// Verifies a data read clears RDRF and a second write overwrites a stalled holding register.
    /// </summary>
    [Test]
    public void WriteData_CtsHeldOff_OverwritesHoldingRegister()
    {
        var acia = EnabledAcia();
        var transmitted = new List<byte>();
        acia.ByteTransmitted += transmitted.Add;
        acia.SetLineInputs(cts: false, dsr: true, dcd: true);

        acia.WriteData(0x11, sideEffectFree: false);
        acia.WriteData(0x22, sideEffectFree: false);

        Assert.That(acia.PeekStatus() & Acia6551.StatusTdre, Is.EqualTo(0));
        Assert.That(transmitted, Is.Empty);

        acia.SetLineInputs(cts: true, dsr: true, dcd: true);
        Assert.That(acia.PeekStatus() & Acia6551.StatusTdre, Is.EqualTo(Acia6551.StatusTdre));
        Assert.That(transmitted, Is.Empty);
        acia.CompleteTransmit();

        Assert.Multiple(() =>
        {
            Assert.That(transmitted, Is.EqualTo(new byte[] { 0x22 }));
            Assert.That(acia.PeekStatus() & Acia6551.StatusTdre, Is.EqualTo(Acia6551.StatusTdre));
        });
    }

    /// <summary>
    /// Verifies DSR and DCD status bits are active low.
    /// </summary>
    [Test]
    public void ReadStatus_DsrAndDcd_AreActiveLow()
    {
        var acia = new Acia6551();
        acia.SetLineInputs(cts: true, dsr: true, dcd: true);
        byte asserted = acia.ReadStatus(sideEffectFree: true);

        acia.SetLineInputs(cts: true, dsr: false, dcd: false);
        byte lost = acia.ReadStatus(sideEffectFree: true);

        Assert.Multiple(() =>
        {
            Assert.That(asserted & Acia6551.StatusDsr, Is.EqualTo(0));
            Assert.That(asserted & Acia6551.StatusDcd, Is.EqualTo(0));
            Assert.That(lost & Acia6551.StatusDsr, Is.EqualTo(Acia6551.StatusDsr));
            Assert.That(lost & Acia6551.StatusDcd, Is.EqualTo(Acia6551.StatusDcd));
        });
    }

    /// <summary>
    /// Verifies a status read clears IRQ and leaves DSR, DCD, TDRE, RDRF, and error bits.
    /// </summary>
    [Test]
    public void ReadStatus_ClearsIrqOnly()
    {
        var acia = EnabledAcia();
        acia.ReceiveByte(0x55, parityErrorOnByte: true);
        byte before = acia.ReadStatus(sideEffectFree: true);
        byte after = acia.ReadStatus(sideEffectFree: false);
        byte again = acia.ReadStatus(sideEffectFree: true);

        Assert.Multiple(() =>
        {
            Assert.That(before & Acia6551.StatusIrq, Is.EqualTo(Acia6551.StatusIrq));
            Assert.That(after & Acia6551.StatusIrq, Is.EqualTo(Acia6551.StatusIrq));
            Assert.That(again & Acia6551.StatusIrq, Is.EqualTo(0));
            Assert.That(again & Acia6551.StatusRdrf, Is.EqualTo(Acia6551.StatusRdrf));
            Assert.That(again & Acia6551.StatusPe, Is.EqualTo(Acia6551.StatusPe));
            Assert.That(again & Acia6551.StatusTdre, Is.EqualTo(Acia6551.StatusTdre));
        });
    }

    /// <summary>
    /// Verifies programmed reset clears command bits 0–4, OVRN, and IRQ, and leaves parity and control.
    /// </summary>
    [Test]
    public void ProgrammedReset_ClearsSpecifiedFieldsOnly()
    {
        var acia = EnabledAcia();
        acia.WriteControl(0x1E, sideEffectFree: false);
        acia.WriteCommand(0x69, sideEffectFree: false);
        acia.ReceiveByte(0x01);
        acia.ReceiveByte(0x02);
        acia.ProgrammedReset(sideEffectFree: false);

        Assert.Multiple(() =>
        {
            Assert.That(acia.Command, Is.EqualTo(0x60));
            Assert.That(acia.Control, Is.EqualTo(0x1E));
            Assert.That(acia.PeekStatus() & Acia6551.StatusOvrn, Is.EqualTo(0));
            Assert.That(acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(Acia6551.StatusRdrf));
            Assert.That(acia.IrqPending, Is.False);
            Assert.That(acia.DtrAsserted, Is.False);
            Assert.That(acia.RtsAsserted, Is.False);
        });
    }

    /// <summary>
    /// Verifies command $09 selects no parity because bit 5 is the parity enable.
    /// </summary>
    [Test]
    public void Command09_SelectsNoParity()
    {
        var acia = new Acia6551();
        acia.WriteCommand(0x09, sideEffectFree: false);

        Assert.Multiple(() =>
        {
            Assert.That(acia.ParityEnabled, Is.False);
            Assert.That(acia.ParityMode, Is.EqualTo(AciaParityMode.Disabled));
            Assert.That(acia.DtrAsserted, Is.True);
            Assert.That(acia.RtsAsserted, Is.True);
        });
    }

    /// <summary>
    /// Verifies the parity table, including mark and space modes.
    /// </summary>
    /// <param name="command">The command byte.</param>
    /// <param name="expected">The expected parity mode.</param>
    [TestCase(0x00, AciaParityMode.Disabled)]
    [TestCase(0x20, AciaParityMode.Odd)]
    [TestCase(0x60, AciaParityMode.Even)]
    [TestCase(0xA0, AciaParityMode.Mark)]
    [TestCase(0xE0, AciaParityMode.Space)]
    [TestCase(0x40, AciaParityMode.Disabled)]
    public void CommandParity_Table_MatchesSpecification(byte command, AciaParityMode expected)
    {
        var acia = new Acia6551();
        acia.WriteCommand(command, sideEffectFree: false);
        Assert.That(acia.ParityMode, Is.EqualTo(expected));
    }

    /// <summary>
    /// Verifies transmitter and receiver baud rates are independent when RCS is clear.
    /// </summary>
    [Test]
    public void Control0F_UsesIndependentTransmitAndReceiveRates()
    {
        var acia = new Acia6551(externalBaud: 9600);
        acia.WriteControl(0x0F, sideEffectFree: false);

        Assert.Multiple(() =>
        {
            Assert.That(acia.TransmitBaud, Is.EqualTo(19200));
            Assert.That(acia.ReceiveBaud, Is.EqualTo(9600));
        });

        acia.WriteControl(0x1F, sideEffectFree: false);
        Assert.Multiple(() =>
        {
            Assert.That(acia.TransmitBaud, Is.EqualTo(19200));
            Assert.That(acia.ReceiveBaud, Is.EqualTo(19200));
        });

        acia.WriteControl(0x00, sideEffectFree: false);
        Assert.Multiple(() =>
        {
            Assert.That(acia.TransmitBaud, Is.EqualTo(9600));
            Assert.That(acia.ReceiveBaud, Is.EqualTo(9600));
        });
    }

    /// <summary>
    /// Verifies stop-bit encoding, including 1.5 stops for five data bits without parity.
    /// </summary>
    [Test]
    public void StopBits_FollowWordLengthAndParityRules()
    {
        var acia = new Acia6551();
        acia.WriteControl(0x80, sideEffectFree: false);
        Assert.That(acia.StopBits, Is.EqualTo(2));

        acia.WriteControl(0xE0, sideEffectFree: false);
        acia.WriteCommand(0x00, sideEffectFree: false);
        Assert.That(acia.StopBits, Is.EqualTo(1.5));

        acia.WriteCommand(0x20, sideEffectFree: false);
        Assert.That(acia.StopBits, Is.EqualTo(2));

        acia.WriteControl(0x80, sideEffectFree: false);
        acia.WriteCommand(0x20, sideEffectFree: false);
        Assert.That(acia.StopBits, Is.EqualTo(1));
    }

    /// <summary>
    /// Verifies receive IRQ, transmit IRQ, and DSR/DCD transition IRQ conditions.
    /// </summary>
    [Test]
    public void Irq_FollowsReceiveTransmitAndLineTransitionConditions()
    {
        var acia = new Acia6551();
        acia.WriteCommand(0x09, sideEffectFree: false);
        acia.ReceiveByte(0x33);
        Assert.That(acia.IrqPending, Is.True);

        acia.ReadStatus(sideEffectFree: false);
        Assert.That(acia.IrqPending, Is.False);
        acia.ReadData(sideEffectFree: false);

        acia.WriteCommand(0x05, sideEffectFree: false);
        Assert.That(acia.IrqPending, Is.True);

        acia.ReadStatus(sideEffectFree: false);
        acia.WriteCommand(0x0B, sideEffectFree: false);
        acia.SetLineInputs(cts: true, dsr: false, dcd: true);
        Assert.That(acia.IrqPending, Is.True);

        acia.WriteCommand(0x0A, sideEffectFree: false);
        Assert.That(acia.IrqPending, Is.False);
    }

    /// <summary>
    /// Verifies parity, framing, and overrun do not raise IRQ when receive IRQ is disabled.
    /// </summary>
    [Test]
    public void Irq_ParityFramingAndOverrun_DoNotRaiseWhenReceiveIrqDisabled()
    {
        var acia = new Acia6551();
        acia.WriteCommand(0x0B, sideEffectFree: false);
        Assert.That(acia.ReceiveByte(0x41, parityErrorOnByte: true, framingErrorOnByte: true), Is.True);
        Assert.That(acia.IrqPending, Is.False);

        Assert.That(acia.ReceiveByte(0x42), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(acia.IrqPending, Is.False);
            Assert.That(acia.PeekStatus() & Acia6551.StatusOvrn, Is.EqualTo(Acia6551.StatusOvrn));
            Assert.That(acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(Acia6551.StatusRdrf));
        });
    }

    /// <summary>
    /// Verifies disabling the interrupt that caused IRQ clears status bit 7.
    /// </summary>
    [Test]
    public void WriteCommand_DisablingReceiveIrq_ClearsIrq()
    {
        var acia = EnabledAcia();
        acia.ReceiveByte(0x44);
        Assert.That(acia.IrqPending, Is.True);

        acia.WriteCommand(0x0B, sideEffectFree: false);
        Assert.That(acia.IrqPending, Is.False);
        Assert.That(acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(Acia6551.StatusRdrf));
    }

    /// <summary>
    /// Verifies CTS not asserted holds the transmitter, and /DCD not asserted stops the receiver.
    /// </summary>
    [Test]
    public void LineGates_CtsHoldsTransmitter_DcdStopsReceiver()
    {
        var acia = EnabledAcia();
        var transmitted = new List<byte>();
        acia.ByteTransmitted += transmitted.Add;

        acia.SetLineInputs(cts: false, dsr: true, dcd: true);
        acia.WriteData(0x77, sideEffectFree: false);
        Assert.That(transmitted, Is.Empty);
        Assert.That(acia.PeekStatus() & Acia6551.StatusTdre, Is.EqualTo(0));

        acia.SetLineInputs(cts: true, dsr: true, dcd: false);
        Assert.That(acia.ReceiveByte(0x88), Is.False);
        Assert.That(acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(0));
        Assert.That(acia.TransmitShifterBusy, Is.True);
        acia.CompleteTransmit();
        Assert.That(transmitted, Is.EqualTo(new byte[] { 0x77 }));
    }

    /// <summary>
    /// Verifies DTR low disables the receiver and all ACIA interrupts.
    /// </summary>
    [Test]
    public void DtrLow_DisablesReceiverAndIrq()
    {
        var acia = EnabledAcia();
        acia.WriteCommand(0x08, sideEffectFree: false);

        Assert.That(acia.ReceiveByte(0x12), Is.False);
        acia.SetLineInputs(cts: true, dsr: false, dcd: true);
        Assert.That(acia.IrqPending, Is.False);
        Assert.That(acia.DtrAsserted, Is.False);
    }

    /// <summary>
    /// Verifies echo retransmits a received byte without a transmit-data write.
    /// </summary>
    [Test]
    public void EchoMode_RetransmitsReceivedByte()
    {
        var acia = new Acia6551();
        var transmitted = new List<byte>();
        acia.ByteTransmitted += transmitted.Add;
        acia.WriteCommand(0x11, sideEffectFree: false);

        Assert.That(acia.ReceiveByte(0x5A), Is.True);
        Assert.That(acia.TryStartEchoTransmit(0x5A), Is.True);
        acia.CompleteTransmit();
        Assert.That(transmitted, Is.EqualTo(new byte[] { 0x5A }));
        Assert.That(acia.PeekStatus() & Acia6551.StatusTdre, Is.EqualTo(Acia6551.StatusTdre));
    }

    /// <summary>
    /// Verifies echo does not emit a byte while CTS is not asserted.
    /// </summary>
    [Test]
    public void EchoMode_CtsNotAsserted_DoesNotTransmit()
    {
        var acia = new Acia6551();
        var transmitted = new List<byte>();
        acia.ByteTransmitted += transmitted.Add;
        acia.WriteCommand(0x11, sideEffectFree: false);
        acia.SetLineInputs(cts: false, dsr: true, dcd: true);

        Assert.That(acia.ReceiveByte(0x5A), Is.True);
        Assert.That(transmitted, Is.Empty);
        Assert.That(acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(Acia6551.StatusRdrf));
    }

    /// <summary>
    /// Verifies a pending incoming break sets FE on the next received null, not on an intervening data byte.
    /// </summary>
    [Test]
    public void IncomingBreak_SetsFramingErrorOnNextReceivedNull()
    {
        var acia = EnabledAcia();
        acia.ReportIncomingBreak();
        acia.ReceiveByte(0x41);
        acia.ReadData(sideEffectFree: false);
        Assert.That(acia.PeekStatus() & Acia6551.StatusFe, Is.EqualTo(0));

        acia.ReceiveByte(0x00);
        Assert.That(acia.PeekStatus() & Acia6551.StatusFe, Is.EqualTo(Acia6551.StatusFe));
    }

    /// <summary>
    /// Verifies a later receive re-raises IRQ while RDRF remains set after a status read.
    /// </summary>
    [Test]
    public void ReceiveByte_OverrunAfterStatusRead_ReevaluatesReceiveIrq()
    {
        var acia = EnabledAcia();
        acia.ReceiveByte(0x01);
        acia.ReadStatus(sideEffectFree: false);
        Assert.That(acia.IrqPending, Is.False);

        acia.ReceiveByte(0x02);
        Assert.Multiple(() =>
        {
            Assert.That(acia.IrqPending, Is.True);
            Assert.That(acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(Acia6551.StatusRdrf));
            Assert.That(acia.PeekStatus() & Acia6551.StatusOvrn, Is.EqualTo(Acia6551.StatusOvrn));
        });
    }

    /// <summary>
    /// Verifies transmitter control 11 asserts break and RTS.
    /// </summary>
    [Test]
    public void TransmitterControl11_AssertsBreakAndRts()
    {
        var acia = new Acia6551();
        acia.WriteCommand(0x0D, sideEffectFree: false);

        Assert.Multiple(() =>
        {
            Assert.That(acia.BreakAsserted, Is.True);
            Assert.That(acia.RtsAsserted, Is.True);
        });
    }

    /// <summary>
    /// Verifies overrun sets when a second byte arrives before the holding register is read.
    /// </summary>
    [Test]
    public void ReceiveByte_SecondByteWhileFull_SetsOverrun()
    {
        var acia = EnabledAcia();
        acia.ReceiveByte(0x01);
        acia.ReceiveByte(0x02);

        Assert.Multiple(() =>
        {
            Assert.That(acia.PeekStatus() & Acia6551.StatusOvrn, Is.EqualTo(Acia6551.StatusOvrn));
            Assert.That(acia.ReadData(sideEffectFree: true), Is.EqualTo(0x01));
        });
    }

    /// <summary>
    /// Verifies error bits clear after a data read and the next error-free reception.
    /// </summary>
    [Test]
    public void ErrorBits_ClearAfterDataReadAndErrorFreeReception()
    {
        var acia = EnabledAcia();
        acia.ReceiveByte(0x01, framingErrorOnByte: true);
        Assert.That(acia.PeekStatus() & Acia6551.StatusFe, Is.EqualTo(Acia6551.StatusFe));

        acia.ReadData(sideEffectFree: false);
        Assert.That(acia.PeekStatus() & Acia6551.StatusFe, Is.EqualTo(Acia6551.StatusFe));

        acia.ReceiveByte(0x02);
        Assert.That(acia.PeekStatus() & Acia6551.StatusFe, Is.EqualTo(0));
    }

    /// <summary>
    /// Verifies side-effect-free accesses do not clear RDRF or IRQ, load TX, or programmed-reset.
    /// </summary>
    [Test]
    public void SideEffectFreeAccess_DoesNotChangeAciaState()
    {
        var acia = EnabledAcia();
        acia.ReceiveByte(0x99);
        byte status = acia.ReadStatus(sideEffectFree: true);
        byte data = acia.ReadData(sideEffectFree: true);
        acia.WriteData(0x01, sideEffectFree: true);
        acia.ProgrammedReset(sideEffectFree: true);

        Assert.Multiple(() =>
        {
            Assert.That(status & Acia6551.StatusIrq, Is.EqualTo(Acia6551.StatusIrq));
            Assert.That(data, Is.EqualTo(0x99));
            Assert.That(acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(Acia6551.StatusRdrf));
            Assert.That(acia.PeekStatus() & Acia6551.StatusIrq, Is.EqualTo(Acia6551.StatusIrq));
            Assert.That(acia.PeekStatus() & Acia6551.StatusTdre, Is.EqualTo(Acia6551.StatusTdre));
            Assert.That(acia.Command, Is.EqualTo(0x09));
        });
    }

    /// <summary>
    /// Verifies hardware reset restores the §5.6 register values after guest programming.
    /// </summary>
    [Test]
    public void HardwareReset_AfterProgramming_RestoresPowerOnValues()
    {
        var acia = EnabledAcia();
        acia.WriteControl(0x1E, sideEffectFree: false);
        acia.ReceiveByte(0x10);
        acia.WriteData(0x20, sideEffectFree: false);
        acia.HardwareReset();

        Assert.Multiple(() =>
        {
            Assert.That(acia.Command, Is.EqualTo(0x00));
            Assert.That(acia.Control, Is.EqualTo(0x00));
            Assert.That(acia.PeekStatus(), Is.EqualTo(Acia6551.StatusTdre));
            Assert.That(acia.ReadData(sideEffectFree: true), Is.EqualTo(0x00));
        });
    }

    /// <summary>
    /// Verifies a transmit-complete handler cannot overwrite the holding byte waiting for the shifter.
    /// </summary>
    [Test]
    public void CompleteTransmit_HandlerWrite_DoesNotOverwriteHoldingByte()
    {
        var acia = EnabledAcia();
        acia.SetLineInputs(cts: true, dsr: true, dcd: true);
        var transmitted = new List<byte>();
        acia.ByteTransmitted += value =>
        {
            transmitted.Add(value);
            if (value == 0x41)
            {
                acia.WriteData(0x43, sideEffectFree: false);
            }
        };

        acia.WriteData(0x41, sideEffectFree: false);
        acia.WriteData(0x42, sideEffectFree: false);
        acia.CompleteTransmit();
        acia.CompleteTransmit();
        acia.CompleteTransmit();

        Assert.That(transmitted, Is.EqualTo(new byte[] { 0x41, 0x42, 0x43 }));
    }

    /// <summary>
    /// Verifies echo notification observes the updated receive holding and overrun state.
    /// </summary>
    [Test]
    public void ReceiveByte_EchoHandler_SeesUpdatedHoldingAndOverrun()
    {
        var acia = new Acia6551();
        acia.WriteCommand(0x11, sideEffectFree: false);
        byte? seen = null;
        bool overrunSeen = false;
        acia.EchoRequested += value =>
        {
            seen = acia.ReadData(sideEffectFree: true);
            overrunSeen = (acia.PeekStatus() & Acia6551.StatusOvrn) != 0;
        };

        Assert.That(acia.ReceiveByte(0x55), Is.True);
        Assert.That(seen, Is.EqualTo(0x55));
        Assert.That(overrunSeen, Is.False);

        Assert.That(acia.ReceiveByte(0x66), Is.True);
        Assert.That(seen, Is.EqualTo(0x55));
        Assert.That(overrunSeen, Is.True);
    }

    /// <summary>
    /// Verifies ACIA IRQ events fire in receive-then-status order.
    /// </summary>
    [Test]
    public void IrqStateChanged_ReceiveThenStatusRead_RaisesInOrder()
    {
        var acia = EnabledAcia();
        var order = new List<bool>();
        acia.IrqStateChanged += order.Add;

        Assert.That(acia.ReceiveByte(0x41), Is.True);
        acia.ReadStatus(sideEffectFree: false);

        Assert.Multiple(() =>
        {
            Assert.That(order, Is.EqualTo(new[] { true, false }));
            Assert.That(acia.IrqPending, Is.False);
        });
    }

    /// <summary>
    /// Verifies transmit completion latches IRQ before a handler reloads the holding register.
    /// </summary>
    [Test]
    public void CompleteTransmit_HandlerWrite_LatchesIrqBeforeDataEvents()
    {
        var acia = new Acia6551();
        acia.WriteCommand(0x05, sideEffectFree: false);
        acia.WriteData(0x41, sideEffectFree: false);
        acia.ReadStatus(sideEffectFree: false);
        acia.WriteData(0x42, sideEffectFree: false);

        List<string> order = RecordIrqEvents(acia);
        bool transmittedSawIrq = false;
        bool startedSawIrq = false;
        acia.ByteTransmitted += value =>
        {
            transmittedSawIrq = acia.IrqPending;
            order.Add("ByteTransmitted");
            if (value == 0x41)
            {
                acia.WriteData(0x43, sideEffectFree: false);
            }
        };
        acia.TransmitShifterStarted += () =>
        {
            startedSawIrq = acia.IrqPending;
            order.Add("TransmitShifterStarted");
        };

        acia.CompleteTransmit();

        Assert.Multiple(() =>
        {
            Assert.That(acia.TransmitShifterByte, Is.EqualTo(0x42));
            Assert.That(acia.TransmitHoldingByte, Is.EqualTo(0x43));
            Assert.That(acia.IrqPending, Is.True);
            Assert.That(order, Is.EqualTo(new[] { "ByteTransmitted", "TransmitShifterStarted", "IrqStateChanged(true)" }));
            Assert.That(transmittedSawIrq, Is.True);
            Assert.That(startedSawIrq, Is.True);
        });
    }

    /// <summary>
    /// Verifies transmit start latches IRQ before a handler reloads the holding register.
    /// </summary>
    [Test]
    public void TryStartTransmit_HandlerWrite_LatchesIrqBeforeStartEvent()
    {
        var acia = new Acia6551();
        acia.WriteCommand(0x05, sideEffectFree: false);
        acia.SetLineInputs(cts: false, dsr: true, dcd: true);
        acia.WriteData(0x42, sideEffectFree: false);
        acia.ReadStatus(sideEffectFree: false);

        List<string> order = RecordIrqEvents(acia);
        bool startedSawIrq = false;
        acia.TransmitShifterStarted += () =>
        {
            startedSawIrq = acia.IrqPending;
            order.Add("TransmitShifterStarted");
            acia.WriteData(0x43, sideEffectFree: false);
        };

        acia.SetLineInputs(cts: true, dsr: true, dcd: true);

        Assert.Multiple(() =>
        {
            Assert.That(acia.IrqPending, Is.True);
            Assert.That(order, Is.EqualTo(new[] { "TransmitShifterStarted", "IrqStateChanged(true)" }));
            Assert.That(startedSawIrq, Is.True);
        });
    }

    /// <summary>
    /// Verifies receive latches IRQ before an echo handler reads the holding register.
    /// </summary>
    [Test]
    public void ReceiveByte_EchoHandlerReadData_LatchesIrqBeforeEcho()
    {
        var acia = new Acia6551();
        acia.WriteCommand(0x11, sideEffectFree: false);

        List<string> order = RecordIrqEvents(acia);
        bool echoSawIrq = false;
        acia.EchoRequested += _ =>
        {
            echoSawIrq = acia.IrqPending;
            order.Add("EchoRequested");
            acia.ReadData(sideEffectFree: false);
        };

        Assert.That(acia.ReceiveByte(0x41), Is.True);

        Assert.Multiple(() =>
        {
            Assert.That(acia.ReceiveHoldingFull, Is.False);
            Assert.That(acia.IrqPending, Is.True);
            Assert.That(order, Is.EqualTo(new[] { "EchoRequested", "IrqStateChanged(true)" }));
            Assert.That(echoSawIrq, Is.True);
        });
    }

    /// <summary>
    /// Verifies an echo handler status read acknowledges a receive IRQ that started unpublished.
    /// </summary>
    [Test]
    public void ReceiveByte_EchoHandlerReadStatus_AcknowledgesWithoutPublishingIrq()
    {
        var acia = new Acia6551();
        acia.WriteCommand(0x11, sideEffectFree: false);

        List<string> order = RecordIrqEvents(acia);
        byte handlerStatus = 0;
        acia.EchoRequested += _ =>
        {
            order.Add("EchoRequested");
            handlerStatus = acia.ReadStatus(sideEffectFree: false);
        };

        Assert.That(acia.ReceiveByte(0x41), Is.True);

        Assert.Multiple(() =>
        {
            Assert.That(handlerStatus & Acia6551.StatusIrq, Is.EqualTo(Acia6551.StatusIrq));
            Assert.That(acia.IrqPending, Is.False);
            Assert.That(order, Is.EqualTo(new[] { "EchoRequested" }));
        });
    }

    /// <summary>
    /// Verifies acknowledging a later receive publishes only the IRQ release after echo.
    /// </summary>
    [Test]
    public void ReceiveByte_EchoHandlerReadStatus_PublishesIrqReleaseAfterPriorReceive()
    {
        var acia = new Acia6551();
        acia.WriteCommand(0x11, sideEffectFree: false);

        Assert.That(acia.ReceiveByte(0x41), Is.True);
        Assert.That(acia.IrqPending, Is.True);
        acia.ReadData(sideEffectFree: false);

        List<string> order = RecordIrqEvents(acia);
        acia.EchoRequested += _ =>
        {
            order.Add("EchoRequested");
            acia.ReadStatus(sideEffectFree: false);
        };

        Assert.That(acia.ReceiveByte(0x42), Is.True);

        Assert.Multiple(() =>
        {
            Assert.That(acia.IrqPending, Is.False);
            Assert.That(order, Is.EqualTo(new[] { "EchoRequested", "IrqStateChanged(false)" }));
        });
    }

    /// <summary>
    /// Verifies a command write that starts transmission keeps a start-handler acknowledgment.
    /// </summary>
    [Test]
    public void WriteCommand_StartHandlerReadStatus_DoesNotReassertAcknowledgedIrq()
    {
        var acia = new Acia6551();
        acia.WriteCommand(0x01, sideEffectFree: false);
        acia.WriteData(0x42, sideEffectFree: false);

        List<string> order = RecordIrqEvents(acia);
        acia.TransmitShifterStarted += () => acia.ReadStatus(sideEffectFree: false);

        acia.WriteCommand(0x05, sideEffectFree: false);

        Assert.Multiple(() =>
        {
            Assert.That(acia.IrqPending, Is.False);
            Assert.That(order, Does.Not.Contain("IrqStateChanged(true)"));
        });
    }

    /// <summary>
    /// Verifies a throwing echo handler remains the observed failure when IRQ publication also throws.
    /// </summary>
    [Test]
    public void ReceiveByte_EchoAndIrqHandlersThrow_PreservesEchoException()
    {
        var acia = new Acia6551();
        acia.WriteCommand(0x11, sideEffectFree: false);
        var echoError = new InvalidOperationException("echo");
        Action<bool> throwingIrqHandler = _ => throw new InvalidOperationException("irq");
        acia.EchoRequested += _ => throw echoError;
        acia.IrqStateChanged += throwingIrqHandler;

        InvalidOperationException thrown = Assert.Throws<InvalidOperationException>(() => acia.ReceiveByte(0x41))!;

        acia.IrqStateChanged -= throwingIrqHandler;
        List<string> order = RecordIrqEvents(acia);
        Assert.That(acia.IrqPending, Is.True);
        acia.ReadStatus(sideEffectFree: false);

        Assert.Multiple(() =>
        {
            Assert.That(thrown, Is.SameAs(echoError));
            Assert.That(acia.IrqPending, Is.False);
            Assert.That(order, Is.EqualTo(new[] { "IrqStateChanged(false)" }));
        });
    }

    /// <summary>
    /// Verifies command writes raise <see cref="Acia6551.TimingChanged"/> only when the frame size changes.
    /// </summary>
    [Test]
    public void WriteCommand_ParityEnable_RaisesTimingChangedOnce()
    {
        var acia = new Acia6551();
        int timingChangedCount = 0;
        acia.TimingChanged += () => timingChangedCount++;

        acia.WriteCommand(0x01, sideEffectFree: false);
        Assert.That(timingChangedCount, Is.EqualTo(0));

        acia.WriteCommand(0x20, sideEffectFree: false);
        Assert.That(timingChangedCount, Is.EqualTo(1));

        acia.WriteCommand(0x20, sideEffectFree: false);
        Assert.That(timingChangedCount, Is.EqualTo(1));
    }

    /// <summary>
    /// Verifies a side-effect-free command write does not raise <see cref="Acia6551.TimingChanged"/>.
    /// </summary>
    [Test]
    public void WriteCommand_SideEffectFree_DoesNotRaiseTimingChanged()
    {
        var acia = new Acia6551();
        int timingChangedCount = 0;
        acia.TimingChanged += () => timingChangedCount++;
        acia.WriteControl(0xE0, sideEffectFree: false);
        timingChangedCount = 0;

        acia.WriteCommand(0x20, sideEffectFree: true);
        Assert.That(timingChangedCount, Is.EqualTo(0));
    }

    /// <summary>
    /// Verifies rewriting the same control byte is silent and a word-length change raises timing.
    /// </summary>
    [Test]
    public void WriteControl_UnchangedThenWordLength_RaisesTimingChangedOnce()
    {
        var acia = new Acia6551();
        int timingChangedCount = 0;
        acia.TimingChanged += () => timingChangedCount++;
        acia.WriteControl(0x1E, sideEffectFree: false);
        timingChangedCount = 0;

        acia.WriteControl(0x1E, sideEffectFree: false);
        Assert.That(timingChangedCount, Is.EqualTo(0));

        acia.WriteControl(0x3E, sideEffectFree: false);
        Assert.That(timingChangedCount, Is.EqualTo(1));
    }

    /// <summary>
    /// Verifies a half-bit frame-size change, from five data bits with one stop bit
    /// to five data bits with 1.5 stop bits, raises timing.
    /// </summary>
    [Test]
    public void WriteControl_FiveDataBitsOneToOneAndHalfStopBits_RaisesTimingChanged()
    {
        var acia = new Acia6551();
        int timingChangedCount = 0;
        acia.TimingChanged += () => timingChangedCount++;
        acia.WriteControl(0x60, sideEffectFree: false);
        timingChangedCount = 0;

        acia.WriteControl(0xE0, sideEffectFree: false);
        Assert.That(timingChangedCount, Is.EqualTo(1));
    }

    /// <summary>
    /// Verifies baud-source and receiver-clock control writes raise timing.
    /// </summary>
    [Test]
    public void WriteControl_BaudSourceOrReceiverClock_RaisesTimingChanged()
    {
        var baudSource = new Acia6551();
        int baudSourceCount = 0;
        baudSource.TimingChanged += () => baudSourceCount++;
        baudSource.WriteControl(0x00, sideEffectFree: false);
        baudSourceCount = 0;
        baudSource.WriteControl(0x03, sideEffectFree: false);
        Assert.That(baudSourceCount, Is.EqualTo(1));

        var receiverClock = new Acia6551();
        int receiverClockCount = 0;
        receiverClock.TimingChanged += () => receiverClockCount++;
        receiverClock.WriteControl(0x00, sideEffectFree: false);
        receiverClockCount = 0;
        receiverClock.WriteControl(0x10, sideEffectFree: false);
        Assert.That(receiverClockCount, Is.EqualTo(1));
    }

    private static List<string> RecordIrqEvents(Acia6551 acia)
    {
        var order = new List<string>();
        acia.IrqStateChanged += pending => order.Add(pending ? "IrqStateChanged(true)" : "IrqStateChanged(false)");
        return order;
    }

    private static Acia6551 EnabledAcia()
    {
        var acia = new Acia6551();
        acia.WriteCommand(0x09, sideEffectFree: false);
        return acia;
    }
}