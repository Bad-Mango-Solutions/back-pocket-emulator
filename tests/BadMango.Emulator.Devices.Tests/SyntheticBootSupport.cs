// <copyright file="SyntheticBootSupport.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Cpu;
using BadMango.Emulator.Core.Interfaces.Cpu;
using BadMango.Emulator.Debug.Abstractions;
using BadMango.Emulator.Storage;

/// <summary>
/// Builds synthetic block-0 boot programs and asserts a clean-room slot-ROM boot reaches <c>$0801</c> and stops on <c>STP</c>.
/// </summary>
internal static class SyntheticBootSupport
{
    /// <summary>The address the boot stub enters after it loads block 0.</summary>
    public const ushort BootEntry = 0x0801;

    /// <summary>The address where the synthetic boot program stores its marker.</summary>
    public const ushort BootMarkerAddress = 0x0240;

    /// <summary>The <c>STP</c> opcode.</summary>
    public const byte StpOpcode = 0xDB;

    private const int MaxSteps = 4096;

    /// <summary>The cycle budget for each session run in the session-driven boot check.</summary>
    private const ulong RunCycleBudget = 1_000_000;

    /// <summary>
    /// An address in the interrupt-vector page that the synthetic boot program never executes,
    /// so a run to it ends only when the CPU halts or the budget runs out.
    /// </summary>
    private const uint NeverReachedAddress = 0xFFFF;

    /// <summary>
    /// Writes a block image whose block 0, starting at offset 1, is <c>LDA #marker</c>, <c>STA $0240</c>, <c>STP</c>.
    /// </summary>
    /// <param name="root">The temp directory that receives the image.</param>
    /// <param name="name">The image file name.</param>
    /// <param name="blockCount">The image size in 512-byte blocks.</param>
    /// <param name="marker">The marker byte the boot program stores.</param>
    /// <returns>The path of the written image.</returns>
    public static string WriteSyntheticBootBlockImage(string root, string name, int blockCount, byte marker)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(blockCount, 1);
        var image = new byte[blockCount * BlockDriveMediaSizes.BlockSize];
        image[1] = 0xA9;
        image[2] = marker;
        image[3] = 0x8D;
        image[4] = (byte)(BootMarkerAddress & 0xFF);
        image[5] = (byte)(BootMarkerAddress >> 8);
        image[6] = StpOpcode;
        string path = Path.Join(root, name);
        File.WriteAllBytes(path, image);
        return path;
    }

    /// <summary>
    /// Sets PC to the card's <c>$Cn00</c>, runs until <c>$0801</c>, checks X = <c>slot &lt;&lt; 4</c>, then runs until the CPU halts
    /// and checks that it stopped on <c>STP</c> after the marker store.
    /// </summary>
    /// <param name="machine">The powered machine.</param>
    /// <param name="slot">The slot of the block card under test.</param>
    /// <param name="marker">The marker byte the synthetic block-0 program stores at <see cref="BootMarkerAddress"/>.</param>
    public static void AssertSyntheticBoot(IMachine machine, int slot, byte marker)
    {
        ICpu cpu = machine.Cpu;
        Assert.That(RunBootToEntry(machine, slot), Is.True, "Boot did not reach $0801.");
        Assert.That(cpu.Registers.X.GetByte(), Is.EqualTo((byte)(slot << 4)));

        RunUntilHalt(machine);
        Assert.Multiple(() =>
        {
            Assert.That(cpu.Halted, Is.True);
            Assert.That(cpu.HaltReason, Is.EqualTo(HaltState.Stp));
            Assert.That(cpu.GetPC(), Is.EqualTo((uint)(BootEntry + 6)));
            Assert.That(cpu.Read8(BootMarkerAddress), Is.EqualTo(marker));
        });
    }

    /// <summary>
    /// Runs a synthetic boot through <see cref="IDebugSession"/> and checks the register,
    /// marker, and halt state through the session.
    /// </summary>
    /// <param name="machine">The powered machine.</param>
    /// <param name="session">The debug session attached to the machine.</param>
    /// <param name="slot">The slot of the block card under test.</param>
    /// <param name="marker">The marker byte the synthetic block-0 program stores.</param>
    /// <remarks>
    /// <see cref="IDebugSession"/> has no API that sets the program counter, so the boot starts by
    /// setting PC to the card's <c>$Cn00</c> on the machine CPU. Running, and every check of PC,
    /// X, the marker, and the halt, go through the session.
    /// </remarks>
    public static void AssertSyntheticBoot(IMachine machine, IDebugSession session, int slot, byte marker)
    {
        ArgumentNullException.ThrowIfNull(session);
        machine.Cpu.SetPC((ushort)(0xC000 | (slot << 8)));
        RunResult toEntry = session.RunUntil(
            new RunCondition(RunConditionKind.ProgramCounter, Address: BootEntry),
            new RunBudget(RunCycleBudget));
        RegisterSnapshot atEntry = session.GetRegisters();
        Assert.Multiple(() =>
        {
            Assert.That(toEntry.StopReason, Is.EqualTo(StopReason.Breakpoint), "Boot did not reach $0801.");
            Assert.That(atEntry.ProgramCounter, Is.EqualTo((ulong)BootEntry), "Boot did not reach $0801.");
            Assert.That(atEntry.XRegister, Is.EqualTo((ulong)(slot << 4)));
        });

        // No condition can match, so this run ends only when the CPU halts or the budget runs out.
        RunResult halted = session.RunUntil(
            new RunCondition(RunConditionKind.ProgramCounter, Address: NeverReachedAddress),
            new RunBudget(RunCycleBudget));
        Assert.Multiple(() =>
        {
            Assert.That(halted.StopReason, Is.EqualTo(StopReason.Halted), "Boot program did not stop the CPU.");
            Assert.That(halted.Message, Does.Contain(nameof(HaltState.Stp)), "CPU did not stop on STP.");
            Assert.That(session.GetRegisters().ProgramCounter, Is.EqualTo((ulong)(BootEntry + 6)));
            Assert.That(session.ReadMemory(BootMarkerAddress, 1).Data[0], Is.EqualTo(marker));
        });
    }

    /// <summary>
    /// Sets PC to the card's <c>$Cn00</c> and steps until PC reaches <c>$0801</c> or the CPU halts.
    /// </summary>
    /// <param name="machine">The powered machine.</param>
    /// <param name="slot">The slot of the block card under test.</param>
    /// <returns><see langword="true"/> when PC reached <c>$0801</c>; <see langword="false"/> when the CPU halted first.</returns>
    public static bool RunBootToEntry(IMachine machine, int slot)
    {
        ICpu cpu = machine.Cpu;
        cpu.SetPC((ushort)(0xC000 | (slot << 8)));
        for (int step = 0; step < MaxSteps; step++)
        {
            if (cpu.GetPC() == BootEntry)
            {
                return true;
            }

            if (cpu.Halted)
            {
                return false;
            }

            machine.Step();
        }

        Assert.Fail($"Boot did not reach $0801 or halt within {MaxSteps} steps.");
        return false;
    }

    private static void RunUntilHalt(IMachine machine)
    {
        ICpu cpu = machine.Cpu;
        for (int step = 0; step < MaxSteps && !cpu.Halted; step++)
        {
            machine.Step();
        }

        Assert.That(cpu.Halted, Is.True, "Expected CPU to halt.");
    }
}