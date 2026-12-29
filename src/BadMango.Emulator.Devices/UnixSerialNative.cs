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
    /// Finds a descriptor this process already holds for <paramref name="path"/>.
    /// </summary>
    /// <param name="path">The device path, which may be a symlink.</param>
    /// <returns>The descriptor, or <c>-1</c>.</returns>
    /// <remarks>
    /// <c>SerialPort</c> opens Unix devices exclusively, so a second open fails. Matching
    /// uses the device and inode, so a symlink such as <c>/dev/serial/by-id/...</c> still
    /// finds the descriptor. macOS <c>/dev/fd</c> entries are not path symlinks.
    /// </remarks>
    public static int TryFindOpenDescriptor(string path)
    {
        if (!TryGetIdentity(path, followSymlink: true, out ulong pathDev, out ulong pathIno))
        {
            return -1;
        }

        string directory = OperatingSystem.IsMacOS() ? "/dev/fd" : "/proc/self/fd";
        if (!Directory.Exists(directory))
        {
            return -1;
        }

        int fallback = -1;
        foreach (string entry in Directory.GetFiles(directory))
        {
            if (!int.TryParse(Path.GetFileName(entry), out int fd) || fd < 3)
            {
                continue;
            }

            if (!TryGetDescriptorIdentity(fd, out ulong fdDev, out ulong fdIno)
                || fdDev != pathDev
                || fdIno != pathIno)
            {
                continue;
            }

            if (TryReadModemBits(fd, out _))
            {
                return fd;
            }

            fallback = fd;
        }

        return fallback;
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
        => Read(fd, buffer, (nuint)buffer.Length);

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

    private static int OpenFlags()
        => OperatingSystem.IsMacOS()
            ? MacORdwr | MacONoctty | MacONonblock | MacOCloexec
            : LinuxORdwr | LinuxONoctty | LinuxONonblock | LinuxOCloexec;

    private static bool TryGetPtsName(int fd, out string path)
    {
        path = string.Empty;
        byte[] buffer = new byte[128];
        if (PtsnameR(fd, buffer, (nuint)buffer.Length) == 0)
        {
            int length = Array.IndexOf(buffer, (byte)0);
            path = System.Text.Encoding.ASCII.GetString(buffer, 0, length < 0 ? buffer.Length : length);
            return !string.IsNullOrWhiteSpace(path);
        }

        nint name = Ptsname(fd);
        string? fallback = name == 0 ? null : Marshal.PtrToStringAnsi(name);
        if (string.IsNullOrWhiteSpace(fallback))
        {
            return false;
        }

        path = fallback;
        return true;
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

    private static bool TryGetIdentity(string path, bool followSymlink, out ulong device, out ulong inode)
    {
        device = 0;
        inode = 0;
        byte[] buffer = new byte[256];
        int result = followSymlink ? Stat(path, buffer) : LStat(path, buffer);
        if (result != 0)
        {
            return false;
        }

        ReadIdentity(buffer, out device, out inode);
        return true;
    }

    private static bool TryGetDescriptorIdentity(int fd, out ulong device, out ulong inode)
    {
        device = 0;
        inode = 0;
        byte[] buffer = new byte[256];
        if (FStat(fd, buffer) != 0)
        {
            return false;
        }

        ReadIdentity(buffer, out device, out inode);
        return true;
    }

    private static void ReadIdentity(byte[] buffer, out ulong device, out ulong inode)
    {
        if (OperatingSystem.IsMacOS())
        {
            device = BitConverter.ToUInt32(buffer, 0);
            inode = BitConverter.ToUInt64(buffer, 8);
            return;
        }

        device = BitConverter.ToUInt64(buffer, 0);
        inode = BitConverter.ToUInt64(buffer, 8);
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
    private static extern int PtsnameR(int fd, byte[] buffer, nuint buflen);

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int Open(string pathname, int flags);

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

    [DllImport("libc", EntryPoint = "stat", SetLastError = true)]
    private static extern int Stat(string path, byte[] buffer);

    [DllImport("libc", EntryPoint = "lstat", SetLastError = true)]
    private static extern int LStat(string path, byte[] buffer);

    [DllImport("libc", EntryPoint = "fstat", SetLastError = true)]
    private static extern int FStat(int fd, byte[] buffer);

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