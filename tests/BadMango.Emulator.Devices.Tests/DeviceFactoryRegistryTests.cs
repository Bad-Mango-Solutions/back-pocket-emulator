// <copyright file="DeviceFactoryRegistryTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Collections;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Devices.Interfaces;
using BadMango.Unit.Components;

using Serilog;

/// <summary>
/// Unit tests for the <see cref="DeviceFactoryRegistry"/> class.
/// </summary>
[TestFixture]
public class DeviceFactoryRegistryTests
{
    /// <summary>
    /// Verifies that construction discovers motherboard device factories.
    /// </summary>
    [Test]
    public void Constructor_DiscoversMotherboardDeviceFactories()
    {
        var registry = new DeviceFactoryRegistry();

        Assert.That(registry.MotherboardDeviceFactories, Does.ContainKey("speaker"));
    }

    /// <summary>
    /// Verifies that construction discovers keyboard device factory.
    /// </summary>
    [Test]
    public void Constructor_DiscoversAppleIIeKeyboardFactory()
    {
        var registry = new DeviceFactoryRegistry();

        Assert.That(registry.MotherboardDeviceFactories, Does.ContainKey("keyboard"));
    }

    /// <summary>
    /// Verifies that construction discovers video device factory.
    /// </summary>
    [Test]
    public void Constructor_DiscoversVideoDeviceFactory()
    {
        var registry = new DeviceFactoryRegistry();

        Assert.That(registry.MotherboardDeviceFactories, Does.ContainKey("video"));
    }

    /// <summary>
    /// Verifies that construction discovers the RGB card factory.
    /// </summary>
    [Test]
    public void Constructor_DiscoversRgbCardFactory()
    {
        var registry = new DeviceFactoryRegistry();

        Assert.That(registry.MotherboardDeviceFactories, Does.ContainKey("rgb-card"));
    }

    /// <summary>
    /// Verifies that construction discovers slot card factories.
    /// </summary>
    [Test]
    public void Constructor_DiscoversSlotCardFactories()
    {
        var registry = new DeviceFactoryRegistry();

        Assert.That(registry.SlotCardFactories, Does.ContainKey("pocketwatch"));
        Assert.That(registry.SlotCardFactories, Does.ContainKey("pocketserial"));
        Assert.That(registry.SlotCardFactories, Does.Not.ContainKey("superserial"));
    }

    /// <summary>
    /// Verifies that speaker factory creates a valid SpeakerController.
    /// </summary>
    [Test]
    public void SpeakerFactory_CreatesSpeakerController()
    {
        var registry = new DeviceFactoryRegistry();

        var factory = registry.MotherboardDeviceFactories["speaker"];
        using var device = factory(null!) as IDisposable;

        Assert.That(device, Is.Not.Null);
        Assert.That(device, Is.InstanceOf<IMotherboardDevice>());
    }

    /// <summary>
    /// Verifies that keyboard factory creates a valid AppleIIeKeyboard.
    /// </summary>
    [Test]
    public void KeyboardFactory_CreatesAppleIIeKeyboard()
    {
        var registry = new DeviceFactoryRegistry();

        var factory = registry.MotherboardDeviceFactories["keyboard"];
        var device = factory(null!);

        Assert.That(device, Is.Not.Null);
        Assert.That(device, Is.InstanceOf<IKeyboardDevice>());
        Assert.That(device.Name, Is.EqualTo("Keyboard"));
    }

    /// <summary>
    /// Verifies that video factory creates a valid VideoDevice.
    /// </summary>
    [Test]
    public void VideoFactory_CreatesVideoDevice()
    {
        var registry = new DeviceFactoryRegistry();

        var factory = registry.MotherboardDeviceFactories["video"];
        var device = factory(null!);

        Assert.That(device, Is.Not.Null);
        Assert.That(device, Is.InstanceOf<IVideoDevice>());
        Assert.That(device.Name, Is.EqualTo("Video Device"));
    }

    /// <summary>
    /// Verifies that pocketwatch factory creates a valid PocketWatchCard.
    /// </summary>
    [Test]
    public void PocketWatchFactory_CreatesPocketWatchCard()
    {
        var registry = new DeviceFactoryRegistry();

        var factory = registry.SlotCardFactories["pocketwatch"];
        var card = factory(null!, null);

        Assert.That(card, Is.Not.Null);
        Assert.That(card, Is.InstanceOf<ISlotCard>());
        Assert.That(card.Name, Is.EqualTo("PocketWatch"));
    }

    /// <summary>
    /// Verifies that the pocketserial factory creates a valid PocketSerialCard.
    /// </summary>
    [Test]
    public void PocketSerialFactory_CreatesPocketSerialCard()
    {
        var registry = new DeviceFactoryRegistry();

        var factory = registry.SlotCardFactories["pocketserial"];
        var card = factory(null!, null);

        Assert.That(card, Is.Not.Null);
        Assert.That(card, Is.InstanceOf<PocketSerialCard>());
        Assert.That(card.Name, Is.EqualTo("PocketSerial"));
    }

    /// <summary>
    /// Verifies that device type lookups are case-insensitive.
    /// </summary>
    [Test]
    public void Factories_AreCaseInsensitive()
    {
        var registry = new DeviceFactoryRegistry();

        Assert.Multiple(() =>
        {
            Assert.That(registry.MotherboardDeviceFactories, Does.ContainKey("SPEAKER"));
            Assert.That(registry.MotherboardDeviceFactories, Does.ContainKey("Speaker"));
            Assert.That(registry.MotherboardDeviceFactories, Does.ContainKey("KEYBOARD"));
            Assert.That(registry.MotherboardDeviceFactories, Does.ContainKey("Keyboard"));
            Assert.That(registry.MotherboardDeviceFactories, Does.ContainKey("VIDEO"));
            Assert.That(registry.MotherboardDeviceFactories, Does.ContainKey("Video"));
            Assert.That(registry.SlotCardFactories, Does.ContainKey("POCKETWATCH"));
            Assert.That(registry.SlotCardFactories, Does.ContainKey("PocketWatch"));
            Assert.That(registry.SlotCardFactories, Does.ContainKey("DISK-II-COMPATIBLE"));
            Assert.That(registry.SlotCardFactories, Does.ContainKey("Disk-II-Compatible"));
            Assert.That(registry.SlotCardFactories, Does.ContainKey("SCSI"));
            Assert.That(registry.SlotCardFactories, Does.ContainKey("Scsi"));
        });
    }

    /// <summary>
    /// Verifies that construction discovers the SCSI slot card factory.
    /// </summary>
    [Test]
    public void Constructor_DiscoversScsiFactory()
    {
        var registry = new DeviceFactoryRegistry();

        Assert.That(registry.SlotCardFactories, Does.ContainKey("scsi"));
    }

    /// <summary>
    /// Verifies that construction discovers the DrivePort slot card factory.
    /// </summary>
    [Test]
    public void Constructor_DiscoversDrivePortFactory()
    {
        var registry = new DeviceFactoryRegistry();

        Assert.That(registry.SlotCardFactories, Does.ContainKey("driveport"));
    }

    /// <summary>
    /// Verifies that the DrivePort factory creates a valid <see cref="DrivePortCard"/>.
    /// </summary>
    [Test]
    public void DrivePortFactory_CreatesDrivePortCard()
    {
        var registry = new DeviceFactoryRegistry();

        var factory = registry.SlotCardFactories["driveport"];
        var card = factory(null!, null);

        Assert.That(card, Is.InstanceOf<DrivePortCard>());
        Assert.That(card.Name, Is.EqualTo("DrivePort"));
    }

    /// <summary>
    /// Verifies that the SCSI factory creates a valid <see cref="ScsiCard"/>.
    /// </summary>
    [Test]
    public void ScsiFactory_CreatesScsiCard()
    {
        var registry = new DeviceFactoryRegistry();

        var factory = registry.SlotCardFactories["scsi"];
        var card = factory(null!, null);

        Assert.That(card, Is.InstanceOf<ScsiCard>());
        Assert.That(card.Name, Is.EqualTo("SCSI"));
    }

    /// <summary>
    /// Verifies that construction discovers the Disk II compatible slot card factory.
    /// The full <see cref="DiskIIController"/> is the registered implementation; the
    /// registry resolves its <see cref="Serilog.ILogger"/> dependency at invocation time.
    /// </summary>
    [Test]
    public void Constructor_DiscoversDiskIIFactory()
    {
        var registry = new DeviceFactoryRegistry();

        Assert.That(registry.SlotCardFactories, Does.ContainKey("disk-ii-compatible"));
    }

    /// <summary>
    /// Verifies that the Disk II factory produces the full <see cref="DiskIIController"/>
    /// (not the stub), demonstrating that the registry can satisfy constructor
    /// dependencies (here, an injected <see cref="Serilog.ILogger"/>).
    /// </summary>
    [Test]
    public void DiskIIFactory_CreatesFullDiskIIController()
    {
        var registry = new DeviceFactoryRegistry();

        var factory = registry.SlotCardFactories["disk-ii-compatible"];
        var card = factory(null!, null);

        Assert.That(card, Is.Not.Null);
        Assert.That(card, Is.InstanceOf<DiskIIController>());
        Assert.That(card.DeviceType, Is.EqualTo("DiskII"));
    }

    /// <summary>
    /// Verifies that the configurable <see cref="DeviceFactoryRegistry.LoggerFactory"/>
    /// is consulted when the registry constructs a device that takes an injected logger.
    /// </summary>
    [Test]
    public void DiskIIFactory_UsesConfiguredLoggerFactory()
    {
        var loggerMock = Generator.Log();
        var requestedTypes = new List<Type>();
        var registry = new DeviceFactoryRegistry(t =>
        {
            requestedTypes.Add(t);
            return loggerMock.Object;
        });
        var factory = registry.SlotCardFactories["disk-ii-compatible"];
        var card = factory(null!, null);

        Assert.That(card, Is.InstanceOf<DiskIIController>());
        Assert.That(requestedTypes, Does.Contain(typeof(DiskIIController)));
    }

    /// <summary>
    /// Verifies that the auto-discovered speaker factory uses the logger-taking
    /// <see cref="SpeakerController"/> constructor and obtains its logger from
    /// <see cref="DeviceFactoryRegistry.LoggerFactory"/>.
    /// </summary>
    [Test]
    public void SpeakerFactory_UsesConfiguredLoggerFactory()
    {
        var loggerMock = Generator.Log();
        var requestedTypes = new List<Type>();
        var registry = new DeviceFactoryRegistry(t =>
        {
            requestedTypes.Add(t);
            return loggerMock.Object;
        });
        var factory = registry.MotherboardDeviceFactories["speaker"];
        using var device = factory(null!) as IDisposable;

        Assert.That(device, Is.InstanceOf<SpeakerController>());
        Assert.That(requestedTypes, Does.Contain(typeof(SpeakerController)));
    }

    /// <summary>
    /// Two registries keep independent factories, including explicit registrations.
    /// </summary>
    [Test]
    public void Constructor_DiscoversBuiltIns_AndKeepsRegistriesIsolated()
    {
        var registryA = new DeviceFactoryRegistry();
        var registryB = new DeviceFactoryRegistry();

        Assert.Multiple(() =>
        {
            Assert.That(registryA.MotherboardDeviceFactories, Does.ContainKey("speaker"));
            Assert.That(registryA.SlotCardFactories, Does.ContainKey("pocketwatch"));
            Assert.That(registryA.SlotCardFactories, Does.ContainKey("disk-ii-compatible"));
        });

        registryA.RegisterMotherboardDeviceFactory("test-device", builder => registryA.MotherboardDeviceFactories["prodos-clock"](builder));
        registryA.RegisterSlotCardFactory("test-card", (_, _) => registryA.SlotCardFactories["pocketwatch"](null!, null));

        Assert.Multiple(() =>
        {
            Assert.That(registryA.MotherboardDeviceFactories, Does.ContainKey("test-device"));
            Assert.That(registryA.MotherboardDeviceFactories, Does.ContainKey("TEST-DEVICE"));
            Assert.That(registryA.SlotCardFactories, Does.ContainKey("test-card"));
            Assert.That(registryA.SlotCardFactories, Does.ContainKey("TEST-CARD"));
            Assert.That(registryB.MotherboardDeviceFactories, Does.Not.ContainKey("test-device"));
            Assert.That(registryB.SlotCardFactories, Does.Not.ContainKey("test-card"));
        });

        var originalSpeaker = registryA.MotherboardDeviceFactories["speaker"];
        var originalPocketWatch = registryA.SlotCardFactories["pocketwatch"];
        Assert.Throws<ArgumentException>(() => registryA.RegisterMotherboardDeviceFactory("SPEAKER", builder => originalSpeaker(builder)));
        Assert.Throws<ArgumentException>(() => registryA.RegisterSlotCardFactory("POCKETWATCH", (builder, config) => originalPocketWatch(builder, config)));
        Assert.That(registryA.MotherboardDeviceFactories["speaker"], Is.SameAs(originalSpeaker));
        Assert.That(registryA.SlotCardFactories["pocketwatch"], Is.SameAs(originalPocketWatch));

        Assert.Throws<ArgumentNullException>(() => registryA.RegisterMotherboardDeviceFactory("another-device", null!));
        Assert.Throws<ArgumentNullException>(() => registryA.RegisterSlotCardFactory("another-card", null!));
        Assert.Throws<ArgumentException>(() => registryA.RegisterMotherboardDeviceFactory(" ", builder => originalSpeaker(builder)));
        Assert.Throws<ArgumentException>(() => registryA.RegisterSlotCardFactory("\t", (builder, config) => originalPocketWatch(builder, config)));
    }

    /// <summary>
    /// Snapshots stay frozen, and a builder keeps the factories copied onto it.
    /// </summary>
    [Test]
    public void Snapshots_DoNotChange_AndBuildersKeepCopiedFactories()
    {
        var registryA = new DeviceFactoryRegistry();
        var snapshot = registryA.MotherboardDeviceFactories;
        var slotSnapshot = registryA.SlotCardFactories;
        var skippedSnapshot = registryA.SkippedDeviceTypes;
        registryA.RegisterMotherboardDeviceFactory(
            "later-device",
            builder => registryA.MotherboardDeviceFactories["speaker"](builder));

        Assert.Multiple(() =>
        {
            Assert.That(snapshot, Is.InstanceOf<IDictionary>());
            Assert.That(((IDictionary)snapshot).IsReadOnly, Is.True);
            Assert.That(slotSnapshot, Is.InstanceOf<IDictionary>());
            Assert.That(((IDictionary)slotSnapshot).IsReadOnly, Is.True);
            Assert.That(skippedSnapshot, Is.InstanceOf<IDictionary>());
            Assert.That(((IDictionary)skippedSnapshot).IsReadOnly, Is.True);
            Assert.That(snapshot, Does.ContainKey("SPEAKER"));
            Assert.That(slotSnapshot, Does.ContainKey("POCKETWATCH"));
            Assert.That(snapshot, Does.Not.ContainKey("later-device"));
            Assert.That(registryA.MotherboardDeviceFactories, Does.ContainKey("later-device"));
        });

        int invocations = 0;
        MachineProfile profile = CreateDefaultTestProfile();
        var builderBefore = new MachineBuilder()
            .RegisterAllDeviceFactories(registryA)
            .WithCpuFactory(TestCpuFactory.Create());
        registryA.RegisterMotherboardDeviceFactory(
            "test-device",
            builder =>
            {
                invocations++;
                return registryA.MotherboardDeviceFactories["prodos-clock"](builder);
            });
        var builderAfter = new MachineBuilder()
            .RegisterAllDeviceFactories(registryA)
            .WithCpuFactory(TestCpuFactory.Create());

        InvalidOperationException beforeEx = Assert.Throws<InvalidOperationException>(
            () => builderBefore.FromProfile(profile))!;
        using IMachine machineAfter = builderAfter.FromProfile(profile).Build();

        Assert.Multiple(() =>
        {
            Assert.That(beforeEx.Message, Does.Contain("test-device"));
            Assert.That(invocations, Is.EqualTo(1));
            Assert.That(machineAfter, Is.Not.Null);
        });
    }

    /// <summary>
    /// Each registry invokes only its own logger delegate when creating devices.
    /// </summary>
    [Test]
    public void DeviceCreation_UsesOnlyThatRegistryLogger()
    {
        var requestedA = new List<Type>();
        var requestedB = new List<Type>();
        var registryA = new DeviceFactoryRegistry(type =>
        {
            requestedA.Add(type);
            return Generator.Log().Object;
        });
        var registryB = new DeviceFactoryRegistry(type =>
        {
            requestedB.Add(type);
            return Generator.Log().Object;
        });

        CreateLoggedDevices(registryA);
        Assert.That(requestedA, Is.Not.Empty);
        Assert.That(requestedB, Is.Empty);

        int requestedACount = requestedA.Count;
        CreateLoggedDevices(registryB);
        Assert.That(requestedA, Has.Count.EqualTo(requestedACount));
        Assert.That(requestedB, Is.Not.Empty);

        CreateLoggedDevices(new DeviceFactoryRegistry());
        CreateLoggedDevices(new DeviceFactoryRegistry(_ => null!));
    }

    /// <summary>
    /// A logger callback does not hold the registry lock.
    /// </summary>
    [Test]
    public void LoggerCallback_DoesNotHoldRegistryLock()
    {
        using var entered = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        TimeSpan timeout = TimeSpan.FromSeconds(10);
        var registry = new DeviceFactoryRegistry(_ =>
        {
            entered.Set();
            release.Wait();
            return new LoggerConfiguration().CreateLogger();
        });

        try
        {
            Task createTask = Task.Run(() => registry.SlotCardFactories["disk-ii-compatible"](null!, null));
            Assert.That(entered.Wait(timeout), Is.True, "The logger callback did not start.");

            Task registerTask = Task.Run(() => registry.RegisterMotherboardDeviceFactory(
                "late-device",
                builder => registry.MotherboardDeviceFactories["speaker"](builder)));
            Assert.That(registerTask.Wait(timeout), Is.True, "Registration blocked while the logger callback was running.");
            Assert.That(registry.MotherboardDeviceFactories, Does.ContainKey("late-device"));
            Assert.That(release.IsSet, Is.False);
            Assert.That(createTask.IsCompleted, Is.False);

            release.Set();
            Assert.That(createTask.Wait(timeout), Is.True, "Device creation did not finish.");
        }
        finally
        {
            release.Set();
        }
    }

    private static void CreateLoggedDevices(DeviceFactoryRegistry registry)
    {
        using var speaker = registry.MotherboardDeviceFactories["speaker"](null!) as IDisposable;
        _ = registry.SlotCardFactories["disk-ii-compatible"](null!, null);
        _ = registry.SlotCardFactories["pocketwatch"](null!, null);
        _ = registry.SlotCardFactories["pocketserial"](null!, null);
        Assert.That(speaker, Is.Not.Null);
    }

    private static MachineProfile CreateDefaultTestProfile()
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
            Devices = new()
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
            },
        };
    }
}