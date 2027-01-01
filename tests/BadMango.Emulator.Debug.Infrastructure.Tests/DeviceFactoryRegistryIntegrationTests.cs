// <copyright file="DeviceFactoryRegistryIntegrationTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Tests;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Systems;

/// <summary>
/// Machine construction uses the supplied <see cref="DeviceFactoryRegistry"/>.
/// </summary>
[TestFixture]
public sealed class DeviceFactoryRegistryIntegrationTests
{
    /// <summary>
    /// Each three-parameter factory method builds the default profile with registry A
    /// and invokes A's test-device factory once.
    /// </summary>
    [Test]
    public void MachineFactory_WithRegistryA_InvokesTestDeviceFactory()
    {
        MachineProfile profile = DeviceFactoryRegistryTestSetup.CreateDefaultTestProfile();
        var invocations = new DeviceFactoryRegistryTestSetup.InvocationCounter();
        DeviceFactoryRegistry registryA = DeviceFactoryRegistryTestSetup.CreateRegistryWithTestDevice(invocations);

        MachineFactory.CreateSystem(profile, null, registryA);
        Assert.That(invocations.Count, Is.EqualTo(1));

        invocations.Count = 0;
        var debug = MachineFactory.CreateDebugSystem(profile, null, registryA);
        Assert.That(invocations.Count, Is.EqualTo(1));
        debug.Machine.Dispose();

        invocations.Count = 0;
        using IMachine machine = MachineFactory.CreateMachine(profile, null, registryA);
        Assert.That(invocations.Count, Is.EqualTo(1));
    }

    /// <summary>
    /// Registry B does not invoke registry A's factory, and building the
    /// <c>test-device</c> profile fails because B has no factory for that type.
    /// </summary>
    [Test]
    public void MachineFactory_WithRegistryB_DoesNotInvokeRegistryAFactory()
    {
        MachineProfile profile = DeviceFactoryRegistryTestSetup.CreateDefaultTestProfile();
        var invocations = new DeviceFactoryRegistryTestSetup.InvocationCounter();
        DeviceFactoryRegistry registryA = DeviceFactoryRegistryTestSetup.CreateRegistryWithTestDevice(invocations);
        var registryB = new DeviceFactoryRegistry();

        InvalidOperationException systemEx = Assert.Throws<InvalidOperationException>(() =>
            MachineFactory.CreateSystem(profile, null, registryB))!;
        InvalidOperationException debugEx = Assert.Throws<InvalidOperationException>(() =>
            MachineFactory.CreateDebugSystem(profile, null, registryB))!;
        InvalidOperationException machineEx = Assert.Throws<InvalidOperationException>(() =>
            MachineFactory.CreateMachine(profile, null, registryB))!;

        Assert.Multiple(() =>
        {
            Assert.That(systemEx.Message, Does.Contain("test-device"));
            Assert.That(debugEx.Message, Does.Contain("test-device"));
            Assert.That(machineEx.Message, Does.Contain("test-device"));
            Assert.That(invocations.Count, Is.Zero);
            Assert.That(registryA.MotherboardDeviceFactories, Does.ContainKey("test-device"));
        });
    }

    /// <summary>
    /// A null registry is rejected by each three-parameter overload.
    /// </summary>
    [Test]
    public void MachineFactory_NullRegistry_ThrowsArgumentNullException()
    {
        MachineProfile profile = DeviceFactoryRegistryTestSetup.CreateDefaultTestProfile();

        Assert.Multiple(() =>
        {
            Assert.Throws<ArgumentNullException>(() => MachineFactory.CreateSystem(profile, null, null!));
            Assert.Throws<ArgumentNullException>(() => MachineFactory.CreateDebugSystem(profile, null, null!));
            Assert.Throws<ArgumentNullException>(() => MachineFactory.CreateMachine(profile, null, null!));
        });
    }
}