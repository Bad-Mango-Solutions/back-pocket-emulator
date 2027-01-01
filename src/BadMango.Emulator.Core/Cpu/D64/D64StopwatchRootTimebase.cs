// <copyright file="D64StopwatchRootTimebase.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

using System.Diagnostics;

/// <summary>
/// Root timebase that reports elapsed host time in nanoseconds.
/// </summary>
public sealed class D64StopwatchRootTimebase : ID64RootTimebase
{
    private readonly long startTimestamp = Stopwatch.GetTimestamp();

    /// <inheritdoc />
    public ulong NowNanoseconds
    {
        get
        {
            TimeSpan elapsed = Stopwatch.GetElapsedTime(startTimestamp);
            return (ulong)elapsed.Ticks * 100UL;
        }
    }
}