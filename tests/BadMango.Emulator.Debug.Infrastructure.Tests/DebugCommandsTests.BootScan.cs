// <copyright file="DebugCommandsTests.BootScan.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Tests;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;

using Moq;

/// <content>
/// Unit tests for <see cref="BootScanCommand"/>.
/// </content>
public partial class DebugCommandsTests
{
    /// <summary>
    /// Verifies that BootScanCommand has the expected command name.
    /// </summary>
    [Test]
    public void BootScanCommand_HasCorrectName()
    {
        var command = new BootScanCommand();
        Assert.That(command.Name, Is.EqualTo("bootscan"));
    }

    /// <summary>
    /// Verifies that BootScanCommand fails when no machine is attached.
    /// </summary>
    [Test]
    public void BootScanCommand_NoMachine_ReturnsError()
    {
        var command = new BootScanCommand();
        CommandResult result = command.Execute(debugContext, []);

        Assert.That(result.Success, Is.False);
        Assert.That(result.Message, Does.Contain("No machine"));
    }

    /// <summary>
    /// Verifies that BootScanCommand prints status when a policy component is present.
    /// </summary>
    [Test]
    public void BootScanCommand_WithPolicy_PrintsStatus()
    {
        var command = new BootScanCommand();
        var machine = new Mock<IMachine>();
        machine.SetupGet(m => m.Cpu).Returns(cpu);
        machine.Setup(m => m.GetComponent<BootScanTrapController>()).Returns(new BootScanTrapController());
        var contextWithMachine = new DebugContext(dispatcher, outputWriter, errorWriter, cpu, bus, disassembler);
        contextWithMachine.AttachMachine(machine.Object);

        CommandResult result = command.Execute(contextWithMachine, []);

        Assert.That(result.Success, Is.True);
        Assert.That(result.Message, Does.Contain("Boot scan trap"));
        Assert.That(result.Message, Does.Contain("skipEmptyDrives: on"));
        Assert.That(result.Message, Does.Contain("removableMediaPrecedence: off"));
        Assert.That(result.Message, Does.Contain("bootOrder: (none)"));
    }
}