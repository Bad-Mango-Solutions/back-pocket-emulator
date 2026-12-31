// <copyright file="MachineBuilderDrivePortTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Tests;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Cpu;
using BadMango.Emulator.Core.Drives;
using BadMango.Emulator.Core.Interfaces.Cpu;
using BadMango.Emulator.Devices;

using Moq;

/// <summary>
/// Tests DrivePort profile integration through <see cref="MachineBuilder"/>.
/// </summary>
[TestFixture]
public sealed class MachineBuilderDrivePortTests
{
    /// <summary>
    /// Verifies a configured high-unit DrivePort profile loads mixed storage kinds.
    /// </summary>
    [Test]
    public void FromProfile_DrivePortWithConfiguredMaximum_BuildsMixedHighUnits()
    {
        string root = Path.Join(Path.GetTempPath(), "bms-driveport-high-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllBytes(Path.Join(root, "disk.hdv"), new byte[16 * 512]);
            MachineProfile profile = CreateDrivePortProfileFromConfig(
                """
                {
                  "maxUnits": 127,
                  "drives": [
                    { "unit": 9, "kind": "harddisk", "image": "disk.hdv", "blocks": 16 },
                    { "unit": 10, "kind": "floppy35", "blocks": 1600 },
                    { "unit": 127, "kind": "floppy525", "mode": "nibble" }
                  ]
                }
                """);

            using IMachine machine = BuildMachine(profile, new ProfilePathResolver(null, Path.Join(root, "profile.json")));
            DrivePortCard card = (DrivePortCard)machine.GetComponent<ISlotManager>()!.GetCard(5)!;

            Assert.Multiple(() =>
            {
                Assert.That(card.MaxUnits, Is.EqualTo(127));
                Assert.That(card.GetProfileUnits(), Is.EqualTo(new[] { 9, 10, 127 }));
                Assert.That(card.UnitTable.Select(unit => unit.Kind), Is.EqualTo(new[]
                {
                    VolumeKind.HardDisk,
                    VolumeKind.Floppy35,
                    VolumeKind.Floppy525,
                }));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies factory construction reports invalid DrivePort maxima as profile errors.
    /// </summary>
    /// <param name="maximumUnits">The invalid maximum.</param>
    [TestCase(0)]
    [TestCase(128)]
    public void FromProfile_DrivePortInvalidMaximum_IsRejected(int maximumUnits)
    {
        MachineProfile profile = CreateDrivePortProfileFromConfig(
            $$"""{ "maxUnits": {{maximumUnits}}, "drives": [] }""");

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => Build(profile))!;

        Assert.That(error!.Message, Does.Contain("config.maxUnits").And.Contain("1..127"));
    }

    /// <summary>
    /// Verifies driveport profiles parse and construct the shell card through registry factories.
    /// </summary>
    [Test]
    public void FromProfile_DrivePortCard_IsConstructedAndReceivesProfileId()
    {
        var cpu = new Mock<ICpu>();
        cpu.Setup(core => core.Halted).Returns(false);
        cpu.Setup(core => core.IsStopRequested).Returns(false);
        cpu.Setup(core => core.Step()).Returns(new CpuStepResult(CpuRunState.Running, 1));

        var slotManager = new SlotManager(new IOPageDispatcher());
        MachineProfile profile = CreateDrivePortProfile();

        using IMachine machine = new MachineBuilder()
            .WithCpuFactory(_ => cpu.Object)
            .AddComponent(slotManager)
            .RegisterStandardDeviceFactories(new DeviceFactoryRegistry())
            .FromProfile(profile)
            .Build();

        ISlotCard? slotCard = slotManager.GetCard(5);

        Assert.Multiple(() =>
        {
            Assert.That(slotCard, Is.InstanceOf<DrivePortCard>());
            Assert.That(slotCard, Is.InstanceOf<IProfileIdentified>());
            Assert.That(((IProfileIdentified)slotCard!).ProfileId, Is.EqualTo("driveport"));
        });
    }

    /// <summary>
    /// Verifies driveport boot-order validation accepts configured profile units.
    /// </summary>
    [Test]
    public void FromProfile_DrivePortBootOrder_UnitTargetsAreAccepted()
    {
        var cpu = new Mock<ICpu>();
        cpu.Setup(core => core.Halted).Returns(false);
        cpu.Setup(core => core.IsStopRequested).Returns(false);
        cpu.Setup(core => core.Step()).Returns(new CpuStepResult(CpuRunState.Running, 1));

        var slotManager = new SlotManager(new IOPageDispatcher());
        MachineProfile profile = CreateDrivePortProfile();
        profile.Boot = new BootProfile
        {
            SkipEmptyDrives = true,
            RemovableMediaPrecedence = false,
            BootOrder = ["5:1", "5:3"],
        };

        using IMachine machine = new MachineBuilder()
            .WithCpuFactory(_ => cpu.Object)
            .AddComponent(slotManager)
            .RegisterStandardDeviceFactories(new DeviceFactoryRegistry())
            .FromProfile(profile)
            .Build();

        BootScanTrapController? scan = machine.GetComponent<BootScanTrapController>();
        Assert.That(scan, Is.Not.Null);
        Assert.That(scan!.ConfiguredBootOrder, Is.EqualTo(new[] { "5:1", "5:3" }));
    }

    /// <summary>
    /// Verifies a driveport boot target that is not in the unit declarations is rejected.
    /// </summary>
    [Test]
    public void FromProfile_DrivePortBootOrder_RejectsUnknownUnit()
    {
        MachineProfile profile = CreateDrivePortProfile();
        profile.Boot = new BootProfile { BootOrder = ["5:2"] };

        InvalidOperationException? error = Assert.Throws<InvalidOperationException>(() => Build(profile));

        Assert.That(error!.Message, Does.Contain(BootScanOrder.UnknownUnitMessage(5, 2)));
    }

    /// <summary>
    /// Verifies an empty drive list does not accept an arbitrary boot unit.
    /// </summary>
    /// <param name="drivesJson">The <c>drives</c> array, or an empty config when the array is omitted.</param>
    [TestCase("[]")]
    [TestCase(null)]
    public void FromProfile_DrivePortBootOrder_RejectsUnitWhenDrivesAreEmpty(string? drivesJson)
    {
        MachineProfile profile = CreateDrivePortProfile(drivesJson);
        profile.Boot = new BootProfile { BootOrder = ["5:1"] };

        InvalidOperationException? error = Assert.Throws<InvalidOperationException>(() => Build(profile));

        Assert.That(error!.Message, Does.Contain(BootScanOrder.UnknownUnitMessage(5, 1)));
    }

    private static void Build(MachineProfile profile)
    {
        using IMachine machine = BuildMachine(profile, pathResolver: null);
    }

    private static IMachine BuildMachine(MachineProfile profile, ProfilePathResolver? pathResolver)
    {
        var cpu = new Mock<ICpu>();
        cpu.Setup(core => core.Halted).Returns(false);
        cpu.Setup(core => core.IsStopRequested).Returns(false);
        cpu.Setup(core => core.Step()).Returns(new CpuStepResult(CpuRunState.Running, 1));

        IMachine built = new MachineBuilder()
            .WithCpuFactory(_ => cpu.Object)
            .AddComponent(new SlotManager(new IOPageDispatcher()))
            .RegisterStandardDeviceFactories(new DeviceFactoryRegistry())
            .FromProfile(profile, pathResolver)
            .Build();
        Assert.That(built.Cpu, Is.Not.Null);
        return built;
    }

    private static MachineProfile CreateDrivePortProfile()
        => CreateDrivePortProfile(
            """
            [
              { "unit": 1, "kind": "floppy525" },
              { "unit": 3, "kind": "floppy35", "blocks": 1600 }
            ]
            """);

    private static MachineProfile CreateDrivePortProfile(string? drivesJson)
    {
        string config = drivesJson is null ? "{}" : $$"""{ "drives": {{drivesJson}} }""";
        return CreateDrivePortProfileFromConfig(config);
    }

    private static MachineProfile CreateDrivePortProfileFromConfig(string config)
    {
        string json =
            $$"""
            {
              "name": "driveport-test",
              "displayName": "DrivePort Test",
              "addressSpace": 16,
              "cpu": { "type": "65C02", "clockSpeed": 1000000 },
              "memory": {
                "regions": [
                  {
                    "name": "main-ram",
                    "type": "composite",
                    "start": "0x0000",
                    "size": "0x10000",
                    "permissions": "rwx"
                  }
                ]
              },
              "devices": {
                "slots": {
                  "enabled": true,
                  "cards": [
                    {
                      "slot": 5,
                      "type": "driveport",
                      "id": "driveport",
                      "config": {{config}}
                    }
                  ]
                }
              }
            }
            """;

        return new MachineProfileSerializer().Deserialize(json);
    }
}