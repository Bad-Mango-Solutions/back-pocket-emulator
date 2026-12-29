// <copyright file="SerialPortHostSerialConnection.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using System.IO.Ports;

using BadMango.Emulator.Devices.Interfaces;

using Serilog;
using Serilog.Core;

/// <summary>
/// Existing-path host serial connection backed by <see cref="SerialPort"/>.
/// </summary>
internal sealed class SerialPortHostSerialConnection : IHostSerialConnection
{
    private readonly SerialPort port;
    private readonly int ioctlFd;
    private readonly nint windowsModemHandle;
    private readonly Lock errorGate = new();
    private HostSerialReceiveError pendingError;
    private bool disposed;
    private bool stopping;

    /// <summary>
    /// Initializes a new instance of the <see cref="SerialPortHostSerialConnection"/> class.
    /// </summary>
    /// <param name="path">The device path to open.</param>
    /// <param name="logger">Optional logger for a native handle that cannot be borrowed.</param>
    public SerialPortHostSerialConnection(string path, ILogger? logger = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Path = path;
        ILogger log = (logger ?? Logger.None).ForContext<SerialPortHostSerialConnection>();
        port = new SerialPort(path)
        {
            Handshake = Handshake.None,
            DtrEnable = false,
            RtsEnable = false,
            ReadTimeout = 50,
            WriteTimeout = 500,
            ParityReplace = 0,
        };
        port.ErrorReceived += OnErrorReceived;
        port.PinChanged += OnPinChanged;
        port.Open();
        ReportsModemLines = ProbeModemLines();
        ioctlFd = -1;
        windowsModemHandle = -1;
        if (SerialPortNativeHandle.TryBorrow(port, out nint borrowed))
        {
            if (OperatingSystem.IsWindows())
            {
                windowsModemHandle = borrowed;
            }
            else if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            {
                ioctlFd = (int)borrowed;
            }
        }
        else
        {
            log.Warning(
                "PocketSerial host-serial could not borrow the native handle for {Path}. RI is reported deasserted.",
                path);
        }
    }

    /// <inheritdoc />
    public string Path { get; }

    /// <inheritdoc />
    public bool CreatedPty => false;

    /// <inheritdoc />
    public bool ReportsModemLines { get; }

    /// <inheritdoc />
    public bool IsOpen => !disposed && port.IsOpen;

    /// <inheritdoc />
    public void RequestStop() => stopping = true;

    /// <inheritdoc />
    public int Read(byte[] buffer, int timeoutMs)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if (!IsOpen || stopping)
        {
            return -1;
        }

        try
        {
            port.ReadTimeout = timeoutMs < 1 ? 1 : timeoutMs;
            int available = port.BytesToRead;
            if (available <= 0)
            {
                int first = port.ReadByte();
                if (first < 0)
                {
                    return -1;
                }

                buffer[0] = (byte)first;
                int extra = Math.Min(port.BytesToRead, buffer.Length - 1);
                return extra > 0 ? 1 + port.Read(buffer, 1, extra) : 1;
            }

            return port.Read(buffer, 0, Math.Min(available, buffer.Length));
        }
        catch (TimeoutException)
        {
            return 0;
        }
        catch (InvalidOperationException)
        {
            return -1;
        }
        catch (IOException)
        {
            return -1;
        }
    }

    /// <inheritdoc />
    public void Write(ReadOnlySpan<byte> buffer)
    {
        if (!IsOpen || stopping || buffer.IsEmpty)
        {
            return;
        }

        byte[] copy = buffer.ToArray();
        port.Write(copy, 0, copy.Length);
    }

    /// <inheritdoc />
    public bool TryReadLines(out HostSerialModemLines lines)
    {
        lines = default;
        if (!ReportsModemLines || !IsOpen)
        {
            return false;
        }

        try
        {
            bool ring = false;
            bool ringAvailable = false;
            if (ioctlFd >= 0 && UnixSerialNative.TryReadModemBits(ioctlFd, out HostSerialModemLines ioctlLines))
            {
                ring = ioctlLines.Ri;
                ringAvailable = true;
            }
            else if (windowsModemHandle >= 0 && WindowsSerialNative.TryReadRing(windowsModemHandle, out bool windowsRing))
            {
                ring = windowsRing;
                ringAvailable = true;
            }

            lines = new HostSerialModemLines(
                Dsr: port.DsrHolding,
                Dcd: port.CDHolding,
                Cts: port.CtsHolding,
                Ri: ringAvailable && ring,
                RingAvailable: ringAvailable);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public void SetDtr(bool asserted)
    {
        if (IsOpen)
        {
            port.DtrEnable = asserted;
        }
    }

    /// <inheritdoc />
    public void SetRts(bool asserted)
    {
        if (IsOpen)
        {
            port.RtsEnable = asserted;
        }
    }

    /// <inheritdoc />
    public void SetBreak(bool asserted)
    {
        if (IsOpen)
        {
            port.BreakState = asserted;
        }
    }

    /// <inheritdoc />
    public bool TryApplyFraming(HostSerialFraming framing, out string? error)
    {
        error = null;
        if (!IsOpen)
        {
            error = "The host serial port is closed.";
            return false;
        }

        try
        {
            port.BaudRate = framing.BaudRate;
            port.DataBits = framing.DataBits;
            port.Parity = ToParity(framing.Parity);
            port.StopBits = ToStopBits(framing.StopBits);
            return true;
        }
        catch (ArgumentOutOfRangeException ex)
        {
            error = ex.Message;
            return false;
        }
        catch (IOException ex)
        {
            error = ex.Message;
            return false;
        }
        catch (InvalidOperationException ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <inheritdoc />
    public HostSerialReceiveError TakeReceiveError()
    {
        lock (errorGate)
        {
            HostSerialReceiveError current = pendingError;
            pendingError = default;
            return current;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        port.ErrorReceived -= OnErrorReceived;
        port.PinChanged -= OnPinChanged;
        try
        {
            if (port.IsOpen)
            {
                port.Close();
            }
        }
        catch (IOException)
        {
            // Teardown continues after a close failure.
        }
        catch (InvalidOperationException)
        {
            // Teardown continues after a close failure.
        }

        port.Dispose();
    }

    private static Parity ToParity(AciaParityMode parity)
        => parity switch
        {
            AciaParityMode.Odd => Parity.Odd,
            AciaParityMode.Even => Parity.Even,
            AciaParityMode.Mark => Parity.Mark,
            AciaParityMode.Space => Parity.Space,
            _ => Parity.None,
        };

    private static StopBits ToStopBits(double stopBits)
    {
        if (stopBits >= 1.5 && stopBits < 2)
        {
            return StopBits.OnePointFive;
        }

        return stopBits >= 2 ? StopBits.Two : StopBits.One;
    }

    private bool ProbeModemLines()
    {
        try
        {
            _ = port.CtsHolding;
            _ = port.DsrHolding;
            _ = port.CDHolding;
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private void OnErrorReceived(object sender, SerialErrorReceivedEventArgs e)
    {
        lock (errorGate)
        {
            pendingError = e.EventType switch
            {
                SerialError.RXParity => pendingError with { ParityError = true },
                SerialError.Frame => pendingError with { FramingError = true },
                _ => pendingError,
            };
        }
    }

    private void OnPinChanged(object sender, SerialPinChangedEventArgs e)
    {
        if (e.EventType != SerialPinChange.Break)
        {
            return;
        }

        lock (errorGate)
        {
            pendingError = pendingError with { BreakCondition = true };
        }
    }
}