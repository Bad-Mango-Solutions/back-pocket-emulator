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
    private const uint GenericRead = 0x80000000;
    private const uint FileShareRead = 0x00000001;
    private const uint FileShareWrite = 0x00000002;
    private const uint OpenExisting = 3;
    private const uint MsRingOn = 0x0040;

    /// <summary>
    /// Opens a second handle for modem-status queries.
    /// </summary>
    /// <param name="path">The COM port path.</param>
    /// <returns>The native handle, or <c>-1</c>.</returns>
    public static nint TryOpen(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return -1;
        }

        string device = path.StartsWith(@"\\.\", StringComparison.Ordinal) ? path : @"\\.\" + path;
        nint handle = CreateFile(device, GenericRead, FileShareRead | FileShareWrite, 0, OpenExisting, 0, 0);
        return handle == -1 ? -1 : handle;
    }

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

    /// <summary>
    /// Closes a native COM handle.
    /// </summary>
    /// <param name="handle">The handle.</param>
    public static void Close(nint handle)
    {
        if (handle >= 0)
        {
            CloseHandle(handle);
        }
    }

    [DllImport("kernel32", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateFile(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        nint lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        nint hTemplateFile);

    [DllImport("kernel32", EntryPoint = "GetCommModemStatus", SetLastError = true)]
    private static extern bool GetCommModemStatus(nint hFile, out uint lpModemStat);

    [DllImport("kernel32", EntryPoint = "CloseHandle", SetLastError = true)]
    private static extern bool CloseHandle(nint hObject);
}