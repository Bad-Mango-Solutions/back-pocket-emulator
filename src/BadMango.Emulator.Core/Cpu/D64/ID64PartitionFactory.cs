// <copyright file="ID64PartitionFactory.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Milestone 1 callout that builds a partition machine from a profile name.
/// </summary>
public interface ID64PartitionFactory
{
    /// <summary>
    /// Builds a machine from the named profile.
    /// </summary>
    /// <param name="profileName">The machine-profile <c>name</c> field.</param>
    /// <param name="guestMode">The create-record guest <c>MODE</c>.</param>
    /// <returns>The created partition, or <see langword="null"/> when construction fails.</returns>
    ID64CreatedPartition? Create(string profileName, byte guestMode);
}