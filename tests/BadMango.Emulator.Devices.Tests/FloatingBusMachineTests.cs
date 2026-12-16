// <copyright file="FloatingBusMachineTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Cpu;
using BadMango.Emulator.Core.Interfaces.Cpu;
using BadMango.Emulator.Debug.Infrastructure;

/// <summary>
/// Machine-level floating-bus checks for the profile composite path and soft-switch side effects.
/// </summary>
[TestFixture]
public sealed class FloatingBusMachineTests
{
    private const byte Marker = 0x3C;
    private const int SyncLine = 80;
    private const ushort Program = 0x0800;
    private const ushort Loop = 0x0806;
    private const ushort Locked = 0x080D;

    /// <summary>
    /// Verifies a profile machine with a video device returns the scanner byte from unassigned I/O,
    /// an empty slot ROM, and a default composite region.
    /// </summary>
    [Test]
    public void ProfileMachine_UnassignedIo_ReturnsFloatingBusByte()
    {
        using IMachine machine = CreateMachine(includeVideo: true);
        FillDisplayRam(machine, Marker);

        Assert.Multiple(() =>
        {
            Assert.That(Read(machine, 0xC020), Is.EqualTo(Marker));
            Assert.That(Read(machine, 0x9000), Is.EqualTo(Marker));
        });
    }

    /// <summary>
    /// Verifies an empty slot ROM and expansion ROM use the floating-bus source.
    /// </summary>
    [Test]
    public void CompositeIoWithoutRom_SlotAndExpansionReads_UseFloatingBusSource()
    {
        var dispatcher = new IOPageDispatcher();
        var slots = new SlotManager(dispatcher);
        var io = new CompositeIOTarget("I/O Page", dispatcher, slots);
        io.SetFloatingBusSource(new FixedFloatingBus(Marker));
        var access = new BusAccess(
            Address: 0xC100,
            Value: 0,
            WidthBits: 8,
            Mode: BusAccessMode.Atomic,
            EmulationFlag: true,
            Intent: AccessIntent.DataRead,
            SourceId: 1,
            Cycle: 0,
            Flags: AccessFlags.None);

        Assert.Multiple(() =>
        {
            Assert.That(io.Read8(0x100, access), Is.EqualTo(Marker));
            Assert.That(io.Read8(0x800, access), Is.EqualTo(Marker));
        });
    }

    /// <summary>
    /// Verifies a profile machine without a video device still returns <c>$FF</c>.
    /// </summary>
    [Test]
    public void ProfileMachine_WithoutVideo_ReturnsFf()
    {
        using IMachine machine = CreateMachine(includeVideo: false);
        FillDisplayRam(machine, Marker);

        Assert.Multiple(() =>
        {
            Assert.That(Read(machine, 0xC020), Is.EqualTo(0xFF));
            Assert.That(Read(machine, 0x9000), Is.EqualTo(0xFF));
            Assert.That(Read(machine, 0xD000), Is.EqualTo(0xFF));
        });
    }

    /// <summary>
    /// Verifies soft-switch reads keep their side effects and return the scanner byte.
    /// </summary>
    [Test]
    public void SoftSwitchReads_ChangeStateAndReturnFloatingBus()
    {
        using IMachine machine = CreateMachine(includeVideo: true);
        FillDisplayRam(machine, Marker);
        var video = machine.GetComponent<VideoDevice>()!;
        var card = machine.GetComponent<LanguageCardDevice>()!;
        var speaker = machine.GetComponent<SpeakerController>()!;
        var game = machine.GetComponent<GameIOController>()!;
        game.SetPaddle(0, 200);

        Assert.That(machine.GetComponent<AuxiliaryMemoryController>(), Is.Null);
        Assert.That(video.IsPage2, Is.False);
        byte page2 = Read(machine, 0xC055);
        Assert.Multiple(() =>
        {
            Assert.That(page2, Is.EqualTo(Marker));
            Assert.That(video.IsPage2, Is.True);
        });

        byte page1 = Read(machine, 0xC054);
        Assert.Multiple(() =>
        {
            Assert.That(page1, Is.EqualTo(Marker));
            Assert.That(video.IsPage2, Is.False);
        });

        Assert.That(card.IsRamReadEnabled, Is.False);
        byte language = Read(machine, 0xC080);
        Assert.Multiple(() =>
        {
            Assert.That(language, Is.EqualTo(Marker));
            Assert.That(card.IsRamReadEnabled, Is.True);
            Assert.That(card.SelectedBank, Is.EqualTo(2));
        });

        Assert.That(speaker.State, Is.False);
        byte click = Read(machine, 0xC030);
        Assert.Multiple(() =>
        {
            Assert.That(click, Is.EqualTo(Marker));
            Assert.That(speaker.State, Is.True);
        });

        Assert.That(Read(machine, 0xC064), Is.EqualTo(0x00));
        byte trigger = Read(machine, 0xC070);
        Assert.Multiple(() =>
        {
            Assert.That(trigger, Is.EqualTo(Marker));
            Assert.That(Read(machine, 0xC064), Is.EqualTo(0x80));
        });
    }

    /// <summary>
    /// Verifies side-effect-free reads of the floating soft switches leave the machine alone.
    /// </summary>
    [Test]
    public void SideEffectFreeReads_LeaveStateUnchanged()
    {
        using IMachine machine = CreateMachine(includeVideo: true);
        FillDisplayRam(machine, Marker);
        var video = machine.GetComponent<VideoDevice>()!;
        var card = machine.GetComponent<LanguageCardDevice>()!;
        var speaker = machine.GetComponent<SpeakerController>()!;
        var game = machine.GetComponent<GameIOController>()!;
        game.SetPaddle(0, 200);
        video.SetPage2(true);

        bool text = video.IsTextMode;
        bool page2 = video.IsPage2;
        bool ram = card.IsRamReadEnabled;
        int bank = card.SelectedBank;
        bool click = speaker.State;

        Assert.Multiple(() =>
        {
            Assert.That(Read(machine, 0xC050, AccessFlags.NoSideEffects), Is.EqualTo(Marker));
            Assert.That(Read(machine, 0xC054, AccessFlags.NoSideEffects), Is.EqualTo(Marker));
            Assert.That(Read(machine, 0xC030, AccessFlags.NoSideEffects), Is.EqualTo(Marker));
            Assert.That(Read(machine, 0xC070, AccessFlags.NoSideEffects), Is.EqualTo(Marker));
            Assert.That(Read(machine, 0xC080, AccessFlags.NoSideEffects), Is.EqualTo(Marker));
            Assert.That(video.IsTextMode, Is.EqualTo(text));
            Assert.That(video.IsPage2, Is.EqualTo(page2));
            Assert.That(card.IsRamReadEnabled, Is.EqualTo(ram));
            Assert.That(card.SelectedBank, Is.EqualTo(bank));
            Assert.That(speaker.State, Is.EqualTo(click));
            Assert.That(Read(machine, 0xC064), Is.EqualTo(0x00));
        });
    }

    /// <summary>
    /// Verifies vertical-blank and pushbutton status reads stay status values.
    /// </summary>
    [Test]
    public void StatusReads_StayUnchanged()
    {
        using IMachine machine = CreateMachine(includeVideo: true);
        FillDisplayRam(machine, Marker);
        var video = machine.GetComponent<VideoDevice>()!;

        byte vblank = Read(machine, 0xC019);
        byte button = Read(machine, 0xC061);

        Assert.Multiple(() =>
        {
            Assert.That(vblank, Is.EqualTo(0x80));
            Assert.That(button, Is.EqualTo(0x00));
            Assert.That(Read(machine, 0xC019), Is.EqualTo(vblank));
            Assert.That(Read(machine, 0xC061), Is.EqualTo(button));
            Assert.That(video.IsTextMode, Is.True);
            Assert.That(video.IsPage2, Is.False);
        });
    }

    /// <summary>
    /// Verifies a 6502 loop that polls <c>$C050</c> locks to the scanline whose bytes it was waiting for.
    /// </summary>
    [Test]
    public void ProgramPollingC050_LocksToExpectedLine()
    {
        using IMachine machine = CreateMachine(includeVideo: true);
        machine.PowerOnAsync().GetAwaiter().GetResult();
        var cpu = machine.Cpu;
        DisplaySwitchState hires = DisplaySwitchState.Default
            .With(DisplaySwitch.Text, false)
            .With(DisplaySwitch.HiRes, true);
        PaintUniqueLine(cpu, hires, SyncLine, 0x5A, 0x11);
        AssertScannerMarkerIsOnlyOnLine(cpu, hires, SyncLine, 0x5A);

        // LDA $C057 / LDA $C050 / loop: LDA $C050, CMP #$5A, BNE loop.
        cpu.Write8(Program, 0xAD);
        cpu.Write8(Program + 1, 0x57);
        cpu.Write8(Program + 2, 0xC0);
        cpu.Write8(Program + 3, 0xAD);
        cpu.Write8(Program + 4, 0x50);
        cpu.Write8(Program + 5, 0xC0);
        cpu.Write8(Loop, 0xAD);
        cpu.Write8(Loop + 1, 0x50);
        cpu.Write8(Loop + 2, 0xC0);
        cpu.Write8(Loop + 3, 0xC9);
        cpu.Write8(Loop + 4, 0x5A);
        cpu.Write8(Loop + 5, 0xD0);
        cpu.Write8(Loop + 6, 0xF9);
        cpu.SetPC(Program);

        bool locked = false;
        for (int step = 0; step < 30000 && !locked; step++)
        {
            _ = machine.Step();
            locked = cpu.GetPC() == Locked && cpu.Registers.A.GetByte() == 0x5A;
        }

        Assert.That(locked, Is.True, "The poll loop did not see the marker byte.");
        ulong readCycle = (ulong)machine.Scheduler.Now - 5;
        var video = machine.GetComponent<VideoDevice>()!;
        int vertical = ScannerLine(video, readCycle, out int horizontal);

        Assert.Multiple(() =>
        {
            Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(0x5A));
            Assert.That(video.ReadFloatingBus(readCycle), Is.EqualTo(0x5A));
            Assert.That(vertical, Is.EqualTo(SyncLine), $"horizontal {horizontal}");
        });
    }

    private static int ScannerLine(VideoDevice video, ulong cycle, out int horizontal)
    {
        long delta = (long)cycle - video.GetFrameStartCycle();
        long mod = delta % (long)VideoDevice.CyclesPerFrame;
        if (mod < 0)
        {
            mod += (long)VideoDevice.CyclesPerFrame;
        }

        int cycleLine = (int)mod / ScannerAddress.CyclesPerLine;
        horizontal = (int)mod % ScannerAddress.CyclesPerLine;
        return (cycleLine + ScannerAddress.DisplayLines) % ScannerAddress.LinesPerFrame;
    }

    private static void PaintUniqueLine(ICpu cpu, DisplaySwitchState switches, int markerLine, byte marker, byte other)
    {
        var owner = new Dictionary<ushort, int>();
        for (int line = 0; line < ScannerAddress.LinesPerFrame; line++)
        {
            for (int horizontal = 0; horizontal < ScannerAddress.CyclesPerLine; horizontal++)
            {
                ushort address = ScannerAddress.Compute(line, horizontal, switches);
                if (!owner.TryAdd(address, line) && owner[address] != line)
                {
                    owner[address] = -1;
                }
            }
        }

        foreach (ushort address in owner.Keys)
        {
            cpu.Write8(address, owner[address] == markerLine ? marker : other);
        }

        int uniqueDisplay = 0;
        for (int horizontal = 25; horizontal < ScannerAddress.CyclesPerLine; horizontal++)
        {
            ushort address = ScannerAddress.Compute(markerLine, horizontal, switches);
            if (owner[address] == markerLine)
            {
                uniqueDisplay++;
            }
        }

        Assert.That(uniqueDisplay, Is.GreaterThan(0));
    }

    private static void AssertScannerMarkerIsOnlyOnLine(ICpu cpu, DisplaySwitchState switches, int markerLine, byte marker)
    {
        for (int line = 0; line < ScannerAddress.LinesPerFrame; line++)
        {
            for (int horizontal = 0; horizontal < ScannerAddress.CyclesPerLine; horizontal++)
            {
                ushort address = ScannerAddress.Compute(line, horizontal, switches);
                if (cpu.Read8(address) != marker)
                {
                    continue;
                }

                Assert.That(line, Is.EqualTo(markerLine), $"${address:X4} at line {line} cycle {horizontal}");
            }
        }
    }

    private static void FillDisplayRam(IMachine machine, byte value)
    {
        for (ushort address = 0; address < 0xC000; address++)
        {
            Write(machine, address, value);
        }
    }

    private static byte Read(IMachine machine, ushort address, AccessFlags flags = AccessFlags.None)
    {
        var access = Access(machine, address, flags);
        return machine.Bus.Read8(access);
    }

    private static void Write(IMachine machine, ushort address, byte value)
    {
        var access = Access(machine, address, AccessFlags.None);
        machine.Bus.Write8(access, value);
    }

    private static BusAccess Access(IMachine machine, ushort address, AccessFlags flags)
    {
        return new(
            Address: address,
            Value: 0,
            WidthBits: 8,
            Mode: BusAccessMode.Atomic,
            EmulationFlag: true,
            Intent: AccessIntent.DataRead,
            SourceId: 1,
            Cycle: (ulong)machine.Scheduler.Now,
            Flags: flags);
    }

    private static IMachine CreateMachine(bool includeVideo)
    {
        var motherboard = new List<MotherboardDeviceEntry>();
        if (includeVideo)
        {
            motherboard.Add(new() { Type = "video", Enabled = true });
            motherboard.Add(new() { Type = "extended80column", Enabled = true });
            motherboard.Add(new() { Type = "speaker", Enabled = true });
            motherboard.Add(new() { Type = "gameio", Enabled = true });
            motherboard.Add(new() { Type = "languagecard", Enabled = true });
        }

        List<MemoryRegionProfile> regions = includeVideo ? VideoRegions() : NoVideoRegions();

        var profile = new MachineProfile
        {
            Name = "floating-bus-profile",
            DisplayName = "Floating bus profile",
            Cpu = new()
            {
                Type = "65C02",
                ClockSpeed = 1_020_484,
            },
            AddressSpace = 16,
            Memory = new()
            {
                Physical =
                [
                    new()
                    {
                        Name = "main-ram",
                        Size = "0xC000",
                        Fill = "0x00",
                    },
                    new()
                    {
                        Name = "high-ram",
                        Size = "0x3000",
                        Fill = "0x00",
                    },
                ],
                Regions = regions,
            },
            Devices = new()
            {
                Motherboard = motherboard,
                Slots = new()
                {
                    Enabled = true,
                    Cards = [],
                },
            },
        };

        return MachineFactory.CreateMachine(profile);
    }

    private static List<MemoryRegionProfile> VideoRegions()
    {
        return
        [
            Ram("main-ram", "0x0000", "0x9000", "main-ram", "0x0000"),
            Composite("open-composite", "0x9000", "default"),
            Ram("main-ram-high", "0xA000", "0x2000", "main-ram", "0xA000"),
            Composite("io-region", "0xC000", "composite-io"),
            Ram("high-ram", "0xD000", "0x3000", "high-ram", "0x0000"),
        ];
    }

    private static List<MemoryRegionProfile> NoVideoRegions()
    {
        return
        [
            Ram("main-ram", "0x0000", "0x9000", "main-ram", "0x0000"),
            Composite("open-composite", "0x9000", "default"),
            Ram("main-ram-high", "0xA000", "0x2000", "main-ram", "0xA000"),
            Composite("io-region", "0xC000", "composite-io"),
        ];
    }

    private static MemoryRegionProfile Ram(string name, string start, string size, string source, string sourceOffset)
    {
        return new()
        {
            Name = name,
            Type = "ram",
            Start = start,
            Size = size,
            Permissions = "rwx",
            Source = source,
            SourceOffset = sourceOffset,
        };
    }

    private static MemoryRegionProfile Composite(string name, string start, string handler)
    {
        return new()
        {
            Name = name,
            Type = "composite",
            Start = start,
            Size = "0x1000",
            Permissions = "rw",
            Handler = handler,
        };
    }

    private sealed class FixedFloatingBus(byte value) : IFloatingBusSource
    {
        public byte ReadFloatingBus(ulong cycle) => value;
    }
}