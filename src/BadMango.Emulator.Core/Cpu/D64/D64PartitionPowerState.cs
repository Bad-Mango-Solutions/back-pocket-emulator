// <copyright file="D64PartitionPowerState.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Partition power states from host-architecture §2.
/// </summary>
public enum D64PartitionPowerState : byte
{
    /// <summary>Power is off.</summary>
    Off = 0,

    /// <summary>Power is on.</summary>
    On = 1,

    /// <summary>Shut Down has been accepted and power is not off yet.</summary>
    ShuttingDown = 2,
}