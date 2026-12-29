// <copyright file="SerialPortNativeHandle.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using System.IO.Ports;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

/// <summary>
/// Borrows the native handle <see cref="SerialPort"/> already owns.
/// </summary>
/// <remarks>
/// The borrowed handle stays owned by <see cref="SerialPort"/>. Callers must not close it.
/// </remarks>
internal static class SerialPortNativeHandle
{
    /// <summary>
    /// Reads the Unix descriptor or Windows handle owned by <paramref name="port"/>.
    /// </summary>
    /// <param name="port">The open serial port.</param>
    /// <param name="handle">The borrowed native handle.</param>
    /// <returns><see langword="true"/> when the handle was found.</returns>
    public static bool TryBorrow(SerialPort port, out nint handle)
    {
        handle = -1;
        try
        {
            SerialStreamProxy? stream = GetInternalSerialStream(port);
            if (stream is null)
            {
                return false;
            }

            SafeHandle? safe = GetHandle(stream);
            if (safe is null || safe.IsInvalid || safe.IsClosed)
            {
                return false;
            }

            bool added = false;
            try
            {
                safe.DangerousAddRef(ref added);
                handle = safe.DangerousGetHandle();
                return handle >= 0;
            }
            finally
            {
                if (added)
                {
                    safe.DangerousRelease();
                }
            }
        }
        catch (Exception ex) when (ex is MissingFieldException or NotSupportedException)
        {
            handle = -1;
            return false;
        }
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_internalSerialStream")]
    [return: UnsafeAccessorType("System.IO.Ports.SerialStream, System.IO.Ports")]
    private static extern ref SerialStreamProxy? GetInternalSerialStream(SerialPort port);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_handle")]
    private static extern ref SafeHandle? GetHandle(
        [UnsafeAccessorType("System.IO.Ports.SerialStream, System.IO.Ports")] SerialStreamProxy stream);

    private sealed class SerialStreamProxy
    {
    }
}