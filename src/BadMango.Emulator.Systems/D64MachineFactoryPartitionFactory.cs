// <copyright file="D64MachineFactoryPartitionFactory.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Systems;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Interfaces;
using BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Milestone 1 <c>Create</c> callout that builds a machine from a profile through <see cref="MachineFactory"/>.
/// </summary>
public sealed class D64MachineFactoryPartitionFactory : ID64PartitionFactory
{
    private readonly IMachineProfileLoader profileLoader;
    private readonly ProfilePathResolver? pathResolver;

    /// <summary>
    /// Initializes a new instance of the <see cref="D64MachineFactoryPartitionFactory"/> class.
    /// </summary>
    /// <param name="profileLoader">The profile loader.</param>
    /// <param name="pathResolver">Optional path resolver for profile ROM files.</param>
    public D64MachineFactoryPartitionFactory(
        IMachineProfileLoader profileLoader,
        ProfilePathResolver? pathResolver = null)
    {
        ArgumentNullException.ThrowIfNull(profileLoader);
        this.profileLoader = profileLoader;
        this.pathResolver = pathResolver;
    }

    /// <inheritdoc />
    public ID64CreatedPartition? Create(string profileName, byte guestMode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileName);
        _ = guestMode;
        MachineProfile? profile = profileLoader.LoadProfile(profileName);
        if (profile is null)
        {
            return null;
        }

        try
        {
            IMachine machine = MachineFactory.CreateMachine(profile, pathResolver);
            return new D64CreatedPartition(machine);
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }
}