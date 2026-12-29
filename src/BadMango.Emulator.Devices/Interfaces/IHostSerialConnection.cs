// <copyright file="IHostSerialConnection.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Interfaces;

using BadMango.Emulator.Devices;

/// <summary>
/// One open host serial device or created PTY master.
/// </summary>
public interface IHostSerialConnection : IDisposable
{
    /// <summary>
    /// Gets the opened path, or the created PTY slave path.
    /// </summary>
    string Path { get; }

    /// <summary>
    /// Gets a value indicating whether this connection is a created PTY master.
    /// </summary>
    bool CreatedPty { get; }

    /// <summary>
    /// Gets a value indicating whether the host reports DSR, DCD, and CTS.
    /// </summary>
    bool ReportsModemLines { get; }

    /// <summary>
    /// Gets a value indicating whether the connection is still open.
    /// </summary>
    bool IsOpen { get; }

    /// <summary>
    /// Asks blocked reads and writes to return without closing the native handle.
    /// </summary>
    void RequestStop();

    /// <summary>
    /// Reads available bytes, waiting up to <paramref name="timeoutMs"/>.
    /// </summary>
    /// <param name="buffer">The destination buffer.</param>
    /// <param name="timeoutMs">The maximum wait in milliseconds.</param>
    /// <returns>
    /// The number of bytes read, <c>0</c> when the wait timed out, or <c>-1</c> when the
    /// device was removed.
    /// </returns>
    int Read(byte[] buffer, int timeoutMs);

    /// <summary>
    /// Writes bytes to the host.
    /// </summary>
    /// <param name="buffer">The bytes to write.</param>
    void Write(ReadOnlySpan<byte> buffer);

    /// <summary>
    /// Reads the current host modem-control inputs.
    /// </summary>
    /// <param name="lines">The reported lines when the read succeeds.</param>
    /// <returns><see langword="true"/> when DSR, DCD, and CTS were read.</returns>
    bool TryReadLines(out HostSerialModemLines lines);

    /// <summary>
    /// Drives host DTR.
    /// </summary>
    /// <param name="asserted">Whether DTR is asserted.</param>
    void SetDtr(bool asserted);

    /// <summary>
    /// Drives host RTS.
    /// </summary>
    /// <param name="asserted">Whether RTS is asserted.</param>
    void SetRts(bool asserted);

    /// <summary>
    /// Drives host break.
    /// </summary>
    /// <param name="asserted">Whether break is asserted.</param>
    void SetBreak(bool asserted);

    /// <summary>
    /// Applies baud and framing to an existing serial device.
    /// </summary>
    /// <param name="framing">The requested host settings.</param>
    /// <param name="error">The failure text when the device rejects a setting.</param>
    /// <returns><see langword="true"/> when the settings were accepted.</returns>
    bool TryApplyFraming(HostSerialFraming framing, out string? error);

    /// <summary>
    /// Takes the receive error that applies to the next posted byte.
    /// </summary>
    /// <returns>The pending parity, framing, or break flags.</returns>
    HostSerialReceiveError TakeReceiveError();
}