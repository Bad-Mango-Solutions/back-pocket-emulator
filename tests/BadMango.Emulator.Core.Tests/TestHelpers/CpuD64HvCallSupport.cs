// <copyright file="CpuD64HvCallSupport.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Tests.TestHelpers;

using System.Buffers.Binary;
using System.Text;

using BadMango.Emulator.Core.Cpu;
using BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Shared <c>HVCALL</c> fixture helpers.
/// </summary>
internal static class CpuD64HvCallSupport
{
    /// <summary>Firmware address of the create record.</summary>
    public const ulong CreateRecordAddress = 0xCA000;

    /// <summary>Firmware address of the profile name.</summary>
    public const ulong ProfileNameAddress = 0xCA100;

    /// <summary>Firmware address of guest-state and exit-frame records.</summary>
    public const ulong RecordAddress = 0xCB000;

    /// <summary>Firmware address of the trap-policy record.</summary>
    public const ulong PolicyAddress = 0xCC000;

    /// <summary>
    /// Creates a firmware fixture whose first instruction is <c>HVCALL</c>.
    /// </summary>
    /// <param name="hypervisor">The hypervisor to bind.</param>
    /// <returns>The loaded fixture.</returns>
    public static CpuD64TestContext CreateHvCallContext(D64Hypervisor hypervisor)
    {
        var memory = new D64FirmwareMemory();
        var cpu = new CpuD64(memory, hypervisor);
        var context = new CpuD64TestContext(cpu, memory, CpuD64TestContext.Form0(46));
        return context;
    }

    /// <summary>
    /// Creates a hypervisor with a manual timebase, recording receiver and optional factory.
    /// </summary>
    /// <param name="timebase">The manual timebase.</param>
    /// <param name="receiver">The recording receiver.</param>
    /// <param name="factory">The partition factory.</param>
    /// <returns>The hypervisor.</returns>
    public static D64Hypervisor CreateHypervisor(
        D64ManualRootTimebase timebase,
        RecordingHostNotificationReceiver receiver,
        ID64PartitionFactory? factory = null) =>
        new(timebase, factory, receiver);

    /// <summary>
    /// Executes one <c>HVCALL</c> with the supplied registers.
    /// </summary>
    /// <param name="context">The firmware fixture.</param>
    /// <param name="service">The service id.</param>
    /// <param name="operation">The operation id.</param>
    /// <param name="r2">Argument <c>R2</c>.</param>
    /// <param name="r3">Argument <c>R3</c>.</param>
    /// <param name="r4">Argument <c>R4</c>.</param>
    /// <param name="r5">Argument <c>R5</c>.</param>
    /// <param name="r6">Argument <c>R6</c>.</param>
    /// <param name="r7">Argument <c>R7</c>.</param>
    /// <returns>The step result.</returns>
    public static CpuStepResult Call(
        CpuD64TestContext context,
        ulong service,
        ulong operation,
        ulong r2 = 0,
        ulong r3 = 0,
        ulong r4 = 0,
        ulong r5 = 0,
        ulong r6 = 0,
        ulong r7 = 0)
    {
        context.Cpu.SetRegister(0, service);
        context.Cpu.SetRegister(1, operation);
        context.Cpu.SetRegister(2, r2);
        context.Cpu.SetRegister(3, r3);
        context.Cpu.SetRegister(4, r4);
        context.Cpu.SetRegister(5, r5);
        context.Cpu.SetRegister(6, r6);
        context.Cpu.SetRegister(7, r7);
        context.Poke(CpuD64TestContext.CodeAddress, CpuD64TestContext.Form0(46));
        context.Cpu.SetPc(CpuD64TestContext.CodeAddress);
        return context.Cpu.Step();
    }

    /// <summary>
    /// Writes a valid create record and profile name into firmware memory.
    /// </summary>
    /// <param name="context">The firmware fixture.</param>
    /// <param name="profileName">The profile name.</param>
    /// <param name="startPaused">Whether the partition starts paused.</param>
    public static void WriteCreateRecord(CpuD64TestContext context, string profileName, bool startPaused = false)
    {
        byte[] name = Encoding.UTF8.GetBytes(profileName);
        var record = new byte[D64Constants.CreateRecordSize];
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(0, 2), 1);
        record[2] = D64Constants.Mode65C02;
        record[3] = startPaused ? (byte)1 : (byte)0;
        record[4] = 1;
        record[5] = 1;
        BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(16, 8), ProfileNameAddress);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(24, 2), (ushort)name.Length);
        context.Poke(CreateRecordAddress, record);
        context.Poke(ProfileNameAddress, name);
    }

    /// <summary>
    /// Writes a valid guest-state record.
    /// </summary>
    /// <param name="context">The firmware fixture.</param>
    /// <param name="privilege">The guest privilege.</param>
    /// <param name="mode">The guest mode.</param>
    public static void WriteGuestStateRecord(CpuD64TestContext context, byte privilege, byte mode)
    {
        var record = new byte[D64Constants.GuestStateRecordSize];
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(0, 2), 1);
        record[D64Constants.GuestStateModeOffset] = mode;
        record[D64Constants.GuestStatePrivilegeOffset] = privilege;
        context.Poke(RecordAddress, record);
    }

    /// <summary>
    /// Writes a valid trap-policy record.
    /// </summary>
    /// <param name="context">The firmware fixture.</param>
    public static void WritePolicyRecord(CpuD64TestContext context)
    {
        var record = new byte[D64Constants.TrapPolicyRecordSize];
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(0, 2), 1);
        record[2] = 1;
        record[3] = 1;
        context.Poke(PolicyAddress, record);
    }
}