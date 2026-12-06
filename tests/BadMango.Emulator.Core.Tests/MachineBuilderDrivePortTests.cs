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
            .RegisterStandardDeviceFactories()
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
            .RegisterStandardDeviceFactories()
            .FromProfile(profile)
            .Build();

        BootScanTrapController? scan = machine.GetComponent<BootScanTrapController>();
        Assert.That(scan, Is.Not.Null);
        Assert.That(scan!.ConfiguredBootOrder, Is.EqualTo(new[] { "5:1", "5:3" }));
    }

    private static MachineProfile CreateDrivePortProfile()
    {
        const string json =
            """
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
                      "config": {
                        "drives": [
                          { "unit": 1, "kind": "floppy525" },
                          { "unit": 3, "kind": "floppy35", "blocks": 1600 }
                        ]
                      }
                    }
                  ]
                }
              }
            }
            """;

        return new MachineProfileSerializer().Deserialize(json);
    }
}