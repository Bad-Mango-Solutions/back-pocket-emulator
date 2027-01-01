// <copyright file="UnknownProfileDeviceTypeTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Tests;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Cpu;
using BadMango.Emulator.Core.Interfaces.Cpu;
using BadMango.Emulator.Emulation.Cpu;
using BadMango.Emulator.Systems;

/// <summary>
/// Verifies that unknown motherboard device and slot-card types fail profile loading.
/// </summary>
[TestFixture]
public sealed class UnknownProfileDeviceTypeTests
{
    /// <summary>
    /// Verifies that an enabled motherboard device with an unregistered type fails
    /// and names the type and its index in <c>devices.motherboard</c>.
    /// </summary>
    [Test]
    public void FromProfile_EnabledUnknownMotherboardType_ThrowsNamingTypeAndIndex()
    {
        MachineProfile profile = CreateProfile(
            motherboard:
            [
                new() { Type = "known-device", Enabled = true },
                new() { Type = "missing-motherboard-type", Enabled = true },
            ]);

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() =>
            CreateBuilder()
                .RegisterMotherboardDeviceFactory("known-device", _ => new FakeMotherboardDevice())
                .FromProfile(profile))!;

        Assert.Multiple(() =>
        {
            Assert.That(ex.Message, Does.Contain("missing-motherboard-type"));
            Assert.That(ex.Message, Does.Contain("devices.motherboard[1]"));
        });
    }

    /// <summary>
    /// Verifies that an enabled slot card with an unregistered type fails
    /// and names the type and slot number.
    /// </summary>
    [Test]
    public void FromProfile_EnabledUnknownSlotType_ThrowsNamingTypeAndSlot()
    {
        MachineProfile profile = CreateProfile(
            slots:
            [
                new() { Slot = 4, Type = "missing-slot-type" },
            ]);

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() =>
            CreateBuilder().FromProfile(profile))!;

        Assert.Multiple(() =>
        {
            Assert.That(ex.Message, Does.Contain("missing-slot-type"));
            Assert.That(ex.Message, Does.Contain("slot 4"));
        });
    }

    /// <summary>
    /// Verifies that a disabled motherboard entry with an unregistered type still builds
    /// and does not invoke a factory for that type.
    /// </summary>
    [Test]
    public void FromProfile_DisabledUnknownMotherboardType_BuildsWithoutFactoryLookup()
    {
        int factoryInvocations = 0;
        MachineProfile profile = CreateProfile(
            motherboard:
            [
                new() { Type = "host-optional-device", Enabled = false },
            ]);

        using IMachine machine = CreateBuilder()
            .RegisterMotherboardDeviceFactory(
                "host-optional-device",
                _ =>
                {
                    factoryInvocations++;
                    throw new InvalidOperationException("Disabled motherboard factory was invoked.");
                })
            .FromProfile(profile)
            .Build();

        Assert.Multiple(() =>
        {
            Assert.That(machine.Cpu, Is.Not.Null);
            Assert.That(factoryInvocations, Is.EqualTo(0));
        });
    }

    /// <summary>
    /// Verifies that a disabled unregistered motherboard type still builds when no factory exists.
    /// </summary>
    [Test]
    public void FromProfile_DisabledUnregisteredMotherboardType_Builds()
    {
        MachineProfile profile = CreateProfile(
            motherboard:
            [
                new() { Type = "unregistered-disabled-device", Enabled = false },
            ]);

        using IMachine machine = CreateBuilder().FromProfile(profile).Build();

        Assert.That(machine.Cpu, Is.Not.Null);
    }

    /// <summary>
    /// Verifies that <see cref="MachineFactory.CreateMachine(MachineProfile, ProfilePathResolver?)"/>
    /// fails for an enabled unknown motherboard device type.
    /// </summary>
    [Test]
    public void MachineFactory_EnabledUnknownMotherboardType_ThrowsNamingTypeAndIndex()
    {
        MachineProfile profile = CreateProfile(
            motherboard:
            [
                new() { Type = "missing-motherboard-type", Enabled = true },
            ]);

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() =>
            MachineFactory.CreateMachine(profile))!;

        Assert.Multiple(() =>
        {
            Assert.That(ex.Message, Does.Contain("missing-motherboard-type"));
            Assert.That(ex.Message, Does.Contain("devices.motherboard[0]"));
        });
    }

    /// <summary>
    /// Verifies that <see cref="MachineFactory.CreateMachine(MachineProfile, ProfilePathResolver?)"/>
    /// fails for an enabled unknown slot-card type.
    /// </summary>
    [Test]
    public void MachineFactory_EnabledUnknownSlotType_ThrowsNamingTypeAndSlot()
    {
        MachineProfile profile = CreateProfile(
            slots:
            [
                new() { Slot = 2, Type = "missing-slot-type" },
            ]);

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() =>
            MachineFactory.CreateMachine(profile))!;

        Assert.Multiple(() =>
        {
            Assert.That(ex.Message, Does.Contain("missing-slot-type"));
            Assert.That(ex.Message, Does.Contain("slot 2"));
        });
    }

    /// <summary>
    /// Verifies that <see cref="MachineFactory.CreateMachine(MachineProfile, ProfilePathResolver?)"/>
    /// still builds a disabled motherboard entry whose type has no registered factory.
    /// </summary>
    [Test]
    public void MachineFactory_DisabledUnknownMotherboardType_Builds()
    {
        MachineProfile profile = CreateProfile(
            motherboard:
            [
                new() { Type = "unregistered-disabled-device", Enabled = false },
            ]);

        using IMachine machine = MachineFactory.CreateMachine(profile);

        Assert.That(machine.Cpu, Is.Not.Null);
    }

    private static MachineBuilder CreateBuilder()
    {
        return new MachineBuilder()
            .WithCpuFactory(static context => new Cpu65C02(context));
    }

    private static MachineProfile CreateProfile(
        List<MotherboardDeviceEntry>? motherboard = null,
        List<SlotCardProfile>? slots = null)
    {
        return new MachineProfile
        {
            Name = "unknown-device-type",
            Cpu = new CpuProfileSection
            {
                Type = "65C02",
            },
            AddressSpace = 16,
            Memory = new MemoryProfileSection
            {
                Physical =
                [
                    new PhysicalMemoryProfile
                    {
                        Name = "main-ram",
                        Size = "0x10000",
                        Fill = "0x00",
                    },
                ],
                Regions =
                [
                    new MemoryRegionProfile
                    {
                        Name = "main-ram",
                        Type = "ram",
                        Start = "0x0000",
                        Size = "0xC000",
                        Permissions = "rwx",
                        Source = "main-ram",
                        SourceOffset = "0x0000",
                    },
                    new MemoryRegionProfile
                    {
                        Name = "io-page",
                        Type = "composite",
                        Start = "0xC000",
                        Size = "0x1000",
                    },
                ],
            },
            Devices = new DevicesProfile
            {
                Motherboard = motherboard,
                Slots = slots is null
                    ? null
                    : new SlotSystemProfile
                    {
                        Enabled = true,
                        Cards = slots,
                    },
            },
        };
    }

    private sealed class FakeMotherboardDevice : IMotherboardDevice
    {
        public string Name => "FakeMotherboardDevice";

        public string DeviceType => "known-device";

        public PeripheralKind Kind => PeripheralKind.Motherboard;

        public void Initialize(IEventContext context)
        {
        }

        public void Reset()
        {
        }

        public void RegisterHandlers(IOPageDispatcher dispatcher)
        {
        }
    }
}