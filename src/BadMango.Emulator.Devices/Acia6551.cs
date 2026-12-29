// <copyright file="Acia6551.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Register-level model of the Synertek SY6551 ACIA used by <see cref="PocketSerialCard"/>.
/// </summary>
/// <remarks>
/// Guest-visible bits follow the PocketSerial serial-port specification §5 and §7.
/// The transmit holding register moves into the shifter when the shifter is idle, CTS is
/// asserted, and transmitter control enables the transmitter. Frame completion is clocked
/// by <see cref="PocketSerialCard"/> using the §8.1 cycle counts.
/// Status bits 6 (DSR) and 5 (DCD) are active low: 0 means the pin is asserted.
/// </remarks>
public sealed class Acia6551
{
    /// <summary>
    /// Status bit 7: this ACIA has an interrupt pending.
    /// </summary>
    public const byte StatusIrq = 0x80;

    /// <summary>
    /// Status bit 6: DSR, active low.
    /// </summary>
    public const byte StatusDsr = 0x40;

    /// <summary>
    /// Status bit 5: DCD, active low.
    /// </summary>
    public const byte StatusDcd = 0x20;

    /// <summary>
    /// Status bit 4: transmit holding register empty.
    /// </summary>
    public const byte StatusTdre = 0x10;

    /// <summary>
    /// Status bit 3: receive holding register full.
    /// </summary>
    public const byte StatusRdrf = 0x08;

    /// <summary>
    /// Status bit 2: overrun.
    /// </summary>
    public const byte StatusOvrn = 0x04;

    /// <summary>
    /// Status bit 1: framing error.
    /// </summary>
    public const byte StatusFe = 0x02;

    /// <summary>
    /// Status bit 0: parity error.
    /// </summary>
    public const byte StatusPe = 0x01;

    private const byte PendingIrq = 0;
    private const byte PendingTransmitStarted = 1;
    private const byte PendingByteTransmitted = 2;
    private const byte PendingEcho = 3;
    private const byte PendingTiming = 4;
    private const byte PendingOutputs = 5;

    private static readonly double[] SelectedBaudRates =
    [
        0,
        50,
        75,
        109.92,
        134.58,
        150,
        300,
        600,
        1200,
        1800,
        2400,
        3600,
        4800,
        7200,
        9600,
        19200,
    ];

    private readonly Lock sync = new();
    private readonly Queue<(byte Kind, bool IrqPending, byte Value)> pendingEvents = new();
    private readonly int externalBaud;
    private bool deliveringEvents;
    private int deliveringEventsThreadId;
    private int deliveringEventsDepth;
    private byte command;
    private byte control;
    private byte receiveHolding;
    private byte lastReceived;
    private byte transmitHolding;
    private byte transmitShifter;
    private bool hasReceived;
    private bool receiveFull;
    private bool transmitHoldingFull;
    private bool transmitShifterFull;
    private bool irq;
    private bool overrun;
    private bool framingError;
    private bool parityError;
    private bool errorsAwaitDataRead;
    private bool dsrDcdTransition;
    private bool ctsAsserted = true;
    private bool dsrAsserted = true;
    private bool dcdAsserted = true;
    private bool pendingIncomingBreak;

    /// <summary>
    /// Initializes a new instance of the <see cref="Acia6551"/> class.
    /// </summary>
    /// <param name="externalBaud">
    /// Guest-visible baud used when SBR selects the 16× external clock. Values less than 1 use 9600.
    /// </param>
    public Acia6551(int externalBaud = 9600)
    {
        this.externalBaud = externalBaud < 1 ? 9600 : externalBaud;
        HardwareReset();
    }

    /// <summary>
    /// Raised when the ACIA IRQ flag changes. The argument is the new pending state.
    /// </summary>
    public event Action<bool>? IrqStateChanged;

    /// <summary>
    /// Raised when the transmit shifter accepts a holding-register or echo byte.
    /// </summary>
    public event Action? TransmitShifterStarted;

    /// <summary>
    /// Raised when a completed transmit or echo delivers a byte toward the transport seam.
    /// </summary>
    public event Action<byte>? ByteTransmitted;

    /// <summary>
    /// Raised when echo mode asks the card to retransmit a received byte.
    /// </summary>
    public event Action<byte>? EchoRequested;

    /// <summary>
    /// Raised when a control or command write changes baud or frame size.
    /// </summary>
    public event Action? TimingChanged;

    /// <summary>
    /// Raised when guest DTR, RTS, or break outputs change.
    /// </summary>
    public event Action? OutputsChanged;

    /// <summary>
    /// Gets the command register.
    /// </summary>
    public byte Command => command;

    /// <summary>
    /// Gets the control register.
    /// </summary>
    public byte Control => control;

    /// <summary>
    /// Gets a value indicating whether status bit 7 is set.
    /// </summary>
    public bool IrqPending => irq;

    /// <summary>
    /// Gets a value indicating whether guest DTR is asserted (command bit 0).
    /// </summary>
    public bool DtrAsserted => (command & 0x01) != 0;

    /// <summary>
    /// Gets a value indicating whether guest RTS is asserted (transmitter control not <c>00</c>).
    /// </summary>
    public bool RtsAsserted => TransmitterControl != 0;

    /// <summary>
    /// Gets a value indicating whether the transmitter is holding TxD in space.
    /// </summary>
    public bool BreakAsserted => TransmitterControl == 0b11;

    /// <summary>
    /// Gets a value indicating whether the 6551 CTS input is asserted.
    /// </summary>
    public bool CtsAsserted => ctsAsserted;

    /// <summary>
    /// Gets a value indicating whether the 6551 DSR input is asserted.
    /// </summary>
    public bool DsrAsserted => dsrAsserted;

    /// <summary>
    /// Gets a value indicating whether the 6551 <c>/DCD</c> input is asserted.
    /// </summary>
    public bool DcdAsserted => dcdAsserted;

    /// <summary>
    /// Gets the independent transmitter baud rate.
    /// </summary>
    public double TransmitBaud => ResolveBaud(control & 0x0F);

    /// <summary>
    /// Gets the independent receiver baud rate.
    /// </summary>
    public double ReceiveBaud => (control & 0x10) != 0
        ? ResolveBaud(control & 0x0F)
        : externalBaud;

    /// <summary>
    /// Gets the data-bit count selected by the control register.
    /// </summary>
    public int DataBits => (control & 0x60) switch
    {
        0x00 => 8,
        0x20 => 7,
        0x40 => 6,
        _ => 5,
    };

    /// <summary>
    /// Gets a value indicating whether a parity bit is present on the frame.
    /// </summary>
    public bool ParityEnabled => (command & 0x20) != 0;

    /// <summary>
    /// Gets the stop-bit count, including 1.5 when word length is 5 and parity is disabled.
    /// </summary>
    public double StopBits
    {
        get
        {
            if ((control & 0x80) == 0)
            {
                return 1;
            }

            if (DataBits == 5 && !ParityEnabled)
            {
                return 1.5;
            }

            return DataBits == 8 && ParityEnabled ? 1 : 2;
        }
    }

    /// <summary>
    /// Gets the frame size in bits: start, data, optional parity, and stop.
    /// </summary>
    public double FrameBits => 1 + DataBits + (ParityEnabled ? 1 : 0) + StopBits;

    /// <summary>
    /// Gets a value indicating whether the transmit shifter currently holds a byte.
    /// </summary>
    public bool TransmitShifterBusy => transmitShifterFull;

    /// <summary>
    /// Gets the byte currently in the transmit shifter.
    /// </summary>
    public byte TransmitShifterByte => transmitShifter;

    /// <summary>
    /// Gets a value indicating whether the transmit holding register is occupied.
    /// </summary>
    public bool TransmitHoldingFull => transmitHoldingFull;

    /// <summary>
    /// Gets the byte currently in the transmit holding register.
    /// </summary>
    public byte TransmitHoldingByte => transmitHolding;

    /// <summary>
    /// Gets a value indicating whether the receive holding register is occupied.
    /// </summary>
    public bool ReceiveHoldingFull
    {
        get
        {
            lock (sync)
            {
                return receiveFull;
            }
        }
    }

    /// <summary>
    /// Gets the parity mode selected by command bits 5–7.
    /// </summary>
    public AciaParityMode ParityMode
    {
        get
        {
            if ((command & 0x20) == 0)
            {
                return AciaParityMode.Disabled;
            }

            return ((command >> 5) & 0x07) switch
            {
                0b001 => AciaParityMode.Odd,
                0b011 => AciaParityMode.Even,
                0b101 => AciaParityMode.Mark,
                0b111 => AciaParityMode.Space,
                _ => AciaParityMode.Disabled,
            };
        }
    }

    private int TransmitterControl => (command >> 2) & 0x03;

    private bool TransmitterEnabled => TransmitterControl is 0b01 or 0b10;

    private bool TransmitIrqEnabled => TransmitterControl == 0b01;

    private bool ReceiveIrqEnabled => (command & 0x02) == 0;

    private bool EchoEnabled => (command & 0x10) != 0 && TransmitterControl == 0;

    private bool ReceiverEnabled => DtrAsserted && dcdAsserted;

    /// <summary>
    /// Computes a frame time in CPU cycles from the §8.1 formula.
    /// </summary>
    /// <param name="cpuClockHz">The machine CPU clock in hertz.</param>
    /// <param name="frameBits">Start, data, parity, and stop bits in the frame.</param>
    /// <param name="baud">The independent transmit or receive baud rate.</param>
    /// <returns><c>max(1, round(cpuClockHz * frameBits / baud))</c>.</returns>
    public static int CyclesPerFrame(double cpuClockHz, double frameBits, double baud)
    {
        if (cpuClockHz <= 0 || frameBits <= 0 || baud <= 0)
        {
            return 1;
        }

        double cycles = Math.Round(cpuClockHz * frameBits / baud, MidpointRounding.AwayFromZero);
        return (int)Math.Max(1, cycles);
    }

    /// <summary>
    /// Computes the transmit frame time in CPU cycles.
    /// </summary>
    /// <param name="cpuClockHz">The machine CPU clock in hertz.</param>
    /// <returns>The §8.1 transmit cycle count.</returns>
    public int TransmitCyclesPerFrame(double cpuClockHz)
        => CyclesPerFrame(cpuClockHz, FrameBits, TransmitBaud);

    /// <summary>
    /// Computes the receive frame time in CPU cycles.
    /// </summary>
    /// <param name="cpuClockHz">The machine CPU clock in hertz.</param>
    /// <returns>The §8.1 receive cycle count.</returns>
    public int ReceiveCyclesPerFrame(double cpuClockHz)
        => CyclesPerFrame(cpuClockHz, FrameBits, ReceiveBaud);

    /// <summary>
    /// Applies a hardware reset (power-on or <c>RES</c>).
    /// </summary>
    public void HardwareReset()
    {
        lock (sync)
        {
            HardwareResetUnlocked();
        }

        RaisePendingEvents();
    }

    /// <summary>
    /// Updates the 6551 CTS, DSR, and <c>/DCD</c> inputs.
    /// </summary>
    /// <param name="cts">Whether CTS is asserted.</param>
    /// <param name="dsr">Whether DSR is asserted.</param>
    /// <param name="dcd">Whether <c>/DCD</c> is asserted.</param>
    public void SetLineInputs(bool cts, bool dsr, bool dcd)
    {
        lock (sync)
        {
            SetLineInputsUnlocked(cts, dsr, dcd);
        }

        RaisePendingEvents();
    }

    /// <summary>
    /// Reads the receive data register.
    /// </summary>
    /// <param name="sideEffectFree">
    /// When <see langword="true"/>, returns the current holding or last byte without clearing RDRF.
    /// </param>
    /// <returns>The receive holding register, the last received byte, or <c>$00</c>.</returns>
    public byte ReadData(bool sideEffectFree)
    {
        lock (sync)
        {
            return ReadDataUnlocked(sideEffectFree);
        }
    }

    /// <summary>
    /// Writes the transmit data register.
    /// </summary>
    /// <param name="value">The byte to load into the transmit holding register.</param>
    /// <param name="sideEffectFree">
    /// When <see langword="true"/>, the write is ignored.
    /// </param>
    public void WriteData(byte value, bool sideEffectFree)
    {
        if (sideEffectFree)
        {
            return;
        }

        lock (sync)
        {
            transmitHolding = value;
            transmitHoldingFull = true;
            TryStartTransmitUnlocked();
        }

        RaisePendingEvents();
    }

    /// <summary>
    /// Reads the status register.
    /// </summary>
    /// <param name="sideEffectFree">
    /// When <see langword="true"/>, returns status without clearing IRQ.
    /// </param>
    /// <returns>The composed status byte.</returns>
    public byte ReadStatus(bool sideEffectFree)
    {
        byte statusResult;
        lock (sync)
        {
            byte status = ComposeStatus();
            if (!sideEffectFree)
            {
                dsrDcdTransition = false;
                SetIrq(false);
            }

            statusResult = status;
        }

        RaisePendingEvents();
        return statusResult;
    }

    /// <summary>
    /// Performs a programmed reset. The written value is ignored.
    /// </summary>
    /// <param name="sideEffectFree">
    /// When <see langword="true"/>, the write is ignored.
    /// </param>
    public void ProgrammedReset(bool sideEffectFree)
    {
        if (sideEffectFree)
        {
            return;
        }

        lock (sync)
        {
            command = (byte)(command & 0xE0);
            overrun = false;
            dsrDcdTransition = false;
            SetIrq(false);
            QueueEvent(PendingOutputs);
        }

        RaisePendingEvents();
    }

    /// <summary>
    /// Writes the command register.
    /// </summary>
    /// <param name="value">The new command byte.</param>
    /// <param name="sideEffectFree">
    /// When <see langword="true"/>, the write is ignored.
    /// </param>
    public void WriteCommand(byte value, bool sideEffectFree)
    {
        if (sideEffectFree)
        {
            return;
        }

        lock (sync)
        {
            double previousFrameBits = FrameBits;
            command = value;
            TryStartTransmitUnlocked();
            EvaluateIrq(raiseIfCondition: true);
            QueueEvent(PendingOutputs);
            if (FrameBits != previousFrameBits)
            {
                QueueEvent(PendingTiming);
            }
        }

        RaisePendingEvents();
    }

    /// <summary>
    /// Writes the control register.
    /// </summary>
    /// <param name="value">The new control byte.</param>
    /// <param name="sideEffectFree">
    /// When <see langword="true"/>, the write is ignored.
    /// </param>
    public void WriteControl(byte value, bool sideEffectFree)
    {
        if (sideEffectFree)
        {
            return;
        }

        lock (sync)
        {
            byte previous = control;
            double previousFrameBits = FrameBits;
            double previousTxBaud = TransmitBaud;
            double previousRxBaud = ReceiveBaud;
            control = value;
            if (control != previous
                && (FrameBits != previousFrameBits
                    || TransmitBaud != previousTxBaud
                    || ReceiveBaud != previousRxBaud
                    || ((previous ^ control) & 0x1F) != 0))
            {
                QueueEvent(PendingTiming);
            }
        }

        RaisePendingEvents();
    }

    /// <summary>
    /// Clocks one received byte into the ACIA when the receiver is enabled.
    /// </summary>
    /// <param name="value">The received data byte.</param>
    /// <param name="parityErrorOnByte">Whether debug injection reports a parity error.</param>
    /// <param name="framingErrorOnByte">Whether debug injection reports a framing error.</param>
    /// <returns>
    /// <see langword="true"/> when the receiver accepted the frame;
    /// <see langword="false"/> when DTR is low or <c>/DCD</c> is not asserted.
    /// </returns>
    public bool ReceiveByte(byte value, bool parityErrorOnByte = false, bool framingErrorOnByte = false)
    {
        bool accepted;
        lock (sync)
        {
            accepted = ReceiveByteUnlocked(value, parityErrorOnByte, framingErrorOnByte);
        }

        RaisePendingEvents();
        return accepted;
    }

    /// <summary>
    /// Records an incoming break so the next received null sets FE.
    /// </summary>
    public void ReportIncomingBreak()
    {
        lock (sync)
        {
            pendingIncomingBreak = true;
        }
    }

    /// <summary>
    /// Moves the holding register into the transmit shifter when the §8.2 start conditions hold.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> when the shifter accepted a byte and TDRE is set;
    /// otherwise, <see langword="false"/>.
    /// </returns>
    public bool TryStartTransmit()
    {
        bool started;
        lock (sync)
        {
            started = TryStartTransmitUnlocked();
        }

        RaisePendingEvents();
        return started;
    }

    /// <summary>
    /// Loads an echo byte into the transmit shifter when the shifter is idle and CTS is asserted.
    /// </summary>
    /// <param name="value">The echoed data byte.</param>
    /// <returns>
    /// <see langword="true"/> when the shifter accepted the echo byte;
    /// otherwise, <see langword="false"/>.
    /// </returns>
    public bool TryStartEchoTransmit(byte value)
    {
        bool started;
        lock (sync)
        {
            started = TryStartEchoTransmitUnlocked(value);
        }

        RaisePendingEvents();
        return started;
    }

    /// <summary>
    /// Completes the current transmit frame and delivers the shifter byte.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> when a shifter byte was delivered;
    /// otherwise, <see langword="false"/>.
    /// </returns>
    public bool CompleteTransmit()
    {
        bool completed;
        lock (sync)
        {
            completed = CompleteTransmitUnlocked();
        }

        RaisePendingEvents();
        return completed;
    }

    /// <summary>
    /// Composes the current status byte without side effects.
    /// </summary>
    /// <returns>The status register value.</returns>
    public byte PeekStatus()
    {
        lock (sync)
        {
            return ComposeStatus();
        }
    }

    private byte ComposeStatus()
    {
        byte status = 0;
        if (irq)
        {
            status |= StatusIrq;
        }

        if (!dsrAsserted)
        {
            status |= StatusDsr;
        }

        if (!dcdAsserted)
        {
            status |= StatusDcd;
        }

        if (!transmitHoldingFull)
        {
            status |= StatusTdre;
        }

        if (receiveFull)
        {
            status |= StatusRdrf;
        }

        if (overrun)
        {
            status |= StatusOvrn;
        }

        if (framingError)
        {
            status |= StatusFe;
        }

        if (parityError)
        {
            status |= StatusPe;
        }

        return status;
    }

    private void EvaluateIrq(bool raiseIfCondition)
    {
        if (!DtrAsserted)
        {
            dsrDcdTransition = false;
            SetIrq(false);
            return;
        }

        bool receiveCondition = ReceiveIrqEnabled && receiveFull;
        bool transmitCondition = TransmitIrqEnabled && !transmitHoldingFull;
        bool transitionCondition = dsrDcdTransition;
        bool condition = receiveCondition || transmitCondition || transitionCondition;
        if (!condition)
        {
            SetIrq(false);
            return;
        }

        if (raiseIfCondition)
        {
            SetIrq(true);
        }
    }

    private void SetIrq(bool pending)
    {
        if (irq == pending)
        {
            return;
        }

        irq = pending;
        QueueEvent(PendingIrq, irqPending: pending);
    }

    private double ResolveBaud(int sbr)
        => sbr == 0 ? externalBaud : SelectedBaudRates[sbr];

    private void HardwareResetUnlocked()
    {
        command = 0;
        control = 0;
        receiveHolding = 0;
        lastReceived = 0;
        transmitHolding = 0;
        transmitShifter = 0;
        hasReceived = false;
        receiveFull = false;
        transmitHoldingFull = false;
        transmitShifterFull = false;
        overrun = false;
        framingError = false;
        parityError = false;
        errorsAwaitDataRead = false;
        dsrDcdTransition = false;
        pendingIncomingBreak = false;
        SetIrq(false);
        QueueEvent(PendingOutputs);
    }

    private void SetLineInputsUnlocked(bool cts, bool dsr, bool dcd)
    {
        bool dsrChanged = dsrAsserted != dsr;
        bool dcdChanged = dcdAsserted != dcd;
        ctsAsserted = cts;
        dsrAsserted = dsr;
        dcdAsserted = dcd;
        if (dsrChanged || dcdChanged)
        {
            dsrDcdTransition = true;
            EvaluateIrq(raiseIfCondition: true);
        }

        TryStartTransmitUnlocked();
    }

    private byte ReadDataUnlocked(bool sideEffectFree)
    {
        byte value = receiveFull
            ? receiveHolding
            : (hasReceived ? lastReceived : (byte)0x00);
        if (sideEffectFree)
        {
            return value;
        }

        receiveFull = false;
        errorsAwaitDataRead = true;
        return value;
    }

    private bool ReceiveByteUnlocked(byte value, bool parityErrorOnByte, bool framingErrorOnByte)
    {
        if (!ReceiverEnabled)
        {
            return false;
        }

        bool fe = framingErrorOnByte;
        if (pendingIncomingBreak && value == 0x00)
        {
            fe = true;
            pendingIncomingBreak = false;
        }

        bool pe = parityErrorOnByte;

        if (EchoEnabled && ctsAsserted)
        {
            QueueEvent(PendingEcho, value: value);
        }

        if (receiveFull)
        {
            overrun = true;
            errorsAwaitDataRead = false;
            EvaluateIrq(raiseIfCondition: true);
            return true;
        }

        if (errorsAwaitDataRead && !pe && !fe)
        {
            parityError = false;
            framingError = false;
            overrun = false;
        }

        errorsAwaitDataRead = false;
        if (pe)
        {
            parityError = true;
        }

        if (fe)
        {
            framingError = true;
        }

        receiveHolding = value;
        lastReceived = value;
        hasReceived = true;
        receiveFull = true;
        EvaluateIrq(raiseIfCondition: true);
        return true;
    }

    private bool TryStartTransmitUnlocked()
    {
        if (transmitShifterFull || !transmitHoldingFull || !TransmitterEnabled || !ctsAsserted)
        {
            return false;
        }

        transmitShifter = transmitHolding;
        transmitShifterFull = true;
        transmitHoldingFull = false;
        QueueEvent(PendingTransmitStarted);
        EvaluateIrq(raiseIfCondition: true);
        return true;
    }

    private bool TryStartEchoTransmitUnlocked(byte value)
    {
        if (transmitShifterFull || !EchoEnabled || !ctsAsserted)
        {
            return false;
        }

        transmitShifter = value;
        transmitShifterFull = true;
        QueueEvent(PendingTransmitStarted);
        return true;
    }

    private bool CompleteTransmitUnlocked()
    {
        if (!transmitShifterFull)
        {
            return false;
        }

        byte value = transmitShifter;
        transmitShifterFull = false;
        QueueEvent(PendingByteTransmitted, value: value);
        TryStartTransmitUnlocked();
        return true;
    }

    private void QueueEvent(byte kind, bool irqPending = false, byte value = 0)
        => pendingEvents.Enqueue((kind, irqPending, value));

    private void RaisePendingEvents()
    {
        int threadId = Environment.CurrentManagedThreadId;
        lock (sync)
        {
            if (deliveringEvents && deliveringEventsThreadId != threadId)
            {
                return;
            }

            deliveringEvents = true;
            deliveringEventsThreadId = threadId;
            deliveringEventsDepth++;
        }

        try
        {
            while (true)
            {
                byte kind;
                bool irqPending;
                byte value;
                lock (sync)
                {
                    if (pendingEvents.Count == 0)
                    {
                        deliveringEventsDepth--;
                        if (deliveringEventsDepth == 0)
                        {
                            deliveringEvents = false;
                            deliveringEventsThreadId = 0;
                        }

                        return;
                    }

                    (kind, irqPending, value) = pendingEvents.Dequeue();
                }

                switch (kind)
                {
                    case PendingIrq:
                        IrqStateChanged?.Invoke(irqPending);
                        break;
                    case PendingTransmitStarted:
                        TransmitShifterStarted?.Invoke();
                        break;
                    case PendingByteTransmitted:
                        ByteTransmitted?.Invoke(value);
                        break;
                    case PendingEcho:
                        EchoRequested?.Invoke(value);
                        break;
                    case PendingTiming:
                        TimingChanged?.Invoke();
                        break;
                    default:
                        OutputsChanged?.Invoke();
                        break;
                }
            }
        }
        catch
        {
            lock (sync)
            {
                deliveringEventsDepth = 0;
                deliveringEvents = false;
                deliveringEventsThreadId = 0;
            }

            throw;
        }
    }
}