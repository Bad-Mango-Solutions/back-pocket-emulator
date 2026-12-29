// <copyright file="PtyHostSerialConnection.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Created PTY master that stays alive while the slave is closed or reopened.
/// </summary>
internal sealed class PtyHostSerialConnection : IHostSerialConnection
{
    private const int Eintr = 4;
    private const int LinuxEagain = 11;
    private const int MacEagain = 35;
    private const int Eio = 5;

    private readonly int masterFd;
    private readonly int slaveFd;
    private bool disposed;
    private bool stopping;

    /// <summary>
    /// Initializes a new instance of the <see cref="PtyHostSerialConnection"/> class.
    /// </summary>
    public PtyHostSerialConnection()
    {
        if (!UnixSerialNative.TryCreatePty(out masterFd, out slaveFd, out string slavePath))
        {
            throw new IOException("The host could not create a PTY pair.");
        }

        Path = slavePath;
    }

    /// <inheritdoc />
    public string Path { get; }

    /// <inheritdoc />
    public bool CreatedPty => true;

    /// <inheritdoc />
    public bool ReportsModemLines => false;

    /// <inheritdoc />
    public bool IsOpen => !disposed && masterFd >= 0;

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

        int waitMs = timeoutMs < 1 ? 1 : timeoutMs;
        UnixPollResult poll = UnixSerialNative.PollReadable(masterFd, waitMs);
        if (poll == UnixPollResult.Hangup)
        {
            Thread.Sleep(waitMs);
            return IsOpen ? 0 : -1;
        }

        if (poll != UnixPollResult.Readable)
        {
            return IsOpen ? 0 : -1;
        }

        nint read = UnixSerialNative.ReadFd(masterFd, buffer);
        if (read > 0)
        {
            return (int)read;
        }

        int error = UnixSerialNative.LastError();
        int eagain = OperatingSystem.IsMacOS() ? MacEagain : LinuxEagain;
        if (read == 0 || error is Eintr or Eio || error == eagain)
        {
            return 0;
        }

        return IsOpen ? 0 : -1;
    }

    /// <inheritdoc />
    public void Write(ReadOnlySpan<byte> buffer)
    {
        if (!IsOpen || buffer.IsEmpty)
        {
            return;
        }

        try
        {
            UnixSerialNative.WriteFd(masterFd, buffer, () => IsOpen && !stopping);
        }
        catch (IOException)
        {
            // A write with no slave attached is dropped; the pair stays alive.
        }
    }

    /// <inheritdoc />
    public bool TryReadLines(out HostSerialModemLines lines)
    {
        lines = default;
        return false;
    }

    /// <inheritdoc />
    public void SetDtr(bool asserted)
    {
    }

    /// <inheritdoc />
    public void SetRts(bool asserted)
    {
    }

    /// <inheritdoc />
    public void SetBreak(bool asserted)
    {
    }

    /// <inheritdoc />
    public bool TryApplyFraming(HostSerialFraming framing, out string? error)
    {
        error = null;
        return true;
    }

    /// <inheritdoc />
    public HostSerialReceiveError TakeReceiveError()
        => default;

    /// <inheritdoc />
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        UnixSerialNative.CloseFd(slaveFd);
        UnixSerialNative.CloseFd(masterFd);
    }
}