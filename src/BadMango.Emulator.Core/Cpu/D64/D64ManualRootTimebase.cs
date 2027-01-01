// <copyright file="D64ManualRootTimebase.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Root timebase whose value is advanced by the owner. Tests use this to fire timers.
/// </summary>
public sealed class D64ManualRootTimebase : ID64RootTimebase
{
    /// <inheritdoc />
    public ulong NowNanoseconds { get; private set; }

    /// <summary>
    /// Sets the current root time.
    /// </summary>
    /// <param name="nowNanoseconds">The new root time in nanoseconds.</param>
    public void SetNow(ulong nowNanoseconds) => NowNanoseconds = nowNanoseconds;

    /// <summary>
    /// Advances the current root time.
    /// </summary>
    /// <param name="deltaNanoseconds">The nanoseconds to add.</param>
    public void Advance(ulong deltaNanoseconds) => NowNanoseconds += deltaNanoseconds;
}