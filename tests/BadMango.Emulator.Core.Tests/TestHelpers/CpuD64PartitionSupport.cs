// <copyright file="CpuD64PartitionSupport.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Tests.TestHelpers;

using System.Buffers.Binary;

using BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Shared guest-partition setup for <see cref="CpuD64"/> tests.
/// </summary>
internal static class CpuD64PartitionSupport
{
    /// <summary>Default guest program counter used by partition tests.</summary>
    public const ushort GuestPc = 0x1000;

    /// <summary>
    /// Creates a firmware fixture with unexpected-vector loop stubs.
    /// </summary>
    /// <param name="code">Instruction bytes placed at the firmware code address.</param>
    /// <returns>The loaded fixture.</returns>
    public static CpuD64TestContext CreateContext(byte[] code)
    {
        var context = new CpuD64TestContext(code);
        InstallLoopStub(context, 0x3100, 1);
        InstallLoopStub(context, 0x3200, 2);
        InstallLoopStub(context, 0x3300, 3);
        InstallLoopStub(context, 0x3400, 4);
        InstallLoopStub(context, 0x3500, 5);
        InstallLoopStub(context, 0x3600, 6);
        InstallLoopStub(context, 0x3700, 7);
        return context;
    }

    /// <summary>
    /// Writes a looping unexpected-vector stub at one handler address.
    /// </summary>
    /// <param name="context">The firmware fixture.</param>
    /// <param name="address">The handler address.</param>
    /// <param name="vector">The vector index recorded by the stub.</param>
    public static void InstallLoopStub(CpuD64TestContext context, ulong address, int vector)
    {
        byte[] stub = CpuD64TestContext.Concat(
            CpuD64TestContext.Form1(2, 0, 0, (uint)vector),
            CpuD64TestContext.Form2(3, 1, CpuD64TestContext.DataAddress + (ulong)(8 * vector)),
            CpuD64TestContext.Form0(23, 0, 1),
            CpuD64TestContext.Form1(24, 0, 0, unchecked((uint)-6)));
        context.Poke(address, stub);
    }

    /// <summary>
    /// Installs a <c>RETX</c> Exit handler.
    /// </summary>
    /// <param name="context">The firmware fixture.</param>
    public static void InstallRetxHandler(CpuD64TestContext context) =>
        context.Poke(0x3300, CpuD64TestContext.Form0(41));

    /// <summary>
    /// Installs an <c>IRET</c> handler at one vector address.
    /// </summary>
    /// <param name="context">The firmware fixture.</param>
    /// <param name="address">The handler address.</param>
    public static void InstallIretHandler(CpuD64TestContext context, ulong address) =>
        context.Poke(address, CpuD64TestContext.Form0(45));

    /// <summary>
    /// Builds the firmware sequence that writes <c>MODE</c>, partition index and <c>ENTERG</c>.
    /// </summary>
    /// <param name="index">The partition index.</param>
    /// <param name="mode">The stored <c>MODE</c> value.</param>
    /// <returns>The instruction bytes.</returns>
    public static byte[] EnterPartition(ulong index, byte mode) =>
        CpuD64TestContext.Concat(
            CpuD64TestContext.Form1(2, 0, 0, mode),
            CpuD64TestContext.Form0(39, 8, 0),
            CpuD64TestContext.Form1(2, 1, 0, (uint)index),
            CpuD64TestContext.Form0(40, 0, 1));

    /// <summary>
    /// Steps the four firmware instructions that enter a guest.
    /// </summary>
    /// <param name="context">The firmware fixture.</param>
    public static void StepEnterG(CpuD64TestContext context)
    {
        context.Cpu.Step();
        context.Cpu.Step();
        context.Cpu.Step();
        context.Cpu.Step();
    }

    /// <summary>
    /// Attaches a reset 65C02 guest at the supplied <c>PC</c>.
    /// </summary>
    /// <param name="context">The firmware fixture.</param>
    /// <param name="guest">The guest machine.</param>
    /// <param name="index">The partition index.</param>
    /// <param name="pc">The guest <c>PC</c>.</param>
    /// <returns>The attached 65C02 state.</returns>
    public static D64Cpu65C02 AttachCpu65C02(CpuD64TestContext context, CpuD64GuestMachine guest, int index, ushort pc)
    {
        D64Cpu65C02 state = context.Cpu.CreateCpu65C02State(guest.Context);
        state.Cpu.Reset();
        context.Cpu.AttachCpu65C02Partition(index, state);
        WriteGuestPc(context.Cpu, index, pc);
        return state;
    }

    /// <summary>
    /// Writes a partition guest-state <c>PC</c>.
    /// </summary>
    /// <param name="cpu">The CPU.</param>
    /// <param name="index">The partition index.</param>
    /// <param name="pc">The guest <c>PC</c>.</param>
    public static void WriteGuestPc(CpuD64 cpu, int index, ulong pc)
    {
        var record = new byte[D64Constants.GuestStateRecordSize];
        cpu.CopyGuestStateRecord(index, record);
        WriteGuestPc(record, pc);
        cpu.WriteGuestStateRecord(index, record);
    }

    /// <summary>
    /// Writes a guest-state record <c>PC</c>.
    /// </summary>
    /// <param name="record">The 728-byte guest-state record.</param>
    /// <param name="pc">The guest <c>PC</c>.</param>
    public static void WriteGuestPc(byte[] record, ulong pc) =>
        BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(D64Constants.GuestStatePcOffset, 8), pc);

    /// <summary>
    /// Writes a guest-state record <c>SP</c>.
    /// </summary>
    /// <param name="cpu">The CPU.</param>
    /// <param name="index">The partition index.</param>
    /// <param name="sp">The guest <c>SP</c>.</param>
    public static void WriteGuestSp(CpuD64 cpu, int index, ulong sp)
    {
        var record = new byte[D64Constants.GuestStateRecordSize];
        cpu.CopyGuestStateRecord(index, record);
        BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(D64Constants.GuestStateSpOffset, 8), sp);
        cpu.WriteGuestStateRecord(index, record);
    }

    /// <summary>
    /// Copies instruction bytes into identity-mapped D64 guest memory.
    /// </summary>
    /// <param name="memory">The guest memory.</param>
    /// <param name="address">The guest address.</param>
    /// <param name="instruction">The instruction bytes.</param>
    public static void WriteD64(byte[] memory, int address, byte[] instruction) =>
        instruction.CopyTo(memory, address);
}