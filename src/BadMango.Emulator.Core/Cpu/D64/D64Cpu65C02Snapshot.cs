// <copyright file="D64Cpu65C02Snapshot.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Side-effect-free snapshot of a <see cref="D64Cpu65C02"/> state.
/// </summary>
internal readonly struct D64Cpu65C02Snapshot
{
    /// <summary>
    /// Initializes a new instance of the <see cref="D64Cpu65C02Snapshot"/> struct.
    /// </summary>
    /// <param name="mode">The stored 65C02 <c>MODE</c> value.</param>
    /// <param name="pc">The 65C02 program counter.</param>
    /// <param name="a">The 65C02 accumulator.</param>
    /// <param name="x">The 65C02 X index.</param>
    /// <param name="y">The 65C02 Y index.</param>
    /// <param name="s">The 65C02 stack pointer.</param>
    /// <param name="p">The 65C02 status byte, including bit 5.</param>
    public D64Cpu65C02Snapshot(byte mode, ushort pc, byte a, byte x, byte y, byte s, byte p)
    {
        Mode = mode;
        Pc = pc;
        A = a;
        X = x;
        Y = y;
        S = s;
        P = p;
    }

    /// <summary>Gets the stored 65C02 <c>MODE</c> value.</summary>
    public byte Mode { get; }

    /// <summary>Gets the 65C02 program counter.</summary>
    public ushort Pc { get; }

    /// <summary>Gets the 65C02 accumulator.</summary>
    public byte A { get; }

    /// <summary>Gets the 65C02 X index.</summary>
    public byte X { get; }

    /// <summary>Gets the 65C02 Y index.</summary>
    public byte Y { get; }

    /// <summary>Gets the 65C02 stack pointer.</summary>
    public byte S { get; }

    /// <summary>Gets the 65C02 status byte, including bit 5.</summary>
    public byte P { get; }
}