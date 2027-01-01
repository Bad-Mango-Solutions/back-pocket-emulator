// <copyright file="ThrowingDestroyPartitionFactory.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Tests.TestHelpers;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Emulation.Cpu;
using BadMango.Emulator.Systems;

/// <summary>
/// Partition factory whose created partitions throw on destroy.
/// </summary>
internal sealed class ThrowingDestroyPartitionFactory : ID64PartitionFactory
{
    /// <inheritdoc />
    public ID64CreatedPartition? Create(string profileName, byte guestMode)
    {
        _ = guestMode;
        _ = profileName;
        MachineProfile profile = DeviceFactoryRegistryTestSetup.CreateBaseTestProfile();
        IMachine machine = MachineFactory.CreateMachine(profile);
        return new ThrowingCreatedPartition(machine);
    }
}