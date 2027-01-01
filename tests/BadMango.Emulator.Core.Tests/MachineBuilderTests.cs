// <copyright file="MachineBuilderTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Bus.Tests;

using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Cpu;
using BadMango.Emulator.Core.Interfaces.Cpu;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Storage.Media;

using Interfaces;

using Moq;

/// <summary>
/// Unit tests for <see cref="MachineBuilder"/>.
/// </summary>
[TestFixture]
public class MachineBuilderTests
{
    /// <summary>
    /// Verifies that a basic machine can be built with default configuration.
    /// </summary>
    [Test]
    public void Build_WithDefaultConfiguration_CreatesMachine()
    {
        var mockCpu = CreateMockCpu();
        var builder = new MachineBuilder()
            .WithCpuFactory(_ => mockCpu.Object);

        var machine = builder.Build();

        Assert.Multiple(() =>
        {
            Assert.That(machine, Is.Not.Null);
            Assert.That(machine.Cpu, Is.SameAs(mockCpu.Object));
            Assert.That(machine.State, Is.EqualTo(MachineState.Off));
        });
    }

    /// <summary>
    /// Verifies that address space can be configured.
    /// </summary>
    [Test]
    public void WithAddressSpace_SetsAddressSpaceBits()
    {
        var mockCpu = CreateMockCpu();
        var builder = new MachineBuilder()
            .WithAddressSpace(24)
            .WithCpuFactory(_ => mockCpu.Object);

        var machine = builder.Build();

        // 24 bits = 16MB = 4096 pages of 4KB each
        Assert.That(machine.Bus.PageCount, Is.EqualTo(4096));
    }

    /// <summary>
    /// Verifies that invalid address space throws.
    /// </summary>
    [Test]
    public void WithAddressSpace_InvalidBits_ThrowsArgumentOutOfRangeException()
    {
        var builder = new MachineBuilder();

        Assert.Multiple(() =>
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => builder.WithAddressSpace(11));
            Assert.Throws<ArgumentOutOfRangeException>(() => builder.WithAddressSpace(33));
        });
    }

    /// <summary>
    /// Verifies that CPU family can be configured.
    /// </summary>
    [Test]
    public void WithCpu_SetsCpuFamily()
    {
        // This test verifies the configuration works, actual CPU creation
        // is tested via WithCpuFactory
        var mockCpu = CreateMockCpu();
        var builder = new MachineBuilder()
            .WithCpu(CpuFamily.Cpu65C02)
            .WithCpuFactory(_ => mockCpu.Object);

        var machine = builder.Build();

        Assert.That(machine.Cpu, Is.Not.Null);
    }

    /// <summary>
    /// Verifies that components can be added and retrieved.
    /// </summary>
    [Test]
    public void AddComponent_CanRetrieveComponent()
    {
        var mockCpu = CreateMockCpu();
        var testComponent = new TestComponent { Name = "Test" };

        var machine = new MachineBuilder()
            .WithCpuFactory(_ => mockCpu.Object)
            .AddComponent(testComponent)
            .Build();

        var retrieved = machine.GetComponent<TestComponent>();

        Assert.Multiple(() =>
        {
            Assert.That(retrieved, Is.Not.Null);
            Assert.That(retrieved!.Name, Is.EqualTo("Test"));
        });
    }

    /// <summary>
    /// Verifies that a generic component factory runs after the machine exists.
    /// </summary>
    [Test]
    public void AddComponentFactory_AddsComponentAfterBuild()
    {
        var mockCpu = CreateMockCpu();
        var machine = new MachineBuilder()
            .WithCpuFactory(_ => mockCpu.Object)
            .AddComponentFactory<TestComponent>(_ => new TestComponent { Name = "FromFactory" })
            .Build();

        TestComponent? retrieved = machine.GetComponent<TestComponent>();

        Assert.Multiple(() =>
        {
            Assert.That(retrieved, Is.Not.Null);
            Assert.That(retrieved!.Name, Is.EqualTo("FromFactory"));
        });
    }

    /// <summary>
    /// Verifies that a factory result of <see langword="null"/> is not registered.
    /// </summary>
    [Test]
    public void AddComponentFactory_NullResult_IsNotRegistered()
    {
        var mockCpu = CreateMockCpu();
        var machine = new MachineBuilder()
            .WithCpuFactory(_ => mockCpu.Object)
            .AddComponentFactory<TestComponent>(_ => null)
            .Build();

        Assert.That(machine.GetComponent<TestComponent>(), Is.Null);
    }

    /// <summary>
    /// Verifies that multiple components can be retrieved.
    /// </summary>
    [Test]
    public void AddComponent_MultipleComponents_CanRetrieveAll()
    {
        var mockCpu = CreateMockCpu();
        var component1 = new TestComponent { Name = "First" };
        var component2 = new TestComponent { Name = "Second" };

        var machine = new MachineBuilder()
            .WithCpuFactory(_ => mockCpu.Object)
            .AddComponent(component1)
            .AddComponent(component2)
            .Build();

        var all = machine.GetComponents<TestComponent>().ToList();

        Assert.Multiple(() =>
        {
            Assert.That(all, Has.Count.EqualTo(2));
            Assert.That(all[0].Name, Is.EqualTo("First"));
            Assert.That(all[1].Name, Is.EqualTo("Second"));
        });
    }

    /// <summary>
    /// Verifies HasComponent returns true when component exists.
    /// </summary>
    [Test]
    public void HasComponent_WhenExists_ReturnsTrue()
    {
        var mockCpu = CreateMockCpu();

        var machine = new MachineBuilder()
            .WithCpuFactory(_ => mockCpu.Object)
            .AddComponent(new TestComponent())
            .Build();

        Assert.That(machine.HasComponent<TestComponent>(), Is.True);
    }

    /// <summary>
    /// Verifies HasComponent returns false when component doesn't exist.
    /// </summary>
    [Test]
    public void HasComponent_WhenNotExists_ReturnsFalse()
    {
        var mockCpu = CreateMockCpu();

        var machine = new MachineBuilder()
            .WithCpuFactory(_ => mockCpu.Object)
            .Build();

        Assert.That(machine.HasComponent<TestComponent>(), Is.False);
    }

    /// <summary>
    /// Verifies that ROM can be added to the machine.
    /// </summary>
    [Test]
    public void WithRom_MapsRomToAddress()
    {
        var mockCpu = CreateMockCpu();
        var romData = new byte[4096];
        romData[0] = 0xEA; // NOP

        var machine = new MachineBuilder()
            .WithCpuFactory(_ => mockCpu.Object)
            .WithRom(romData, 0xF000, "Test ROM")
            .Build();

        // Verify ROM is mapped - read should succeed
        var access = new BusAccess(
            Address: 0xF000u,
            Value: 0,
            WidthBits: 8,
            Mode: BusAccessMode.Decomposed,
            EmulationFlag: true,
            Intent: AccessIntent.DataRead,
            SourceId: 0,
            Cycle: 0,
            Flags: AccessFlags.None);
        var result = machine.Bus.TryRead8(access);

        Assert.Multiple(() =>
        {
            Assert.That(result.Ok, Is.True);
            Assert.That(result.Value, Is.EqualTo(0xEA));
        });
    }

    /// <summary>
    /// Verifies that multiple ROMs can be added.
    /// </summary>
    [Test]
    public void WithRoms_MapsMultipleRoms()
    {
        var mockCpu = CreateMockCpu();
        var rom1 = new byte[4096];
        rom1[0] = 0x01;
        var rom2 = new byte[4096];
        rom2[0] = 0x02;

        var machine = new MachineBuilder()
            .WithCpuFactory(_ => mockCpu.Object)
            .WithRoms(
                RomDescriptor.Custom(rom1, 0xE000, "ROM1"),
                RomDescriptor.Custom(rom2, 0xF000, "ROM2"))
            .Build();

        var access1 = new BusAccess(
            Address: 0xE000u,
            Value: 0,
            WidthBits: 8,
            Mode: BusAccessMode.Decomposed,
            EmulationFlag: true,
            Intent: AccessIntent.DataRead,
            SourceId: 0,
            Cycle: 0,
            Flags: AccessFlags.None);
        var access2 = new BusAccess(
            Address: 0xF000u,
            Value: 0,
            WidthBits: 8,
            Mode: BusAccessMode.Decomposed,
            EmulationFlag: true,
            Intent: AccessIntent.DataRead,
            SourceId: 0,
            Cycle: 0,
            Flags: AccessFlags.None);

        Assert.Multiple(() =>
        {
            Assert.That(machine.Bus.TryRead8(access1).Value, Is.EqualTo(0x01));
            Assert.That(machine.Bus.TryRead8(access2).Value, Is.EqualTo(0x02));
        });
    }

    /// <summary>
    /// Verifies that memory can be configured via callback.
    /// </summary>
    [Test]
    public void ConfigureMemory_CallbackIsInvoked()
    {
        var mockCpu = CreateMockCpu();
        var callbackInvoked = false;

        _ = new MachineBuilder()
            .WithCpuFactory(_ => mockCpu.Object)
            .ConfigureMemory((bus, devices) =>
            {
                callbackInvoked = true;
            })
            .Build();

        Assert.That(callbackInvoked, Is.True);
    }

    /// <summary>
    /// Verifies that layers can be created.
    /// </summary>
    /// <remarks>
    /// Layers are created but NOT auto-activated during build. This allows
    /// controlling devices (like LanguageCardController) to manage their
    /// layer's active state based on soft switch configuration.
    /// </remarks>
    [Test]
    public void CreateLayer_CreatesLayerWithPriority()
    {
        var mockCpu = CreateMockCpu();

        var machine = new MachineBuilder()
            .WithCpuFactory(_ => mockCpu.Object)
            .CreateLayer("TestLayer", 100)
            .Build();

        var layer = machine.Bus.GetLayer("TestLayer");

        Assert.Multiple(() =>
        {
            Assert.That(layer, Is.Not.Null);
            Assert.That(layer!.Value.Name, Is.EqualTo("TestLayer"));
            Assert.That(layer.Value.Priority, Is.EqualTo(100));
            Assert.That(layer.Value.IsActive, Is.False, "Layers are not auto-activated");
        });
    }

    /// <summary>
    /// Verifies that duplicate layer names throw.
    /// </summary>
    [Test]
    public void CreateLayer_DuplicateName_ThrowsArgumentException()
    {
        var builder = new MachineBuilder()
            .CreateLayer("Test", 1);

        Assert.Throws<ArgumentException>(() => builder.CreateLayer("Test", 2));
    }

    /// <summary>
    /// Verifies that scheduled devices are initialized.
    /// </summary>
    [Test]
    public void AddDevice_InitializesDeviceWithContext()
    {
        var mockCpu = CreateMockCpu();
        var mockDevice = new Mock<IScheduledDevice>();
        mockDevice.Setup(d => d.Name).Returns("TestDevice");

        _ = new MachineBuilder()
            .WithCpuFactory(_ => mockCpu.Object)
            .AddDevice(mockDevice.Object)
            .Build();

        mockDevice.Verify(d => d.Initialize(It.IsAny<IEventContext>()), Times.Once);
    }

    /// <summary>
    /// Verifies that null component throws.
    /// </summary>
    [Test]
    public void AddComponent_NullComponent_ThrowsArgumentNullException()
    {
        var builder = new MachineBuilder();

        Assert.Throws<ArgumentNullException>(() => builder.AddComponent<object>(null!));
    }

    /// <summary>
    /// Verifies that null device throws.
    /// </summary>
    [Test]
    public void AddDevice_NullDevice_ThrowsArgumentNullException()
    {
        var builder = new MachineBuilder();

        Assert.Throws<ArgumentNullException>(() => builder.AddDevice(null!));
    }

    /// <summary>
    /// Verifies that null CPU factory throws.
    /// </summary>
    [Test]
    public void WithCpuFactory_NullFactory_ThrowsArgumentNullException()
    {
        var builder = new MachineBuilder();

        Assert.Throws<ArgumentNullException>(() => builder.WithCpuFactory(null!));
    }

    /// <summary>
    /// Verifies builder returns same instance for chaining.
    /// </summary>
    [Test]
    public void FluentMethods_ReturnSameBuilder()
    {
        var builder = new MachineBuilder();
        var mockCpu = CreateMockCpu();

        var result1 = builder.WithAddressSpace(16);
        var result2 = builder.WithCpu(CpuFamily.Cpu65C02);
        var result3 = builder.WithCpuFactory(_ => mockCpu.Object);
        var result4 = builder.AddComponent(new TestComponent());
        var result5 = builder.ConfigureMemory((_, _) => { });
        var result6 = builder.CreateLayer("Test", 1);

        Assert.Multiple(() =>
        {
            Assert.That(result1, Is.SameAs(builder));
            Assert.That(result2, Is.SameAs(builder));
            Assert.That(result3, Is.SameAs(builder));
            Assert.That(result4, Is.SameAs(builder));
            Assert.That(result5, Is.SameAs(builder));
            Assert.That(result6, Is.SameAs(builder));
        });
    }

    /// <summary>
    /// Verifies that AfterBuild callback is invoked after machine is built.
    /// </summary>
    [Test]
    public void AfterBuild_CallbackIsInvokedAfterBuild()
    {
        var mockCpu = CreateMockCpu();
        IMachine? receivedMachine = null;
        var callbackInvoked = false;

        var machine = new MachineBuilder()
            .WithCpuFactory(_ => mockCpu.Object)
            .AfterBuild(m =>
            {
                callbackInvoked = true;
                receivedMachine = m;
            })
            .Build();

        Assert.Multiple(() =>
        {
            Assert.That(callbackInvoked, Is.True);
            Assert.That(receivedMachine, Is.SameAs(machine));
        });
    }

    /// <summary>
    /// Verifies that multiple AfterBuild callbacks are invoked in order.
    /// </summary>
    [Test]
    public void AfterBuild_MultipleCallbacks_InvokedInOrder()
    {
        var mockCpu = CreateMockCpu();
        var invocationOrder = new List<int>();

        _ = new MachineBuilder()
            .WithCpuFactory(_ => mockCpu.Object)
            .AfterBuild(_ => invocationOrder.Add(1))
            .AfterBuild(_ => invocationOrder.Add(2))
            .AfterBuild(_ => invocationOrder.Add(3))
            .Build();

        Assert.That(invocationOrder, Is.EqualTo(new[] { 1, 2, 3 }));
    }

    /// <summary>
    /// Verifies that AfterBuild null callback throws.
    /// </summary>
    [Test]
    public void AfterBuild_NullCallback_ThrowsArgumentNullException()
    {
        var builder = new MachineBuilder();

        Assert.Throws<ArgumentNullException>(() => builder.AfterBuild(null!));
    }

    /// <summary>
    /// Verifies that AfterBuild callback can access components.
    /// </summary>
    [Test]
    public void AfterBuild_CallbackCanAccessComponents()
    {
        var mockCpu = CreateMockCpu();
        var testComponent = new TestComponent { Name = "TestValue" };
        TestComponent? retrievedComponent = null;

        _ = new MachineBuilder()
            .WithCpuFactory(_ => mockCpu.Object)
            .AddComponent(testComponent)
            .AfterBuild(m => retrievedComponent = m.GetComponent<TestComponent>())
            .Build();

        Assert.Multiple(() =>
        {
            Assert.That(retrievedComponent, Is.Not.Null);
            Assert.That(retrievedComponent!.Name, Is.EqualTo("TestValue"));
        });
    }

    /// <summary>
    /// Verifies that AfterDeviceInit callback is invoked after device initialization.
    /// </summary>
    [Test]
    public void AfterDeviceInit_CallbackIsInvokedAfterDeviceInit()
    {
        var mockCpu = CreateMockCpu();
        var callbackInvoked = false;

        _ = new MachineBuilder()
            .WithCpuFactory(_ => mockCpu.Object)
            .AfterDeviceInit(m =>
            {
                callbackInvoked = true;
            })
            .Build();

        Assert.That(callbackInvoked, Is.True);
    }

    /// <summary>
    /// Verifies that null AfterDeviceInit callback throws.
    /// </summary>
    [Test]
    public void AfterDeviceInit_NullCallback_ThrowsArgumentNullException()
    {
        var builder = new MachineBuilder();

        Assert.Throws<ArgumentNullException>(() => builder.AfterDeviceInit(null!));
    }

    /// <summary>
    /// Verifies that BeforeSlotCardInstall callback is invoked before slot card installation.
    /// </summary>
    [Test]
    public void BeforeSlotCardInstall_CallbackIsInvokedBeforeSlotCardInstall()
    {
        var mockCpu = CreateMockCpu();
        var callbackInvoked = false;

        _ = new MachineBuilder()
            .WithCpuFactory(_ => mockCpu.Object)
            .BeforeSlotCardInstall(m =>
            {
                callbackInvoked = true;
            })
            .Build();

        Assert.That(callbackInvoked, Is.True);
    }

    /// <summary>
    /// Verifies that null BeforeSlotCardInstall callback throws.
    /// </summary>
    [Test]
    public void BeforeSlotCardInstall_NullCallback_ThrowsArgumentNullException()
    {
        var builder = new MachineBuilder();

        Assert.Throws<ArgumentNullException>(() => builder.BeforeSlotCardInstall(null!));
    }

    /// <summary>
    /// Verifies that AfterSlotCardInstall callback is invoked after slot card installation.
    /// </summary>
    [Test]
    public void AfterSlotCardInstall_CallbackIsInvokedAfterSlotCardInstall()
    {
        var mockCpu = CreateMockCpu();
        var callbackInvoked = false;

        _ = new MachineBuilder()
            .WithCpuFactory(_ => mockCpu.Object)
            .AfterSlotCardInstall(m =>
            {
                callbackInvoked = true;
            })
            .Build();

        Assert.That(callbackInvoked, Is.True);
    }

    /// <summary>
    /// Verifies that null AfterSlotCardInstall callback throws.
    /// </summary>
    [Test]
    public void AfterSlotCardInstall_NullCallback_ThrowsArgumentNullException()
    {
        var builder = new MachineBuilder();

        Assert.Throws<ArgumentNullException>(() => builder.AfterSlotCardInstall(null!));
    }

    /// <summary>
    /// Verifies that build callbacks are invoked in the correct order.
    /// </summary>
    [Test]
    public void Build_CallbacksInvokedInCorrectOrder()
    {
        var mockCpu = CreateMockCpu();
        var callOrder = new List<string>();

        _ = new MachineBuilder()
            .WithCpuFactory(_ => mockCpu.Object)
            .BeforeDeviceInit(m => callOrder.Add("BeforeDeviceInit"))
            .AfterDeviceInit(m => callOrder.Add("AfterDeviceInit"))
            .BeforeSlotCardInstall(m => callOrder.Add("BeforeSlotCardInstall"))
            .AfterSlotCardInstall(m => callOrder.Add("AfterSlotCardInstall"))
            .AfterBuild(m => callOrder.Add("AfterBuild"))
            .Build();

        Assert.That(callOrder, Is.EqualTo(new[]
        {
            "BeforeDeviceInit",
            "AfterDeviceInit",
            "BeforeSlotCardInstall",
            "AfterSlotCardInstall",
            "AfterBuild",
        }));
    }

    /// <summary>
    /// Verifies that composite layers can be added to the builder.
    /// </summary>
    [Test]
    public void AddCompositeLayer_AddsLayerAndComponent()
    {
        var mockCpu = CreateMockCpu();
        var mockLayer = new Mock<ICompositeLayer>();
        mockLayer.Setup(l => l.Name).Returns("TestLayer");
        mockLayer.Setup(l => l.Priority).Returns(100);
        mockLayer.Setup(l => l.AddressRange).Returns((0xD000u, 0x3000u));

        var machine = new MachineBuilder()
            .WithCpuFactory(_ => mockCpu.Object)
            .AddCompositeLayer(mockLayer.Object)
            .Build();

        var retrieved = machine.GetComponent<ICompositeLayer>();

        Assert.Multiple(() =>
        {
            Assert.That(retrieved, Is.Not.Null);
            Assert.That(retrieved!.Name, Is.EqualTo("TestLayer"));
        });
    }

    /// <summary>
    /// Verifies that null composite layer throws.
    /// </summary>
    [Test]
    public void AddCompositeLayer_NullLayer_ThrowsArgumentNullException()
    {
        var builder = new MachineBuilder();

        Assert.Throws<ArgumentNullException>(() => builder.AddCompositeLayer(null!));
    }

    /// <summary>
    /// Verifies that composite regions with no handler use the default open-bus target.
    /// </summary>
    [Test]
    public void FromProfile_CompositeRegionWithNoHandler_UsesDefaultTarget()
    {
        var mockCpu = CreateMockCpu();

        // Create a profile with a composite region that has no handler
        var profile = new Core.Configuration.MachineProfile
        {
            Name = "test-profile",
            DisplayName = "Test Profile",
            Description = "Test",
            AddressSpace = 16,
            Cpu = new() { Type = "65C02", ClockSpeed = 1000000 },
            Memory = new()
            {
                Regions =
                [
                    new()
                    {
                        Name = "test-composite",
                        Type = "composite",
                        Start = "0xC000",
                        Size = "0x1000",
                        Permissions = "rw",
                        Handler = null, // No handler specified
                    },
                ],
            },
        };

        var machine = new MachineBuilder()
            .WithCpuFactory(_ => mockCpu.Object)
            .FromProfile(profile)
            .Build();

        // Read from the composite region should return $FF (open bus)
        var access = new BusAccess(
            Address: 0xC000u,
            Value: 0,
            WidthBits: 8,
            Mode: BusAccessMode.Decomposed,
            EmulationFlag: true,
            Intent: AccessIntent.DataRead,
            SourceId: 0,
            Cycle: 0,
            Flags: AccessFlags.None);
        var result = machine.Bus.TryRead8(access);

        Assert.Multiple(() =>
        {
            Assert.That(result.Ok, Is.True);
            Assert.That(result.Value, Is.EqualTo(0xFF), "Default composite should return open-bus value");
        });
    }

    /// <summary>
    /// Verifies that composite regions with "default" handler use the default open-bus target.
    /// </summary>
    [Test]
    public void FromProfile_CompositeRegionWithDefaultHandler_UsesDefaultTarget()
    {
        var mockCpu = CreateMockCpu();

        // Create a profile with a composite region that explicitly specifies "default" handler
        var profile = new Core.Configuration.MachineProfile
        {
            Name = "test-profile",
            DisplayName = "Test Profile",
            Description = "Test",
            AddressSpace = 16,
            Cpu = new() { Type = "65C02", ClockSpeed = 1000000 },
            Memory = new()
            {
                Regions =
                [
                    new()
                    {
                        Name = "test-composite",
                        Type = "composite",
                        Start = "0xC000",
                        Size = "0x1000",
                        Permissions = "rw",
                        Handler = "default", // Explicit default handler
                    },
                ],
            },
        };

        var machine = new MachineBuilder()
            .WithCpuFactory(_ => mockCpu.Object)
            .FromProfile(profile)
            .Build();

        // Read from the composite region should return $FF (open bus)
        var access = new BusAccess(
            Address: 0xC000u,
            Value: 0,
            WidthBits: 8,
            Mode: BusAccessMode.Decomposed,
            EmulationFlag: true,
            Intent: AccessIntent.DataRead,
            SourceId: 0,
            Cycle: 0,
            Flags: AccessFlags.None);
        var result = machine.Bus.TryRead8(access);

        Assert.Multiple(() =>
        {
            Assert.That(result.Ok, Is.True);
            Assert.That(result.Value, Is.EqualTo(0xFF), "Default composite should return open-bus value");
        });
    }

    /// <summary>
    /// Verifies that composite regions with unknown handler throw an error.
    /// </summary>
    [Test]
    public void FromProfile_CompositeRegionWithUnknownHandler_ThrowsInvalidOperationException()
    {
        var mockCpu = CreateMockCpu();

        // Create a profile with a composite region that has an unknown handler
        var profile = new Core.Configuration.MachineProfile
        {
            Name = "test-profile",
            DisplayName = "Test Profile",
            Description = "Test",
            AddressSpace = 16,
            Cpu = new() { Type = "65C02", ClockSpeed = 1000000 },
            Memory = new()
            {
                Regions =
                [
                    new()
                    {
                        Name = "test-composite",
                        Type = "composite",
                        Start = "0xC000",
                        Size = "0x1000",
                        Permissions = "rw",
                        Handler = "unknown-handler", // Unknown handler
                    },
                ],
            },
        };

        var builder = new MachineBuilder()
            .WithCpuFactory(_ => mockCpu.Object);

        var ex = Assert.Throws<InvalidOperationException>(() => builder.FromProfile(profile));

        Assert.That(ex!.Message, Does.Contain("unknown-handler"));
    }

    /// <summary>
    /// Verifies that <see cref="MachineBuilder.FromProfile"/> passes the optional per-card
    /// <see cref="System.Text.Json.JsonElement"/> configuration blob through to the registered
    /// slot-card factory. This is the plumbing required by config-driven cards such as the
    /// Disk II controller and SmartPort.
    /// </summary>
    [Test]
    public void FromProfile_SlotCardFactory_ReceivesConfigBlob()
    {
        var mockCpu = CreateMockCpu();

        // Parse a config blob that the fake "diskii"-style factory will require.
        using var configDoc = System.Text.Json.JsonDocument.Parse(
            "{\"drives\":[{\"unit\":1,\"image\":\"foo.dsk\"}],\"custom\":\"value\"}");
        var configElement = configDoc.RootElement.Clone();

        var profile = new Core.Configuration.MachineProfile
        {
            Name = "test-profile",
            DisplayName = "Test Profile",
            Description = "Test",
            AddressSpace = 16,
            Cpu = new() { Type = "65C02", ClockSpeed = 1000000 },
            Memory = new()
            {
                Regions =
                [
                    new()
                    {
                        Name = "test-composite",
                        Type = "composite",
                        Start = "0xC000",
                        Size = "0x1000",
                        Permissions = "rw",
                    },
                ],
            },
            Devices = new()
            {
                Slots = new()
                {
                    Enabled = true,
                    Cards =
                    [
                        new()
                        {
                            Slot = 6,
                            Type = "fakediskii",
                            Config = configElement,
                        },
                    ],
                },
            },
        };

        System.Text.Json.JsonElement? capturedConfig = null;
        int callCount = 0;
        var fakeCard = new FakeSlotCard();

        var builder = new MachineBuilder()
            .WithCpuFactory(_ => mockCpu.Object);

        builder.RegisterSlotCardFactory("fakediskii", (_, cfg) =>
        {
            callCount++;
            capturedConfig = cfg;
            return fakeCard;
        });

        builder.FromProfile(profile);

        Assert.Multiple(() =>
        {
            Assert.That(callCount, Is.EqualTo(1), "Slot-card factory should be invoked exactly once.");
            Assert.That(capturedConfig.HasValue, Is.True, "Factory should receive the config blob from SlotCardProfile.Config.");
            Assert.That(capturedConfig!.Value.GetProperty("drives")[0].GetProperty("image").GetString(), Is.EqualTo("foo.dsk"));
            Assert.That(capturedConfig.Value.GetProperty("custom").GetString(), Is.EqualTo("value"));
        });
    }

    /// <summary>
    /// Verifies that slot-card factories registered without per-card configuration still
    /// receive a <see langword="null"/> <see cref="System.Text.Json.JsonElement"/> when the
    /// profile entry omits the <c>config</c> property. This guards the "ignore the config
    /// argument" adaptation of legacy parameterless registrations.
    /// </summary>
    [Test]
    public void FromProfile_SlotCardFactory_ReceivesNullConfig_WhenProfileOmitsConfig()
    {
        var mockCpu = CreateMockCpu();

        var profile = new Core.Configuration.MachineProfile
        {
            Name = "test-profile",
            DisplayName = "Test Profile",
            Description = "Test",
            AddressSpace = 16,
            Cpu = new() { Type = "65C02", ClockSpeed = 1000000 },
            Memory = new()
            {
                Regions =
                [
                    new()
                    {
                        Name = "test-composite",
                        Type = "composite",
                        Start = "0xC000",
                        Size = "0x1000",
                        Permissions = "rw",
                    },
                ],
            },
            Devices = new()
            {
                Slots = new()
                {
                    Enabled = true,
                    Cards =
                    [
                        new()
                        {
                            Slot = 4,
                            Type = "fakecard",

                            // No Config specified - factory should receive null.
                        },
                    ],
                },
            },
        };

        System.Text.Json.JsonElement? capturedConfig = default;
        bool factoryCalled = false;
        var fakeCard = new FakeSlotCard();

        var builder = new MachineBuilder()
            .WithCpuFactory(_ => mockCpu.Object);

        builder.RegisterSlotCardFactory("fakecard", (_, cfg) =>
        {
            factoryCalled = true;
            capturedConfig = cfg;
            return fakeCard;
        });

        builder.FromProfile(profile);

        Assert.Multiple(() =>
        {
            Assert.That(factoryCalled, Is.True);
            Assert.That(capturedConfig.HasValue, Is.False, "Factory should receive null when profile omits config.");
        });
    }

    /// <summary>
    /// Verifies that a Disk II image declared in <c>config.drives</c> mounts during build.
    /// </summary>
    [Test]
    public void FromProfile_DiskIiDrives_MountsDeclaredImageDuringBuild()
    {
        var mockCpu = CreateMockCpu();
        var card = new RecordingDiskControllerSlotCard();

        string tempDir = Path.Join(Path.GetTempPath(), "MachineBuilderTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string imagePath = Path.Join(tempDir, "disk.do");
        using (var stream = new FileStream(imagePath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            stream.SetLength(35L * 16 * 256);
        }

        try
        {
            var profile = CreateProfileWithSlotCard(
                6,
                "disk-ii-compatible",
                $$"""
                {
                  "drives": [
                    { "unit": 1, "image": "{{Path.GetFileName(imagePath)}}" },
                    { "unit": 2 }
                  ]
                }
                """);

            string profilePath = Path.Join(tempDir, "test-profile.json");
            File.WriteAllText(profilePath, "{}");
            var resolver = new ProfilePathResolver(null, profilePath);

            using IMachine machine = new MachineBuilder()
                .WithCpuFactory(_ => mockCpu.Object)
                .AddComponent(new SlotManager(new IOPageDispatcher()))
                .RegisterSlotCardFactory("disk-ii-compatible", (_, _) => card)
                .FromProfile(profile, resolver)
                .Build();

            Assert.Multiple(() =>
            {
                Assert.That(card.MountCalls, Has.Count.EqualTo(1));
                Assert.That(card.MountCalls[0].DriveIndex, Is.EqualTo(0));
                Assert.That(card.MountCalls[0].ImagePath, Is.EqualTo(Path.GetFullPath(imagePath)));
                Assert.That(card.GetDriveSnapshot(0).HasMedia, Is.True);
            });
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    /// <summary>
    /// Verifies that legacy Disk II keys are rejected with guidance to <c>drives</c>.
    /// </summary>
    [Test]
    public void FromProfile_DiskIiLegacyDriveKeys_ThrowsAndMentionsDrives()
    {
        var mockCpu = CreateMockCpu();
        var profile = CreateProfileWithSlotCard(
            6,
            "disk-ii-compatible",
            """
            {
              "drive1": null
            }
            """);

        var builder = new MachineBuilder()
            .WithCpuFactory(_ => mockCpu.Object)
            .RegisterSlotCardFactory("disk-ii-compatible", (_, _) => new RecordingDiskControllerSlotCard());

        var ex = Assert.Throws<InvalidOperationException>(() => builder.FromProfile(profile));

        Assert.That(ex!.Message, Does.Contain("drives"));
    }

    /// <summary>Verifies that the slot-card-like <c>type</c> key is rejected on block drives with a kind hint.</summary>
    [Test]
    public void FromProfile_BlockDriveTypeKey_ThrowsWithKindHint()
    {
        var mockCpu = CreateMockCpu();
        var profile = CreateProfileWithSlotCard(
            5,
            "smartport",
            """
            {
              "drives": [
                { "unit": 1, "type": "floppy35" }
              ]
            }
            """);

        var builder = new MachineBuilder()
            .WithCpuFactory(_ => mockCpu.Object);

        var ex = Assert.Throws<InvalidOperationException>(() => builder.FromProfile(profile));

        Assert.Multiple(() =>
        {
            Assert.That(ex!.Message, Does.Contain("Slot 5"));
            Assert.That(ex.Message, Does.Contain("smartport"));
            Assert.That(ex.Message, Does.Contain("unit 1"));
            Assert.That(ex.Message, Does.Contain("unknown key 'type'"));
            Assert.That(ex.Message, Does.Contain("Did you mean 'kind'?"));
        });
    }

    /// <summary>Verifies that arbitrary unknown block-drive keys are rejected at parse time.</summary>
    [Test]
    public void FromProfile_BlockDriveArbitraryUnknownKey_Throws()
    {
        var mockCpu = CreateMockCpu();
        var profile = CreateProfileWithSlotCard(
            5,
            "scsi",
            """
            {
              "drives": [
                { "unit": 2, "mystery": true }
              ]
            }
            """);

        var builder = new MachineBuilder()
            .WithCpuFactory(_ => mockCpu.Object);

        var ex = Assert.Throws<InvalidOperationException>(() => builder.FromProfile(profile));

        Assert.That(ex!.Message, Does.Contain("Slot 5 (scsi) drive unit 2: unknown key 'mystery'."));
    }

    /// <summary>Verifies every currently valid block-drive key parses successfully.</summary>
    [Test]
    public void SlotCardDriveParser_BlockAllValidKeys_Parses()
    {
        var profile = CreateProfileWithSlotCard(
            5,
            "workstation",
            """
            {
              "drives": [
                {
                  "unit": 1,
                  "kind": "harddisk",
                  "backing": "image",
                  "image": null,
                  "saveImage": null,
                  "blocks": 8192,
                  "removable": false,
                  "writeProtect": true
                }
              ]
            }
            """);

        IReadOnlyList<DriveDeclaration> declarations =
            SlotCardDriveParser.Parse(profile.Devices!.Slots!.Cards![0]);

        Assert.That(declarations, Has.Count.EqualTo(1));
        Assert.Multiple(() =>
        {
            Assert.That(declarations[0].Unit, Is.EqualTo(1));
            Assert.That(declarations[0].Kind, Is.EqualTo(VolumeKind.HardDisk));
            Assert.That(declarations[0].Backing, Is.EqualTo(VolumeBacking.Image));
            Assert.That(declarations[0].Blocks, Is.EqualTo(8192));
            Assert.That(declarations[0].Removable, Is.False);
            Assert.That(declarations[0].WriteProtect, Is.True);
        });
    }

    /// <summary>Verifies every key read by the Disk II parser parses successfully.</summary>
    [Test]
    public void SlotCardDriveParser_DiskIiAllValidKeys_Parses()
    {
        var profile = CreateProfileWithSlotCard(
            6,
            "disk-ii-compatible",
            """
            {
              "drives": [
                {
                  "unit": 1,
                  "kind": "floppy525",
                  "backing": "image",
                  "image": null,
                  "removable": true,
                  "writeProtect": true
                }
              ]
            }
            """);

        IReadOnlyList<DriveDeclaration> declarations =
            SlotCardDriveParser.Parse(profile.Devices!.Slots!.Cards![0]);

        Assert.That(declarations, Has.Count.EqualTo(1));
        Assert.Multiple(() =>
        {
            Assert.That(declarations[0].Unit, Is.EqualTo(1));
            Assert.That(declarations[0].Kind, Is.EqualTo(VolumeKind.Floppy525));
            Assert.That(declarations[0].Backing, Is.EqualTo(VolumeBacking.Image));
            Assert.That(declarations[0].Removable, Is.True);
            Assert.That(declarations[0].WriteProtect, Is.True);
        });
    }

    /// <summary>
    /// Verifies that a Disk II drive rejects unknown keys, including <c>type</c> with a kind hint.
    /// </summary>
    [Test]
    public void FromProfile_DiskIiDriveUnknownKeys_ThrowsWithSlotCardUnitAndKey()
    {
        var mockCpu = CreateMockCpu();
        var typeProfile = CreateProfileWithSlotCard(
            6,
            "disk-ii-compatible",
            """
            {
              "drives": [
                { "unit": 1, "type": "floppy525" }
              ]
            }
            """);
        var arbitraryProfile = CreateProfileWithSlotCard(
            6,
            "disk-ii-compatible",
            """
            {
              "drives": [
                { "unit": 2, "mystery": true }
              ]
            }
            """);

        var typeError = Assert.Throws<InvalidOperationException>(
            () => new MachineBuilder().WithCpuFactory(_ => mockCpu.Object).FromProfile(typeProfile));
        var arbitraryError = Assert.Throws<InvalidOperationException>(
            () => new MachineBuilder().WithCpuFactory(_ => mockCpu.Object).FromProfile(arbitraryProfile));

        Assert.Multiple(() =>
        {
            Assert.That(
                typeError!.Message,
                Is.EqualTo("Slot 6 (disk-ii-compatible) drive unit 1: unknown key 'type'. Did you mean 'kind'?"));
            Assert.That(
                arbitraryError!.Message,
                Is.EqualTo("Slot 6 (disk-ii-compatible) drive unit 2: unknown key 'mystery'."));
        });
    }

    /// <summary>
    /// Verifies that a workstation card drive rejects the slot-card-like <c>type</c> key.
    /// </summary>
    [Test]
    public void FromProfile_WorkstationDriveTypeKey_ThrowsWithKindHint()
    {
        var mockCpu = CreateMockCpu();
        var profile = CreateProfileWithSlotCard(
            5,
            "workstation",
            """
            {
              "drives": [
                { "unit": 1, "type": "harddisk" }
              ]
            }
            """);

        var builder = new MachineBuilder()
            .WithCpuFactory(_ => mockCpu.Object);

        var ex = Assert.Throws<InvalidOperationException>(() => builder.FromProfile(profile));

        Assert.That(
            ex!.Message,
            Is.EqualTo("Slot 5 (workstation) drive unit 1: unknown key 'type'. Did you mean 'kind'?"));
    }

    /// <summary>
    /// Verifies that missing profile images fail machine build.
    /// </summary>
    [Test]
    public void FromProfile_DiskIiMissingImage_ThrowsInvalidOperationExceptionWithSlotAndPath()
    {
        var mockCpu = CreateMockCpu();
        var profile = CreateProfileWithSlotCard(
            6,
            "disk-ii-compatible",
            """
            {
              "drives": [
                { "unit": 1, "image": "missing.do" }
              ]
            }
            """);
        var card = new RecordingDiskControllerSlotCard();
        var builder = new MachineBuilder()
            .WithCpuFactory(_ => mockCpu.Object)
            .AddComponent(new SlotManager(new IOPageDispatcher()))
            .RegisterSlotCardFactory("disk-ii-compatible", (_, _) => card)
            .FromProfile(profile, new ProfilePathResolver(null, Path.Join(Path.GetTempPath(), "profile.json")));

        var ex = Assert.Throws<InvalidOperationException>(() => builder.Build());

        Assert.Multiple(() =>
        {
            Assert.That(ex!.Message, Does.Contain("Slot 6"));
            Assert.That(ex.Message, Does.Contain("missing.do"));
        });
    }

    /// <summary>
    /// Verifies that embedded-resource image paths are rejected for disk images.
    /// </summary>
    [Test]
    public void FromProfile_DiskIiEmbeddedImage_ThrowsInvalidOperationException()
    {
        var mockCpu = CreateMockCpu();
        var profile = CreateProfileWithSlotCard(
            6,
            "disk-ii-compatible",
            """
            {
              "drives": [
                { "unit": 1, "image": "embedded://My.Assembly/Disks.boot" }
              ]
            }
            """);
        var builder = new MachineBuilder()
            .WithCpuFactory(_ => mockCpu.Object)
            .AddComponent(new SlotManager(new IOPageDispatcher()))
            .RegisterSlotCardFactory("disk-ii-compatible", (_, _) => new RecordingDiskControllerSlotCard())
            .FromProfile(profile);

        var ex = Assert.Throws<InvalidOperationException>(() => builder.Build());

        Assert.Multiple(() =>
        {
            Assert.That(ex!.Message, Does.Contain("Slot 6"));
            Assert.That(ex.Message, Does.Contain("embedded://"));
        });
    }

    /// <summary>
    /// Verifies that known block storage card types fail fast on bad <c>drives</c> values.
    /// </summary>
    [Test]
    public void FromProfile_KnownBlockStorageWithInvalidDrives_DoesNotSkipAndThrows()
    {
        var mockCpu = CreateMockCpu();
        var profile = CreateProfileWithSlotCard(
            5,
            "smartport",
            """
            {
              "drives": [
                { "unit": 1 },
                { "unit": 1 }
              ]
            }
            """);
        var builder = new MachineBuilder().WithCpuFactory(_ => mockCpu.Object);

        var ex = Assert.Throws<InvalidOperationException>(() => builder.FromProfile(profile));

        Assert.That(ex!.Message, Does.Contain("duplicate unit").IgnoreCase);
    }

    /// <summary>
    /// Verifies smartport drive declarations are applied as AddUnit calls, including empty bays.
    /// </summary>
    [Test]
    public void FromProfile_SmartPortDrives_AreAppliedBeforeBuildReturns()
    {
        string tempRoot = Path.Join(Path.GetTempPath(), Path.GetRandomFileName());
        Directory.CreateDirectory(tempRoot);
        try
        {
            string imageName = "disk.hdv";
            string imagePath = Path.Join(tempRoot, imageName);
            File.WriteAllBytes(imagePath, new byte[1024]);
            var mockCpu = CreateMockCpu();
            var profile = CreateProfileWithSlotCard(
                7,
                "smartport",
                $$"""
                {
                  "drives": [
                    { "unit": 1, "image": "{{imageName}}" },
                    { "unit": 2, "removable": true }
                  ]
                }
                """);
            var card = new RecordingBlockControllerSlotCard();
            using var machine = new MachineBuilder()
                .WithCpuFactory(_ => mockCpu.Object)
                .AddComponent(new SlotManager(new IOPageDispatcher()))
                .RegisterSlotCardFactory("smartport", (_, _) => card)
                .FromProfile(profile, new ProfilePathResolver(null, Path.Join(tempRoot, "profile.json")))
                .Build();

            Assert.Multiple(() =>
            {
                Assert.That(card.AddUnitCalls.Count, Is.EqualTo(2));
                Assert.That(card.AddUnitCalls[0].Declaration.Unit, Is.EqualTo(1));
                Assert.That(card.AddUnitCalls[0].ImagePath, Is.EqualTo(imagePath));
                Assert.That(card.AddUnitCalls[0].Media, Is.Not.Null);
                Assert.That(card.AddUnitCalls[1].Declaration.Unit, Is.EqualTo(2));
                Assert.That(card.AddUnitCalls[1].Declaration.Removable, Is.True);
                Assert.That(card.AddUnitCalls[1].Media, Is.Null);
            });
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    /// <summary>
    /// Verifies scsi drive declarations are applied as AddUnit calls, including empty bays.
    /// </summary>
    [Test]
    public void FromProfile_ScsiDrives_AreAppliedBeforeBuildReturns()
    {
        string tempRoot = Path.Join(Path.GetTempPath(), Path.GetRandomFileName());
        Directory.CreateDirectory(tempRoot);
        try
        {
            string imageName = "disk.hdv";
            string imagePath = Path.Join(tempRoot, imageName);
            File.WriteAllBytes(imagePath, new byte[1024]);
            var mockCpu = CreateMockCpu();
            var profile = CreateProfileWithSlotCard(
                7,
                "scsi",
                $$"""
                {
                  "drives": [
                    { "unit": 1, "image": "{{imageName}}" },
                    { "unit": 2, "removable": true }
                  ]
                }
                """);
            var card = new RecordingBlockControllerSlotCard();
            using var machine = new MachineBuilder()
                .WithCpuFactory(_ => mockCpu.Object)
                .AddComponent(new SlotManager(new IOPageDispatcher()))
                .RegisterSlotCardFactory("scsi", (_, _) => card)
                .FromProfile(profile, new ProfilePathResolver(null, Path.Join(tempRoot, "profile.json")))
                .Build();

            Assert.Multiple(() =>
            {
                Assert.That(card.AddUnitCalls.Count, Is.EqualTo(2));
                Assert.That(card.AddUnitCalls[0].Declaration.Unit, Is.EqualTo(1));
                Assert.That(card.AddUnitCalls[0].ImagePath, Is.EqualTo(imagePath));
                Assert.That(card.AddUnitCalls[0].Media, Is.Not.Null);
                Assert.That(card.AddUnitCalls[1].Declaration.Unit, Is.EqualTo(2));
                Assert.That(card.AddUnitCalls[1].Declaration.Removable, Is.True);
                Assert.That(card.AddUnitCalls[1].Media, Is.Null);
            });
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    /// <summary>
    /// Verifies a missing image on a scsi profile mount names slot and unit.
    /// </summary>
    [Test]
    public void FromProfile_ScsiMissingImage_NamesSlotAndUnit()
    {
        string tempRoot = Path.Join(Path.GetTempPath(), Path.GetRandomFileName());
        Directory.CreateDirectory(tempRoot);
        try
        {
            var mockCpu = CreateMockCpu();
            var profile = CreateProfileWithSlotCard(
                7,
                "scsi",
                """
                {
                  "drives": [
                    { "unit": 1, "image": "missing.hdv" }
                  ]
                }
                """);
            var builder = new MachineBuilder()
                .WithCpuFactory(_ => mockCpu.Object)
                .AddComponent(new SlotManager(new IOPageDispatcher()))
                .RegisterSlotCardFactory("scsi", (_, _) => new RecordingBlockControllerSlotCard())
                .FromProfile(profile, new ProfilePathResolver(null, Path.Join(tempRoot, "profile.json")));

            var ex = Assert.Throws<InvalidOperationException>(() => builder.Build());
            Assert.That(ex!.Message, Does.Contain("Slot 7 unit 1").And.Contain("missing.hdv").And.Contain("not found"));
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    /// <summary>
    /// Verifies scsi rejects network units during profile mount application.
    /// </summary>
    [Test]
    public void FromProfile_ScsiNetworkKind_ThrowsWithSlotAndUnit()
    {
        var mockCpu = CreateMockCpu();
        var profile = CreateProfileWithSlotCard(
            7,
            "scsi",
            """
            {
              "drives": [
                { "unit": 1, "kind": "network" }
              ]
            }
            """);
        var builder = new MachineBuilder()
            .WithCpuFactory(_ => mockCpu.Object)
            .AddComponent(new SlotManager(new IOPageDispatcher()))
            .RegisterSlotCardFactory("scsi", (_, _) => new RecordingBlockControllerSlotCard())
            .FromProfile(profile);

        var ex = Assert.Throws<InvalidOperationException>(() => builder.Build());
        Assert.That(ex!.Message, Does.Contain("Slot 7 unit 1").And.Contain("network").And.Contain("scsi"));
    }

    /// <summary>
    /// Verifies smartport rejects non-removable image-backed units that omit an image path.
    /// </summary>
    [Test]
    public void FromProfile_SmartPortNonRemovableWithoutImage_Throws()
    {
        var mockCpu = CreateMockCpu();
        var profile = CreateProfileWithSlotCard(
            7,
            "smartport",
            """
            {
              "drives": [
                { "unit": 1, "removable": false }
              ]
            }
            """);
        var builder = new MachineBuilder()
            .WithCpuFactory(_ => mockCpu.Object)
            .AddComponent(new SlotManager(new IOPageDispatcher()))
            .RegisterSlotCardFactory("smartport", (_, _) => new RecordingBlockControllerSlotCard())
            .FromProfile(profile);

        var ex = Assert.Throws<InvalidOperationException>(() => builder.Build());

        Assert.Multiple(() =>
        {
            Assert.That(ex!.Message, Does.Contain("Slot 7"));
            Assert.That(ex.Message, Does.Contain("non-removable"));
        });
    }

    /// <summary>
    /// Verifies an explicit Floppy35 declaration defaults removable=true when omitted and allows an empty bay.
    /// </summary>
    [Test]
    public void FromProfile_SmartPortFloppy35WithoutRemovable_BuildsAsRemovableEmptyUnit()
    {
        var mockCpu = CreateMockCpu();
        var profile = CreateProfileWithSlotCard(
            7,
            "smartport",
            """
            {
              "drives": [
                { "unit": 1, "kind": "floppy35" }
              ]
            }
            """);
        var card = new RecordingBlockControllerSlotCard();

        using IMachine machine = new MachineBuilder()
            .WithCpuFactory(_ => mockCpu.Object)
            .AddComponent(new SlotManager(new IOPageDispatcher()))
            .RegisterSlotCardFactory("smartport", (_, _) => card)
            .FromProfile(profile)
            .Build();

        Assert.Multiple(() =>
        {
            Assert.That(card.AddUnitCalls.Count, Is.EqualTo(1));
            Assert.That(card.AddUnitCalls[0].Declaration.Kind, Is.EqualTo(VolumeKind.Floppy35));
            Assert.That(card.AddUnitCalls[0].Declaration.Removable, Is.True);
            Assert.That(card.AddUnitCalls[0].Media, Is.Null);
        });
    }

    /// <summary>Explicit floppy525 builds an empty removable bay, and removable false is rejected.</summary>
    [Test]
    public void FromProfile_SmartPortFloppy525_EmptyBayAndRemovableFalse()
    {
        var mockCpu = CreateMockCpu();
        var profile = CreateProfileWithSlotCard(
            7,
            "smartport",
            """
            {
              "drives": [
                { "unit": 1, "kind": "floppy525" }
              ]
            }
            """);
        var card = new RecordingBlockControllerSlotCard();
        using IMachine machine = new MachineBuilder()
            .WithCpuFactory(_ => mockCpu.Object)
            .AddComponent(new SlotManager(new IOPageDispatcher()))
            .RegisterSlotCardFactory("smartport", (_, _) => card)
            .FromProfile(profile)
            .Build();
        Assert.Multiple(() =>
        {
            Assert.That(card.AddUnitCalls[0].Declaration.Kind, Is.EqualTo(VolumeKind.Floppy525));
            Assert.That(card.AddUnitCalls[0].Declaration.Removable, Is.True);
            Assert.That(card.AddUnitCalls[0].Media, Is.Null);
        });

        var rejected = CreateProfileWithSlotCard(
            7,
            "smartport",
            """
            {
              "drives": [
                { "unit": 1, "kind": "floppy525", "removable": false }
              ]
            }
            """);
        var builder = new MachineBuilder().WithCpuFactory(_ => mockCpu.Object);
        var ex = Assert.Throws<InvalidOperationException>(() => builder.FromProfile(rejected));
        Assert.That(ex!.Message, Does.Contain("floppy525").And.Contain("removable"));
    }

    /// <summary>An 800K image mounts on Floppy35 and a 140K image mounts on Floppy525. The crossed pair fails.</summary>
    [Test]
    public void FromProfile_FloppyImages_MountOnlyOnTheMatchingKind()
    {
        string root = Path.Join(Path.GetTempPath(), "bms-floppy-mount-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllBytes(Path.Join(root, "eight.hdv"), new byte[1600 * 512]);
            File.WriteAllBytes(Path.Join(root, "dos.do"), new byte[280 * 512]);
            var mockCpu = CreateMockCpu();
            var logger = new Moq.Mock<Serilog.ILogger>(Moq.MockBehavior.Loose);
            logger.Setup(log => log.ForContext<SmartPortCard>()).Returns(logger.Object);
            logger.Setup(log => log.ForContext<BlockDeviceRuntime>()).Returns(logger.Object);
            var profile = CreateProfileWithSlotCard(
                7,
                "smartport",
                """
                {
                  "drives": [
                    { "unit": 1, "kind": "floppy35", "image": "eight.hdv" },
                    { "unit": 2, "kind": "floppy525", "image": "dos.do" }
                  ]
                }
                """);
            using IMachine machine = new MachineBuilder()
                .WithCpuFactory(_ => mockCpu.Object)
                .AddComponent(new SlotManager(new IOPageDispatcher()))
                .RegisterSlotCardFactory("smartport", (_, _) => new SmartPortCard(logger.Object))
                .FromProfile(profile, new ProfilePathResolver(null, Path.Join(root, "profile.json")))
                .Build();
            var card = (SmartPortCard)machine.GetComponent<ISlotManager>()!.GetCard(7)!;
            Assert.Multiple(() =>
            {
                Assert.That(card.GetUnit(0).Kind, Is.EqualTo(VolumeKind.Floppy35));
                Assert.That(card.GetUnit(0).BlockCount, Is.EqualTo(1600));
                Assert.That(card.GetUnit(1).Kind, Is.EqualTo(VolumeKind.Floppy525));
                Assert.That(card.GetUnit(1).BlockCount, Is.EqualTo(280));
            });

            var crossed = CreateProfileWithSlotCard(
                5,
                "smartport",
                """
                {
                  "drives": [
                    { "unit": 1, "kind": "floppy35", "image": "dos.do" }
                  ]
                }
                """);
            var crossedBuilder = new MachineBuilder()
                .WithCpuFactory(_ => mockCpu.Object)
                .AddComponent(new SlotManager(new IOPageDispatcher()))
                .RegisterSlotCardFactory("smartport", (_, _) => new SmartPortCard(logger.Object));
            var ex = Assert.Throws<InvalidOperationException>(() =>
                crossedBuilder.FromProfile(crossed, new ProfilePathResolver(null, Path.Join(root, "profile.json"))).Build());
            Assert.That(ex!.Message, Does.Contain("floppy35").And.Contain("280").And.Contain("allowed"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies an explicit Floppy35 declaration rejects removable=false.
    /// </summary>
    [Test]
    public void FromProfile_SmartPortFloppy35WithRemovableFalse_Throws()
    {
        var mockCpu = CreateMockCpu();
        var profile = CreateProfileWithSlotCard(
            7,
            "smartport",
            """
            {
              "drives": [
                { "unit": 1, "kind": "floppy35", "removable": false }
              ]
            }
            """);
        var builder = new MachineBuilder().WithCpuFactory(_ => mockCpu.Object);

        var ex = Assert.Throws<InvalidOperationException>(() => builder.FromProfile(profile));
        Assert.That(ex!.Message, Does.Contain("floppy35").And.Contain("removable"));
    }

    /// <summary>
    /// Verifies Floppy35 block declarations reject a count that is not on the compatibility list.
    /// </summary>
    [Test]
    public void FromProfile_SmartPortFloppy35WithWrongBlocks_Throws()
    {
        var mockCpu = CreateMockCpu();
        var profile = CreateProfileWithSlotCard(
            7,
            "smartport",
            """
            {
              "drives": [
                { "unit": 1, "kind": "floppy35", "blocks": 280 }
              ]
            }
            """);
        var builder = new MachineBuilder().WithCpuFactory(_ => mockCpu.Object);

        var ex = Assert.Throws<InvalidOperationException>(() => builder.FromProfile(profile));
        Assert.That(ex!.Message, Does.Contain("not an allowed size").And.Contain("280").And.Contain("1600"));
    }

    /// <summary>
    /// Verifies PocketDrive accepts hard-disk-class sizes that are not on the floppy compatibility lists.
    /// </summary>
    [Test]
    public void FromProfile_SmartPortPocketDrive_AcceptsNonFloppySizes()
    {
        string root = Path.Join(Path.GetTempPath(), Path.GetRandomFileName());
        Directory.CreateDirectory(root);
        File.WriteAllBytes(Path.Join(root, "size-2048.hdv"), new byte[2048 * 512]);

        try
        {
            var mockCpu = CreateMockCpu();
            var profile = CreateProfileWithSlotCard(
                7,
                "smartport",
                """
                {
                  "drives": [
                    { "unit": 1, "kind": "pocketdrive", "image": "size-2048.hdv" },
                    { "unit": 2, "kind": "pocketdrive", "blocks": 65535 }
                  ]
                }
                """);
            var logger = new Moq.Mock<Serilog.ILogger>(Moq.MockBehavior.Loose);
            logger.Setup(log => log.ForContext<SmartPortCard>()).Returns(logger.Object);
            logger.Setup(log => log.ForContext<BlockDeviceRuntime>()).Returns(logger.Object);

            using IMachine machine = new MachineBuilder()
                .WithCpuFactory(_ => mockCpu.Object)
                .AddComponent(new SlotManager(new IOPageDispatcher()))
                .RegisterSlotCardFactory("smartport", (_, _) => new SmartPortCard(logger.Object))
                .FromProfile(profile, new ProfilePathResolver(null, Path.Join(root, "profile.json")))
                .Build();

            var card = (SmartPortCard)machine.GetComponent<ISlotManager>()!.GetCard(7)!;
            Assert.Multiple(() =>
            {
                Assert.That(card.GetUnit(0).Kind, Is.EqualTo(VolumeKind.PocketDrive));
                Assert.That(card.GetUnit(0).BlockCount, Is.EqualTo(2048));
                Assert.That(card.GetUnit(1).Kind, Is.EqualTo(VolumeKind.PocketDrive));
                Assert.That(card.GetUnit(1).HasMedia, Is.False);
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies PocketDrive rejects out-of-range block counts.
    /// </summary>
    /// <param name="blocks">The rejected block count.</param>
    [TestCase(65536)]
    public void FromProfile_SmartPortPocketDrive_OutOfRangeBlocks_Throws(int blocks)
    {
        string root = Path.Join(Path.GetTempPath(), Path.GetRandomFileName());

        var mockCpu = CreateMockCpu();
        var profile = CreateProfileWithSlotCard(
            7,
            "smartport",
            $$"""
            {
              "drives": [
                { "unit": 1, "kind": "pocketdrive", "image": "bad-size.hdv" }
              ]
            }
            """);
        var logger = new Moq.Mock<Serilog.ILogger>(Moq.MockBehavior.Loose);
        logger.Setup(log => log.ForContext<SmartPortCard>()).Returns(logger.Object);
        logger.Setup(log => log.ForContext<BlockDeviceRuntime>()).Returns(logger.Object);

        var builder = new MachineBuilder()
            .WithCpuFactory(_ => mockCpu.Object)
            .AddComponent(new SlotManager(new IOPageDispatcher()))
            .RegisterSlotCardFactory("smartport", (_, _) => new SmartPortCard(logger.Object))
            .FromProfile(profile, new ProfilePathResolver(null, Path.Join(root, "profile.json")));

        try
        {
            Directory.CreateDirectory(root);
            File.WriteAllBytes(Path.Join(root, "bad-size.hdv"), new byte[blocks * 512]);

            InvalidOperationException? ex = Assert.Throws<InvalidOperationException>(() => builder.Build());
            Assert.That(ex!.Message, Does.Contain("block count").And.Contain("1..65535"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies Floppy35 image-backed declarations reject non-1600-block media during build.
    /// </summary>
    [Test]
    public void FromProfile_SmartPortFloppy35ImageWrongBlockCount_Throws()
    {
        string tempRoot = Path.Join(Path.GetTempPath(), Path.GetRandomFileName());
        Directory.CreateDirectory(tempRoot);
        string imagePath = Path.Join(tempRoot, "wrong-size.hdv");
        File.WriteAllBytes(imagePath, new byte[2 * 512]);

        try
        {
            var mockCpu = CreateMockCpu();
            var profile = CreateProfileWithSlotCard(
                7,
                "smartport",
                """
                {
                  "drives": [
                    { "unit": 1, "kind": "floppy35", "image": "wrong-size.hdv" }
                  ]
                }
                """);
            var builder = new MachineBuilder()
                .WithCpuFactory(_ => mockCpu.Object)
                .AddComponent(new SlotManager(new IOPageDispatcher()))
                .RegisterSlotCardFactory(
                    "smartport",
                    (_, _) =>
                    {
                        var logger = new Moq.Mock<Serilog.ILogger>(Moq.MockBehavior.Strict);
                        logger.Setup(log => log.ForContext<SmartPortCard>()).Returns(logger.Object);
                        logger.Setup(log => log.ForContext<BlockDeviceRuntime>()).Returns(logger.Object);
                        return new SmartPortCard(logger.Object);
                    })
                .FromProfile(profile, new ProfilePathResolver(null, Path.Join(tempRoot, "profile.json")));

            var ex = Assert.Throws<InvalidOperationException>(() => builder.Build());
            Assert.That(ex!.Message, Does.Contain("Slot 7 unit 1").And.Contain("not an allowed size").And.Contain("2").And.Contain("1600"));
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    /// <summary>
    /// Verifies smartport factory timing errors include slot context.
    /// </summary>
    [Test]
    public void FromProfile_SmartPortTimingError_ReportsSlot()
    {
        var mockCpu = CreateMockCpu();
        var profile = CreateProfileWithSlotCard(
            7,
            "smartport",
            """
            {
              "timing": "instant",
              "cyclesPerBlock": 7
            }
            """);

        var builder = new MachineBuilder()
            .WithCpuFactory(_ => mockCpu.Object)
            .RegisterSlotCardFactory(
                "smartport",
                (_, config) =>
                {
                    var logger = new Moq.Mock<Serilog.ILogger>(Moq.MockBehavior.Strict);
                    logger.Setup(log => log.ForContext<SmartPortCard>()).Returns(logger.Object);
                    return SmartPortCard.FromProfileConfig(config, logger.Object);
                });

        var ex = Assert.Throws<InvalidOperationException>(() => builder.FromProfile(profile));
        Assert.That(ex!.Message, Does.Contain("Slot 7"));
    }

    /// <summary>
    /// Verifies that an unknown slot-card type fails the build even when config has a malformed drives property.
    /// </summary>
    [Test]
    public void FromProfile_UnknownSlotTypeWithMalformedDrives_ThrowsNamingTypeAndSlot()
    {
        var mockCpu = CreateMockCpu();
        var profile = CreateProfileWithSlotCard(
            3,
            "mystery-storage",
            """
            {
              "drives": "not-an-array"
            }
            """);

        var ex = Assert.Throws<InvalidOperationException>(() =>
            new MachineBuilder()
                .WithCpuFactory(_ => mockCpu.Object)
                .FromProfile(profile));

        Assert.Multiple(() =>
        {
            Assert.That(ex!.Message, Does.Contain("mystery-storage"));
            Assert.That(ex.Message, Does.Contain("slot 3"));
        });
    }

    /// <summary>
    /// Verifies that named slot sets resolve base cards plus the default set at load time.
    /// </summary>
    [Test]
    public void FromProfile_SlotSets_UsesDefaultSetCardsAndAddsRuntimeState()
    {
        var mockCpu = CreateMockCpu();
        var profile = new Core.Configuration.MachineProfile
        {
            Name = "test-profile",
            DisplayName = "Test Profile",
            Description = "Test",
            AddressSpace = 16,
            Cpu = new() { Type = "65C02", ClockSpeed = 1000000 },
            Memory = new()
            {
                Regions =
                [
                    new()
                    {
                        Name = "test-composite",
                        Type = "composite",
                        Start = "0xC000",
                        Size = "0x1000",
                        Permissions = "rw",
                    },
                ],
            },
            Devices = new()
            {
                Slots = new()
                {
                    Enabled = true,
                    Cards =
                    [
                        new()
                        {
                            Slot = 6,
                            Type = "base-card",
                        },
                    ],
                    DefaultSet = "game",
                    Sets = new Dictionary<string, Core.Configuration.SlotCardSetProfile>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["game"] = new()
                        {
                            Description = "Game profile",
                            Cards =
                            [
                                new()
                                {
                                    Slot = 4,
                                    Type = "game-card",
                                },
                            ],
                        },
                        ["workstation"] = new()
                        {
                            Description = "Work profile",
                            Cards =
                            [
                                new()
                                {
                                    Slot = 2,
                                    Type = "work-card",
                                },
                                new()
                                {
                                    Slot = 4,
                                    Type = "work-card",
                                },
                            ],
                        },
                    },
                },
            },
        };

        var createdTypes = new List<string>();
        var builder = new MachineBuilder().WithCpuFactory(_ => mockCpu.Object);
        builder.RegisterSlotCardFactory("base-card", (_, _) =>
        {
            createdTypes.Add("base-card");
            return new FakeSlotCard("base-card");
        });
        builder.RegisterSlotCardFactory("game-card", (_, _) =>
        {
            createdTypes.Add("game-card");
            return new FakeSlotCard("game-card");
        });
        builder.RegisterSlotCardFactory("work-card", (_, _) =>
        {
            createdTypes.Add("work-card");
            return new FakeSlotCard("work-card");
        });

        var machine = builder.FromProfile(profile).Build();
        var runtimeState = machine.GetComponent<SlotSetRuntimeState>();

        Assert.Multiple(() =>
        {
            Assert.That(createdTypes, Is.EquivalentTo(new[] { "base-card", "game-card" }));
            Assert.That(runtimeState, Is.Not.Null);
            Assert.That(runtimeState!.ActiveSetName, Is.EqualTo("game"));
            Assert.That(runtimeState.Sets, Contains.Key("game"));
            Assert.That(runtimeState.Sets, Contains.Key("workstation"));
            Assert.That(runtimeState.Sets["game"].Cards.Select(static card => card.Slot), Is.EquivalentTo(new[] { 4, 6 }));
            Assert.That(runtimeState.Sets["workstation"].Cards.Select(static card => card.Slot), Is.EquivalentTo(new[] { 2, 4, 6 }));
        });
    }

    /// <summary>
    /// Verifies that named slot sets fail fast when <c>defaultSet</c> is missing or invalid.
    /// </summary>
    [Test]
    public void FromProfile_SlotSets_MissingOrUnknownDefaultSet_Throws()
    {
        var mockCpu = CreateMockCpu();
        var missingDefault = CreateSlotSetProfile(defaultSet: null);
        var unknownDefault = CreateSlotSetProfile(defaultSet: "unknown");
        var missingBuilder = new MachineBuilder().WithCpuFactory(_ => mockCpu.Object);
        missingBuilder.RegisterSlotCardFactory("base-card", (_, _) => new FakeSlotCard("base-card"));
        missingBuilder.RegisterSlotCardFactory("game-card", (_, _) => new FakeSlotCard("game-card"));
        var unknownBuilder = new MachineBuilder().WithCpuFactory(_ => mockCpu.Object);
        unknownBuilder.RegisterSlotCardFactory("base-card", (_, _) => new FakeSlotCard("base-card"));
        unknownBuilder.RegisterSlotCardFactory("game-card", (_, _) => new FakeSlotCard("game-card"));

        var missingEx = Assert.Throws<InvalidOperationException>(() => missingBuilder.FromProfile(missingDefault));
        var unknownEx = Assert.Throws<InvalidOperationException>(() => unknownBuilder.FromProfile(unknownDefault));

        Assert.Multiple(() =>
        {
            Assert.That(missingEx!.Message, Does.Contain("defaultSet"));
            Assert.That(unknownEx!.Message, Does.Contain("does not match any configured set"));
        });
    }

    /// <summary>
    /// Verifies that named slot sets reject duplicate slots and out-of-range slot numbers.
    /// </summary>
    [Test]
    public void FromProfile_SlotSets_DuplicateOrOutOfRangeSlots_Throw()
    {
        var mockCpu = CreateMockCpu();
        var duplicate = CreateSlotSetProfile(
            defaultSet: "game",
            cards:
            [
                new() { Slot = 4, Type = "game-card" },
                new() { Slot = 4, Type = "base-card" },
            ]);
        var outOfRange = CreateSlotSetProfile(
            defaultSet: "game",
            cards:
            [
                new() { Slot = 8, Type = "game-card" },
            ]);
        var duplicateBuilder = new MachineBuilder().WithCpuFactory(_ => mockCpu.Object);
        duplicateBuilder.RegisterSlotCardFactory("base-card", (_, _) => new FakeSlotCard("base-card"));
        duplicateBuilder.RegisterSlotCardFactory("game-card", (_, _) => new FakeSlotCard("game-card"));
        var rangeBuilder = new MachineBuilder().WithCpuFactory(_ => mockCpu.Object);
        rangeBuilder.RegisterSlotCardFactory("base-card", (_, _) => new FakeSlotCard("base-card"));
        rangeBuilder.RegisterSlotCardFactory("game-card", (_, _) => new FakeSlotCard("game-card"));

        var duplicateEx = Assert.Throws<InvalidOperationException>(() => duplicateBuilder.FromProfile(duplicate));
        var rangeEx = Assert.Throws<InvalidOperationException>(() => rangeBuilder.FromProfile(outOfRange));

        Assert.Multiple(() =>
        {
            Assert.That(duplicateEx!.Message, Does.Contain("Duplicate slot"));
            Assert.That(rangeEx!.Message, Does.Contain("Invalid slot number"));
        });
    }

    /// <summary>
    /// Verifies that a JSON <c>defaultSet</c> which differs from the set name only by case
    /// still loads that set, using the set name's original casing.
    /// </summary>
    [Test]
    public void FromProfile_SlotSets_DefaultSetDiffersOnlyByCase_LoadsMatchingSet()
    {
        var mockCpu = CreateMockCpu();
        var profile = DeserializeSlotSetProfile(
            "game",
            """
            {
              "Game": {
                "description": "Cased game set",
                "cards": [
                  { "slot": 4, "type": "game-card" }
                ]
              },
              "workstation": {
                "cards": [
                  { "slot": 2, "type": "work-card" }
                ]
              }
            }
            """);
        var sets = profile.Devices?.Slots?.Sets;
        Assume.That(sets, Is.Not.Null);
        var jsonSets = sets!;
        Assume.That(jsonSets.ContainsKey("Game"), Is.True);
        Assume.That(jsonSets.ContainsKey("game"), Is.False, "JSON set names are case-sensitive.");

        var createdTypes = new List<string>();
        var builder = new MachineBuilder().WithCpuFactory(_ => mockCpu.Object);
        builder.RegisterSlotCardFactory("base-card", (_, _) =>
        {
            createdTypes.Add("base-card");
            return new FakeSlotCard("base-card");
        });
        builder.RegisterSlotCardFactory("game-card", (_, _) =>
        {
            createdTypes.Add("game-card");
            return new FakeSlotCard("game-card");
        });
        builder.RegisterSlotCardFactory("work-card", (_, _) =>
        {
            createdTypes.Add("work-card");
            return new FakeSlotCard("work-card");
        });

        var machine = builder.FromProfile(profile).Build();
        var runtimeState = machine.GetComponent<SlotSetRuntimeState>();

        Assert.Multiple(() =>
        {
            Assert.That(createdTypes, Is.EquivalentTo(new[] { "base-card", "game-card" }));
            Assert.That(runtimeState, Is.Not.Null);
            Assert.That(runtimeState!.ActiveSetName, Is.EqualTo("Game"));
            Assert.That(
                runtimeState.Sets[runtimeState.ActiveSetName].Cards.Select(static card => card.Type),
                Is.EquivalentTo(new[] { "base-card", "game-card" }));
        });
    }

    /// <summary>
    /// Verifies that set names which differ only by case are rejected at profile load.
    /// </summary>
    [Test]
    public void FromProfile_SlotSets_SetNamesThatDifferOnlyByCase_Throws()
    {
        var mockCpu = CreateMockCpu();
        var profile = DeserializeSlotSetProfile(
            "game",
            """
            {
              "Game": {
                "cards": [
                  { "slot": 4, "type": "game-card" }
                ]
              },
              "game": {
                "cards": [
                  { "slot": 2, "type": "work-card" }
                ]
              }
            }
            """);
        var builder = new MachineBuilder().WithCpuFactory(_ => mockCpu.Object);
        builder.RegisterSlotCardFactory("base-card", (_, _) => new FakeSlotCard("base-card"));
        builder.RegisterSlotCardFactory("game-card", (_, _) => new FakeSlotCard("game-card"));
        builder.RegisterSlotCardFactory("work-card", (_, _) => new FakeSlotCard("work-card"));

        var ex = Assert.Throws<InvalidOperationException>(() => builder.FromProfile(profile));

        Assert.Multiple(() =>
        {
            Assert.That(ex!.Message, Does.Contain("differ only by case"));
            Assert.That(ex.Message, Does.Contain("Game"));
            Assert.That(ex.Message, Does.Contain("'game'"));
        });
    }

    /// <summary>
    /// Verifies that <see cref="MachineBuilder.FromProfile"/> consumes a per-card
    /// <c>config.rom</c> string by looking up the named entry in <c>memory.rom-images</c>,
    /// loading the bytes, and pushing them into the freshly-built slot card via a
    /// public <c>LoadBootRom(byte[])</c> method. This is the wiring required for the
    /// Disk II controller (and any other card with a slot ROM) to honour the
    /// user-supplied $C600 P5A image declared in the profile.
    /// </summary>
    [Test]
    public void FromProfile_SlotCard_ConfigRom_LoadsBootRomBytesIntoCard()
    {
        var mockCpu = CreateMockCpu();

        // Lay down a sentinel ROM file on disk.
        string romPath = Path.Combine(Path.GetTempPath(), $"bm-config-rom-{Guid.NewGuid():N}.rom");
        var romBytes = new byte[256];
        romBytes[0] = 0xA9; // LDA #imm
        romBytes[1] = 0xC6;
        romBytes[2] = 0x60; // RTS
        File.WriteAllBytes(romPath, romBytes);

        try
        {
            using var configDoc = System.Text.Json.JsonDocument.Parse(
                "{\"rom\":\"slot6-boot-rom\"}");
            var configElement = configDoc.RootElement.Clone();

            var profile = new Core.Configuration.MachineProfile
            {
                Name = "test-profile",
                DisplayName = "Test Profile",
                Description = "Test",
                AddressSpace = 16,
                Cpu = new() { Type = "65C02", ClockSpeed = 1000000 },
                Memory = new()
                {
                    RomImages =
                    [
                        new()
                        {
                            Name = "slot6-boot-rom",
                            Source = romPath,
                            Size = "0x100",
                            Required = true,
                        },
                    ],
                    Regions =
                    [
                        new()
                        {
                            Name = "test-composite",
                            Type = "composite",
                            Start = "0xC000",
                            Size = "0x1000",
                            Permissions = "rw",
                        },
                    ],
                },
                Devices = new()
                {
                    Slots = new()
                    {
                        Enabled = true,
                        Cards =
                        [
                            new()
                            {
                                Slot = 6,
                                Type = "fakebootcard",
                                Config = configElement,
                            },
                        ],
                    },
                },
            };

            var fakeCard = new FakeBootRomSlotCard();

            var builder = new MachineBuilder()
                .WithCpuFactory(_ => mockCpu.Object);

            builder.RegisterSlotCardFactory("fakebootcard", (_, _) => fakeCard);

            builder.FromProfile(profile);

            Assert.Multiple(() =>
            {
                Assert.That(fakeCard.LoadedRom, Is.Not.Null, "LoadBootRom should have been invoked.");
                Assert.That(fakeCard.LoadedRom!.Length, Is.EqualTo(256));
                Assert.That(fakeCard.LoadedRom[0], Is.EqualTo((byte)0xA9));
                Assert.That(fakeCard.LoadedRom[1], Is.EqualTo((byte)0xC6));
                Assert.That(fakeCard.LoadedRom[2], Is.EqualTo((byte)0x60));
            });
        }
        finally
        {
            if (File.Exists(romPath))
            {
                File.Delete(romPath);
            }
        }
    }

    /// <summary>
    /// Verifies that <see cref="MachineBuilder.FromProfile"/> raises a clear diagnostic
    /// when <c>config.rom</c> names a ROM image that is not declared in
    /// <c>memory.rom-images</c>, instead of silently dropping the configuration.
    /// </summary>
    [Test]
    public void FromProfile_SlotCard_ConfigRom_UnknownRomImage_Throws()
    {
        var mockCpu = CreateMockCpu();

        using var configDoc = System.Text.Json.JsonDocument.Parse(
            "{\"rom\":\"missing-rom\"}");
        var configElement = configDoc.RootElement.Clone();

        var profile = new Core.Configuration.MachineProfile
        {
            Name = "test-profile",
            DisplayName = "Test Profile",
            Description = "Test",
            AddressSpace = 16,
            Cpu = new() { Type = "65C02", ClockSpeed = 1000000 },
            Memory = new()
            {
                Regions =
                [
                    new()
                    {
                        Name = "test-composite",
                        Type = "composite",
                        Start = "0xC000",
                        Size = "0x1000",
                        Permissions = "rw",
                    },
                ],
            },
            Devices = new()
            {
                Slots = new()
                {
                    Enabled = true,
                    Cards =
                    [
                        new()
                        {
                            Slot = 6,
                            Type = "fakebootcard-missing",
                            Config = configElement,
                        },
                    ],
                },
            },
        };

        var builder = new MachineBuilder()
            .WithCpuFactory(_ => mockCpu.Object);
        builder.RegisterSlotCardFactory("fakebootcard-missing", (_, _) => new FakeBootRomSlotCard());

        var ex = Assert.Throws<InvalidOperationException>(() => builder.FromProfile(profile));
        Assert.That(ex!.Message, Does.Contain("missing-rom"));
    }

    /// <summary>
    /// Verifies that <see cref="MachineBuilder.FromProfile"/> raises a clear diagnostic
    /// when <c>config.rom</c> targets a slot card whose type does not implement the
    /// reflected <c>LoadBootRom(byte[])</c> contract — preventing silent loss of the
    /// requested ROM image.
    /// </summary>
    [Test]
    public void FromProfile_SlotCard_ConfigRom_CardWithoutLoadBootRom_Throws()
    {
        var mockCpu = CreateMockCpu();

        string romPath = Path.Combine(Path.GetTempPath(), $"bm-config-rom-{Guid.NewGuid():N}.rom");
        File.WriteAllBytes(romPath, new byte[256]);

        try
        {
            using var configDoc = System.Text.Json.JsonDocument.Parse(
                "{\"rom\":\"slot6-boot-rom\"}");
            var configElement = configDoc.RootElement.Clone();

            var profile = new Core.Configuration.MachineProfile
            {
                Name = "test-profile",
                DisplayName = "Test Profile",
                Description = "Test",
                AddressSpace = 16,
                Cpu = new() { Type = "65C02", ClockSpeed = 1000000 },
                Memory = new()
                {
                    RomImages =
                    [
                        new()
                        {
                            Name = "slot6-boot-rom",
                            Source = romPath,
                            Size = "0x100",
                            Required = true,
                        },
                    ],
                    Regions =
                    [
                        new()
                        {
                            Name = "test-composite",
                            Type = "composite",
                            Start = "0xC000",
                            Size = "0x1000",
                            Permissions = "rw",
                        },
                    ],
                },
                Devices = new()
                {
                    Slots = new()
                    {
                        Enabled = true,
                        Cards =
                        [
                            new()
                            {
                                Slot = 6,
                                Type = "fakecard-noloader",
                                Config = configElement,
                            },
                        ],
                    },
                },
            };

            var builder = new MachineBuilder()
                .WithCpuFactory(_ => mockCpu.Object);
            builder.RegisterSlotCardFactory("fakecard-noloader", (_, _) => new FakeSlotCard());

            var ex = Assert.Throws<InvalidOperationException>(() => builder.FromProfile(profile));
            Assert.That(ex!.Message, Does.Contain("LoadBootRom"));
        }
        finally
        {
            if (File.Exists(romPath))
            {
                File.Delete(romPath);
            }
        }
    }

    private static Mock<ICpu> CreateMockCpu()
    {
        var mockCpu = new Mock<ICpu>();
        mockCpu.Setup(c => c.Halted).Returns(false);
        mockCpu.Setup(c => c.IsStopRequested).Returns(false);
        mockCpu.Setup(c => c.Step()).Returns(new CpuStepResult(CpuRunState.Running, 1));
        return mockCpu;
    }

    private static Core.Configuration.MachineProfile DeserializeSlotSetProfile(string defaultSet, string setsJson)
    {
        string json = $$"""
            {
              "name": "test-profile",
              "displayName": "Test Profile",
              "description": "Test",
              "addressSpace": 16,
              "cpu": { "type": "65C02", "clockSpeed": 1000000 },
              "memory": {
                "regions": [
                  {
                    "name": "test-composite",
                    "type": "composite",
                    "start": "0xC000",
                    "size": "0x1000",
                    "permissions": "rw"
                  }
                ]
              },
              "devices": {
                "slots": {
                  "enabled": true,
                  "defaultSet": "{{defaultSet}}",
                  "cards": [
                    { "slot": 6, "type": "base-card" }
                  ],
                  "sets": {{setsJson}}
                }
              }
            }
            """;

        return new Core.Configuration.MachineProfileSerializer().Deserialize(json);
    }

    private static Core.Configuration.MachineProfile CreateSlotSetProfile(
        string? defaultSet,
        IReadOnlyList<Core.Configuration.SlotSetCardProfile>? cards = null)
    {
        return new Core.Configuration.MachineProfile
        {
            Name = "test-profile",
            DisplayName = "Test Profile",
            Description = "Test",
            AddressSpace = 16,
            Cpu = new() { Type = "65C02", ClockSpeed = 1000000 },
            Memory = new()
            {
                Regions =
                [
                    new()
                    {
                        Name = "test-composite",
                        Type = "composite",
                        Start = "0xC000",
                        Size = "0x1000",
                        Permissions = "rw",
                    },
                ],
            },
            Devices = new()
            {
                Slots = new()
                {
                    Enabled = true,
                    Cards =
                    [
                        new()
                        {
                            Slot = 6,
                            Type = "base-card",
                        },
                    ],
                    DefaultSet = defaultSet,
                    Sets = new Dictionary<string, Core.Configuration.SlotCardSetProfile>
                    {
                        ["game"] = new()
                        {
                            Cards = cards is null ? [new() { Slot = 4, Type = "game-card" }] : cards.ToList(),
                        },
                    },
                },
            },
        };
    }

    private static Core.Configuration.MachineProfile CreateProfileWithSlotCard(int slot, string cardType, string configJson)
    {
        using var configDoc = System.Text.Json.JsonDocument.Parse(configJson);
        return new Core.Configuration.MachineProfile
        {
            Name = "test-profile",
            DisplayName = "Test Profile",
            Description = "Test",
            AddressSpace = 16,
            Cpu = new() { Type = "65C02", ClockSpeed = 1000000 },
            Memory = new()
            {
                Regions =
                [
                    new()
                    {
                        Name = "test-composite",
                        Type = "composite",
                        Start = "0xC000",
                        Size = "0x1000",
                        Permissions = "rw",
                    },
                ],
            },
            Devices = new()
            {
                Slots = new()
                {
                    Enabled = true,
                    Cards =
                    [
                        new()
                        {
                            Slot = slot,
                            Type = cardType,
                            Config = configDoc.RootElement.Clone(),
                        },
                    ],
                },
            },
        };
    }

    private sealed class TestComponent
    {
        public string Name { get; set; } = string.Empty;
    }

    /// <summary>
    /// Minimal <see cref="ISlotCard"/> implementation used by slot-card factory tests
    /// to verify that <see cref="MachineBuilder.RegisterSlotCardFactory"/> and
    /// <see cref="MachineBuilder.FromProfile"/> plumb the per-card configuration blob
    /// through to the factory.
    /// </summary>
    private sealed class FakeSlotCard : ISlotCard
    {
        private readonly string deviceType;

        public FakeSlotCard()
            : this(nameof(FakeSlotCard).ToLowerInvariant())
        {
        }

        public FakeSlotCard(string deviceType)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(deviceType);
            this.deviceType = deviceType;
        }

        public string Name => "FakeSlotCard";

        public string DeviceType => this.deviceType;

        public PeripheralKind Kind => PeripheralKind.SlotCard;

        public int SlotNumber { get; set; }

        public SlotIOHandlers? IOHandlers => null;

        public IBusTarget? ROMRegion => null;

        public IBusTarget? ExpansionROMRegion => null;

        public void Initialize(IEventContext context)
        {
        }

        public void Reset()
        {
        }

        public void OnExpansionROMSelected()
        {
        }

        public void OnExpansionROMDeselected()
        {
        }
    }

    /// <summary>
    /// Slot-card test double exposing a public <c>LoadBootRom(byte[])</c> method that
    /// captures the bytes pushed in by <see cref="MachineBuilder.FromProfile"/> when a
    /// per-card <c>config.rom</c> entry is resolved against <c>memory.rom-images</c>.
    /// </summary>
    private sealed class FakeBootRomSlotCard : ISlotCard
    {
        public string Name => "FakeBootRomSlotCard";

        public string DeviceType => "fakebootcard";

        public PeripheralKind Kind => PeripheralKind.SlotCard;

        public int SlotNumber { get; set; }

        public SlotIOHandlers? IOHandlers => null;

        public IBusTarget? ROMRegion => null;

        public IBusTarget? ExpansionROMRegion => null;

        public byte[]? LoadedRom { get; private set; }

        public void LoadBootRom(byte[] romData)
        {
            ArgumentNullException.ThrowIfNull(romData);
            LoadedRom = (byte[])romData.Clone();
        }

        public void Initialize(IEventContext context)
        {
        }

        public void Reset()
        {
        }

        public void OnExpansionROMSelected()
        {
        }

        public void OnExpansionROMDeselected()
        {
        }
    }

    private sealed class RecordingDiskControllerSlotCard : ISlotCard, IDiskController
    {
        private readonly I525Media?[] mounted = new I525Media?[2];
        private readonly string?[] mountedPaths = new string?[2];

        public string Name => "RecordingDiskControllerSlotCard";

        public string DeviceType => "DiskII";

        public PeripheralKind Kind => PeripheralKind.SlotCard;

        public int SlotNumber { get; set; }

        public SlotIOHandlers? IOHandlers => null;

        public IBusTarget? ROMRegion => null;

        public IBusTarget? ExpansionROMRegion => null;

        public int DriveCount => 2;

        public List<(int DriveIndex, string? ImagePath)> MountCalls { get; } = [];

        public void Initialize(IEventContext context)
        {
        }

        public void Reset()
        {
        }

        public void OnExpansionROMSelected()
        {
        }

        public void OnExpansionROMDeselected()
        {
        }

        public void Mount(int driveIndex, I525Media media, string? imagePath = null)
        {
            if (driveIndex < 0 || driveIndex >= this.DriveCount)
            {
                throw new ArgumentOutOfRangeException(nameof(driveIndex));
            }

            mounted[driveIndex] = media;
            mountedPaths[driveIndex] = imagePath;
            MountCalls.Add((driveIndex, imagePath));
        }

        public bool Eject(int driveIndex)
        {
            if (driveIndex < 0 || driveIndex >= this.DriveCount)
            {
                throw new ArgumentOutOfRangeException(nameof(driveIndex));
            }

            bool hadMedia = mounted[driveIndex] is not null;
            mounted[driveIndex] = null;
            mountedPaths[driveIndex] = null;
            return hadMedia;
        }

        public void Flush(int driveIndex)
        {
        }

        public DriveSnapshot GetDriveSnapshot(int driveIndex)
        {
            if (driveIndex < 0 || driveIndex >= this.DriveCount)
            {
                throw new ArgumentOutOfRangeException(nameof(driveIndex));
            }

            return new DriveSnapshot(
                Selected: false,
                MotorOn: false,
                PhaseLatch: 0,
                QuarterTrack: 0,
                WriteProtect: mounted[driveIndex]?.IsReadOnly ?? false,
                HasMedia: mounted[driveIndex] is not null,
                MountedImagePath: mountedPaths[driveIndex]);
        }

        public I525Media? GetMedia(int driveIndex)
        {
            if (driveIndex < 0 || driveIndex >= this.DriveCount)
            {
                throw new ArgumentOutOfRangeException(nameof(driveIndex));
            }

            return mounted[driveIndex];
        }

        // No cached track, so the interface's flush-before-drop has nothing to preserve.
        public void InvalidateTrackCache(int driveIndex)
        {
            if (driveIndex < 0 || driveIndex >= this.DriveCount)
            {
                throw new ArgumentOutOfRangeException(nameof(driveIndex));
            }
        }

        public DiskActivitySnapshot GetActivitySnapshot()
            => new(
                dataReadCount: 0,
                freshByteCount: 0,
                settleSuppressedReadCount: 0,
                staleByteCount: 0,
                dataWriteCount: 0,
                phasePulseCount: 0,
                phaseNoOpCount: 0,
                trackChangeCount: 0,
                motorOnCount: 0,
                motorOffCount: 0,
                driveSelectCount: 0,
                cacheLoadCount: 0,
                cacheFlushCount: 0,
                motorOffPending: false,
                drives: []);
    }

    private sealed class RecordingBlockControllerSlotCard : ISlotCard, IProfileStorageCard
    {
        public string Name => "RecordingBlockControllerSlotCard";

        public string DeviceType => "SmartPort";

        public PeripheralKind Kind => PeripheralKind.SlotCard;

        public int SlotNumber { get; set; }

        public SlotIOHandlers? IOHandlers => null;

        public IBusTarget? ROMRegion => null;

        public IBusTarget? ExpansionROMRegion => null;

        public List<(DriveDeclaration Declaration, IBlockMedia? Media, string? ImagePath)> AddUnitCalls { get; } = [];

        public void AddUnit(DriveDeclaration declaration, IBlockMedia? media, string? imagePath)
        {
            ArgumentNullException.ThrowIfNull(declaration);
            AddUnitCalls.Add((declaration, media, imagePath));
        }

        public void Initialize(IEventContext context)
        {
        }

        public void Reset()
        {
        }

        public void OnExpansionROMSelected()
        {
        }

        public void OnExpansionROMDeselected()
        {
        }
    }
}