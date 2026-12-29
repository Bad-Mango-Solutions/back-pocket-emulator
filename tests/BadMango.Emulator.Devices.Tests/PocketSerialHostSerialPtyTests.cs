// <copyright file="PocketSerialHostSerialPtyTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Runtime.InteropServices;

using BadMango.Emulator.Core.Configuration;

/// <summary>
/// Explicit Linux PTY coverage for the <c>host-serial</c> transport.
/// </summary>
[TestFixture]
[Explicit("Requires a usable POSIX PTY.")]
public sealed class PocketSerialHostSerialPtyTests
{
    private PocketSerialLiveCard? live;

    /// <summary>
    /// Verifies a guest exchanges bytes through a PTY created with <c>auto</c>.
    /// </summary>
    [Test]
    public void AutoPty_BidirectionalExchange_PassesBytes()
    {
        AssumePtyAvailable();
        using PocketSerialLiveCard session = StartLive(HostConfig("auto"));
        PocketSerialCard card = session.Card;
        var transport = (HostSerialSerialTransport)card.Transport;
        if (!transport.HostConnected || string.IsNullOrWhiteSpace(transport.HostPath))
        {
            Assert.Inconclusive("The host did not create a PTY.");
        }

        EnablePort(card);
        int slave = OpenSlave(transport.HostPath!);
        try
        {
            WriteSlave(slave, [0x41, 0x0D, 0x00]);
            Assert.That(ReadGuestBytes(card, 3), Is.EqualTo(new byte[] { 0x41, 0x0D, 0x00 }));

            WriteGuestByte(card, 0x42);
            Assert.That(ReadSlave(slave, 1), Is.EqualTo(new byte[] { 0x42 }));
        }
        finally
        {
            Close(slave);
        }
    }

    /// <summary>
    /// Verifies a guest exchanges bytes through an existing PTY slave path.
    /// </summary>
    [Test]
    public void ExistingPtyPath_BidirectionalExchange_PassesBytes()
    {
        AssumePtyAvailable();
        if (!TryCreatePair(out int master, out string slavePath))
        {
            Assert.Inconclusive("The host could not create a PTY pair.");
        }

        try
        {
            using PocketSerialLiveCard session = StartLive(HostConfig(slavePath));
            PocketSerialCard card = session.Card;
            var transport = (HostSerialSerialTransport)card.Transport;
            if (!transport.HostConnected)
            {
                Assert.Inconclusive($"The host could not open existing PTY path '{slavePath}'.");
            }

            EnablePort(card);
            WriteFd(master, [0x51]);
            Assert.That(ReadGuestBytes(card, 1), Is.EqualTo(new byte[] { 0x51 }));
            WriteGuestByte(card, 0x52);
            Assert.That(ReadFd(master, 1), Is.EqualTo(new byte[] { 0x52 }));
        }
        finally
        {
            Close(master);
        }
    }

    /// <summary>
    /// Verifies a symlinked existing path still resolves the descriptor SerialPort opened.
    /// </summary>
    [Test]
    public void ExistingSymlinkPath_FindsOpenedDescriptor()
    {
        AssumePtyAvailable();
        if (!TryCreatePair(out int master, out string slavePath))
        {
            Assert.Inconclusive("The host could not create a PTY pair.");
        }

        string link = Path.Combine(Path.GetTempPath(), "pocketserial-pty-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.CreateSymbolicLink(link, slavePath);
            using var connection = new SerialPortHostSerialConnection(link);
            Assert.That(UnixSerialNative.TryFindOpenDescriptor(link), Is.GreaterThanOrEqualTo(0));
            if (connection.TryReadLines(out HostSerialModemLines lines) && !lines.RingAvailable)
            {
                Assert.That(lines.Ri, Is.False);
            }
        }
        finally
        {
            if (File.Exists(link) || Directory.Exists(link))
            {
                File.Delete(link);
            }

            Close(master);
        }
    }

    /// <summary>
    /// Verifies a blocked PTY write returns when shutdown is requested.
    /// </summary>
    [Test]
    public void CreatedPty_RequestStop_UnblocksFullWrite()
    {
        AssumePtyAvailable();
        using var connection = new PtyHostSerialConnection();
        byte[] payload = new byte[64 * 1024];
        using var started = new ManualResetEventSlim(false);
        Exception? writeError = null;
        var writer = new Thread(() =>
        {
            try
            {
                started.Set();
                connection.Write(payload);
            }
            catch (Exception ex)
            {
                writeError = ex;
            }
        })
        {
            IsBackground = true,
        };
        writer.Start();
        Assert.That(started.Wait(TimeSpan.FromSeconds(2)), Is.True);
        Thread.Sleep(50);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        connection.RequestStop();
        Assert.That(writer.Join(TimeSpan.FromSeconds(1)), Is.True);
        Assert.That(clock.Elapsed, Is.LessThan(TimeSpan.FromSeconds(1)));
        Assert.That(writeError, Is.Null);
    }

    /// <summary>
    /// Verifies a created PTY stays alive when the slave closes and reopens.
    /// </summary>
    [Test]
    public void AutoPty_SlaveCloseAndReopen_KeepsPairAlive()
    {
        AssumePtyAvailable();
        using PocketSerialLiveCard session = StartLive(HostConfig("auto"));
        PocketSerialCard card = session.Card;
        var transport = (HostSerialSerialTransport)card.Transport;
        if (!transport.HostConnected || string.IsNullOrWhiteSpace(transport.HostPath))
        {
            Assert.Inconclusive("The host did not create a PTY.");
        }

        EnablePort(card);
        int first = OpenSlave(transport.HostPath!);
        WriteSlave(first, [0x61]);
        Assert.That(ReadGuestBytes(card, 1), Is.EqualTo(new byte[] { 0x61 }));
        Close(first);

        int second = OpenSlave(transport.HostPath!);
        try
        {
            WriteSlave(second, [0x62]);
            Assert.That(ReadGuestBytes(card, 1), Is.EqualTo(new byte[] { 0x62 }));
            Assert.That(transport.HostConnected, Is.True);
        }
        finally
        {
            Close(second);
        }
    }

    [DllImport("libc", EntryPoint = "posix_openpt", SetLastError = true)]
    private static extern int PosixOpenpt(int flags);

    [DllImport("libc", EntryPoint = "grantpt", SetLastError = true)]
    private static extern int Grantpt(int fd);

    [DllImport("libc", EntryPoint = "unlockpt", SetLastError = true)]
    private static extern int Unlockpt(int fd);

    [DllImport("libc", EntryPoint = "ptsname", SetLastError = true)]
    private static extern nint Ptsname(int fd);

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int Open(string pathname, int flags);

    [DllImport("libc", EntryPoint = "close", SetLastError = true)]
    private static extern int CloseFd(int fd);

    [DllImport("libc", EntryPoint = "read", SetLastError = true)]
    private static extern int Read(int fd, byte[] buf, int count);

    [DllImport("libc", EntryPoint = "write", SetLastError = true)]
    private static extern int Write(int fd, byte[] buf, int count);

    private void AssumePtyAvailable()
    {
        Assume.That(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS(), Is.True, "POSIX PTY platforms only.");
        Assume.That(File.Exists("/dev/ptmx") || Directory.Exists("/dev/pts"), Is.True, "No PTY device node is present.");
    }

    private PocketSerialConfig HostConfig(string path)
        => new()
        {
            Transport = new PocketSerialConfig.PocketSerialTransportConfig
            {
                Kind = "host-serial",
                Path = path,
            },
        };

    private void EnablePort(PocketSerialCard card)
    {
        card.Acia.WriteControl(0x1E, sideEffectFree: false);
        card.Acia.WriteCommand(0x0B, sideEffectFree: false);
    }

    private byte[] ReadGuestBytes(PocketSerialCard card, int count)
    {
        byte[] buffer = new byte[count];
        for (int i = 0; i < count; i++)
        {
            WaitUntil(() => (card.Acia.PeekStatus() & Acia6551.StatusRdrf) != 0);
            buffer[i] = card.Acia.ReadData(sideEffectFree: false);
            card.Acia.WriteCommand(0x0B, sideEffectFree: false);
        }

        return buffer;
    }

    private void WriteGuestByte(PocketSerialCard card, byte value)
    {
        WaitUntil(() => (card.Acia.PeekStatus() & Acia6551.StatusTdre) != 0);
        card.Acia.WriteData(value, sideEffectFree: false);
        live?.Context.Pump();
        live?.Context.AdvanceTransmit(card);
        live?.Context.Pump();
        WaitUntil(() => (card.Acia.PeekStatus() & Acia6551.StatusTdre) != 0);
    }

    private PocketSerialLiveCard StartLive(PocketSerialConfig config)
    {
        live = PocketSerialLiveCard.Start(config);
        return live;
    }

    private void WaitUntil(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            live?.Context.PumpLive(live.Card);
            if (condition())
            {
                return;
            }

            Thread.Sleep(10);
        }

        Assert.Fail("Timed out waiting for the PTY condition.");
    }

    private bool TryCreatePair(out int master, out string slavePath)
    {
        master = PosixOpenpt(2 | 0x100);
        slavePath = string.Empty;
        if (master < 0 || Grantpt(master) != 0 || Unlockpt(master) != 0)
        {
            return false;
        }

        nint name = Ptsname(master);
        string? path = name == 0 ? null : Marshal.PtrToStringAnsi(name);
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        slavePath = path;
        return true;
    }

    private int OpenSlave(string path)
    {
        int fd = Open(path, 2 | 0x100);
        if (fd < 0)
        {
            Assert.Inconclusive($"Could not open PTY slave '{path}'.");
        }

        return fd;
    }

    private void WriteSlave(int fd, byte[] bytes) => WriteFd(fd, bytes);

    private byte[] ReadSlave(int fd, int count) => ReadFd(fd, count);

    private void WriteFd(int fd, byte[] bytes)
    {
        int written = Write(fd, bytes, bytes.Length);
        Assert.That(written, Is.EqualTo(bytes.Length));
    }

    private byte[] ReadFd(int fd, int count)
    {
        byte[] buffer = new byte[count];
        DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        int offset = 0;
        while (offset < count && DateTime.UtcNow < deadline)
        {
            int read = Read(fd, buffer, count - offset);
            if (read > 0)
            {
                offset += read;
                continue;
            }

            Thread.Sleep(10);
        }

        Assert.That(offset, Is.EqualTo(count));
        return buffer;
    }

    private void Close(int fd) => CloseFd(fd);
}