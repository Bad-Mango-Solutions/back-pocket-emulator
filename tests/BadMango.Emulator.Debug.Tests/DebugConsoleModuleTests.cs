// <copyright file="DebugConsoleModuleTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Tests;

using Autofac;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Devices;

/// <summary>
/// Unit tests for the <see cref="DebugConsoleModule"/> class.
/// </summary>
[TestFixture]
public class DebugConsoleModuleTests
{
    /// <summary>
    /// Verifies that the module registers ICommandDispatcher.
    /// </summary>
    [Test]
    public void Module_RegistersCommandDispatcher()
    {
        var builder = new ContainerBuilder();
        builder.RegisterModule<DebugConsoleModule>();
        using var container = builder.Build();

        var dispatcher = container.Resolve<ICommandDispatcher>();

        Assert.That(dispatcher, Is.Not.Null);
        Assert.That(dispatcher, Is.InstanceOf<CommandDispatcher>());
    }

    /// <summary>
    /// Verifies that the module registers ICommandContext.
    /// </summary>
    [Test]
    public void Module_RegistersCommandContext()
    {
        var builder = new ContainerBuilder();
        builder.RegisterModule<DebugConsoleModule>();
        using var container = builder.Build();

        var context = container.Resolve<ICommandContext>();

        Assert.That(context, Is.Not.Null);
        Assert.That(context, Is.InstanceOf<DebugContext>());
    }

    /// <summary>
    /// Verifies that the module registers all built-in command handlers.
    /// </summary>
    [Test]
    public void Module_RegistersBuiltInCommandHandlers()
    {
        var builder = new ContainerBuilder();
        builder.RegisterModule<DebugConsoleModule>();
        using var container = builder.Build();

        var handlers = container.Resolve<IEnumerable<ICommandHandler>>().ToList();
        var handlerNames = handlers.Select(h => h.Name).ToList();

        // Verify core built-in commands are registered
        Assert.That(handlerNames, Does.Contain("help"));
        Assert.That(handlerNames, Does.Contain("exit"));
        Assert.That(handlerNames, Does.Contain("version"));
        Assert.That(handlerNames, Does.Contain("clear"));
        Assert.That(handlerNames, Does.Contain("about"));
        Assert.That(handlerNames, Does.Contain("log"));

        // Verify debug commands are registered
        Assert.That(handlerNames, Does.Contain("regs"));
        Assert.That(handlerNames, Does.Contain("step"));
        Assert.That(handlerNames, Does.Contain("run"));
        Assert.That(handlerNames, Does.Contain("reset"));
        Assert.That(handlerNames, Does.Contain("mem"));
        Assert.That(handlerNames, Does.Contain("dasm"));

        // Verify bus-aware commands are registered
        Assert.That(handlerNames, Does.Contain("regions"));
        Assert.That(handlerNames, Does.Contain("pages"));
        Assert.That(handlerNames, Does.Contain("switches"));
    }

    /// <summary>
    /// Verifies that the module registers DebugRepl with handlers wired up.
    /// </summary>
    [Test]
    public void Module_RegistersDebugReplWithHandlers()
    {
        var builder = new ContainerBuilder();
        builder.RegisterModule<DebugConsoleModule>();
        using var container = builder.Build();

        var repl = container.Resolve<DebugRepl>();
        var dispatcher = container.Resolve<ICommandDispatcher>();

        Assert.Multiple(() =>
        {
            Assert.That(repl, Is.Not.Null);
            Assert.That(dispatcher.Commands, Is.Not.Empty);
        });
    }

    /// <summary>
    /// Verifies that ICommandDispatcher is registered as singleton.
    /// </summary>
    [Test]
    public void Module_CommandDispatcherIsSingleton()
    {
        var builder = new ContainerBuilder();
        builder.RegisterModule<DebugConsoleModule>();
        using var container = builder.Build();

        var dispatcher1 = container.Resolve<ICommandDispatcher>();
        var dispatcher2 = container.Resolve<ICommandDispatcher>();

        Assert.That(dispatcher1, Is.SameAs(dispatcher2));
    }

    /// <summary>
    /// Verifies that custom command handlers can be added via the module.
    /// </summary>
    [Test]
    public void Module_AllowsAdditionalCommandHandlerRegistration()
    {
        var builder = new ContainerBuilder();
        builder.RegisterModule<DebugConsoleModule>();
        builder.RegisterType<TestCustomCommand>()
            .As<ICommandHandler>()
            .SingleInstance();
        using var container = builder.Build();

        var handlers = container.Resolve<IEnumerable<ICommandHandler>>().ToList();

        Assert.That(handlers.Select(h => h.Name), Does.Contain("testcmd"));
    }

    /// <summary>
    /// A supplied registry is the container singleton used by machine construction and debug commands.
    /// </summary>
    [Test]
    public void Module_WithSuppliedRegistry_SharesRegistryAcrossDebugServices()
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
        registryA.RegisterSlotCardFactory("custom-slot-card", (_, _) => registryA.SlotCardFactories["pocketwatch"](null!, null));

        var builder = new ContainerBuilder();
        builder.RegisterModule(new DebugConsoleModule(registryA));
        builder.RegisterInstance(CreateDefaultTestProfile()).AsSelf();
        using var container = builder.Build();

        Assert.That(container.Resolve<DeviceFactoryRegistry>(), Is.SameAs(registryA));
        Assert.That(container.Resolve<DeviceFactoryRegistry>(), Is.SameAs(registryA));

        var resolvedContext = container.Resolve<IDebugContext>();
        Assert.That(invocations, Is.EqualTo(1));

        var dispatcher = new CommandDispatcher();
        using var outputWriter = new StringWriter();
        using var errorWriter = new StringWriter();
        var context = new DebugContext(dispatcher, outputWriter, errorWriter);
        context.AttachMachine(resolvedContext.Machine!);

        var handlers = container.Resolve<IEnumerable<ICommandHandler>>().ToList();
        var deviceTypes = handlers.OfType<DeviceTypesCommand>().Single();
        var slot = handlers.OfType<SlotCommand>().Single();
        CommandResult typesResult = deviceTypes.Execute(context, []);
        string typesOutput = outputWriter.ToString();
        Assert.Multiple(() =>
        {
            Assert.That(typesResult.Success, Is.True, typesResult.Message);
            Assert.That(typesOutput, Does.Contain("custom-slot-card"));
        });

        outputWriter.GetStringBuilder().Clear();
        CommandResult slotResult = slot.Execute(context, ["types"]);
        string slotOutput = outputWriter.ToString();
        Assert.Multiple(() =>
        {
            Assert.That(slotResult.Success, Is.True, slotResult.Message);
            Assert.That(slotOutput, Does.Contain("custom-slot-card"));
        });

        resolvedContext.Machine?.Dispose();
        if (resolvedContext is IDisposable disposable)
        {
            disposable.Dispose();
        }

        context.Dispose();

        var otherBuilder = new ContainerBuilder();
        otherBuilder.RegisterModule<DebugConsoleModule>();
        using var otherContainer = otherBuilder.Build();
        DeviceFactoryRegistry otherRegistry = otherContainer.Resolve<DeviceFactoryRegistry>();
        Assert.That(otherRegistry, Is.Not.SameAs(registryA));
        Assert.That(otherContainer.Resolve<DeviceFactoryRegistry>(), Is.SameAs(otherRegistry));
        Assert.That(otherRegistry.SlotCardFactories, Does.Not.ContainKey("custom-slot-card"));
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

    private sealed class TestCustomCommand : CommandHandlerBase
    {
        public TestCustomCommand()
            : base("testcmd", "A test custom command")
        {
        }

        public override CommandResult Execute(ICommandContext context, string[] args)
        {
            return CommandResult.Ok("Custom command executed");
        }
    }
}