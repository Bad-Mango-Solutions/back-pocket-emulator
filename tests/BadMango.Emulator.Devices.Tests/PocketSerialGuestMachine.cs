// <copyright file="PocketSerialGuestMachine.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Text.Json;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Debug.Infrastructure;
using BadMango.Emulator.Systems;

/// <summary>
/// Synthetic 65C02 machine with optional PocketSerial cards for guest-program tests.
/// </summary>
internal sealed class PocketSerialGuestMachine : IDisposable
{
    /// <summary>
    /// Pocket2e CPU clock used by the synthetic profile.
    /// </summary>
    public const double CpuClockHz = 1_020_484;

    /// <summary>
    /// Bound on every guest wait, in <see cref="IMachine.Step"/> calls.
    /// </summary>
    public const int MaxGuestSteps = 10_000_000;

    private const int YieldInterval = 1_024;

    private PocketSerialGuestMachine(IMachine machine, ISlotManager slots)
    {
        Machine = machine;
        Slots = slots;
    }

    /// <summary>
    /// Gets the powered synthetic machine.
    /// </summary>
    public IMachine Machine { get; }

    /// <summary>
    /// Gets the slot manager.
    /// </summary>
    public ISlotManager Slots { get; }

    /// <summary>
    /// Builds a machine with one default slot-2 <c>tcp-listener</c> card.
    /// </summary>
    /// <returns>The powered guest machine.</returns>
    public static PocketSerialGuestMachine Create()
        => Create([DefaultTcpListenerCard(2)]);

    /// <summary>
    /// Builds a machine from <paramref name="cards"/> and powers it on.
    /// </summary>
    /// <param name="cards">Slot cards to install from the profile. Empty installs none.</param>
    /// <param name="beforePowerOn">Optional callback after <c>CreateMachine</c> and before <c>PowerOnAsync</c>.</param>
    /// <returns>The powered guest machine.</returns>
    public static PocketSerialGuestMachine Create(
        IReadOnlyList<SlotCardProfile> cards,
        Action<IMachine>? beforePowerOn = null)
    {
        ArgumentNullException.ThrowIfNull(cards);
        var profile = new MachineProfile
        {
            Name = "pocketserial-guest",
            DisplayName = "PocketSerial Guest",
            AddressSpace = 16,
            Cpu = new CpuProfileSection
            {
                Type = "65C02",
                ClockSpeed = 1_020_484,
            },
            Memory = new MemoryProfileSection
            {
                Physical =
                [
                    new PhysicalMemoryProfile { Name = "main-ram", Size = "0xC000" },
                    new PhysicalMemoryProfile { Name = "high-ram", Size = "0x3000" },
                ],
                Regions =
                [
                    Ram("main-ram", "0x0000", "0xC000", "main-ram", "0x0000"),
                    CompositeIo(),
                    Ram("high-ram", "0xD000", "0x3000", "high-ram", "0x0000"),
                ],
            },
            Devices = new DevicesProfile
            {
                Slots = new SlotSystemProfile
                {
                    Enabled = true,
                    Cards = [.. cards],
                },
            },
        };

        IMachine machine = MachineFactory.CreateMachine(profile);
        beforePowerOn?.Invoke(machine);
        machine.PowerOnMemoryPattern = new PowerOnMemoryPattern(PowerOnMemoryPatternKind.Zero, 0);
        machine.PowerOnMemorySeed = 0;
        machine.PowerOnAsync().GetAwaiter().GetResult();
        ISlotManager slots = machine.GetComponent<ISlotManager>()
            ?? throw new InvalidOperationException("Slot manager missing.");
        return new PocketSerialGuestMachine(machine, slots);
    }

    /// <summary>
    /// Builds a local-ready card profile used by interrupt tests.
    /// </summary>
    /// <param name="slot">The slot number.</param>
    /// <param name="interruptsEnabled">Whether SW2-6 is ON.</param>
    /// <returns>The slot card profile.</returns>
    public static SlotCardProfile LocalReadyCard(int slot, bool interruptsEnabled = true)
        => CardProfile(
            slot,
            new
            {
                firmware = "stub",
                transport = new { kind = "local-ready" },
                dip = new { sw2 = new { interrupts = interruptsEnabled } },
            });

    /// <summary>
    /// Builds the default validation card: slot <paramref name="slot"/>, stub firmware, <c>tcp-listener</c>.
    /// </summary>
    /// <param name="slot">The slot number.</param>
    /// <param name="mode">The TCP mode, <c>raw</c> or <c>telnet</c>.</param>
    /// <param name="stripNullAfterCr">Optional NUL-after-CR filter override.</param>
    /// <returns>The slot card profile.</returns>
    public static SlotCardProfile DefaultTcpListenerCard(int slot, string mode = "raw", bool? stripNullAfterCr = null)
        => CardProfile(
            slot,
            new
            {
                firmware = "stub",
                jumper = "modem",
                cable = "proline-ssc",
                linePolicy = "pulse-carrier",
                transport = new
                {
                    kind = "tcp-listener",
                    bind = "127.0.0.1",
                    port = 0,
                    mode,
                    stripNullAfterCr,
                },
            });

    /// <summary>
    /// Builds a loopback card profile.
    /// </summary>
    /// <param name="slot">The slot number.</param>
    /// <param name="interruptsEnabled">Whether SW2-6 is ON.</param>
    /// <param name="stopBits">Firmware stop-bit DIP setting.</param>
    /// <returns>The slot card profile.</returns>
    public static SlotCardProfile LoopbackCard(int slot, bool interruptsEnabled = true, int stopBits = 1)
        => CardProfile(
            slot,
            new
            {
                firmware = "stub",
                transport = new { kind = "loopback" },
                loopback = new { crossLines = false },
                dip = new { sw2 = new { interrupts = interruptsEnabled, stopBits } },
            });

    /// <summary>
    /// Serializes a card config object for PocketSerial profile construction.
    /// </summary>
    /// <param name="config">The anonymous config object.</param>
    /// <returns>The JSON element.</returns>
    public static JsonElement ConfigElement(object config)
        => JsonSerializer.SerializeToElement(config);

    /// <summary>
    /// Builds a slot card profile from a config object.
    /// </summary>
    /// <param name="slot">The slot number.</param>
    /// <param name="config">The card config object.</param>
    /// <returns>The slot card profile.</returns>
    public static SlotCardProfile CardProfile(int slot, object config)
        => new()
        {
            Slot = slot,
            Type = "pocketserial",
            Config = ConfigElement(config),
        };

    /// <summary>
    /// Returns the PocketSerial card in <paramref name="slot"/>.
    /// </summary>
    /// <param name="slot">The slot number.</param>
    /// <returns>The installed card.</returns>
    public PocketSerialCard Card(int slot)
        => (PocketSerialCard)Slots.Slots[slot];

    /// <summary>
    /// Writes command <c>$09</c> so receive IRQs are enabled.
    /// </summary>
    /// <param name="slot">The slot number.</param>
    public void EnableReceiveIrq(int slot) => WriteCommand(slot, 0x09);

    /// <summary>
    /// Writes the ACIA command register on <paramref name="slot"/>.
    /// </summary>
    /// <param name="slot">The slot number.</param>
    /// <param name="command">The command byte.</param>
    public void WriteCommand(int slot, byte command)
        => Card(slot).Acia.WriteCommand(command, sideEffectFree: false);

    /// <summary>
    /// Returns the device-registry id for <c>Slot/{slot}/PocketSerial</c>.
    /// </summary>
    /// <param name="slot">The slot number.</param>
    /// <returns>The device id.</returns>
    public int DeviceId(int slot)
    {
        string path = $"Slot/{slot}/PocketSerial";
        foreach (DeviceInfo info in Machine.Devices.GetAll())
        {
            if (string.Equals(info.WiringPath, path, StringComparison.Ordinal))
            {
                return info.Id;
            }
        }

        throw new InvalidOperationException($"No device registry entry for {path}.");
    }

    /// <summary>
    /// Side-effect-free RAM or I/O read.
    /// </summary>
    /// <param name="address">The bus address.</param>
    /// <returns>The byte at <paramref name="address"/>.</returns>
    public byte Read(ushort address)
        => Machine.Bus.Read8(PocketSerialTestHelpers.DebugRead(address, (ulong)Machine.Scheduler.Now));

    /// <summary>
    /// Side-effect-free RAM write used to load programs and vectors.
    /// </summary>
    /// <param name="address">The bus address.</param>
    /// <param name="value">The byte to write.</param>
    public void Write(ushort address, byte value)
        => Machine.Bus.Write8(PocketSerialTestHelpers.DebugWrite(address, value, (ulong)Machine.Scheduler.Now), value);

    /// <summary>
    /// Bus read with I/O side effects.
    /// </summary>
    /// <param name="address">The bus address.</param>
    /// <returns>The byte at <paramref name="address"/>.</returns>
    public byte IoRead(ushort address)
        => Machine.Bus.Read8(PocketSerialTestHelpers.DataRead(address, (ulong)Machine.Scheduler.Now));

    /// <summary>
    /// Bus write with I/O side effects.
    /// </summary>
    /// <param name="address">The bus address.</param>
    /// <param name="value">The byte to write.</param>
    public void IoWrite(ushort address, byte value)
        => Machine.Bus.Write8(PocketSerialTestHelpers.DataWrite(address, value, (ulong)Machine.Scheduler.Now), value);

    /// <summary>
    /// Writes <paramref name="bytes"/> to consecutive addresses with debug writes.
    /// </summary>
    /// <param name="address">The start address.</param>
    /// <param name="bytes">The bytes to write.</param>
    public void WriteBytes(ushort address, byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        for (int i = 0; i < bytes.Length; i++)
        {
            Write((ushort)(address + i), bytes[i]);
        }
    }

    /// <summary>
    /// Loads a polled guest program, reset/IRQ vectors, and resets the CPU.
    /// </summary>
    /// <param name="program">The program bytes loaded at <c>$0800</c>.</param>
    public void LoadPolledProgram(byte[] program)
    {
        ArgumentNullException.ThrowIfNull(program);
        WriteIrqAndResetVectors();
        WriteBytes(PocketSerialGuestPrograms.ProgramAddress, program);
        Machine.Cpu.Reset();
    }

    /// <summary>
    /// Loads the default slot handler, an interrupt-driven program, and resets the CPU.
    /// </summary>
    /// <param name="program">The program bytes loaded at <c>$0800</c>.</param>
    /// <param name="slot">The slot whose handler is installed at <c>$0320</c>.</param>
    public void LoadInterruptProgram(byte[] program, int slot = 2)
    {
        ArgumentNullException.ThrowIfNull(program);
        LoadInterruptVectors();
        WriteBytes(PocketSerialGuestPrograms.HandlerAddress, PocketSerialGuestPrograms.Handler(slot));
        WriteBytes(PocketSerialGuestPrograms.ProgramAddress, program);
        Machine.Cpu.Reset();
    }

    /// <summary>
    /// Loads the IRQ dispatcher, handler vector, and reset vector.
    /// </summary>
    /// <param name="handlerAddress">The <c>$03FE</c> handler address.</param>
    public void LoadInterruptVectors(ushort handlerAddress = PocketSerialGuestPrograms.HandlerAddress)
    {
        WriteBytes(PocketSerialGuestPrograms.DispatcherAddress, PocketSerialGuestPrograms.DispatcherBytes);
        WriteBytes(PocketSerialGuestPrograms.JmpIndirectAddress, PocketSerialGuestPrograms.JmpIndirectBytes);
        Write(0x03FE, (byte)(handlerAddress & 0xFF));
        Write(0x03FF, (byte)(handlerAddress >> 8));
        WriteIrqAndResetVectors();
    }

    /// <summary>
    /// Points RESET at <c>$0800</c> and IRQ at the dispatcher.
    /// </summary>
    public void WriteIrqAndResetVectors()
    {
        Write(0xFFFC, (byte)(PocketSerialGuestPrograms.ProgramAddress & 0xFF));
        Write(0xFFFD, (byte)(PocketSerialGuestPrograms.ProgramAddress >> 8));
        Write(0xFFFE, (byte)(PocketSerialGuestPrograms.DispatcherAddress & 0xFF));
        Write(0xFFFF, (byte)(PocketSerialGuestPrograms.DispatcherAddress >> 8));
    }

    /// <summary>
    /// Steps until <paramref name="done"/> is true or the shared bound is exhausted.
    /// </summary>
    /// <param name="done">The wait condition.</param>
    /// <param name="wait">The wait name reported on failure.</param>
    /// <param name="describe">Optional state text included in the failure message.</param>
    /// <param name="onStep">Optional callback run before each condition check.</param>
    /// <param name="maxSteps">Optional step bound. The default is <see cref="MaxGuestSteps"/>.</param>
    public void WaitUntil(
        Func<bool> done,
        string wait,
        Func<string>? describe = null,
        Action? onStep = null,
        int maxSteps = MaxGuestSteps)
    {
        ArgumentNullException.ThrowIfNull(done);
        for (int step = 0; step < maxSteps; step++)
        {
            onStep?.Invoke();
            if (done())
            {
                return;
            }

            Machine.Step();
            if ((step % YieldInterval) == 0)
            {
                Thread.Yield();
            }
        }

        string state = describe is null ? string.Empty : $" {describe()}";
        Assert.Fail($"Timed out waiting for {wait} within {maxSteps} steps.{state}");
    }

    /// <inheritdoc />
    public void Dispose() => Machine.Dispose();

    private static MemoryRegionProfile Ram(string name, string start, string size, string source, string sourceOffset)
        => new()
        {
            Name = name,
            Type = "ram",
            Start = start,
            Size = size,
            Permissions = "rwx",
            Source = source,
            SourceOffset = sourceOffset,
        };

    private static MemoryRegionProfile CompositeIo()
        => new()
        {
            Name = "io-region",
            Type = "composite",
            Start = "0xC000",
            Size = "0x1000",
            Permissions = "rw",
            Handler = "composite-io",
        };
}