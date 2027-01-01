// <copyright file="ProfileReloadDisposeTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Tests;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Interfaces;
using BadMango.Emulator.Debug.Abstractions;
using BadMango.Emulator.Debug.Infrastructure.Commands;
using BadMango.Emulator.Debug.Mcp;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Emulation.Debugging;
using BadMango.Emulator.Systems;

using Microsoft.Extensions.Options;

using Moq;

using SessionMachineInfo = BadMango.Emulator.Debug.Abstractions.MachineInfo;

/// <summary>
/// Profile reload disposes the machine it replaces.
/// </summary>
[TestFixture]
public sealed class ProfileReloadDisposeTests
{
    /// <summary>
    /// <c>profile load</c> disposes the machine that was attached before the reload.
    /// </summary>
    [Test]
    public void ProfileLoad_DisposesPreviousMachine()
    {
        EnsureProfilesInBaseDirectory();
        var loader = new MachineProfileLoader();
        MachineProfile profile = loader.LoadProfile("simple-65c02")!;
        using var fixture = CreateAttachedContext(profile);

        var command = new ProfileCommand(null, new DeviceFactoryRegistry());
        CommandResult result = command.Execute(fixture.Context, ["load", "simple-65c02"]);

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.Message ?? fixture.Output.ToString());
            Assert.That(fixture.Context.Machine, Is.Not.Null);
            Assert.That(fixture.Context.Machine, Is.Not.SameAs(fixture.OriginalMachine));
            Assert.Throws<ObjectDisposedException>(() => fixture.OriginalMachine.Run());
        });
    }

    /// <summary>
    /// The MCP profile loader disposes the machine that was attached before the reload.
    /// </summary>
    [Test]
    public void McpProfileLoader_DisposesPreviousMachine()
    {
        EnsureProfilesInBaseDirectory();
        var loader = new MachineProfileLoader();
        MachineProfile profile = loader.LoadProfile("simple-65c02")!;
        using var fixture = CreateAttachedContext(profile);

        var sandbox = new SandboxPathGuard(Options.Create(new DebugMcpOptions()));
        var profileLoader = new DebugMcpProfileLoader(
            fixture.Context,
            CreateMockSession().Object,
            loader,
            sandbox,
            new DeviceFactoryRegistry());

        SessionMachineInfo loaded = profileLoader.Load("simple-65c02");

        Assert.Multiple(() =>
        {
            Assert.That(loaded.Name, Is.EqualTo("simple-65c02"));
            Assert.That(fixture.Context.Machine, Is.Not.Null);
            Assert.That(fixture.Context.Machine, Is.Not.SameAs(fixture.OriginalMachine));
            Assert.Throws<ObjectDisposedException>(() => fixture.OriginalMachine.Run());
        });
    }

    /// <summary>
    /// <c>profile load</c> rebuilds the machine with the command's registry.
    /// </summary>
    [Test]
    public void ProfileLoad_WithRegistryA_InvokesTestDeviceFactory()
    {
        EnsureProfilesInBaseDirectory();
        var invocations = new DeviceFactoryRegistryTestSetup.InvocationCounter();
        DeviceFactoryRegistry registryA = DeviceFactoryRegistryTestSetup.CreateRegistryWithTestDevice(invocations);
        MachineProfile profile = DeviceFactoryRegistryTestSetup.CreateDefaultTestProfile();
        MachineProfile attachedProfile = new MachineProfileLoader().LoadProfile("simple-65c02")!;
        using var fixture = CreateAttachedContext(attachedProfile);

        var loader = new Mock<IMachineProfileLoader>();
        loader.Setup(l => l.LoadProfileFromFile(It.IsAny<string>())).Returns(profile);
        var command = new ProfileCommand(loader.Object, registryA);
        CommandResult result = command.Execute(fixture.Context, ["load", "simple-65c02"]);

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.Message ?? fixture.Output.ToString());
            Assert.That(invocations.Count, Is.EqualTo(1));
        });
    }

    /// <summary>
    /// The MCP profile loader rebuilds the machine with its registry.
    /// </summary>
    [Test]
    public void McpProfileLoader_WithRegistryA_InvokesTestDeviceFactory()
    {
        EnsureProfilesInBaseDirectory();
        var invocations = new DeviceFactoryRegistryTestSetup.InvocationCounter();
        DeviceFactoryRegistry registryA = DeviceFactoryRegistryTestSetup.CreateRegistryWithTestDevice(invocations);
        MachineProfile profile = DeviceFactoryRegistryTestSetup.CreateDefaultTestProfile();
        MachineProfile attachedProfile = new MachineProfileLoader().LoadProfile("simple-65c02")!;
        using var fixture = CreateAttachedContext(attachedProfile);

        var loader = new Mock<IMachineProfileLoader>();
        loader.Setup(l => l.LoadProfileFromFile(It.IsAny<string>())).Returns(profile);
        var sandbox = new SandboxPathGuard(Options.Create(new DebugMcpOptions()));
        var profileLoader = new DebugMcpProfileLoader(
            fixture.Context,
            CreateMockSession().Object,
            loader.Object,
            sandbox,
            registryA);

        SessionMachineInfo loaded = profileLoader.Load("simple-65c02");

        Assert.Multiple(() =>
        {
            Assert.That(loaded.Name, Is.EqualTo("simple-65c02"));
            Assert.That(invocations.Count, Is.EqualTo(1));
        });
    }

    private static AttachedDebugContext CreateAttachedContext(MachineProfile profile)
    {
        var dispatcher = new CommandDispatcher();
        var output = new StringWriter();
        var error = new StringWriter();
        var context = new DebugContext(dispatcher, output, error);
        (IMachine machine, IDisassembler disassembler, Core.Configuration.MachineInfo info) =
            MachineFactory.CreateDebugSystem(profile);
        context.AttachMachine(machine, disassembler, info, new TracingDebugListener());
        return new AttachedDebugContext(context, output, error, machine);
    }

    private static Mock<IDebugSession> CreateMockSession()
    {
        var session = new Mock<IDebugSession>();
        session.Setup(s => s.GetMachineInfo()).Returns(new SessionMachineInfo(
            "simple-65c02",
            "Simple 65C02 System",
            "65C02",
            65536));
        return session;
    }

    private static void EnsureProfilesInBaseDirectory()
    {
        string destination = Path.Join(AppContext.BaseDirectory, "profiles");
        Directory.CreateDirectory(destination);
        string source = Path.Join(LocateRepositoryRoot(), "profiles");
        foreach (string file in Directory.EnumerateFiles(source, "*.json"))
        {
            string target = Path.Join(destination, Path.GetFileName(file));
            if (!File.Exists(target))
            {
                File.Copy(file, target);
            }
        }
    }

    private static string LocateRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Join(dir.FullName, "BackPocketEmulator.slnx"))
                && Directory.Exists(Path.Join(dir.FullName, "profiles")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException($"Could not locate the repository root from {AppContext.BaseDirectory}.");
    }

    private sealed class AttachedDebugContext : IDisposable
    {
        public AttachedDebugContext(DebugContext context, StringWriter output, StringWriter error, IMachine originalMachine)
        {
            this.Context = context;
            this.Output = output;
            this.Error = error;
            this.OriginalMachine = originalMachine;
        }

        public DebugContext Context { get; }

        public StringWriter Output { get; }

        public StringWriter Error { get; }

        public IMachine OriginalMachine { get; }

        public void Dispose()
        {
            this.Context.Machine?.Dispose();
            this.Context.Dispose();
            this.Output.Dispose();
            this.Error.Dispose();
        }
    }
}