// <copyright file="TestPartitionFactory.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Tests.TestHelpers;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Emulation.Cpu;
using BadMango.Emulator.Systems;

/// <summary>
/// Partition factory that builds machines through <see cref="MachineFactory"/>.
/// </summary>
internal sealed class TestPartitionFactory : ID64PartitionFactory
{
    /// <summary>Gets the machines created by this factory.</summary>
    public List<IMachine> Machines { get; } = [];

    /// <inheritdoc />
    public ID64CreatedPartition? Create(string profileName, byte guestMode)
    {
        _ = guestMode;
        _ = profileName;
        MachineProfile profile = DeviceFactoryRegistryTestSetup.CreateBaseTestProfile();
        IMachine machine = MachineFactory.CreateMachine(profile);
        Machines.Add(machine);
        return new D64CreatedPartition(machine);
    }
}