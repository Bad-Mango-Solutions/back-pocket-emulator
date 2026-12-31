// <copyright file="DebugConsoleModule.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure;

using Autofac;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Interfaces;
using BadMango.Emulator.Debug.Abstractions;
using BadMango.Emulator.Debug.Infrastructure.Commands;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Systems;

using Commands.DeviceCommands;

using Serilog;

/// <summary>
/// Autofac module for registering debug console services.
/// </summary>
/// <remarks>
/// This module registers the command dispatcher, command handlers, and REPL
/// components for the debug console. New commands can be added by registering
/// additional <see cref="ICommandHandler"/> implementations.
/// </remarks>
public class DebugConsoleModule : Module
{
    /// <summary>
    /// The name of the file storing the default profile setting.
    /// </summary>
    private const string DefaultProfileFileName = ".default-profile";

    /// <summary>
    /// Initializes a new instance of the <see cref="DebugConsoleModule"/> class
    /// that creates its own silent device factory registry.
    /// </summary>
    public DebugConsoleModule()
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="DebugConsoleModule"/> class
    /// that shares <paramref name="registry"/> with every machine and command it registers.
    /// </summary>
    /// <param name="registry">The device factory registry for this runtime.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="registry"/> is null.</exception>
    public DebugConsoleModule(DeviceFactoryRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        this.Registry = registry;
    }

    private DeviceFactoryRegistry? Registry { get; }

    /// <inheritdoc/>
    protected override void Load(ContainerBuilder builder)
    {
        if (this.Registry is not null)
        {
            builder.RegisterInstance(this.Registry).AsSelf().SingleInstance();
        }
        else
        {
            builder.Register(_ => new DeviceFactoryRegistry()).AsSelf().SingleInstance();
        }

        // Register the command dispatcher as singleton
        builder.Register(ctx => new DebugOutputRenderer(ctx.ResolveOptional<EmudbgOptions>()))
            .As<IDebugOutputRenderer>()
            .SingleInstance();

        builder.Register(ctx => new DebugExportRoot(ctx.ResolveOptional<EmudbgOptions>()?.ExportRoot))
            .As<IDebugExportRoot>()
            .SingleInstance();

        builder.RegisterType<CommandDispatcher>()
            .As<ICommandDispatcher>()
            .SingleInstance();

        // Register built-in command handlers
        builder.RegisterType<HelpCommand>()
            .As<ICommandHandler>()
            .SingleInstance();

        builder.RegisterType<ExitCommand>()
            .As<ICommandHandler>()
            .SingleInstance();

        builder.RegisterType<VersionCommand>()
            .As<ICommandHandler>()
            .SingleInstance();

        builder.RegisterType<ClearCommand>()
            .As<ICommandHandler>()
            .SingleInstance();

        // Register debug command handlers
        builder.RegisterType<RegsCommand>()
            .As<ICommandHandler>()
            .SingleInstance();

        builder.RegisterType<StepCommand>()
            .As<ICommandHandler>()
            .SingleInstance();

        builder.RegisterType<RunCommand>()
            .As<ICommandHandler>()
            .SingleInstance();

        builder.RegisterType<RunUntilCommand>()
            .As<ICommandHandler>()
            .SingleInstance();

        builder.RegisterType<StopCommand>()
            .As<ICommandHandler>()
            .SingleInstance();

        builder.Register(ctx => new ResetCommand(
                ctx.ResolveOptional<IDebugSession>(),
                ctx.ResolveOptional<IDebugOutputRenderer>(),
                ctx.ResolveOptional<ILogger>() ?? Serilog.Log.Logger))
            .As<ICommandHandler>()
            .SingleInstance();

        builder.Register(ctx =>
            {
                var profile = ctx.ResolveOptional<MachineProfile>();
                var windowManager = ctx.ResolveOptional<IDebugWindowManager>();
                var logger = ctx.ResolveOptional<ILogger>() ?? Serilog.Log.Logger;
                return new BootCommand(profile, windowManager, logger);
            })
            .As<ICommandHandler>()
            .SingleInstance();

        builder.RegisterType<BootScanCommand>()
            .As<ICommandHandler>()
            .SingleInstance();

        builder.RegisterType<PauseCommand>()
            .As<ICommandHandler>()
            .SingleInstance();

        builder.RegisterType<ResumeCommand>()
            .As<ICommandHandler>()
            .SingleInstance();

        builder.RegisterType<HaltCommand>()
            .As<ICommandHandler>()
            .SingleInstance();

        builder.RegisterType<PcCommand>()
            .As<ICommandHandler>()
            .SingleInstance();

        builder.Register(ctx => new OsCommand(ctx.ResolveOptional<ILogger>() ?? Serilog.Log.Logger))
            .As<ICommandHandler>()
            .SingleInstance();

        builder.RegisterType<MemCommand>()
            .As<ICommandHandler>()
            .SingleInstance();

        builder.RegisterType<PokeCommand>()
            .As<ICommandHandler>()
            .SingleInstance();

        builder.RegisterType<LoadCommand>()
            .As<ICommandHandler>()
            .SingleInstance();

        builder.RegisterType<SaveCommand>()
            .As<ICommandHandler>()
            .SingleInstance();

        builder.RegisterType<DasmCommand>()
            .As<ICommandHandler>()
            .SingleInstance();

        // Register new bus-aware debug commands (Phase D4)
        builder.RegisterType<PeekCommand>()
            .As<ICommandHandler>()
            .SingleInstance();

        builder.RegisterType<ReadCommand>()
            .As<ICommandHandler>()
            .SingleInstance();

        builder.RegisterType<WriteCommand>()
            .As<ICommandHandler>()
            .SingleInstance();

        builder.RegisterType<CallCommand>()
            .As<ICommandHandler>()
            .SingleInstance();

        builder.RegisterType<RegionsCommand>()
            .As<ICommandHandler>()
            .SingleInstance();

        builder.RegisterType<PagesCommand>()
            .As<ICommandHandler>()
            .SingleInstance();

        builder.RegisterType<BusLogCommand>()
            .As<ICommandHandler>()
            .SingleInstance();

        builder.RegisterType<TraceCommand>()
            .As<ICommandHandler>()
            .SingleInstance();

        builder.RegisterType<BreakCommand>()
            .As<ICommandHandler>()
            .SingleInstance();

        builder.RegisterType<WatchCommand>()
            .As<ICommandHandler>()
            .SingleInstance();

        builder.RegisterType<FaultCommand>()
            .As<ICommandHandler>()
            .SingleInstance();

        builder.RegisterType<AbortCommand>()
            .As<ICommandHandler>()
            .SingleInstance();

        builder.RegisterType<MapTraceCommand>()
            .As<ICommandHandler>()
            .SingleInstance();

        builder.RegisterType<DeviceMapCommand>()
            .As<ICommandHandler>()
            .SingleInstance();

        builder.Register(ctx => new DeviceTypesCommand(ctx.Resolve<DeviceFactoryRegistry>()))
            .As<ICommandHandler>()
            .SingleInstance();

        builder.Register(ctx => new SlotCommand(ctx.Resolve<DeviceFactoryRegistry>()))
            .As<ICommandHandler>()
            .SingleInstance();

        builder.Register(ctx => new ProfileCommand(ctx.Resolve<IMachineProfileLoader>(), ctx.Resolve<DeviceFactoryRegistry>()))
            .As<ICommandHandler>()
            .SingleInstance();

        builder.RegisterType<SwitchesCommand>()
            .As<ICommandHandler>()
            .SingleInstance();

        builder.Register(ctx =>
            {
                var windowManager = ctx.ResolveOptional<IDebugWindowManager>();
                return new LogCommand(windowManager);
            })
            .As<ICommandHandler>()
            .SingleInstance();

        builder.Register(ctx =>
            {
                var windowManager = ctx.ResolveOptional<IDebugWindowManager>();
                var debugContext = ctx.ResolveOptional<IDebugContext>();
                return new StatMonCommand(windowManager, debugContext);
            })
            .As<ICommandHandler>()
            .SingleInstance();

        builder.Register(ctx =>
            {
                var windowManager = ctx.ResolveOptional<IDebugWindowManager>();
                var debugContext = ctx.ResolveOptional<IDebugContext>();
                return new SchedMonCommand(windowManager, debugContext);
            })
            .As<ICommandHandler>()
            .SingleInstance();

        builder.Register(ctx =>
            {
                var windowManager = ctx.ResolveOptional<IDebugWindowManager>();
                var debugContext = ctx.ResolveOptional<IDebugContext>();
                return new TrapMonCommand(windowManager, debugContext);
            })
            .As<ICommandHandler>()
            .SingleInstance();

        // Register device-specific debug commands (auto-discovered)
        // This includes commands with IDebugWindowManager dependencies (AboutCommand, CharacterMapCommand, etc.)
        builder.RegisterModule<DeviceDebugCommandsModule>();

        builder.RegisterType<MachineProfileLoader>()
            .As<IMachineProfileLoader>()
            .SingleInstance();

        // Register the tracing debug listener
        builder.RegisterType<TracingDebugListener>()
            .AsSelf()
            .SingleInstance();

        // Register the default machine profile, respecting user's choice from .default-profile
        builder.Register(ctx =>
        {
            var loader = ctx.Resolve<IMachineProfileLoader>();
            var options = ctx.ResolveOptional<EmudbgOptions>();
            string profileName = string.IsNullOrWhiteSpace(options?.Profile)
                ? GetUserDefaultProfileName()
                : options.Profile!;

            // Try to load the user's chosen default profile
            var profile = loader.LoadProfile(profileName);
            if (profile is not null)
            {
                return profile;
            }

            // Fall back to the built-in default profile
            return loader.DefaultProfile;
        })
        .AsSelf()
        .SingleInstance();

        // Register the debug context factory (provides access to CPU, Bus, Disassembler)
        builder.Register(ctx =>
        {
            var dispatcher = ctx.Resolve<ICommandDispatcher>();
            var profile = ctx.Resolve<MachineProfile>();
            var tracingListener = ctx.Resolve<TracingDebugListener>();
            var context = DebugContext.CreateConsoleContext(dispatcher);

            // Create a path resolver with the library root for resolving library:// paths
            string libraryRoot = GetLibraryRoot();
            var pathResolver = new ProfilePathResolver(libraryRoot);

            // Create new machine with all debug components from profile
            (IMachine machine, IDisassembler disassembler, BadMango.Emulator.Core.Configuration.MachineInfo info) =
                MachineFactory.CreateDebugSystem(profile, pathResolver, ctx.Resolve<DeviceFactoryRegistry>());

            // Attach the full machine with all debug components. The context
            // wires the tracing listener (and watchpoint manager) onto the CPU
            // via a composite listener, and connects the breakpoint manager to
            // the machine's trap registry.
            context.AttachMachine(machine, disassembler, info, tracingListener);

            return context;
        })
        .As<IDebugContext>()
        .As<ICommandContext>()
        .SingleInstance();

        builder.Register(ctx =>
            {
                var context = ctx.Resolve<IDebugContext>();
                var profile = ctx.Resolve<MachineProfile>();
                var windowManager = ctx.ResolveOptional<IDebugWindowManager>();
                var session = new MachineDebugSession(
                    context,
                    ctx.ResolveOptional<ILogger>(),
                    ctx.ResolveOptional<EmudbgOptions>()?.MaxCycles);
                if (context is DebugContext concrete)
                {
                    concrete.BindSession(session);
                }

                if (context.Machine is not null)
                {
                    _ = BootCommand.AutoStartProfileAsync(
                        context.Machine,
                        profile,
                        windowManager,
                        ctx.ResolveOptional<ILogger>());
                }

                return session;
            })
            .As<IDebugSession>()
            .As<IMachineIoSession>()
            .SingleInstance();

        // Register the REPL
        builder.Register(ctx =>
        {
            var dispatcher = ctx.Resolve<ICommandDispatcher>();
            var context = ctx.Resolve<ICommandContext>();

            // Register all command handlers with the dispatcher
            var handlers = ctx.Resolve<IEnumerable<ICommandHandler>>();
            foreach (var handler in handlers)
            {
                dispatcher.Register(handler);
            }

            return new DebugRepl(dispatcher, context, Console.In, "> ", ctx.ResolveOptional<EmudbgOptions>());
        })
        .AsSelf()
        .SingleInstance();
    }

    /// <summary>
    /// Gets the user's chosen default profile name from the .default-profile file.
    /// </summary>
    /// <returns>
    /// The profile name from the file, or <see cref="MachineProfileLoader.DefaultProfileName"/>
    /// if the file doesn't exist or is empty.
    /// </returns>
    private static string GetUserDefaultProfileName()
    {
        string profilesDir = Path.Combine(AppContext.BaseDirectory, "profiles");
        string defaultFilePath = Path.Combine(profilesDir, DefaultProfileFileName);

        if (File.Exists(defaultFilePath))
        {
            try
            {
                string profileName = File.ReadAllText(defaultFilePath).Trim();
                if (!string.IsNullOrEmpty(profileName))
                {
                    return profileName;
                }
            }
            catch (IOException)
            {
                // Fall through to default
            }
            catch (UnauthorizedAccessException)
            {
                // Fall through to default
            }
        }

        return MachineProfileLoader.DefaultProfileName;
    }

    /// <summary>
    /// Gets the library root directory (user's home directory + .backpocket).
    /// </summary>
    /// <returns>The library root path.</returns>
    private static string GetLibraryRoot()
    {
        string homeDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(homeDir, ".backpocket");
    }
}