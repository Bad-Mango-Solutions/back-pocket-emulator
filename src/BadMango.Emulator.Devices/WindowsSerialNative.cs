// <copyright file="WindowsSerialNative.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using System.Runtime.InteropServices;

/// <summary>
/// Windows modem-status helpers used when <c>SerialPort</c> does not expose RI.
/// </summary>
internal static class WindowsSerialNative
{
    private const uint MsRingOn = 0x0040;

    /// <summary>
    /// Reads the ring-indicator bit from an open COM handle.
    /// </summary>
    /// <param name="handle">The COM handle.</param>
    /// <param name="ring">Whether RI is asserted.</param>
    /// <returns><see langword="true"/> when the status query succeeded.</returns>
    public static bool TryReadRing(nint handle, out bool ring)
    {
        ring = false;
        if (handle < 0 || !GetCommModemStatus(handle, out uint status))
        {
            return false;
        }

        ring = (status & MsRingOn) != 0;
        return true;
    }

    [DllImport("kernel32", EntryPoint = "GetCommModemStatus", SetLastError = true)]
    private static extern bool GetCommModemStatus(nint hFile, out uint lpModemStat);
}