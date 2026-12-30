// <copyright file="UnixSerialNative.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using System.Runtime.InteropServices;

/// <summary>
/// POSIX PTY, termios, and modem-ioctl entry points used by the host-serial backend.
/// </summary>
internal static class UnixSerialNative
{
    /// <summary>
    /// Shared TIOCM bit for CTS.
    /// </summary>
    public const int TiocmCts = 0x020;

    /// <summary>
    /// Shared TIOCM bit for DCD.
    /// </summary>
    public const int TiocmCar = 0x040;

    /// <summary>
    /// Shared TIOCM bit for RI.
    /// </summary>
    public const int TiocmRng = 0x080;

    /// <summary>
    /// Shared TIOCM bit for DSR.
    /// </summary>
    public const int TiocmDsr = 0x100;

    private const nuint LinuxTiocmget = 0x5415;
    private const nuint MacTiocmget = 0x4004746A;
    private const int LinuxORdwr = 2;
    private const int LinuxONoctty = 0x100;
    private const int LinuxONonblock = 0x800;
    private const int LinuxOCloexec = 0x80000;
    private const int MacORdwr = 2;
    private const int MacONoctty = 0x20000;
    private const int MacONonblock = 0x0004;
    private const int MacOCloexec = 0x1000000;
    private const int TcsaNow = 0;
    private const short PollIn = 0x0001;
    private const short PollOut = 0x0004;
    private const short PollHup = 0x0010;
    private const int LinuxEagain = 11;
    private const int MacEagain = 35;
    private const int Eintr = 4;
    private const int Eio = 5;

    /// <summary>
    /// Creates a PTY pair and keeps both the master and a held slave descriptor.
    /// </summary>
    /// <param name="masterFd">The master descriptor.</param>
    /// <param name="slaveFd">A held slave descriptor that keeps raw settings alive.</param>
    /// <param name="slavePath">The slave path, such as <c>/dev/pts/5</c>.</param>
    /// <returns><see langword="true"/> when the pair was created.</returns>
    public static bool TryCreatePty(out int masterFd, out int slaveFd, out string slavePath)
    {
        masterFd = -1;
        slaveFd = -1;
        slavePath = string.Empty;
        int flags = OpenFlags();
        int fd = PosixOpenpt(flags);
        if (fd < 0)
        {
            return false;
        }

        if (Grantpt(fd) != 0 || Unlockpt(fd) != 0)
        {
            Close(fd);
            return false;
        }

        if (!TryGetPtsName(fd, out string path) || string.IsNullOrWhiteSpace(path))
        {
            Close(fd);
            return false;
        }

        if (!TrySetRaw(fd))
        {
            Close(fd);
            return false;
        }

        int slave = Open(path, flags);
        if (slave < 0)
        {
            Close(fd);
            return false;
        }

        if (!TrySetRaw(slave))
        {
            Close(slave);
            Close(fd);
            return false;
        }

        masterFd = fd;
        slaveFd = slave;
        slavePath = path;
        return true;
    }

    /// <summary>
    /// Reads modem bits from an open descriptor.
    /// </summary>
    /// <param name="fd">The descriptor.</param>
    /// <param name="lines">The decoded lines.</param>
    /// <returns><see langword="true"/> when the ioctl succeeded.</returns>
    public static bool TryReadModemBits(int fd, out HostSerialModemLines lines)
    {
        lines = default;
        int bits = 0;
        nuint request = OperatingSystem.IsMacOS() ? MacTiocmget : LinuxTiocmget;
        if (Ioctl(fd, request, ref bits) != 0)
        {
            return false;
        }

        lines = new HostSerialModemLines(
            Dsr: (bits & TiocmDsr) != 0,
            Dcd: (bits & TiocmCar) != 0,
            Cts: (bits & TiocmCts) != 0,
            Ri: (bits & TiocmRng) != 0,
            RingAvailable: true);
        return true;
    }

    /// <summary>
    /// Closes a native descriptor.
    /// </summary>
    /// <param name="fd">The descriptor.</param>
    public static void CloseFd(int fd)
    {
        if (fd >= 0)
        {
            Close(fd);
        }
    }

    /// <summary>
    /// Waits until <paramref name="fd"/> is readable, hung up, or the timeout elapses.
    /// </summary>
    /// <param name="fd">The descriptor.</param>
    /// <param name="timeoutMs">The wait in milliseconds.</param>
    /// <returns>The poll outcome.</returns>
    public static UnixPollResult PollReadable(int fd, int timeoutMs)
    {
        PollFd pollFd = new() { Fd = fd, Events = PollIn };
        int result = Poll(ref pollFd, 1, timeoutMs);
        if (result > 0 && (pollFd.Revents & PollIn) != 0)
        {
            return UnixPollResult.Readable;
        }

        if (result > 0 && (pollFd.Revents & PollHup) != 0)
        {
            return UnixPollResult.Hangup;
        }

        return UnixPollResult.Timeout;
    }

    /// <summary>
    /// Reads bytes from a native descriptor.
    /// </summary>
    /// <param name="fd">The descriptor.</param>
    /// <param name="buffer">The destination.</param>
    /// <returns>The native read result.</returns>
    public static nint ReadFd(int fd, byte[] buffer)
        => ReadFd(fd, buffer, buffer.Length);

    /// <summary>
    /// Writes bytes to a native descriptor.
    /// </summary>
    /// <param name="fd">The descriptor.</param>
    /// <param name="buffer">The source.</param>
    /// <param name="keepWriting">Returns whether the write should continue.</param>
    public static void WriteFd(int fd, ReadOnlySpan<byte> buffer, Func<bool> keepWriting)
    {
        byte[] copy = buffer.ToArray();
        int offset = 0;
        int eagain = OperatingSystem.IsMacOS() ? MacEagain : LinuxEagain;
        while (offset < copy.Length)
        {
            if (!keepWriting())
            {
                return;
            }

            byte[] slice = copy.AsSpan(offset).ToArray();
            nint written = Write(fd, slice, (nuint)slice.Length);
            if (written > 0)
            {
                offset += (int)written;
                continue;
            }

            int error = LastError();
            if (error is Eintr || error == eagain)
            {
                PollWritable(fd, 20);
                continue;
            }

            if (error == Eio)
            {
                return;
            }

            throw new IOException("The PTY master write failed.");
        }
    }

    /// <summary>
    /// Returns the last native error number.
    /// </summary>
    /// <returns>The errno value.</returns>
    public static int LastError()
        => Marshal.GetLastPInvokeError();

    /// <summary>
    /// Reads up to <paramref name="length"/> bytes from a native descriptor.
    /// </summary>
    /// <param name="fd">The descriptor.</param>
    /// <param name="buffer">The destination.</param>
    /// <param name="length">The maximum number of bytes to read.</param>
    /// <returns>The native read result.</returns>
    internal static nint ReadFd(int fd, byte[] buffer, int length)
        => Read(fd, buffer, (nuint)length);

    /// <summary>
    /// Writes a buffer with a single native write.
    /// </summary>
    /// <param name="fd">The descriptor.</param>
    /// <param name="buffer">The source.</param>
    /// <returns>The native write result.</returns>
    internal static int WriteOnce(int fd, byte[] buffer)
        => (int)Write(fd, buffer, (nuint)buffer.Length);

    /// <summary>
    /// Resolves the slave path for an open PTY master.
    /// </summary>
    /// <param name="fd">The master descriptor.</param>
    /// <param name="path">The slave path when the lookup succeeds.</param>
    /// <returns><see langword="true"/> when a non-empty slave path was resolved.</returns>
    internal static bool TryGetPtsName(int fd, out string path)
    {
        path = string.Empty;
        byte[] buffer = new byte[128];
        if (PtsnameR(fd, buffer, (nuint)buffer.Length) != 0)
        {
            return false;
        }

        int length = Array.IndexOf(buffer, (byte)0);
        path = System.Text.Encoding.ASCII.GetString(buffer, 0, length < 0 ? buffer.Length : length);
        return !string.IsNullOrWhiteSpace(path);
    }

    /// <summary>
    /// Opens a POSIX pseudoterminal master.
    /// </summary>
    /// <param name="flags">The open flags passed to <c>posix_openpt</c>.</param>
    /// <returns>The master descriptor, or a negative value on failure.</returns>
    [DllImport("libc", EntryPoint = "posix_openpt", SetLastError = true)]
    internal static extern int PosixOpenpt(int flags);

    /// <summary>
    /// Grants access to the slave pseudoterminal.
    /// </summary>
    /// <param name="fd">The master descriptor.</param>
    /// <returns>Zero on success, or a nonzero value on failure.</returns>
    [DllImport("libc", EntryPoint = "grantpt", SetLastError = true)]
    internal static extern int Grantpt(int fd);

    /// <summary>
    /// Unlocks the slave pseudoterminal.
    /// </summary>
    /// <param name="fd">The master descriptor.</param>
    /// <returns>Zero on success, or a nonzero value on failure.</returns>
    [DllImport("libc", EntryPoint = "unlockpt", SetLastError = true)]
    internal static extern int Unlockpt(int fd);

    /// <summary>
    /// Opens a native path.
    /// </summary>
    /// <param name="pathname">The path to open.</param>
    /// <param name="flags">The open flags.</param>
    /// <returns>The descriptor, or a negative value on failure.</returns>
    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    internal static extern int Open(string pathname, int flags);

    private static int OpenFlags()
        => OperatingSystem.IsMacOS()
            ? MacORdwr | MacONoctty | MacONonblock | MacOCloexec
            : LinuxORdwr | LinuxONoctty | LinuxONonblock | LinuxOCloexec;

    private static bool TrySetRaw(int fd)
    {
        if (OperatingSystem.IsMacOS())
        {
            MacTermios mac = default;
            mac.Cc = new byte[20];
            if (TcgetattrMac(fd, ref mac) != 0)
            {
                return false;
            }

            CfmakerawMac(ref mac);
            return TcsetattrMac(fd, TcsaNow, ref mac) == 0;
        }

        LinuxTermios linux = default;
        linux.Cc = new byte[32];
        if (TcgetattrLinux(fd, ref linux) != 0)
        {
            return false;
        }

        CfmakerawLinux(ref linux);
        return TcsetattrLinux(fd, TcsaNow, ref linux) == 0;
    }

    private static int Ioctl(int fd, nuint request, ref int argp)
    {
        if (OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
        {
            return IoctlMacArm64(fd, request, 0, 0, 0, 0, 0, 0, ref argp);
        }

        return IoctlNative(fd, request, ref argp);
    }

    private static void PollWritable(int fd, int timeoutMs)
    {
        PollFd pollFd = new() { Fd = fd, Events = PollOut };
        _ = Poll(ref pollFd, 1, timeoutMs);
    }

    [DllImport("libc", EntryPoint = "ptsname_r", SetLastError = true)]
    private static extern int PtsnameR(int fd, byte[] buffer, nuint buflen);

    [DllImport("libc", EntryPoint = "close", SetLastError = true)]
    private static extern int Close(int fd);

    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    private static extern int IoctlNative(int fd, nuint request, ref int argp);

    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    private static extern int IoctlMacArm64(
        int fd,
        nuint request,
        nint unused2,
        nint unused3,
        nint unused4,
        nint unused5,
        nint unused6,
        nint unused7,
        ref int argp);

    [DllImport("libc", EntryPoint = "poll", SetLastError = true)]
    private static extern int Poll(ref PollFd fds, nuint nfds, int timeout);

    [DllImport("libc", EntryPoint = "read", SetLastError = true)]
    private static extern nint Read(int fd, byte[] buf, nuint count);

    [DllImport("libc", EntryPoint = "write", SetLastError = true)]
    private static extern nint Write(int fd, byte[] buf, nuint count);

    [DllImport("libc", EntryPoint = "tcgetattr", SetLastError = true)]
    private static extern int TcgetattrLinux(int fd, ref LinuxTermios termios);

    [DllImport("libc", EntryPoint = "tcsetattr", SetLastError = true)]
    private static extern int TcsetattrLinux(int fd, int optionalActions, ref LinuxTermios termios);

    [DllImport("libc", EntryPoint = "cfmakeraw", SetLastError = true)]
    private static extern void CfmakerawLinux(ref LinuxTermios termios);

    [DllImport("libc", EntryPoint = "tcgetattr", SetLastError = true)]
    private static extern int TcgetattrMac(int fd, ref MacTermios termios);

    [DllImport("libc", EntryPoint = "tcsetattr", SetLastError = true)]
    private static extern int TcsetattrMac(int fd, int optionalActions, ref MacTermios termios);

    [DllImport("libc", EntryPoint = "cfmakeraw", SetLastError = true)]
    private static extern void CfmakerawMac(ref MacTermios termios);

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd
    {
        public int Fd;
        public short Events;
        public short Revents;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LinuxTermios
    {
        public uint IFlag;
        public uint OFlag;
        public uint CFlag;
        public uint LFlag;
        public byte Line;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[] Cc;
        public uint ISpeed;
        public uint OSpeed;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MacTermios
    {
        public ulong IFlag;
        public ulong OFlag;
        public ulong CFlag;
        public ulong LFlag;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 20)]
        public byte[] Cc;
        public ulong ISpeed;
        public ulong OSpeed;
    }
}