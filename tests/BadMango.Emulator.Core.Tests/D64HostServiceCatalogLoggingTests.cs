// <copyright file="D64HostServiceCatalogLoggingTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Tests;

using BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Catalog service names and registered-backend enumeration for the boot log.
/// </summary>
[TestFixture]
public sealed class D64HostServiceCatalogLoggingTests
{
    /// <summary>
    /// A registered catalog backend is listed after firmware-only services 10–12.
    /// </summary>
    [Test]
    public void EnumerateRegisteredBackends_IncludesRegisteredServiceAfterFirmwareServices()
    {
        var catalog = new D64HostServiceCatalog();
        catalog.Register(2, 0, new ClockBackend());

        IReadOnlyList<D64HostServiceCatalog.RegisteredBackend> backends = catalog.EnumerateRegisteredBackends();
        var services = new List<string>
        {
            "10:" + D64HostServiceCatalog.ServiceName(10),
            "11:" + D64HostServiceCatalog.ServiceName(11),
            "12:" + D64HostServiceCatalog.ServiceName(12),
        };
        foreach (D64HostServiceCatalog.RegisteredBackend backend in backends)
        {
            services.Add(backend.Service + ":" + D64HostServiceCatalog.ServiceName(backend.Service));
        }

        var devices = new List<string> { "12:Timer=D64StopwatchRootTimebase" };
        foreach (D64HostServiceCatalog.RegisteredBackend backend in backends)
        {
            devices.Add(backend.Service + ":" + backend.Operation + "=" + backend.BackendType);
        }

        Assert.Multiple(() =>
        {
            Assert.That(backends, Has.Count.EqualTo(1));
            Assert.That(backends[0].Service, Is.EqualTo(2));
            Assert.That(backends[0].Operation, Is.EqualTo(0));
            Assert.That(backends[0].BackendType, Is.EqualTo(nameof(ClockBackend)));
            Assert.That(
                D64LogFormat.ServicesLine(services, devices),
                Is.EqualTo("hypervisor services: services=[10:PartitionMemory,11:PartitionControl,12:HostControl,2:Clock] devices=[12:Timer=D64StopwatchRootTimebase,2:0=ClockBackend]"));
        });
    }

    private sealed class ClockBackend : ID64HostServiceBackend
    {
        public D64HvCallError Execute(D64HostServiceCall call) => D64HvCallError.None;
    }
}