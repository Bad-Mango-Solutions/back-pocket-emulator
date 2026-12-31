// <copyright file="DeviceFactoryRegistryTestSetup.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Tests;

using BadMango.Emulator.Core.Configuration;

/// <summary>
/// Shared base profile used by <see cref="MachineFactoryTests"/>.
/// </summary>
internal static class DeviceFactoryRegistryTestSetup
{
    /// <summary>
    /// Creates the base 16-bit 65C02 profile with 64 KB of RAM.
    /// </summary>
    /// <returns>The base test profile.</returns>
    internal static MachineProfile CreateBaseTestProfile()
    {
        return new()
        {
            Name = "test-65c02",
            DisplayName = "Test 65C02",
            Cpu = new() { Type = "65C02" },
            AddressSpace = 16,
            Memory = new()
            {
                Physical =
                [
                    new()
                    {
                        Name = "main-ram-64k",
                        Size = "0x10000",
                        Fill = "0x00",
                    },
                ],
                Regions =
                [
                    new()
                    {
                        Name = "main-ram",
                        Type = "ram",
                        Start = "0x0000",
                        Size = "0x10000",
                        Permissions = "rwx",
                        Source = "main-ram-64k",
                        SourceOffset = "0x0000",
                    },
                ],
            },
        };
    }
}