// <copyright file="D64CpuSnapshot.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Side-effect-free snapshot of D64 architectural state for debug views and partition snapshots.
/// </summary>
internal readonly struct D64CpuSnapshot
{
    /// <summary>
    /// Initializes a new instance of the <see cref="D64CpuSnapshot"/> struct.
    /// </summary>
    /// <param name="mode">The stored <c>MODE</c> value.</param>
    /// <param name="privilege">The running privilege.</param>
    /// <param name="registers">The general registers <c>R0</c>–<c>R15</c>.</param>
    /// <param name="pc">The program counter.</param>
    /// <param name="p">The status register.</param>
    /// <param name="sr">The system register.</param>
    /// <param name="ptbr">The page-table base.</param>
    /// <param name="asid">The address-space id.</param>
    /// <param name="vbar">The vector base.</param>
    /// <param name="far">The faulting address.</param>
    /// <param name="fsc">The fault status.</param>
    public D64CpuSnapshot(
        byte mode,
        PrivilegeLevel privilege,
        ulong[] registers,
        ulong pc,
        ushort p,
        ushort sr,
        ulong ptbr,
        ushort asid,
        ulong vbar,
        ulong far,
        ulong fsc)
    {
        Mode = mode;
        Privilege = privilege;
        Registers = registers;
        Pc = pc;
        P = p;
        Sr = sr;
        Ptbr = ptbr;
        Asid = asid;
        Vbar = vbar;
        Far = far;
        Fsc = fsc;
    }

    /// <summary>Gets the stored <c>MODE</c> value.</summary>
    public byte Mode { get; }

    /// <summary>Gets the running privilege.</summary>
    public PrivilegeLevel Privilege { get; }

    /// <summary>Gets a copy of <c>R0</c>–<c>R15</c>.</summary>
    public ulong[] Registers { get; }

    /// <summary>Gets the program counter.</summary>
    public ulong Pc { get; }

    /// <summary>Gets the status register.</summary>
    public ushort P { get; }

    /// <summary>Gets the system register.</summary>
    public ushort Sr { get; }

    /// <summary>Gets the page-table base.</summary>
    public ulong Ptbr { get; }

    /// <summary>Gets the address-space id.</summary>
    public ushort Asid { get; }

    /// <summary>Gets the vector base.</summary>
    public ulong Vbar { get; }

    /// <summary>Gets the faulting address.</summary>
    public ulong Far { get; }

    /// <summary>Gets the fault status.</summary>
    public ulong Fsc { get; }

    /// <summary>Gets <c>A</c>, the alias of <c>R0</c>.</summary>
    public ulong A => Registers[0];

    /// <summary>Gets <c>X</c>, the alias of <c>R1</c>.</summary>
    public ulong X => Registers[1];

    /// <summary>Gets <c>Y</c>, the alias of <c>R2</c>.</summary>
    public ulong Y => Registers[2];

    /// <summary>Gets <c>D</c>, the alias of <c>R3</c>.</summary>
    public ulong D => Registers[3];

    /// <summary>Gets <c>SP</c>, the alias of <c>R15</c>.</summary>
    public ulong Sp => Registers[15];
}