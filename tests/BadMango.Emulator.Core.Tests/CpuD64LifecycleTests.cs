// <copyright file="CpuD64LifecycleTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Tests;

using BadMango.Emulator.Core.Cpu;
using BadMango.Emulator.Emulation.Cpu;
using BadMango.Emulator.Tests.TestHelpers;

/// <summary>
/// Reset, dispose, firmware-memory load and allocation tests for <see cref="CpuD64"/>.
/// </summary>
[TestFixture]
public sealed class CpuD64LifecycleTests
{
    /// <summary>
    /// Reset restores the firmware boot state and loads <c>PC</c> from vector 0.
    /// </summary>
    [Test]
    public void Reset_RestoresFirmwareBootState()
    {
        using var context = new CpuD64TestContext(CpuD64TestContext.Form1(2, 0, 0, 7));
        context.Cpu.Step();
        context.Cpu.Reset();
        D64CpuSnapshot snapshot = context.Cpu.CaptureSnapshot();
        Assert.Multiple(() =>
        {
            Assert.That(context.Cpu.PC, Is.EqualTo(0x1040UL));
            Assert.That(context.Cpu.SP, Is.EqualTo(0xC0000UL));
            Assert.That(context.Cpu.P, Is.EqualTo(D64Constants.InterruptDisableFlag));
            Assert.That(context.Cpu.SR, Is.EqualTo((ushort)PrivilegeLevel.Hypervisor));
            Assert.That(context.Cpu.MODE, Is.Zero);
            Assert.That(context.Cpu.VBAR, Is.Zero);
            Assert.That(context.Cpu.PTBR, Is.Zero);
            Assert.That(context.Cpu.ASID, Is.Zero);
            Assert.That(context.Cpu.FAR, Is.Zero);
            Assert.That(context.Cpu.FSC, Is.Zero);
            Assert.That(context.Cpu.A, Is.Zero);
            Assert.That(snapshot.Mode, Is.Zero);
            Assert.That(snapshot.Privilege, Is.EqualTo(PrivilegeLevel.Hypervisor));
            Assert.That(snapshot.Sp, Is.EqualTo(0xC0000UL));
            Assert.That(context.Cpu.RootTicks, Is.EqualTo(context.BootRootTicks));
        });
    }

    /// <summary>
    /// Disposing twice succeeds, and <c>Step</c> after disposal throws <see cref="ObjectDisposedException"/>.
    /// </summary>
    [Test]
    public void Dispose_IsIdempotent_AndStepThrowsAfterDispose()
    {
        var memory = new D64FirmwareMemory();
        var cpu = new CpuD64(memory);
        cpu.Dispose();
        cpu.Dispose();
        Assert.Throws<ObjectDisposedException>(() => cpu.Step());
        Assert.Throws<ObjectDisposedException>(() => cpu.Reset());
    }

    /// <summary>
    /// <see cref="D64FirmwareMemory.Load"/> rejects an illegal length and leaves memory unchanged.
    /// </summary>
    [Test]
    public void Load_RejectsIllegalLengthAndLeavesMemoryUnchanged()
    {
        var memory = new D64FirmwareMemory();
        Assert.That(memory.DebugPoke(0x1000, [0x11]), Is.True);
        Assert.Throws<ArgumentException>(() => memory.Load(new byte[63]));
        Span<byte> peek = stackalloc byte[1];
        Assert.That(memory.DebugPeek(0x1000, peek), Is.True);
        byte observed = peek[0];
        Assert.Multiple(() =>
        {
            Assert.That(observed, Is.EqualTo(0x11));
            Assert.That(memory.Generation, Is.Zero);
        });
    }

    /// <summary>
    /// A successful load copies vectors to <c>0x0000</c> and increments <c>Generation</c>.
    /// </summary>
    [Test]
    public void Load_CopiesVectorsAndIncrementsGeneration()
    {
        using var context = new CpuD64TestContext([]);
        Assert.Multiple(() =>
        {
            Assert.That(context.Peek64(0), Is.EqualTo(0x1040UL));
            Assert.That(context.Peek64(8), Is.EqualTo(0x3100UL));
            Assert.That(context.Peek64(32), Is.EqualTo(0x3400UL));
            Assert.That(context.Memory.Generation, Is.EqualTo(1UL));
        });
    }

    /// <summary>
    /// After warm-up, 10,000 native <c>NOP</c> instructions allocate zero managed bytes.
    /// </summary>
    [Test]
    public void Nop_AllocatesZeroBytes_For10000InstructionsAfterWarmup()
    {
        var nops = new byte[32];
        using var context = new CpuD64TestContext(nops);
        for (int i = 0; i < 10000; i++)
        {
            context.Cpu.Step();
        }

        context.Cpu.Reset();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10000; i++)
        {
            context.Cpu.Step();
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.That(allocated, Is.Zero);
        Assert.That(context.Cpu.PC, Is.EqualTo(CpuD64TestContext.CodeAddress + 20000));
    }
}