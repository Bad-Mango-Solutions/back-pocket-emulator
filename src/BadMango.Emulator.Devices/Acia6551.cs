// <copyright file="Acia6551.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using System.Runtime.ExceptionServices;

/// <summary>
/// Register-level model of the Synertek SY6551 ACIA used by <see cref="PocketSerialCard"/>.
/// </summary>
/// <remarks>
/// Guest-visible bits follow the PocketSerial serial-port specification §5 and §7.
/// The transmit holding register moves into the shifter when the shifter is idle, CTS is
/// asserted, and transmitter control enables the transmitter. Frame completion is clocked
/// by <see cref="PocketSerialCard"/> using the §8.1 cycle counts.
/// Status bits 6 (DSR) and 5 (DCD) are active low: 0 means the pin is asserted.
/// Every public member is machine-thread only. Transmit start, transmit completion that
/// reloads the shifter, and receive latch IRQ before delivering data events, then publish
/// <see cref="IrqStateChanged"/> once from the outermost of those operations.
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

    private const double TimingTolerance = 0.000001;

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

    private readonly int externalBaud;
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
    private bool publishedIrq;
    private int irqNotifyDepth;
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
    /// <remarks>Machine-thread only.</remarks>
    public Acia6551(int externalBaud = 9600)
    {
        this.externalBaud = externalBaud < 1 ? 9600 : externalBaud;
        HardwareReset();
    }

    /// <summary>
    /// Raised when the published ACIA IRQ flag changes. The argument is the new pending state.
    /// </summary>
    /// <remarks>
    /// Machine-thread only. Publication is deferred while transmit-start, transmit-complete,
    /// or receive data events are being delivered, then raised once if the published value changed.
    /// </remarks>
    public event Action<bool>? IrqStateChanged;

    /// <summary>
    /// Raised when the transmit shifter accepts a holding-register or echo byte.
    /// </summary>
    /// <remarks>Machine-thread only.</remarks>
    public event Action? TransmitShifterStarted;

    /// <summary>
    /// Raised when a completed transmit or echo delivers a byte toward the transport seam.
    /// </summary>
    /// <remarks>Machine-thread only.</remarks>
    public event Action<byte>? ByteTransmitted;

    /// <summary>
    /// Raised when echo mode asks the card to retransmit a received byte.
    /// </summary>
    /// <remarks>Machine-thread only.</remarks>
    public event Action<byte>? EchoRequested;

    /// <summary>
    /// Raised when a control or command write changes baud or frame size.
    /// </summary>
    /// <remarks>Machine-thread only.</remarks>
    public event Action? TimingChanged;

    /// <summary>
    /// Raised when guest DTR, RTS, or break outputs change.
    /// </summary>
    /// <remarks>Machine-thread only.</remarks>
    public event Action? OutputsChanged;

    private enum IrqNotifyKind
    {
        TransmitStart,
        TransmitCompleteAndStart,
        Receive,
    }

    /// <summary>
    /// Gets the command register.
    /// </summary>
    /// <remarks>Machine-thread only.</remarks>
    public byte Command => command;

    /// <summary>
    /// Gets the control register.
    /// </summary>
    /// <remarks>Machine-thread only.</remarks>
    public byte Control => control;

    /// <summary>
    /// Gets a value indicating whether status bit 7 is set.
    /// </summary>
    /// <remarks>Machine-thread only.</remarks>
    public bool IrqPending => irq;

    /// <summary>
    /// Gets a value indicating whether guest DTR is asserted (command bit 0).
    /// </summary>
    /// <remarks>Machine-thread only.</remarks>
    public bool DtrAsserted => (command & 0x01) != 0;

    /// <summary>
    /// Gets a value indicating whether guest RTS is asserted (transmitter control not <c>00</c>).
    /// </summary>
    /// <remarks>Machine-thread only.</remarks>
    public bool RtsAsserted => TransmitterControl != 0;

    /// <summary>
    /// Gets a value indicating whether the transmitter is holding TxD in space.
    /// </summary>
    /// <remarks>Machine-thread only.</remarks>
    public bool BreakAsserted => TransmitterControl == 0b11;

    /// <summary>
    /// Gets a value indicating whether the 6551 CTS input is asserted.
    /// </summary>
    /// <remarks>Machine-thread only.</remarks>
    public bool CtsAsserted => ctsAsserted;

    /// <summary>
    /// Gets a value indicating whether the 6551 DSR input is asserted.
    /// </summary>
    /// <remarks>Machine-thread only.</remarks>
    public bool DsrAsserted => dsrAsserted;

    /// <summary>
    /// Gets a value indicating whether the 6551 <c>/DCD</c> input is asserted.
    /// </summary>
    /// <remarks>Machine-thread only.</remarks>
    public bool DcdAsserted => dcdAsserted;

    /// <summary>
    /// Gets the independent transmitter baud rate.
    /// </summary>
    /// <remarks>Machine-thread only.</remarks>
    public double TransmitBaud => ResolveBaud(control & 0x0F);

    /// <summary>
    /// Gets the independent receiver baud rate.
    /// </summary>
    /// <remarks>Machine-thread only.</remarks>
    public double ReceiveBaud => (control & 0x10) != 0
        ? ResolveBaud(control & 0x0F)
        : externalBaud;

    /// <summary>
    /// Gets the data-bit count selected by the control register.
    /// </summary>
    /// <remarks>Machine-thread only.</remarks>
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
    /// <remarks>Machine-thread only.</remarks>
    public bool ParityEnabled => (command & 0x20) != 0;

    /// <summary>
    /// Gets the stop-bit count, including 1.5 when word length is 5 and parity is disabled.
    /// </summary>
    /// <remarks>Machine-thread only.</remarks>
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
    /// <remarks>Machine-thread only.</remarks>
    public double FrameBits => 1 + DataBits + (ParityEnabled ? 1 : 0) + StopBits;

    /// <summary>
    /// Gets a value indicating whether the transmit shifter currently holds a byte.
    /// </summary>
    /// <remarks>Machine-thread only.</remarks>
    public bool TransmitShifterBusy => transmitShifterFull;

    /// <summary>
    /// Gets the byte currently in the transmit shifter.
    /// </summary>
    /// <remarks>Machine-thread only.</remarks>
    public byte TransmitShifterByte => transmitShifter;

    /// <summary>
    /// Gets a value indicating whether the transmit holding register is occupied.
    /// </summary>
    /// <remarks>Machine-thread only.</remarks>
    public bool TransmitHoldingFull => transmitHoldingFull;

    /// <summary>
    /// Gets the byte currently in the transmit holding register.
    /// </summary>
    /// <remarks>Machine-thread only.</remarks>
    public byte TransmitHoldingByte => transmitHolding;

    /// <summary>
    /// Gets a value indicating whether the receive holding register is occupied.
    /// </summary>
    /// <remarks>Machine-thread only.</remarks>
    public bool ReceiveHoldingFull => receiveFull;

    /// <summary>
    /// Gets the parity mode selected by command bits 5–7.
    /// </summary>
    /// <remarks>Machine-thread only.</remarks>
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
    /// <remarks>Machine-thread only.</remarks>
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
    /// <remarks>Machine-thread only.</remarks>
    public int TransmitCyclesPerFrame(double cpuClockHz)
        => CyclesPerFrame(cpuClockHz, FrameBits, TransmitBaud);

    /// <summary>
    /// Computes the receive frame time in CPU cycles.
    /// </summary>
    /// <param name="cpuClockHz">The machine CPU clock in hertz.</param>
    /// <returns>The §8.1 receive cycle count.</returns>
    /// <remarks>Machine-thread only.</remarks>
    public int ReceiveCyclesPerFrame(double cpuClockHz)
        => CyclesPerFrame(cpuClockHz, FrameBits, ReceiveBaud);

    /// <summary>
    /// Applies a hardware reset (power-on or <c>RES</c>).
    /// </summary>
    /// <remarks>Machine-thread only.</remarks>
    public void HardwareReset()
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
        OutputsChanged?.Invoke();
    }

    /// <summary>
    /// Updates the 6551 CTS, DSR, and <c>/DCD</c> inputs.
    /// </summary>
    /// <param name="cts">Whether CTS is asserted.</param>
    /// <param name="dsr">Whether DSR is asserted.</param>
    /// <param name="dcd">Whether <c>/DCD</c> is asserted.</param>
    /// <remarks>Machine-thread only.</remarks>
    public void SetLineInputs(bool cts, bool dsr, bool dcd)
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

        TryStartTransmit();
    }

    /// <summary>
    /// Reads the receive data register.
    /// </summary>
    /// <param name="sideEffectFree">
    /// When <see langword="true"/>, returns the current holding or last byte without clearing RDRF.
    /// </param>
    /// <returns>The receive holding register, the last received byte, or <c>$00</c>.</returns>
    /// <remarks>Machine-thread only.</remarks>
    public byte ReadData(bool sideEffectFree)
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

    /// <summary>
    /// Writes the transmit data register.
    /// </summary>
    /// <param name="value">The byte to load into the transmit holding register.</param>
    /// <param name="sideEffectFree">
    /// When <see langword="true"/>, the write is ignored.
    /// </param>
    /// <remarks>Machine-thread only.</remarks>
    public void WriteData(byte value, bool sideEffectFree)
    {
        if (sideEffectFree)
        {
            return;
        }

        transmitHolding = value;
        transmitHoldingFull = true;
        TryStartTransmit();
    }

    /// <summary>
    /// Reads the status register.
    /// </summary>
    /// <param name="sideEffectFree">
    /// When <see langword="true"/>, returns status without clearing IRQ.
    /// </param>
    /// <returns>The composed status byte.</returns>
    /// <remarks>Machine-thread only.</remarks>
    public byte ReadStatus(bool sideEffectFree)
    {
        byte status = ComposeStatus();
        if (!sideEffectFree)
        {
            dsrDcdTransition = false;
            SetIrq(false);
        }

        return status;
    }

    /// <summary>
    /// Performs a programmed reset. The written value is ignored.
    /// </summary>
    /// <param name="sideEffectFree">
    /// When <see langword="true"/>, the write is ignored.
    /// </param>
    /// <remarks>Machine-thread only.</remarks>
    public void ProgrammedReset(bool sideEffectFree)
    {
        if (sideEffectFree)
        {
            return;
        }

        command = (byte)(command & 0xE0);
        overrun = false;
        dsrDcdTransition = false;
        SetIrq(false);
        OutputsChanged?.Invoke();
    }

    /// <summary>
    /// Writes the command register.
    /// </summary>
    /// <param name="value">The new command byte.</param>
    /// <param name="sideEffectFree">
    /// When <see langword="true"/>, the write is ignored.
    /// </param>
    /// <remarks>Machine-thread only.</remarks>
    public void WriteCommand(byte value, bool sideEffectFree)
    {
        if (sideEffectFree)
        {
            return;
        }

        double previousFrameBits = FrameBits;
        command = value;
        if (!TryStartTransmit())
        {
            EvaluateIrq(raiseIfCondition: true);
        }

        OutputsChanged?.Invoke();
        if (TimingDiffers(FrameBits, previousFrameBits))
        {
            TimingChanged?.Invoke();
        }
    }

    /// <summary>
    /// Writes the control register.
    /// </summary>
    /// <param name="value">The new control byte.</param>
    /// <param name="sideEffectFree">
    /// When <see langword="true"/>, the write is ignored.
    /// </param>
    /// <remarks>Machine-thread only.</remarks>
    public void WriteControl(byte value, bool sideEffectFree)
    {
        if (sideEffectFree)
        {
            return;
        }

        byte previous = control;
        double previousFrameBits = FrameBits;
        double previousTxBaud = TransmitBaud;
        double previousRxBaud = ReceiveBaud;
        control = value;
        if (control != previous
            && (TimingDiffers(FrameBits, previousFrameBits)
                || TimingDiffers(TransmitBaud, previousTxBaud)
                || TimingDiffers(ReceiveBaud, previousRxBaud)
                || ((previous ^ control) & 0x1F) != 0))
        {
            TimingChanged?.Invoke();
        }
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
    /// <remarks>Machine-thread only.</remarks>
    public bool ReceiveByte(byte value, bool parityErrorOnByte = false, bool framingErrorOnByte = false)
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

        if (receiveFull)
        {
            overrun = true;
            errorsAwaitDataRead = false;
        }
        else
        {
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
        }

        LatchIrqAndNotify(IrqNotifyKind.Receive, value);
        return true;
    }

    /// <summary>
    /// Records an incoming break so the next received null sets FE.
    /// </summary>
    /// <remarks>Machine-thread only.</remarks>
    public void ReportIncomingBreak()
        => pendingIncomingBreak = true;

    /// <summary>
    /// Moves the holding register into the transmit shifter when the §8.2 start conditions hold.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> when the shifter accepted a byte and TDRE is set;
    /// otherwise, <see langword="false"/>.
    /// </returns>
    /// <remarks>Machine-thread only.</remarks>
    public bool TryStartTransmit()
    {
        if (!TryMoveHoldingToShifter())
        {
            return false;
        }

        LatchIrqAndNotify(IrqNotifyKind.TransmitStart, 0);
        return true;
    }

    /// <summary>
    /// Loads an echo byte into the transmit shifter when the shifter is idle and CTS is asserted.
    /// </summary>
    /// <param name="value">The echoed data byte.</param>
    /// <returns>
    /// <see langword="true"/> when the shifter accepted the echo byte;
    /// otherwise, <see langword="false"/>.
    /// </returns>
    /// <remarks>Machine-thread only.</remarks>
    public bool TryStartEchoTransmit(byte value)
    {
        if (transmitShifterFull || !EchoEnabled || !ctsAsserted)
        {
            return false;
        }

        transmitShifter = value;
        transmitShifterFull = true;
        TransmitShifterStarted?.Invoke();
        return true;
    }

    /// <summary>
    /// Completes the current transmit frame and delivers the shifter byte.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> when a shifter byte was delivered;
    /// otherwise, <see langword="false"/>.
    /// </returns>
    /// <remarks>Machine-thread only.</remarks>
    public bool CompleteTransmit()
    {
        if (!transmitShifterFull)
        {
            return false;
        }

        byte value = transmitShifter;
        transmitShifterFull = false;
        bool started = TryMoveHoldingToShifter();
        if (started)
        {
            LatchIrqAndNotify(IrqNotifyKind.TransmitCompleteAndStart, value);
        }
        else
        {
            ByteTransmitted?.Invoke(value);
        }

        return true;
    }

    /// <summary>
    /// Composes the current status byte without side effects.
    /// </summary>
    /// <returns>The status register value.</returns>
    /// <remarks>Machine-thread only.</remarks>
    public byte PeekStatus() => ComposeStatus();

    private static bool TimingDiffers(double currentValue, double previousValue)
        => Math.Abs(currentValue - previousValue) > TimingTolerance;

    private bool TryMoveHoldingToShifter()
    {
        if (transmitShifterFull || !transmitHoldingFull || !TransmitterEnabled || !ctsAsserted)
        {
            return false;
        }

        transmitShifter = transmitHolding;
        transmitShifterFull = true;
        transmitHoldingFull = false;
        return true;
    }

    private void LatchIrqAndNotify(IrqNotifyKind notifyKind, byte data)
    {
        irqNotifyDepth++;
        ExceptionDispatchInfo? dataEventFailure = null;
        try
        {
            try
            {
                EvaluateIrq(raiseIfCondition: true);
                switch (notifyKind)
                {
                    case IrqNotifyKind.TransmitStart:
                        TransmitShifterStarted?.Invoke();
                        break;
                    case IrqNotifyKind.TransmitCompleteAndStart:
                        ByteTransmitted?.Invoke(data);
                        TransmitShifterStarted?.Invoke();
                        break;
                    case IrqNotifyKind.Receive:
                        if (EchoEnabled && ctsAsserted)
                        {
                            EchoRequested?.Invoke(data);
                        }

                        break;
                }
            }
            catch (Exception dataEventException) when (dataEventFailure is null)
            {
                dataEventFailure = ExceptionDispatchInfo.Capture(dataEventException);
            }
        }
        finally
        {
            irqNotifyDepth--;
            if (irqNotifyDepth == 0)
            {
                try
                {
                    PublishIrqIfChanged();
                }
                catch (Exception) when (dataEventFailure is not null)
                {
                    // Keep the original data-event exception; publication was still attempted.
                }
            }

            dataEventFailure?.Throw();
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
        if (irqNotifyDepth == 0)
        {
            PublishIrqIfChanged();
        }
    }

    private void PublishIrqIfChanged()
    {
        if (publishedIrq == irq)
        {
            return;
        }

        publishedIrq = irq;
        IrqStateChanged?.Invoke(irq);
    }

    private double ResolveBaud(int sbr)
        => sbr == 0 ? externalBaud : SelectedBaudRates[sbr];
}