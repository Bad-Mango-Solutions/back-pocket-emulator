// <copyright file="PocketSerialHostSerialTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Interfaces.Signaling;
using BadMango.Emulator.Core.Signaling;
using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Synthetic tests for the PocketSerial <c>host-serial</c> transport.
/// </summary>
[TestFixture]
public sealed class PocketSerialHostSerialTests
{
    /// <summary>
    /// Verifies the built-in factory creates a <c>host-serial</c> transport.
    /// </summary>
    [Test]
    public void Factory_CreatesHostSerialTransport()
    {
        PocketSerialConfig config = HostConfig("/tmp/pocketserial-missing");
        using ISerialTransport transport = SerialTransportFactory.BuiltIn.Create(config);
        Assert.Multiple(() =>
        {
            Assert.That(SerialTransportFactory.BuiltIn.CanCreate("host-serial"), Is.True);
            Assert.That(transport.Kind, Is.EqualTo("host-serial"));
            Assert.That(transport, Is.InstanceOf<HostSerialSerialTransport>());
        });
    }

    /// <summary>
    /// Verifies a missing path leaves the card disconnected without throwing.
    /// </summary>
    [Test]
    public void MissingPath_LeavesCardDisconnectedWithoutThrowing()
    {
        using var card = new PocketSerialCard(HostConfig("/tmp/pocketserial-does-not-exist-1091"));
        Assert.Multiple(() =>
        {
            Assert.That(card.Transport.Kind, Is.EqualTo("host-serial"));
            Assert.That(((HostSerialSerialTransport)card.Transport).HostConnected, Is.False);
        });
    }

    /// <summary>
    /// Verifies capability query reports both modes on Linux and macOS and only existing paths on Windows.
    /// </summary>
    [Test]
    public void CapabilityQuery_ReportsPlatformModes()
    {
        HostSerialCapabilities linux = HostSerialSupport.Query(linux: true, macOS: false, windows: false);
        HostSerialCapabilities mac = HostSerialSupport.Query(linux: false, macOS: true, windows: false);
        HostSerialCapabilities windows = HostSerialSupport.Query(linux: false, macOS: false, windows: true);
        Assert.Multiple(() =>
        {
            Assert.That(linux.SupportsExistingPath, Is.True);
            Assert.That(linux.SupportsCreatedPty, Is.True);
            Assert.That(mac.SupportsExistingPath, Is.True);
            Assert.That(mac.SupportsCreatedPty, Is.True);
            Assert.That(windows.SupportsExistingPath, Is.True);
            Assert.That(windows.SupportsCreatedPty, Is.False);
        });
    }

    /// <summary>
    /// Verifies Windows <c>auto</c> stays disconnected.
    /// </summary>
    [Test]
    public void AutoPath_OnWindowsCapabilities_LeavesCardDisconnected()
    {
        var backend = new FakeHostSerialBackend(
            new HostSerialCapabilities(SupportsExistingPath: true, SupportsCreatedPty: false),
            "Windows");
        using PocketSerialCard card = StartCard(HostConfig("auto"), backend);
        Assert.That(((HostSerialSerialTransport)card.Transport).HostConnected, Is.False);
        Assert.That(backend.Connections, Is.Empty);
    }

    /// <summary>
    /// Verifies bytes pass unchanged in both directions, including CR/NUL pairs.
    /// </summary>
    [Test]
    public void ExistingPath_BidirectionalBytes_PassUnchanged()
    {
        var backend = new FakeHostSerialBackend();
        FakeHostSerialConnection port = backend.AddExisting("/dev/fake0", reportsModemLines: true);
        using PocketSerialCard card = StartCard(HostConfig("/dev/fake0"), backend);
        EnablePort(card);

        port.EnqueueInbound(0x41, 0x0D, 0x00, 0xFF);
        Assert.That(ReadGuestBytes(card, 4), Is.EqualTo(new byte[] { 0x41, 0x0D, 0x00, 0xFF }));

        WriteGuestByte(card, 0x42);
        WaitUntil(() => port.DrainOutbound() is { Length: > 0 } sent && sent[0] == 0x42);
    }

    /// <summary>
    /// Verifies <c>auto</c> creates a PTY and reports the slave path.
    /// </summary>
    [Test]
    public void AutoPath_CreatesPtyAndReportsSlavePath()
    {
        var backend = new FakeHostSerialBackend();
        using PocketSerialCard card = StartCard(HostConfig("auto"), backend);
        var transport = (HostSerialSerialTransport)card.Transport;
        Assert.Multiple(() =>
        {
            Assert.That(transport.HostConnected, Is.True);
            Assert.That(transport.HostPath, Does.StartWith("/dev/pts/fake-"));
            Assert.That(backend.Connections, Has.Count.EqualTo(1));
            Assert.That(backend.Connections[0].CreatedPty, Is.True);
        });
    }

    /// <summary>
    /// Verifies guest baud and framing follow ACIA changes, and <c>hostBaud</c> pins baud.
    /// </summary>
    [Test]
    public void Framing_FollowsGuest_HostBaudPinsRate()
    {
        var backend = new FakeHostSerialBackend();
        FakeHostSerialConnection port = backend.AddExisting("/dev/fake1", reportsModemLines: true);
        PocketSerialConfig config = HostConfig("/dev/fake1");
        using PocketSerialCard card = StartCard(config, backend);
        EnablePort(card);
        Assert.That(port.AppliedFraming, Is.Not.Null);
        Assert.That(port.AppliedFraming!.Value.BaudRate, Is.EqualTo(9600));

        card.Acia.WriteControl(0x1F, sideEffectFree: false);
        Assert.That(port.AppliedFraming!.Value.BaudRate, Is.EqualTo(19200));

        card.Dispose();

        var pinnedBackend = new FakeHostSerialBackend();
        FakeHostSerialConnection pinned = pinnedBackend.AddExisting("/dev/fake2", reportsModemLines: true);
        PocketSerialConfig pinnedConfig = HostConfig("/dev/fake2");
        pinnedConfig.Transport.HostBaud = 4800;
        using PocketSerialCard pinnedCard = StartCard(pinnedConfig, pinnedBackend);
        EnablePort(pinnedCard);
        pinnedCard.Acia.WriteControl(0x1F, sideEffectFree: false);
        Assert.That(pinned.AppliedFraming!.Value.BaudRate, Is.EqualTo(4800));
        Assert.That(pinned.AppliedFraming!.Value.DataBits, Is.EqualTo(8));
    }

    /// <summary>
    /// Verifies a rejected framing keeps the last accepted settings.
    /// </summary>
    [Test]
    public void Framing_RejectedSetting_KeepsLastAccepted()
    {
        var backend = new FakeHostSerialBackend();
        FakeHostSerialConnection port = backend.AddExisting("/dev/fake3", reportsModemLines: true);
        using PocketSerialCard card = StartCard(HostConfig("/dev/fake3"), backend);
        EnablePort(card);
        HostSerialFraming accepted = port.AppliedFraming!.Value;
        port.RejectNextFraming = true;
        card.Acia.WriteControl(0x1F, sideEffectFree: false);
        Assert.That(port.AppliedFraming, Is.EqualTo(accepted));
        Assert.That(port.RejectedFraming, Has.Count.EqualTo(1));
    }

    /// <summary>
    /// Verifies reported modem lines map 1:1 and survive reset and release-lines.
    /// </summary>
    [Test]
    public void HardwareLines_MapAndSurviveResetAndRelease()
    {
        var backend = new FakeHostSerialBackend();
        FakeHostSerialConnection port = backend.AddExisting("/dev/fake4", reportsModemLines: true);
        port.SetLines(dsr: true, dcd: false, cts: true, ri: true);
        using PocketSerialCard card = StartCard(HostConfig("/dev/fake4"), backend);
        WaitUntil(() => !card.ModemDcdAsserted && card.RiAsserted);
        Assert.Multiple(() =>
        {
            Assert.That(card.ModemDsrAsserted, Is.True);
            Assert.That(card.ModemCtsAsserted, Is.True);
            Assert.That(card.ModemDcdAsserted, Is.False);
            Assert.That(card.RiAsserted, Is.True);
        });

        card.OverrideModemLine(PocketSerialModemLine.Dcd, asserted: true);
        Assert.That(card.ModemDcdAsserted, Is.True);
        card.ReleaseLineOverrides();
        Assert.That(card.ModemDcdAsserted, Is.False);

        card.OnResetAsserted(new BadMango.Emulator.Core.Cycle(0));
        Assert.That(card.ModemDcdAsserted, Is.False);
        Assert.That(card.RiAsserted, Is.True);
    }

    /// <summary>
    /// Verifies RI stays deasserted when the host cannot read it, without dropping other lines.
    /// </summary>
    [Test]
    public void HardwareLines_UnreadRing_StaysDeasserted()
    {
        var backend = new FakeHostSerialBackend();
        FakeHostSerialConnection port = backend.AddExisting("/dev/fake5", reportsModemLines: true);
        port.RingAvailable = false;
        port.SetLines(dsr: true, dcd: true, cts: false, ri: true);
        using PocketSerialCard card = StartCard(HostConfig("/dev/fake5"), backend);
        WaitUntil(() => !card.ModemCtsAsserted);
        Assert.Multiple(() =>
        {
            Assert.That(card.ModemDsrAsserted, Is.True);
            Assert.That(card.ModemDcdAsserted, Is.True);
            Assert.That(card.ModemCtsAsserted, Is.False);
            Assert.That(card.RiAsserted, Is.False);
        });
    }

    /// <summary>
    /// Verifies guest DTR and RTS drive the host and DTR drop does not close the port.
    /// </summary>
    [Test]
    public void GuestDtrRts_DriveHost_DtrDropKeepsPortOpen()
    {
        var backend = new FakeHostSerialBackend();
        FakeHostSerialConnection port = backend.AddExisting("/dev/fake6", reportsModemLines: true);
        using PocketSerialCard card = StartCard(HostConfig("/dev/fake6"), backend);
        EnablePort(card);
        Assert.That(port.Dtr, Is.True);
        Assert.That(port.Rts, Is.True);

        card.Acia.WriteCommand(0x00, sideEffectFree: false);
        Assert.That(port.Dtr, Is.False);
        Assert.That(((HostSerialSerialTransport)card.Transport).HostConnected, Is.True);
    }

    /// <summary>
    /// Verifies fallback <c>follow-session</c> uses port-open as the session.
    /// </summary>
    [Test]
    public void FallbackLines_FollowSessionUsesPortOpen()
    {
        var backend = new FakeHostSerialBackend();
        backend.AddExisting("/dev/pts/existing", reportsModemLines: false);
        using PocketSerialCard card = StartCard(HostConfig("/dev/pts/existing"), backend);
        WaitUntil(() => card.ModemDcdAsserted);
        Assert.Multiple(() =>
        {
            Assert.That(card.ResolvedLinePolicy, Is.EqualTo("follow-session"));
            Assert.That(card.ModemDsrAsserted, Is.True);
            Assert.That(card.ModemCtsAsserted, Is.True);
        });
    }

    /// <summary>
    /// Verifies fallback honor-RTS pauses host reads while guest RTS is down.
    /// </summary>
    [Test]
    public void Fallback_HonorRts_PausesReadsWhenRtsDown()
    {
        var backend = new FakeHostSerialBackend();
        FakeHostSerialConnection port = backend.AddExisting("/dev/pts/rts", reportsModemLines: false);
        using PocketSerialCard card = StartCard(HostConfig("/dev/pts/rts"), backend);
        WaitUntil(() => card.ModemDcdAsserted);
        card.Acia.WriteControl(0x1E, sideEffectFree: false);
        card.Acia.WriteCommand(0x01, sideEffectFree: false);
        port.EnqueueInbound(0x55);
        Thread.Sleep(150);
        Assert.That(card.Acia.PeekStatus() & Acia6551.StatusRdrf, Is.EqualTo(0));

        card.Acia.WriteCommand(0x0B, sideEffectFree: false);
        Assert.That(ReadGuestBytes(card, 1), Is.EqualTo(new byte[] { 0x55 }));
    }

    /// <summary>
    /// Verifies a lost device leaves the card disconnected.
    /// </summary>
    [Test]
    public void LostDevice_LeavesCardDisconnected()
    {
        var backend = new FakeHostSerialBackend();
        FakeHostSerialConnection port = backend.AddExisting("/dev/fake7", reportsModemLines: true);
        using PocketSerialCard card = StartCard(HostConfig("/dev/fake7"), backend);
        WaitUntil(() => ((HostSerialSerialTransport)card.Transport).HostConnected);
        port.Remove();
        WaitUntil(() => !((HostSerialSerialTransport)card.Transport).HostConnected);
    }

    /// <summary>
    /// Verifies two cards bridge independently.
    /// </summary>
    [Test]
    public void TwoCards_BridgeIndependently()
    {
        var firstBackend = new FakeHostSerialBackend();
        var secondBackend = new FakeHostSerialBackend();
        FakeHostSerialConnection firstPort = firstBackend.AddExisting("/dev/fake-a", reportsModemLines: true);
        FakeHostSerialConnection secondPort = secondBackend.AddExisting("/dev/fake-b", reportsModemLines: true);
        using PocketSerialCard first = StartCard(HostConfig("/dev/fake-a"), firstBackend);
        using PocketSerialCard second = StartCard(HostConfig("/dev/fake-b"), secondBackend);
        EnablePort(first);
        EnablePort(second);

        firstPort.EnqueueInbound(0x11);
        secondPort.EnqueueInbound(0x22);
        Assert.That(ReadGuestBytes(first, 1), Is.EqualTo(new byte[] { 0x11 }));
        Assert.That(ReadGuestBytes(second, 1), Is.EqualTo(new byte[] { 0x22 }));
    }

    /// <summary>
    /// Verifies a full receive FIFO keeps unread host bytes until the guest drains them.
    /// </summary>
    [Test]
    public void ReceiveFifo_WhenFull_PreservesUnreadHostBytes()
    {
        var backend = new FakeHostSerialBackend();
        FakeHostSerialConnection port = backend.AddExisting("/dev/fake-fifo", reportsModemLines: true);
        PocketSerialConfig config = HostConfig("/dev/fake-fifo");
        config.ReceiveBufferBytes = 4;
        using PocketSerialCard card = StartCard(config, backend);
        EnablePort(card);
        port.EnqueueInbound(0x01, 0x02, 0x03, 0x04, 0x05, 0x06);
        Assert.That(ReadGuestBytes(card, 6), Is.EqualTo(new byte[] { 0x01, 0x02, 0x03, 0x04, 0x05, 0x06 }));
    }

    /// <summary>
    /// Verifies fallback host-serial restores session lines after reset.
    /// </summary>
    [Test]
    public void FallbackReset_KeepsPortOpenSessionLines()
    {
        var backend = new FakeHostSerialBackend();
        backend.AddExisting("/dev/pts/reset", reportsModemLines: false);
        using PocketSerialCard card = StartCard(HostConfig("/dev/pts/reset"), backend);
        WaitUntil(() => card.ModemDcdAsserted);
        card.OnResetAsserted(new BadMango.Emulator.Core.Cycle(0));
        Assert.That(card.ModemDcdAsserted, Is.True);
        Assert.That(card.ModemDsrAsserted, Is.True);
    }

    /// <summary>
    /// Verifies an unrelated line override does not drop hardware DCD or FIFO bytes.
    /// </summary>
    [Test]
    public void HardwareOverride_UnrelatedLine_KeepsCarrierAndFifo()
    {
        var backend = new FakeHostSerialBackend();
        FakeHostSerialConnection port = backend.AddExisting("/dev/fake-fifo-dcd", reportsModemLines: true);
        using PocketSerialCard card = StartCard(HostConfig("/dev/fake-fifo-dcd"), backend);
        EnablePort(card);
        port.EnqueueInbound(0x77);
        WaitUntil(() => card.ReceiveFifoCount == 1 || (card.Acia.PeekStatus() & Acia6551.StatusRdrf) != 0);
        card.OverrideModemLine(PocketSerialModemLine.Cts, asserted: false);
        card.ReleaseLineOverrides();
        Assert.That(card.ModemDcdAsserted, Is.True);
        Assert.That(ReadGuestBytes(card, 1), Is.EqualTo(new byte[] { 0x77 }));
    }

    /// <summary>
    /// Verifies a hardware DCD pulse drops carrier even when the idle policy has DCD down.
    /// </summary>
    [Test]
    public void HardwarePulse_DropsFromHardwareState()
    {
        var backend = new FakeHostSerialBackend();
        FakeHostSerialConnection port = backend.AddExisting("/dev/fake-pulse", reportsModemLines: true);
        port.SetLines(dsr: true, dcd: true, cts: true);
        using PocketSerialCard card = StartCard(HostConfig("/dev/fake-pulse"), backend);
        WaitUntil(() => card.ModemDcdAsserted);
        var scheduler = new PulseScheduler();
        card.Initialize(new PulseContext(scheduler));
        card.PulseModemLine(PocketSerialModemLine.Dcd, 20);
        Assert.That(card.ModemDcdAsserted, Is.False);
    }

    /// <summary>
    /// Verifies a hardware-line pulse inverts the effective state, including a set-line override.
    /// </summary>
    [Test]
    public void HardwarePulse_InvertsOverrideState()
    {
        var backend = new FakeHostSerialBackend();
        FakeHostSerialConnection port = backend.AddExisting("/dev/fake-pulse-override", reportsModemLines: true);
        port.SetLines(dsr: true, dcd: true, cts: true);
        using PocketSerialCard card = StartCard(HostConfig("/dev/fake-pulse-override"), backend);
        WaitUntil(() => card.ModemDcdAsserted);
        var scheduler = new PulseScheduler();
        card.Initialize(new PulseContext(scheduler));
        card.OverrideModemLine(PocketSerialModemLine.Dcd, asserted: false);
        Assert.That(card.ModemDcdAsserted, Is.False);
        card.PulseModemLine(PocketSerialModemLine.Dcd, 20);
        Assert.That(card.ModemDcdAsserted, Is.True);
    }

    /// <summary>
    /// Verifies a second pulse restores the in-progress pulse before choosing its direction.
    /// </summary>
    [Test]
    public void HardwarePulse_SecondPulse_RestoresBeforeInverting()
    {
        var backend = new FakeHostSerialBackend();
        FakeHostSerialConnection port = backend.AddExisting("/dev/fake-pulse-twice", reportsModemLines: true);
        port.SetLines(dsr: true, dcd: true, cts: true);
        using PocketSerialCard card = StartCard(HostConfig("/dev/fake-pulse-twice"), backend);
        WaitUntil(() => card.ModemDcdAsserted);
        var scheduler = new PulseScheduler();
        card.Initialize(new PulseContext(scheduler));
        card.PulseModemLine(PocketSerialModemLine.Dcd, 20);
        Assert.That(card.ModemDcdAsserted, Is.False);
        card.PulseModemLine(PocketSerialModemLine.Dcd, 20);
        Assert.That(card.ModemDcdAsserted, Is.False);
    }

    /// <summary>
    /// Verifies unchanged guest framing is not reapplied to the host port.
    /// </summary>
    [Test]
    public void Framing_UnchangedGuestSettings_AreNotReapplied()
    {
        var backend = new FakeHostSerialBackend();
        FakeHostSerialConnection port = backend.AddExisting("/dev/fake-reframe", reportsModemLines: true);
        using PocketSerialCard card = StartCard(HostConfig("/dev/fake-reframe"), backend);
        EnablePort(card);
        int applied = port.FramingApplyCount;
        card.Acia.WriteCommand(0x0B, sideEffectFree: false);
        card.Acia.WriteControl(0x1E, sideEffectFree: false);
        Assert.That(port.FramingApplyCount, Is.EqualTo(applied));
    }

    /// <summary>
    /// Verifies dispose releases the connection and is idempotent.
    /// </summary>
    [Test]
    public void Dispose_ReleasesConnectionAndIsIdempotent()
    {
        var backend = new FakeHostSerialBackend();
        FakeHostSerialConnection port = backend.AddExisting("/dev/fake8", reportsModemLines: true);
        PocketSerialCard card = StartCard(HostConfig("/dev/fake8"), backend);
        Assert.That(port.IsOpen, Is.True);
        card.Dispose();
        card.Dispose();
        Assert.That(port.IsOpen, Is.False);
    }

    /// <summary>
    /// Verifies receive parity and framing flags reach the guest.
    /// </summary>
    [Test]
    public void ReceiveErrors_PostParityAndFraming()
    {
        var backend = new FakeHostSerialBackend();
        FakeHostSerialConnection port = backend.AddExisting("/dev/fake9", reportsModemLines: true);
        using PocketSerialCard card = StartCard(HostConfig("/dev/fake9"), backend);
        EnablePort(card);
        port.SetReceiveError(new HostSerialReceiveError(true, true, false));
        port.EnqueueInbound(0x33);
        WaitUntil(() => (card.Acia.PeekStatus() & Acia6551.StatusRdrf) != 0);
        byte status = card.Acia.PeekStatus();
        Assert.Multiple(() =>
        {
            Assert.That(status & Acia6551.StatusPe, Is.EqualTo(Acia6551.StatusPe));
            Assert.That(status & Acia6551.StatusFe, Is.EqualTo(Acia6551.StatusFe));
        });
    }

    /// <summary>
    /// Verifies a full transmit queue returns false from <c>TryEnqueueTransmit</c>.
    /// </summary>
    [Test]
    public void TransmitQueue_WhenFull_ReturnsFalse()
    {
        var backend = new FakeHostSerialBackend();
        FakeHostSerialConnection port = backend.AddExisting("/dev/fake-full", reportsModemLines: true);
        port.BlockWrites = true;
        using var transport = new HostSerialSerialTransport(HostConfig("/dev/fake-full"), logger: null, backend);
        transport.Start(new AcceptingHost());
        bool accepted = true;
        for (int i = 0; i < 5000 && accepted; i++)
        {
            accepted = transport.TryEnqueueTransmit(0x5A);
        }

        Assert.That(accepted, Is.False);
        port.BlockWrites = false;
    }

    private static PocketSerialCard StartCard(PocketSerialConfig config, FakeHostSerialBackend backend)
    {
        var factory = new SerialTransportFactory(
            logger: null,
            additionalCreators: new Dictionary<string, Func<PocketSerialConfig, ISerialTransport>>(StringComparer.OrdinalIgnoreCase)
            {
                ["host-serial"] = serialConfig => new HostSerialSerialTransport(serialConfig, logger: null, backend),
            });
        return new PocketSerialCard(config, logger: null, factory);
    }

    private static PocketSerialConfig HostConfig(string path)
        => new()
        {
            Transport = new PocketSerialConfig.PocketSerialTransportConfig
            {
                Kind = "host-serial",
                Path = path,
            },
        };

    private static void EnablePort(PocketSerialCard card)
    {
        card.Acia.WriteControl(0x1E, sideEffectFree: false);
        card.Acia.WriteCommand(0x0B, sideEffectFree: false);
    }

    private static byte[] ReadGuestBytes(PocketSerialCard card, int count)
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

    private static void WriteGuestByte(PocketSerialCard card, byte value)
    {
        WaitUntil(() => (card.Acia.PeekStatus() & Acia6551.StatusTdre) != 0);
        card.Acia.WriteData(value, sideEffectFree: false);
        WaitUntil(() => (card.Acia.PeekStatus() & Acia6551.StatusTdre) != 0);
    }

    private static void WaitUntil(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return;
            }

            Thread.Sleep(10);
        }

        Assert.Fail("Timed out waiting for the host-serial condition.");
    }

    private sealed class AcceptingHost : ISerialTransportHost
    {
        public event Action<bool>? ReceiveBackpressureChanged
        {
            add { }
            remove { }
        }

        public bool ReceiveCanAccept => true;

        public bool PostReceive(byte value) => true;

        public bool PostReceive(byte value, bool parityError, bool framingError, bool breakCondition = false) => true;

        public void PostLines(SerialLineState lines)
        {
        }

        public void PostFarEndLines(bool farEndDtr, bool farEndRts)
        {
        }

        public void NotifyInboundArrival()
        {
        }

        public void NotifySessionUp()
        {
        }

        public void NotifyRemoteDisconnect()
        {
        }

        public void SetCommandModeProtection(bool enabled)
        {
        }

        public void ScheduleEmulatedDelay(int milliseconds, Action callback)
        {
        }
    }

    private sealed class PulseScheduler : IScheduler
    {
        private Action<IEventContext>? pending;

        public Cycle Now => 0;

        public int PendingEventCount => pending is null ? 0 : 1;

        public EventHandle ScheduleAt(Cycle due, ScheduledEventKind kind, int priority, Action<IEventContext> callback, object? tag = null)
        {
            pending = callback;
            return new EventHandle(1);
        }

        public EventHandle ScheduleAfter(Cycle delta, ScheduledEventKind kind, int priority, Action<IEventContext> callback, object? tag = null)
            => ScheduleAt(delta, kind, priority, callback, tag);

        public bool Cancel(EventHandle handle)
        {
            pending = null;
            return true;
        }

        public void Advance(Cycle delta)
        {
        }

        public void DispatchDue()
        {
        }

        public Cycle? PeekNextDue() => pending is null ? null : 0;

        public bool JumpToNextEventAndDispatch() => false;

        public void FlushPending(bool keepDeferredWork = true) => pending = null;

        public void Reset() => pending = null;
    }

    private sealed class PulseContext : IEventContext
    {
        public PulseContext(IScheduler scheduler)
        {
            Scheduler = scheduler;
        }

        public Cycle Now => Scheduler.Now;

        public IScheduler Scheduler { get; }

        public ISignalBus Signals { get; } = new SignalBus();

        public IMemoryBus Bus => throw new NotSupportedException();

        public T? GetComponent<T>()
            where T : class
            => null;

        public IEnumerable<T> GetComponents<T>()
            where T : class
            => [];

        public bool HasComponent<T>()
            where T : class
            => false;

        public void AddComponent<T>(T component)
            where T : class
        {
        }
    }
}