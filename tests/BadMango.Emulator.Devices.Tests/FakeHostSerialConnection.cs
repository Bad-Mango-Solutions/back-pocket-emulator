// <copyright file="FakeHostSerialConnection.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Collections.Concurrent;

using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// In-memory host serial connection.
/// </summary>
internal sealed class FakeHostSerialConnection : IHostSerialConnection
{
    private readonly ConcurrentQueue<byte> inbound = new();
    private readonly ConcurrentQueue<byte> outbound = new();
    private readonly ManualResetEventSlim changed = new(false);
    private readonly Lock gate = new();
    private HostSerialReceiveError pendingError;
    private HostSerialModemLines lines = new(true, true, true, false, true);
    private bool open = true;
    private bool blockWrites;
    private int readAttempts;

    /// <summary>
    /// Initializes a new instance of the <see cref="FakeHostSerialConnection"/> class.
    /// </summary>
    /// <param name="path">The synthetic path.</param>
    /// <param name="createdPty">Whether this connection is a created PTY.</param>
    /// <param name="reportsModemLines">Whether modem lines are reported.</param>
    public FakeHostSerialConnection(string path, bool createdPty, bool reportsModemLines)
    {
        Path = path;
        CreatedPty = createdPty;
        ReportsModemLines = reportsModemLines;
    }

    /// <inheritdoc />
    public string Path { get; }

    /// <inheritdoc />
    public bool CreatedPty { get; }

    /// <inheritdoc />
    public bool ReportsModemLines { get; }

    /// <inheritdoc />
    public bool IsOpen => open;

    /// <summary>
    /// Gets the last applied framing, if any.
    /// </summary>
    public HostSerialFraming? AppliedFraming { get; private set; }

    /// <summary>
    /// Gets how many times framing was applied.
    /// </summary>
    public int FramingApplyCount { get; private set; }

    /// <summary>
    /// Gets the framing requests that were rejected.
    /// </summary>
    public List<HostSerialFraming> RejectedFraming { get; } = [];

    /// <summary>
    /// Gets or sets a value indicating whether the next framing apply fails.
    /// </summary>
    public bool RejectNextFraming { get; set; }

    /// <summary>
    /// Gets a value indicating whether guest DTR is driven.
    /// </summary>
    public bool Dtr { get; private set; }

    /// <summary>
    /// Gets a value indicating whether guest RTS is driven.
    /// </summary>
    public bool Rts { get; private set; }

    /// <summary>
    /// Gets a value indicating whether guest break is driven.
    /// </summary>
    public bool Break { get; private set; }

    /// <summary>
    /// Gets or sets a value indicating whether RI can be read.
    /// </summary>
    public bool RingAvailable { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether writes block so the transmit queue can fill.
    /// </summary>
    public bool BlockWrites
    {
        get => blockWrites;
        set
        {
            blockWrites = value;
            if (!value)
            {
                changed.Set();
            }
        }
    }

    /// <summary>
    /// Gets a value indicating whether a read has observed queued inbound bytes.
    /// </summary>
    public bool HasReadAttempt => Volatile.Read(ref readAttempts) > 0;

    /// <summary>
    /// Gets the wait handle signaled when inbound bytes, outbound bytes, or connection state change.
    /// </summary>
    public WaitHandle ChangedWaitHandle => changed.WaitHandle;

    /// <summary>
    /// Marks the connection open again after a synthetic reuse.
    /// </summary>
    public void Reopen()
    {
        open = true;
        changed.Set();
    }

    /// <summary>
    /// Queues bytes that the guest will receive.
    /// </summary>
    /// <param name="bytes">The peer bytes.</param>
    public void EnqueueInbound(params byte[] bytes)
    {
        foreach (byte value in bytes)
        {
            inbound.Enqueue(value);
        }

        changed.Set();
    }

    /// <summary>
    /// Drains bytes the guest transmitted.
    /// </summary>
    /// <returns>The transmitted bytes.</returns>
    public byte[] DrainOutbound()
    {
        var bytes = new List<byte>();
        while (outbound.TryDequeue(out byte value))
        {
            bytes.Add(value);
        }

        return [.. bytes];
    }

    /// <summary>
    /// Sets the reported modem lines.
    /// </summary>
    /// <param name="dsr">Whether DSR is asserted.</param>
    /// <param name="dcd">Whether DCD is asserted.</param>
    /// <param name="cts">Whether CTS is asserted.</param>
    /// <param name="ri">Whether RI is asserted.</param>
    public void SetLines(bool dsr, bool dcd, bool cts, bool ri = false)
        => lines = new HostSerialModemLines(dsr, dcd, cts, ri, RingAvailable);

    /// <summary>
    /// Queues a receive error for the next posted byte.
    /// </summary>
    /// <param name="error">The error flags.</param>
    public void SetReceiveError(HostSerialReceiveError error)
    {
        lock (gate)
        {
            pendingError = error;
        }
    }

    /// <summary>
    /// Marks the device removed.
    /// </summary>
    public void Remove()
    {
        open = false;
        changed.Set();
    }

    /// <inheritdoc />
    public int Read(byte[] buffer, int timeoutMs)
    {
        if (!open)
        {
            return -1;
        }

        int count = 0;
        DateTime deadline = DateTime.UtcNow + TimeSpan.FromMilliseconds(Math.Max(1, timeoutMs));
        while (count < buffer.Length && DateTime.UtcNow < deadline)
        {
            if (!IsOpen)
            {
                return count > 0 ? count : -1;
            }

            if (!inbound.IsEmpty)
            {
                Interlocked.Increment(ref readAttempts);
            }

            if (inbound.TryDequeue(out byte value))
            {
                buffer[count++] = value;
                while (count < buffer.Length && inbound.TryDequeue(out value))
                {
                    buffer[count++] = value;
                }

                return count;
            }

            TimeSpan remaining = deadline - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                break;
            }

            changed.Reset();
            if (!inbound.IsEmpty || !IsOpen)
            {
                continue;
            }

            changed.Wait(remaining);
        }

        return 0;
    }

    /// <inheritdoc />
    public void Write(ReadOnlySpan<byte> buffer)
    {
        if (!open)
        {
            throw new IOException("The synthetic port is closed.");
        }

        while (BlockWrites && IsOpen)
        {
            changed.Reset();
            if (!BlockWrites || !IsOpen)
            {
                break;
            }

            changed.Wait();
        }

        foreach (byte value in buffer)
        {
            outbound.Enqueue(value);
        }

        changed.Set();
    }

    /// <inheritdoc />
    public bool TryReadLines(out HostSerialModemLines lines)
    {
        lines = this.lines with { Ri = RingAvailable && this.lines.Ri, RingAvailable = RingAvailable };
        return ReportsModemLines && open;
    }

    /// <inheritdoc />
    public void SetDtr(bool asserted) => Dtr = asserted;

    /// <inheritdoc />
    public void SetRts(bool asserted) => Rts = asserted;

    /// <inheritdoc />
    public void SetBreak(bool asserted) => Break = asserted;

    /// <inheritdoc />
    public bool TryApplyFraming(HostSerialFraming framing, out string? error)
    {
        if (CreatedPty)
        {
            error = null;
            return true;
        }

        if (RejectNextFraming)
        {
            RejectNextFraming = false;
            RejectedFraming.Add(framing);
            error = "synthetic reject";
            return false;
        }

        AppliedFraming = framing;
        FramingApplyCount++;
        error = null;
        return true;
    }

    /// <inheritdoc />
    public HostSerialReceiveError TakeReceiveError()
    {
        lock (gate)
        {
            HostSerialReceiveError current = pendingError;
            pendingError = default;
            return current;
        }
    }

    /// <inheritdoc />
    public void RequestStop()
    {
        changed.Set();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        open = false;
        changed.Set();
        changed.Dispose();
    }
}