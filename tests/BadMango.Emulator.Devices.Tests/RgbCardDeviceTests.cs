// <copyright file="RgbCardDeviceTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Interfaces.Signaling;

using Moq;

/// <summary>
/// RGB card mode-register protocol, reset behavior, and allocation.
/// </summary>
[TestFixture]
public sealed class RgbCardDeviceTests
{
    /// <summary>
    /// Power-on leaves the mode register at 3.
    /// </summary>
    [Test]
    public void PowerOn_LeavesRegisterAtMode3()
    {
        var fixture = RgbCardFixture.Create();

        Assert.Multiple(() =>
        {
            Assert.That(fixture.Card.ModeRegister, Is.EqualTo(3));
            Assert.That(fixture.Card.Flag1, Is.True);
            Assert.That(fixture.Card.Flag2, Is.True);
        });
    }

    /// <summary>
    /// Each canonical §8.2.2 sequence sets the expected register and logs each bit change once.
    /// </summary>
    /// <param name="mode">The expected mode register.</param>
    /// <param name="firstCol80On">Whether the first clock samples 80COL on.</param>
    /// <param name="secondCol80On">Whether the second clock samples 80COL on.</param>
    [TestCase(0, true, true)]
    [TestCase(1, true, false)]
    [TestCase(2, false, true)]
    [TestCase(3, false, false)]
    public void CanonicalSequence_SetsExpectedMode_AndLogsEachChangeOnce(
        int mode,
        bool firstCol80On,
        bool secondCol80On)
    {
        var fixture = RgbCardFixture.Create();
        fixture.ProgramMode(firstCol80On, secondCol80On);

        DisplaySwitchEvent[] events = fixture.RgbEvents();
        Assert.Multiple(() =>
        {
            Assert.That(fixture.Card.ModeRegister, Is.EqualTo(mode));
            Assert.That(events, Has.All.Matches<DisplaySwitchEvent>(change =>
                change.Switch is DisplaySwitch.RgbMode0 or DisplaySwitch.RgbMode1));
        });

        fixture.ProgramMode(firstCol80On, secondCol80On);
        Assert.That(fixture.Card.ModeRegister, Is.EqualTo(mode));
        if (mode is 0 or 3)
        {
            Assert.That(fixture.RgbEvents(), Is.EqualTo(events));
        }
    }

    /// <summary>
    /// Programming mode 0 from the power-on register logs F1 then F2, once each.
    /// </summary>
    [Test]
    public void Mode0Sequence_LogsRgbMode0ThenRgbMode1()
    {
        var fixture = RgbCardFixture.Create();
        fixture.ProgramMode(firstCol80On: true, secondCol80On: true);

        DisplaySwitchEvent[] events = fixture.RgbEvents();
        Assert.Multiple(() =>
        {
            Assert.That(events, Has.Length.EqualTo(2));
            Assert.That(events[0].Switch, Is.EqualTo(DisplaySwitch.RgbMode0));
            Assert.That(events[0].Value, Is.False);
            Assert.That(events[1].Switch, Is.EqualTo(DisplaySwitch.RgbMode1));
            Assert.That(events[1].Value, Is.False);
        });
    }

    /// <summary>
    /// <c>$C05E</c> alone, a repeated <c>$C05F</c>, and a <c>$C05F</c> that does not raise AN3
    /// do not clock.
    /// </summary>
    [Test]
    public void NonClockingAccesses_DoNotChangeTheRegister()
    {
        var fixture = RgbCardFixture.Create();
        fixture.Write(0x0C);
        fixture.Read(0x5E);
        Assert.That(fixture.Card.ModeRegister, Is.EqualTo(3));
        Assert.That(fixture.RgbEvents(), Is.Empty);

        fixture.Read(0x5F);
        Assert.That(fixture.Card.ModeRegister, Is.EqualTo(3));

        fixture.Read(0x5F);
        fixture.Write(0x5F);
        Assert.That(fixture.Card.ModeRegister, Is.EqualTo(3));
        Assert.That(fixture.RgbEvents(), Is.Empty);
    }

    /// <summary>
    /// TEXT, HIRES, and DHIRES do not gate the clock.
    /// </summary>
    [Test]
    public void Clock_DoesNotDependOnTextHiResOrDhiRes()
    {
        var fixture = RgbCardFixture.Create();
        fixture.Read(0x50);
        fixture.Read(0x57);
        fixture.Read(0x5E);
        fixture.Write(0x0D);
        fixture.Clock();
        fixture.Clock();
        fixture.Read(0x5E);

        Assert.That(fixture.Card.ModeRegister, Is.EqualTo(0));
    }

    /// <summary>
    /// Reads and writes both operate AN3 and can clock the register.
    /// </summary>
    [Test]
    public void ReadsAndWrites_BothClockOnClearToSet()
    {
        var fixture = RgbCardFixture.Create();
        fixture.Write(0x0D);
        fixture.Write(0x5E);
        fixture.Read(0x5F);
        Assert.That(fixture.Card.ModeRegister, Is.EqualTo(2));

        fixture.Read(0x5E);
        fixture.Write(0x5F);
        Assert.That(fixture.Card.ModeRegister, Is.EqualTo(0));
    }

    /// <summary>
    /// Without an extended 80-column device, 80COL is off and the clock shifts in 1.
    /// </summary>
    [Test]
    public void MissingExtended80Column_Treats80ColAsOff()
    {
        var fixture = RgbCardFixture.Create(withExtended80: false);
        fixture.Clock();
        fixture.Clock();

        Assert.That(fixture.Card.ModeRegister, Is.EqualTo(3));
    }

    /// <summary>
    /// A warm machine reset leaves the register unchanged and does not clock it.
    /// </summary>
    [Test]
    public void WarmReset_LeavesRegisterUnchanged_AndDoesNotClock()
    {
        var fixture = RgbCardFixture.Create();
        fixture.ProgramMode(firstCol80On: true, secondCol80On: true);
        fixture.Read(0x5F);
        Assert.That(fixture.Card.ModeRegister, Is.EqualTo(0));
        Assert.That(fixture.Video.Annunciators[3], Is.True);

        int eventCount = fixture.RgbEvents().Length;
        fixture.WarmReset();

        Assert.Multiple(() =>
        {
            Assert.That(fixture.Card.ModeRegister, Is.EqualTo(0));
            Assert.That(fixture.Video.Annunciators[3], Is.False);
            Assert.That(fixture.RgbEvents(), Has.Length.EqualTo(eventCount));
        });
    }

    /// <summary>
    /// After reset clears AN3, the Autostart firmware <c>$C05F</c> access clocks once.
    /// </summary>
    [Test]
    public void AfterWarmReset_FirmwareC05F_ClocksOnce()
    {
        var fixture = RgbCardFixture.Create();
        fixture.ProgramMode(firstCol80On: true, secondCol80On: true);
        fixture.Read(0x5F);
        fixture.WarmReset();

        Assert.That(fixture.Card.ModeRegister, Is.EqualTo(0));
        Assert.That(fixture.Video.Annunciators[3], Is.False);

        fixture.Read(0x5F);

        Assert.Multiple(() =>
        {
            Assert.That(fixture.Video.Annunciators[3], Is.True);
            Assert.That(fixture.Card.ModeRegister, Is.EqualTo(1));
            Assert.That(fixture.Extended!.Is80ColumnEnabled, Is.False);
        });

        fixture.Read(0x5F);
        Assert.That(fixture.Card.ModeRegister, Is.EqualTo(1));
    }

    /// <summary>
    /// After power-on reset clears AN3, the firmware <c>$C05F</c> access is a clear-to-set edge.
    /// </summary>
    [Test]
    public void AfterPowerOnReset_FirmwareC05F_ClocksOnce()
    {
        var fixture = RgbCardFixture.Create();
        fixture.ProgramMode(firstCol80On: true, secondCol80On: true);
        fixture.PowerOnReset();

        Assert.Multiple(() =>
        {
            Assert.That(fixture.Card.ModeRegister, Is.EqualTo(3));
            Assert.That(fixture.Video.Annunciators[3], Is.False);
        });

        fixture.Read(0x5F);
        Assert.That(fixture.Video.Annunciators[3], Is.True);
        Assert.That(fixture.Card.ModeRegister, Is.EqualTo(3));

        fixture.Read(0x5E);
        fixture.Write(0x0D);
        fixture.Read(0x5F);
        Assert.That(fixture.Card.ModeRegister, Is.EqualTo(2));
    }

    /// <summary>
    /// A hard reset returns the register to 3.
    /// </summary>
    [Test]
    public void PowerOnReset_ReturnsRegisterToMode3()
    {
        var fixture = RgbCardFixture.Create();
        fixture.ProgramMode(firstCol80On: true, secondCol80On: true);
        fixture.Card.Reset();

        Assert.That(fixture.Card.ModeRegister, Is.EqualTo(3));
    }

    /// <summary>
    /// A side-effect-free peek of <c>$C05F</c> does not clock.
    /// </summary>
    [Test]
    public void SideEffectFreePeek_DoesNotClock()
    {
        var fixture = RgbCardFixture.Create();
        fixture.Write(0x0D);
        fixture.Peek(0x5F);

        Assert.Multiple(() =>
        {
            Assert.That(fixture.Video.Annunciators[3], Is.False);
            Assert.That(fixture.Card.ModeRegister, Is.EqualTo(3));
        });
    }

    /// <summary>
    /// Mode-register decoding and logging allocate 0 B after warm-up.
    /// </summary>
    [Test]
    public void ModeRegisterClock_AllocatesZeroBytes_AfterWarmup()
    {
        var fixture = RgbCardFixture.Create();
        for (int i = 0; i < 128; i++)
        {
            fixture.Clock();
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            fixture.Clock();
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.That(allocated, Is.Zero);
    }

    private sealed class RgbCardFixture
    {
        private readonly BusAccess accessContext;
        private readonly BusAccess peekContext;

        private RgbCardFixture(
            VideoDevice video,
            Extended80ColumnDevice? extended,
            RgbCardDevice card,
            IOPageDispatcher dispatcher,
            BusAccess accessContext,
            BusAccess peekContext)
        {
            Video = video;
            Extended = extended;
            Card = card;
            Dispatcher = dispatcher;
            this.accessContext = accessContext;
            this.peekContext = peekContext;
        }

        public VideoDevice Video { get; }

        public Extended80ColumnDevice? Extended { get; }

        public RgbCardDevice Card { get; }

        public IOPageDispatcher Dispatcher { get; }

        public static RgbCardFixture Create(bool withExtended80 = true)
        {
            var scheduler = new Scheduler();
            var signals = new Mock<ISignalBus>();
            var bus = new Mock<IMemoryBus>();
            var eventContext = new EventContext(scheduler, signals.Object, bus.Object);
            scheduler.SetEventContext(eventContext);

            var video = new VideoDevice();
            var extended = withExtended80 ? new Extended80ColumnDevice() : null;
            var card = new RgbCardDevice();
            var dispatcher = new IOPageDispatcher();

            eventContext.AddComponent(video);
            if (extended is not null)
            {
                eventContext.AddComponent(extended);
            }

            eventContext.AddComponent(card);
            eventContext.AddComponent(dispatcher);

            video.Initialize(eventContext);
            extended?.Initialize(eventContext);
            card.Initialize(eventContext);

            video.RegisterHandlers(dispatcher);
            extended?.RegisterHandlers(dispatcher);
            card.RegisterHandlers(dispatcher);

            return new RgbCardFixture(
                video,
                extended,
                card,
                dispatcher,
                CreateAccessContext(AccessFlags.None),
                CreateAccessContext(AccessFlags.NoSideEffects));
        }

        public void ProgramMode(bool firstCol80On, bool secondCol80On)
        {
            Write(firstCol80On ? (byte)0x0D : (byte)0x0C);
            Clock();
            Write(secondCol80On ? (byte)0x0D : (byte)0x0C);
            Clock();
            Read(0x5E);
        }

        public void Clock()
        {
            Read(0x5E);
            Read(0x5F);
        }

        public void WarmReset()
        {
            Video.OnResetAsserted(new Cycle(0));
            Extended?.OnResetAsserted(new Cycle(0));
            Card.OnResetAsserted(new Cycle(0));
        }

        public void PowerOnReset()
        {
            Video.Reset();
            Extended?.Reset();
            Card.Reset();
        }

        public byte Read(byte offset)
        {
            BusAccess context = accessContext;
            return Dispatcher.Read(offset, in context);
        }

        public void Write(byte offset, byte value = 0x00)
        {
            BusAccess context = accessContext;
            Dispatcher.Write(offset, value, in context);
        }

        public byte Peek(byte offset)
        {
            BusAccess context = peekContext;
            return Dispatcher.Read(offset, in context);
        }

        public DisplaySwitchEvent[] RgbEvents()
        {
            DisplaySwitchLogSlot slot = Video.GetBackSwitchLogSlot();
            return slot.Events
                .AsSpan(0, slot.Count)
                .ToArray()
                .Where(change => change.Switch is DisplaySwitch.RgbMode0 or DisplaySwitch.RgbMode1)
                .ToArray();
        }

        private static BusAccess CreateAccessContext(AccessFlags flags)
        {
            return new(
                Address: 0xC000,
                Value: 0,
                WidthBits: 8,
                Mode: BusAccessMode.Decomposed,
                EmulationFlag: true,
                Intent: AccessIntent.DataRead,
                SourceId: 0,
                Cycle: 0,
                Flags: flags);
        }
    }
}