// <copyright file="BlockBootFailureSupport.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Cpu;
using BadMango.Emulator.Core.Interfaces.Cpu;

using Serilog;
using Serilog.Core;
using Serilog.Events;

/// <summary>
/// Plants the RAM stubs and runs the shared block-card boot-failure paths.
/// </summary>
internal static class BlockBootFailureSupport
{
    private const byte LdaImmediate = 0xA9;
    private const byte StaZeroPage = 0x85;
    private const byte StaAbsolute = 0x8D;
    private const byte Rts = 0x60;
    private const byte Stp = 0xDB;
    private const byte StaAbsoluteX = 0x9D;
    private const byte IncAbsolute = 0xEE;

    private const byte PowerUpXor = 0xA5;
    private const byte SpoilXor = 0x5A;
    private const byte SoftEntry = 0x3C;
    private const byte MarkerValue = 0xA5;
    private const byte Cout1Low = 0xF0;
    private const byte KeyInLow = 0x1B;
    private const byte HookPage = 0xFD;

    private const ushort PowerUpByte = 0x03F3;
    private const ushort PowerUpCheck = 0x03F4;
    private const ushort ResetVector = 0xFFFC;
    private const ushort RebootMarker = 0xE100;
    private const ushort ColdStart = 0xE000;
    private const ushort WarmStart = 0xE003;
    private const ushort MarkerAddress = 0xD001;
    private const ushort Sloop = 0xFABA;
    private const ushort SetVid = 0xFE93;
    private const ushort SetKbd = 0xFE89;
    private const ushort SetTxt = 0xFB39;
    private const ushort Home = 0xFC58;
    private const ushort Cout = 0xFDED;
    private const ushort Bell = 0xFF3A;
    private const ushort CoutBuffer = 0xD100;
    private const ushort BellFlag = 0xD0FE;
    private const ushort Csw = 0x0036;
    private const ushort Ksw = 0x0038;

    private const uint RebootHaltPc = 0xE106;
    private const uint WarmStartHaltPc = 0xE009;
    private const uint ScanHaltPc = 0xFABB;

    /// <summary>
    /// Creates a logger that records rendered warning text.
    /// </summary>
    /// <param name="warnings">Receives each warning, rendered.</param>
    /// <returns>A logger the card factory can take.</returns>
    public static ILogger CreateLogger(List<string> warnings)
        => new LoggerConfiguration().MinimumLevel.Debug().WriteTo.Sink(new WarningSink(warnings)).CreateLogger();

    /// <summary>
    /// Verifies a non-scan failure spoils the power-up byte and reaches the reset-vector marker.
    /// </summary>
    /// <param name="machine">The powered machine.</param>
    /// <param name="slot">The card slot.</param>
    /// <param name="validPowerUp">
    /// When <see langword="false"/>, <c>$03F4</c> starts one below the valid pair, the value <c>INC</c> would repair.
    /// </param>
    public static void AssertReboots(IMachine machine, int slot, bool validPowerUp)
    {
        ICpu cpu = machine.Cpu;
        PlantRebootTarget(cpu, validPowerUp);
        if (!validPowerUp)
        {
            byte valid = (byte)(cpu.Read8(PowerUpByte) ^ PowerUpXor);
            Assert.That(cpu.Read8(PowerUpCheck), Is.Not.EqualTo(valid));
            Assert.That((byte)(cpu.Read8(PowerUpCheck) + 1), Is.EqualTo(valid));
        }

        EnterNonScan(cpu, slot);
        RunUntilHalt(machine);
        AssertRebooted(cpu);
    }

    /// <summary>
    /// Verifies a second non-scan failure inside the window reaches the BASIC warm-start marker.
    /// </summary>
    /// <param name="machine">The powered machine.</param>
    /// <param name="slot">The card slot.</param>
    /// <param name="warnings">Rendered warnings from the card logger.</param>
    public static void AssertSecondFailureWarmStarts(IMachine machine, int slot, IReadOnlyList<string> warnings)
    {
        AssertReboots(machine, slot, validPowerUp: true);
        ICpu cpu = machine.Cpu;
        byte spoiled = cpu.Read8(PowerUpCheck);
        EnterNonScan(cpu, slot);
        RunUntilHalt(machine);
        AssertWarmStart(cpu, slot);
        Assert.That(cpu.Read8(PowerUpCheck), Is.EqualTo(spoiled), "The fallback must not reboot.");
        Assert.That(warnings, Does.Contain(SuppressedWarning(slot)));
    }

    /// <summary>
    /// Verifies a second non-scan failure after the window reboots again.
    /// </summary>
    /// <param name="machine">The powered machine.</param>
    /// <param name="slot">The card slot.</param>
    public static void AssertSecondFailureAfterWindowReboots(IMachine machine, int slot)
    {
        AssertReboots(machine, slot, validPowerUp: true);
        ICpu cpu = machine.Cpu;
        cpu.SetCycles(cpu.GetCycles() + BlockPrFailureGuard.RebootWindowCycles(machine));
        EnterNonScan(cpu, slot);
        RunUntilHalt(machine);
        AssertRebooted(cpu);
    }

    /// <summary>
    /// Verifies soft RESET keeps the window, so the next failure warm-starts.
    /// </summary>
    /// <param name="machine">The powered machine.</param>
    /// <param name="slot">The card slot.</param>
    public static void AssertSoftResetKeepsGuard(IMachine machine, int slot)
    {
        AssertReboots(machine, slot, validPowerUp: true);
        machine.Reset();
        EnterNonScan(machine.Cpu, slot);
        RunUntilHalt(machine);
        AssertWarmStart(machine.Cpu, slot);
    }

    /// <summary>
    /// Verifies power-off and power-on clear the window, so the next failure reboots.
    /// </summary>
    /// <param name="machine">The powered machine.</param>
    /// <param name="slot">The card slot.</param>
    public static void AssertPowerCycleClearsGuard(IMachine machine, int slot)
    {
        AssertReboots(machine, slot, validPowerUp: true);
        machine.PowerOffAsync().GetAwaiter().GetResult();
        machine.PowerOnAsync().GetAwaiter().GetResult();
        PlantRebootTarget(machine.Cpu, validPowerUp: true);
        EnterNonScan(machine.Cpu, slot);
        RunUntilHalt(machine);
        AssertRebooted(machine.Cpu);
    }

    /// <summary>
    /// Verifies a disabled slot-firmware category still executes the 6502 reboot sequence.
    /// </summary>
    /// <param name="machine">The powered machine.</param>
    /// <param name="slot">The card slot.</param>
    public static void AssertDisabledSlotFirmwareStillReboots(IMachine machine, int slot)
    {
        ITrapRegistry traps = machine.GetComponent<ITrapRegistry>()!;
        traps.SetCategoryEnabled(TrapCategory.SlotFirmware, false);
        ICpu cpu = machine.Cpu;
        PlantRebootTarget(cpu, validPowerUp: true);
        cpu.Poke8(MarkerAddress, 0x00);
        cpu.HaltReason = HaltState.None;
        cpu.SetPC((ushort)(0xC000 | (slot << 8) | BlockFirmwareImage.NonScanFailureOffset));
        RunUntilHalt(machine);
        AssertRebooted(cpu);
    }

    /// <summary>
    /// Verifies a scan-initiated failure still halts at <c>$FABA</c>.
    /// </summary>
    /// <param name="machine">The powered machine.</param>
    /// <param name="slot">The card slot.</param>
    public static void AssertScanGivesUp(IMachine machine, int slot)
    {
        ICpu cpu = machine.Cpu;
        PlantScanStop(cpu);
        ISlotCard? card = machine.GetComponent<ISlotManager>()?.GetCard(slot);
        if (card is IBootableStorageSurface storage)
        {
            storage.SetPendingBootCandidate(null);
        }
        else if (card is IBlockBootSurface block)
        {
            block.SetPendingBootUnit(1);
        }

        cpu.Poke8(0x0000, 0x00);
        cpu.Poke8(0x0001, (byte)(0xC0 | slot));
        cpu.HaltReason = HaltState.None;
        cpu.SetPC((ushort)(0xC000 | (slot << 8)));
        RunUntilHalt(machine);

        Assert.Multiple(() =>
        {
            Assert.That(cpu.Halted, Is.True);
            Assert.That(cpu.HaltReason, Is.EqualTo(HaltState.Stp));
            Assert.That(cpu.GetPC(), Is.EqualTo(ScanHaltPc));
            Assert.That(cpu.Read8(Sloop), Is.EqualTo(Stp));
        });
    }

    private static string SuppressedWarning(int slot)
        => $"PR#{slot}: nothing bootable in slot {slot}; reboot loop suppressed";

    private static void PlantRebootTarget(ICpu cpu, bool validPowerUp)
    {
        byte valid = (byte)(SoftEntry ^ PowerUpXor);
        cpu.Poke8(PowerUpByte, SoftEntry);
        cpu.Poke8(PowerUpCheck, validPowerUp ? valid : (byte)(valid - 1));

        // Reset vector points at the reboot marker. $E000 is STP so a cold-start jump halts there.
        cpu.Poke8(ResetVector, (byte)(RebootMarker & 0xFF));
        cpu.Poke8((ushort)(ResetVector + 1), (byte)(RebootMarker >> 8));
        cpu.Poke8(ColdStart, Stp);
        Poke(cpu, RebootMarker, LdaImmediate, MarkerValue, StaAbsolute, 0x01, 0xD0, Stp);
        PlantWarmStartHooks(cpu);
    }

    private static void PlantWarmStartHooks(ICpu cpu)
    {
        // SETVID: restore COUT to $FDF0.
        Poke(cpu, SetVid, LdaImmediate, Cout1Low, StaZeroPage, (byte)Csw, LdaImmediate, HookPage, StaZeroPage, (byte)(Csw + 1), Rts);

        // SETKBD: restore keyboard input to KEYIN ($FD1B).
        Poke(cpu, SetKbd, LdaImmediate, KeyInLow, StaZeroPage, (byte)Ksw, LdaImmediate, HookPage, StaZeroPage, (byte)(Ksw + 1), Rts);

        // SETTXT: RTS. The fallback only needs the call to return.
        cpu.Poke8(SetTxt, Rts);

        // HOME: RTS.
        cpu.Poke8(Home, Rts);

        // COUT: record A at $D100,X. X is the message index, and this stub leaves it alone.
        Poke(cpu, Cout, StaAbsoluteX, (byte)(CoutBuffer & 0xFF), (byte)(CoutBuffer >> 8), Rts);

        // BELL: count the call, then RTS.
        Poke(cpu, Bell, IncAbsolute, (byte)(BellFlag & 0xFF), (byte)(BellFlag >> 8), Rts);

        // $E003: BASIC warm-start marker, then STP.
        Poke(cpu, WarmStart, LdaImmediate, MarkerValue, StaAbsolute, 0x01, 0xD0, Stp);
    }

    private static void PlantScanStop(ICpu cpu)
    {
        // SLOOP: STP so a scan give-up halts at $FABA.
        cpu.Poke8(Sloop, Stp);
    }

    private static void EnterNonScan(ICpu cpu, int slot)
    {
        cpu.Poke8(0x0000, 0x4C);
        cpu.Poke8(0x0001, 0x3C);
        cpu.Poke8(MarkerAddress, 0x00);
        cpu.Poke8(BellFlag, 0x00);
        for (int index = 0; index < BlockFirmwareImage.NoBootMessageLength; index++)
        {
            cpu.Poke8((ushort)(CoutBuffer + index), 0x00);
        }

        cpu.HaltReason = HaltState.None;
        cpu.SetPC((ushort)(0xC000 | (slot << 8)));
    }

    private static void AssertRebooted(ICpu cpu)
    {
        byte valid = (byte)(cpu.Read8(PowerUpByte) ^ PowerUpXor);
        byte spoiled = (byte)(cpu.Read8(PowerUpByte) ^ SpoilXor);
        Assert.Multiple(() =>
        {
            Assert.That(cpu.Halted, Is.True);
            Assert.That(cpu.HaltReason, Is.EqualTo(HaltState.Stp));
            Assert.That(cpu.GetPC(), Is.EqualTo(RebootHaltPc), $"Halted at ${cpu.GetPC():X4}.");
            Assert.That(cpu.Read8(MarkerAddress), Is.EqualTo(MarkerValue));
            Assert.That(cpu.Read8(PowerUpCheck), Is.EqualTo(spoiled));
            Assert.That(cpu.Read8(PowerUpCheck), Is.Not.EqualTo(valid));
        });
    }

    private static void AssertWarmStart(ICpu cpu, int slot)
    {
        Assert.Multiple(() =>
        {
            Assert.That(cpu.Halted, Is.True);
            Assert.That(cpu.HaltReason, Is.EqualTo(HaltState.Stp));
            Assert.That(cpu.GetPC(), Is.EqualTo(WarmStartHaltPc), $"Halted at ${cpu.GetPC():X4}.");
            Assert.That(cpu.Read8(MarkerAddress), Is.EqualTo(MarkerValue));
            Assert.That(cpu.Read8(Csw), Is.EqualTo(Cout1Low));
            Assert.That(cpu.Read8((ushort)(Csw + 1)), Is.EqualTo(HookPage));
            Assert.That(cpu.Read8(Ksw), Is.EqualTo(KeyInLow));
            Assert.That(cpu.Read8((ushort)(Ksw + 1)), Is.EqualTo(HookPage));
            Assert.That(cpu.Read8((ushort)(0xC000 | (slot << 8) | BlockFirmwareImage.NonScanFailureOffset)), Is.EqualTo(0xAD));
            Assert.That(cpu.Read8(BellFlag), Is.EqualTo(1));
            AssertNoBootLine(cpu, slot);
        });
    }

    private static void AssertNoBootLine(ICpu cpu, int slot)
    {
        const string text = "NO BOOT VOLUME FOUND";
        int printed = BlockFirmwareImage.NoBootMessageLength - 1;
        ushort message = (ushort)((0xC000 | (slot << 8)) + BlockFirmwareImage.NoBootMessageOffset);
        Assert.That(text.Length + 1, Is.EqualTo(printed));
        for (int index = 0; index < text.Length; index++)
        {
            byte encoded = (byte)(text[index] | 0x80);
            Assert.That(cpu.Read8((ushort)(CoutBuffer + index)), Is.EqualTo(encoded), $"COUT[{index}]");
            Assert.That(cpu.Read8((ushort)(message + index)), Is.EqualTo(encoded));
        }

        Assert.That(cpu.Read8((ushort)(CoutBuffer + text.Length)), Is.EqualTo(0x8D));
        Assert.That(cpu.Read8((ushort)(message + text.Length)), Is.EqualTo(0x8D));
        Assert.That(cpu.Read8((ushort)(message + text.Length + 1)), Is.EqualTo(0x00));
    }

    private static void RunUntilHalt(IMachine machine)
    {
        ICpu cpu = machine.Cpu;
        for (int step = 0; step < 4096 && !cpu.Halted; step++)
        {
            machine.Step();
        }

        Assert.That(cpu.Halted, Is.True, $"Expected a halt, PC=${cpu.GetPC():X4}.");
    }

    private static void Poke(ICpu cpu, ushort address, params byte[] bytes)
    {
        for (int index = 0; index < bytes.Length; index++)
        {
            cpu.Poke8((ushort)(address + index), bytes[index]);
        }
    }

    private sealed class WarningSink(List<string> warnings) : ILogEventSink
    {
        public void Emit(LogEvent logEvent)
        {
            if (logEvent.Level == LogEventLevel.Warning)
            {
                warnings.Add(logEvent.RenderMessage());
            }
        }
    }
}