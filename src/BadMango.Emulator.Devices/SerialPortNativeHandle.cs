// <copyright file="SerialPortNativeHandle.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using System.IO.Ports;
using System.Reflection;
using System.Runtime.InteropServices;

/// <summary>
/// Borrows the native handle <see cref="SerialPort"/> already owns.
/// </summary>
/// <remarks>
/// The borrowed handle stays owned by <see cref="SerialPort"/>. Callers must not close it.
/// </remarks>
internal static class SerialPortNativeHandle
{
    private static readonly FieldInfo? StreamField = typeof(SerialPort).GetField(
        "_internalSerialStream",
        BindingFlags.Instance | BindingFlags.NonPublic);

    private static readonly FieldInfo? HandleField = StreamField?.FieldType.GetField(
        "_handle",
        BindingFlags.Instance | BindingFlags.NonPublic);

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
            object? stream = StreamField?.GetValue(port);
            if (HandleField?.GetValue(stream) is not SafeHandle safe || safe.IsInvalid || safe.IsClosed)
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
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or TargetException or MemberAccessException)
        {
            handle = -1;
            return false;
        }
    }
}