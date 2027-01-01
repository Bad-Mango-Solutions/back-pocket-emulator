// <copyright file="D64PartitionRunState.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Partition run states from host-architecture §2.
/// </summary>
public enum D64PartitionRunState : byte
{
    /// <summary>The partition exists, power is off, and it is not executing.</summary>
    Created = 0,

    /// <summary>Power is on and the partition is executing.</summary>
    Running = 1,

    /// <summary>Power is on and execution is stopped at an instruction boundary.</summary>
    Paused = 2,

    /// <summary>Power is on and the guest CPU is not executing.</summary>
    Stopped = 3,

    /// <summary>A fault in this partition was contained. Power stays on.</summary>
    Faulted = 4,

    /// <summary>The partition is gone.</summary>
    Destroyed = 5,
}