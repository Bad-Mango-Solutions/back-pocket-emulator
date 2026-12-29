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

    private const uint LinuxTiocmget = 0x5415;
    private const uint MacTiocmget = 0x4004746A;
    private const int LinuxORdwr = 2;
    private const int LinuxONoctty = 0x100;
    private const int LinuxONonblock = 0x800;
    private const int MacORdwr = 2;
    private const int MacONoctty = 0x20000;
    private const int MacONonblock = 0x0004;
    private const int FGetFd = 1;
    private const int FSetFd = 2;
    private const int FGetFl = 3;
    private const int FSetFl = 4;
    private const int FdCloexec = 1;
    private const int TcsaNow = 0;
    private const short PollIn = 0x0001;
    private const short PollHup = 0x0010;
    private const int LinuxEagain = 11;
    private const int MacEagain = 35;
    private const int Eintr = 4;
    private const int Eio = 5;

    /// <summary>
    /// Creates a PTY master, unlocks the slave, and returns the master descriptor plus the slave path.
    /// </summary>
    /// <param name="masterFd">The master descriptor.</param>
    /// <param name="slavePath">The slave path, such as <c>/dev/pts/5</c>.</param>
    /// <returns><see langword="true"/> when the pair was created.</returns>
    public static bool TryCreatePty(out int masterFd, out string slavePath)
    {
        masterFd = -1;
        slavePath = string.Empty;
        int flags = OpenFlags();
        int fd = PosixOpenpt(flags);
        if (fd < 0)
        {
            return false;
        }

        SetCloseOnExec(fd);
        if (Grantpt(fd) != 0 || Unlockpt(fd) != 0)
        {
            Close(fd);
            return false;
        }

        if (!TryGetPtsName(fd, out string path))
        {
            Close(fd);
            return false;
        }

        if (string.IsNullOrWhiteSpace(path))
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
        if (slave >= 0)
        {
            TrySetRaw(slave);
            Close(slave);
        }

        masterFd = fd;
        slavePath = path;
        return true;
    }

    /// <summary>
    /// Sets a descriptor non-blocking after a successful PTY create.
    /// </summary>
    /// <param name="fd">The descriptor.</param>
    public static void SetNonBlocking(int fd)
    {
        int flags = Fcntl(fd, FGetFl, 0);
        if (flags >= 0)
        {
            _ = Fcntl(fd, FSetFl, flags | NonblockFlag());
        }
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
        uint request = OperatingSystem.IsMacOS() ? MacTiocmget : LinuxTiocmget;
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
    /// Opens <paramref name="path"/> for modem ioctl without taking over the data path.
    /// </summary>
    /// <param name="path">The device path.</param>
    /// <returns>The descriptor, or <c>-1</c>.</returns>
    public static int TryOpenForIoctl(string path)
    {
        int fd = Open(path, OpenFlags() | NonblockFlag());
        if (fd >= 0)
        {
            SetCloseOnExec(fd);
        }

        return fd;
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
    /// Waits until <paramref name="fd"/> is readable or the timeout elapses.
    /// </summary>
    /// <param name="fd">The descriptor.</param>
    /// <param name="timeoutMs">The wait in milliseconds.</param>
    /// <returns><see langword="true"/> when the descriptor is readable.</returns>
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
    public static int ReadFd(int fd, byte[] buffer)
        => Read(fd, buffer, buffer.Length);

    /// <summary>
    /// Writes bytes to a native descriptor.
    /// </summary>
    /// <param name="fd">The descriptor.</param>
    /// <param name="buffer">The source.</param>
    /// <param name="isOpen">Returns whether the descriptor is still owned by an open connection.</param>
    public static void WriteFd(int fd, ReadOnlySpan<byte> buffer, Func<bool> isOpen)
    {
        byte[] copy = buffer.ToArray();
        int offset = 0;
        int eagain = OperatingSystem.IsMacOS() ? MacEagain : LinuxEagain;
        while (offset < copy.Length)
        {
            if (!isOpen())
            {
                return;
            }

            byte[] slice = copy.AsSpan(offset).ToArray();
            int written = Write(fd, slice, slice.Length);
            if (written > 0)
            {
                offset += written;
                continue;
            }

            int error = LastError();
            if (error is Eintr || error == eagain)
            {
                Thread.Sleep(5);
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

    private static int OpenFlags()
        => OperatingSystem.IsMacOS()
            ? MacORdwr | MacONoctty
            : LinuxORdwr | LinuxONoctty;

    private static int NonblockFlag()
        => OperatingSystem.IsMacOS() ? MacONonblock : LinuxONonblock;

    private static void SetCloseOnExec(int fd)
    {
        int flags = Fcntl(fd, FGetFd, 0);
        if (flags >= 0)
        {
            _ = Fcntl(fd, FSetFd, flags | FdCloexec);
        }
    }

    private static bool TryGetPtsName(int fd, out string path)
    {
        path = string.Empty;
        byte[] buffer = new byte[128];
        if (PtsnameR(fd, buffer, buffer.Length) != 0)
        {
            nint name = Ptsname(fd);
            string? fallback = name == 0 ? null : Marshal.PtrToStringAnsi(name);
            if (string.IsNullOrWhiteSpace(fallback))
            {
                return false;
            }

            path = fallback;
            return true;
        }

        int length = Array.IndexOf(buffer, (byte)0);
        path = System.Text.Encoding.ASCII.GetString(buffer, 0, length < 0 ? buffer.Length : length);
        return !string.IsNullOrWhiteSpace(path);
    }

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

    [DllImport("libc", EntryPoint = "posix_openpt", SetLastError = true)]
    private static extern int PosixOpenpt(int flags);

    [DllImport("libc", EntryPoint = "grantpt", SetLastError = true)]
    private static extern int Grantpt(int fd);

    [DllImport("libc", EntryPoint = "unlockpt", SetLastError = true)]
    private static extern int Unlockpt(int fd);

    [DllImport("libc", EntryPoint = "ptsname", SetLastError = true)]
    private static extern nint Ptsname(int fd);

    [DllImport("libc", EntryPoint = "ptsname_r", SetLastError = true)]
    private static extern int PtsnameR(int fd, byte[] buffer, int buflen);

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int Open(string pathname, int flags);

    [DllImport("libc", EntryPoint = "close", SetLastError = true)]
    private static extern int Close(int fd);

    [DllImport("libc", EntryPoint = "fcntl", SetLastError = true)]
    private static extern int Fcntl(int fd, int cmd, int arg);

    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    private static extern int Ioctl(int fd, uint request, ref int argp);

    [DllImport("libc", EntryPoint = "poll", SetLastError = true)]
    private static extern int Poll(ref PollFd fds, uint nfds, int timeout);

    [DllImport("libc", EntryPoint = "read", SetLastError = true)]
    private static extern int Read(int fd, byte[] buf, int count);

    [DllImport("libc", EntryPoint = "write", SetLastError = true)]
    private static extern int Write(int fd, byte[] buf, int count);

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