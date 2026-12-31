// <copyright file="DeviceFactoryRegistryTestSetup.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Tests;

using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Devices;

/// <summary>
/// Shared profile and registry setup for device-factory registry integration tests.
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

    /// <summary>
    /// Creates the default 16-bit 65C02 profile with one enabled <c>test-device</c>.
    /// </summary>
    /// <returns>The test profile.</returns>
    internal static MachineProfile CreateDefaultTestProfile()
    {
        MachineProfile profile = CreateBaseTestProfile();
        profile.Devices = new()
        {
            Motherboard =
            [
                new()
                {
                    Type = "test-device",
                    Name = "Test",
                    Enabled = true,
                },
            ],
        };
        return profile;
    }

    /// <summary>
    /// Creates a registry whose <c>test-device</c> factory delegates to <c>prodos-clock</c>
    /// and increments <paramref name="invocations"/>.
    /// </summary>
    /// <param name="invocations">The invocation counter incremented by the test factory.</param>
    /// <returns>The registry.</returns>
    internal static DeviceFactoryRegistry CreateRegistryWithTestDevice(InvocationCounter invocations)
    {
        ArgumentNullException.ThrowIfNull(invocations);
        var registry = new DeviceFactoryRegistry();
        registry.RegisterMotherboardDeviceFactory(
            "test-device",
            builder =>
            {
                invocations.Count++;
                return registry.MotherboardDeviceFactories["prodos-clock"](builder);
            });
        return registry;
    }

    /// <summary>
    /// Counts how many times the test-device factory ran.
    /// </summary>
    internal sealed class InvocationCounter
    {
        /// <summary>
        /// Gets or sets the number of factory invocations.
        /// </summary>
        internal int Count { get; set; }
    }
}