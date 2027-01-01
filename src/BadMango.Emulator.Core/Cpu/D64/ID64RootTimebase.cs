// <copyright file="ID64RootTimebase.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Root timebase used by the D64 hypervisor. One unit is one nanosecond of root time.
/// </summary>
public interface ID64RootTimebase
{
    /// <summary>
    /// Gets the current root time in nanoseconds.
    /// </summary>
    ulong NowNanoseconds { get; }
}