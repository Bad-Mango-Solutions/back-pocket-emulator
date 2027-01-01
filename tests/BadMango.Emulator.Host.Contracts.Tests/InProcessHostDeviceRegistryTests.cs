// <copyright file="InProcessHostDeviceRegistryTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Contracts.Tests;

using BadMango.Emulator.Devices;
using BadMango.Emulator.Host;

/// <summary>
/// The in-process host builds machines from the transport registry.
/// </summary>
[TestFixture]
public sealed class InProcessHostDeviceRegistryTests
{
    /// <summary>
    /// Two sessions share registry A, overlay rebuild invokes the factory again,
    /// and a default transport does not use registry A.
    /// </summary>
    /// <returns>The test task.</returns>
    [Test]
    public async Task Transport_WithRegistryA_InvokesFactoryAcrossSessionsAndOverlay()
    {
        string libraryRoot = Path.Join(Path.GetTempPath(), "bpe-host-registry-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(libraryRoot);
        try
        {
            int invocations = 0;
            var registryA = new DeviceFactoryRegistry();
            registryA.RegisterMotherboardDeviceFactory(
                "test-device",
                builder =>
                {
                    invocations++;
                    return registryA.MotherboardDeviceFactories["prodos-clock"](builder);
                });

            var transport = new InProcessHostTransport(libraryRoot, registryA);
            using InProcessHostSession session1 = transport.Connect(HostApi.Version);
            using InProcessHostSession session2 = transport.Connect(HostApi.Version);
            string profileJson = BootProfile.WithExtra(
                "\"devices\": {\"motherboard\": [{\"type\": \"test-device\", \"name\": \"Test\", \"enabled\": true}]}");
            session1.Control.UpsertProfile(new HostProfileDocument(BootProfile.Id, "Boot ROM Test", profileJson));
            session2.Control.UpsertProfile(new HostProfileDocument(BootProfile.Id, "Boot ROM Test", profileJson));

            MachineId id1 = session1.Control.CreateInstance(new HostInstanceSpec("One", BootProfile.Id, CpuSummary: "65C02"));
            session2.Control.CreateInstance(new HostInstanceSpec("Two", BootProfile.Id, CpuSummary: "65C02"));
            Assert.That(invocations, Is.EqualTo(2));

            session1.Control.SetInstanceOverlay(id1, "{\"cpu\":{}}");
            await session1.Control.PowerOnAsync(id1);
            Assert.That(invocations, Is.EqualTo(3));

            using InProcessHostSession defaultSession = new InProcessHostTransport(libraryRoot).Connect(HostApi.Version);
            defaultSession.Control.UpsertProfile(new HostProfileDocument(BootProfile.Id, "Boot ROM Test", profileJson));
            InvalidOperationException defaultEx = Assert.Throws<InvalidOperationException>(() =>
                defaultSession.Control.CreateInstance(new HostInstanceSpec("Default", BootProfile.Id, CpuSummary: "65C02")))!;
            Assert.That(defaultEx.Message, Does.Contain("test-device"));
            Assert.That(invocations, Is.EqualTo(3));
        }
        finally
        {
            Directory.Delete(libraryRoot, recursive: true);
        }
    }
}