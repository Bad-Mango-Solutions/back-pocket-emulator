// <copyright file="MachineFactory.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Systems;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Cpu;
using BadMango.Emulator.Core.Interfaces;
using BadMango.Emulator.Core.Interfaces.Cpu;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.GuestOs;
using BadMango.Emulator.Emulation.Cpu;
using BadMango.Emulator.Emulation.Debugging;
using BadMango.Emulator.Rendering;

using Serilog;

/// <summary>
/// Factory for creating emulator components from machine profiles.
/// </summary>
public static class MachineFactory
{
    /// <summary>
    /// Creates a complete debug system from a machine profile.
    /// </summary>
    /// <param name="profile">The machine profile to instantiate.</param>
    /// <param name="pathResolver">Optional path resolver for loading ROM files. If null, a default resolver is used.</param>
    /// <returns>A tuple containing the CPU, memory bus, disassembler, and machine info.</returns>
    /// <exception cref="NotSupportedException">Thrown when the CPU type is not supported.</exception>
    /// <exception cref="InvalidOperationException">Thrown when the memory configuration is invalid.</exception>
    public static (ICpu Cpu, IMemoryBus Bus, IDisassembler Disassembler, MachineInfo Info) CreateSystem(
        MachineProfile profile,
        ProfilePathResolver? pathResolver = null)
    {
        var (machine, disassembler, info) = CreateDebugSystem(profile, pathResolver);
        return (machine.Cpu, machine.Bus, disassembler, info);
    }

    /// <summary>
    /// Creates a complete debug system from a machine profile using the supplied device registry.
    /// </summary>
    /// <param name="profile">The machine profile to instantiate.</param>
    /// <param name="pathResolver">Optional path resolver for loading ROM files. If null, a default resolver is used.</param>
    /// <param name="registry">The device factory registry used to build the machine.</param>
    /// <returns>A tuple containing the CPU, memory bus, disassembler, and machine info.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="profile"/> or <paramref name="registry"/> is null.</exception>
    /// <exception cref="NotSupportedException">Thrown when the CPU type is not supported.</exception>
    /// <exception cref="InvalidOperationException">Thrown when the memory configuration is invalid.</exception>
    public static (ICpu Cpu, IMemoryBus Bus, IDisassembler Disassembler, MachineInfo Info) CreateSystem(
        MachineProfile profile,
        ProfilePathResolver? pathResolver,
        DeviceFactoryRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(registry);

        var (machine, disassembler, info) = CreateDebugSystem(profile, pathResolver, registry);
        return (machine.Cpu, machine.Bus, disassembler, info);
    }

    /// <summary>
    /// Creates a complete debug system from a machine profile, including the full machine instance.
    /// </summary>
    /// <param name="profile">The machine profile to instantiate.</param>
    /// <param name="pathResolver">Optional path resolver for loading ROM files. If null, a default resolver is used.</param>
    /// <returns>A tuple containing the machine, disassembler, and machine info.</returns>
    /// <exception cref="NotSupportedException">Thrown when the CPU type is not supported.</exception>
    /// <exception cref="InvalidOperationException">Thrown when the memory configuration is invalid.</exception>
    public static (IMachine Machine, IDisassembler Disassembler, MachineInfo Info) CreateDebugSystem(
        MachineProfile profile,
        ProfilePathResolver? pathResolver = null)
    {
        return CreateDebugSystem(profile, pathResolver, new DeviceFactoryRegistry());
    }

    /// <summary>
    /// Creates a complete debug system from a machine profile, including the full machine instance,
    /// using the supplied device registry.
    /// </summary>
    /// <param name="profile">The machine profile to instantiate.</param>
    /// <param name="pathResolver">Optional path resolver for loading ROM files. If null, a default resolver is used.</param>
    /// <param name="registry">The device factory registry used to build the machine.</param>
    /// <returns>A tuple containing the machine, disassembler, and machine info.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="profile"/> or <paramref name="registry"/> is null.</exception>
    /// <exception cref="NotSupportedException">Thrown when the CPU type is not supported.</exception>
    /// <exception cref="InvalidOperationException">Thrown when the memory configuration is invalid.</exception>
    public static (IMachine Machine, IDisassembler Disassembler, MachineInfo Info) CreateDebugSystem(
        MachineProfile profile,
        ProfilePathResolver? pathResolver,
        DeviceFactoryRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(registry);

        var machine = CreateConfiguredMachine(profile, pathResolver, registry, configurePowerOnMemory: true);

        // Create opcode table and disassembler
        var opcodeTable = GetOpcodeTable(profile.Cpu);
        var disassembler = new Disassembler(opcodeTable, machine.Bus);
        var info = MachineInfo.FromProfile(profile);

        return (machine, disassembler, info);
    }

    /// <summary>
    /// Creates a complete machine from a profile using MachineBuilder.
    /// </summary>
    /// <param name="profile">The machine profile to instantiate.</param>
    /// <param name="pathResolver">Optional path resolver for loading ROM files. If null, a default resolver is used.</param>
    /// <returns>A fully assembled and initialized machine.</returns>
    /// <exception cref="NotSupportedException">Thrown when the CPU type is not supported.</exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the memory configuration is invalid or the profile names an enabled
    /// motherboard device or slot card whose type has no registered factory.
    /// </exception>
    public static IMachine CreateMachine(
        MachineProfile profile,
        ProfilePathResolver? pathResolver = null)
    {
        return CreateMachine(profile, pathResolver, new DeviceFactoryRegistry());
    }

    /// <summary>
    /// Creates a complete machine from a profile using MachineBuilder and the supplied device registry.
    /// </summary>
    /// <param name="profile">The machine profile to instantiate.</param>
    /// <param name="pathResolver">Optional path resolver for loading ROM files. If null, a default resolver is used.</param>
    /// <param name="registry">The device factory registry used to build the machine.</param>
    /// <returns>A fully assembled and initialized machine.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="profile"/> or <paramref name="registry"/> is null.</exception>
    /// <exception cref="NotSupportedException">Thrown when the CPU type is not supported.</exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the memory configuration is invalid or the profile names an enabled
    /// motherboard device or slot card whose type has no registered factory.
    /// </exception>
    public static IMachine CreateMachine(
        MachineProfile profile,
        ProfilePathResolver? pathResolver,
        DeviceFactoryRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(registry);

        return CreateConfiguredMachine(profile, pathResolver, registry, configurePowerOnMemory: false);
    }

    /// <summary>
    /// Builds a machine from <paramref name="profile"/> using factories copied from <paramref name="registry"/>.
    /// </summary>
    /// <param name="profile">The machine profile to instantiate.</param>
    /// <param name="pathResolver">Optional path resolver for loading ROM files. If null, a default resolver is used.</param>
    /// <param name="registry">The device factory registry used to build the machine.</param>
    /// <param name="configurePowerOnMemory">
    /// When <see langword="true"/>, applies the profile power-on memory pattern before wiring traps.
    /// </param>
    /// <returns>A fully assembled and initialized machine.</returns>
    private static IMachine CreateConfiguredMachine(
        MachineProfile profile,
        ProfilePathResolver? pathResolver,
        DeviceFactoryRegistry registry,
        bool configurePowerOnMemory)
    {
        pathResolver ??= new(null);

        // Build the machine using FromProfile as the primary configuration source
        var builder = new MachineBuilder();

        // Register composite handler factories for handlers used by the profile.
        // These only register factories - they don't create components or memory layouts.
        // The actual components are created on-demand when FromProfile processes the regions.
        if (RequiresCompositeIOHandler(profile))
        {
            builder.RegisterCompositeIOHandler();
        }

        // Register standard motherboard device factories for profile-based device loading.
        // This enables profiles to declare devices like speaker, keyboard, video, etc.
        builder.RegisterStandardDeviceFactories(registry);

        builder
            .FromProfile(profile, pathResolver)
            .WithCpuFactory(CreateCpuFactory(profile.Cpu))
            .WithVideoPipeline(profile);
        AttachGuestOs(builder, profile);
        var machine = builder.Build();

        if (configurePowerOnMemory)
        {
            ConfigurePowerOnMemory(machine, profile);
        }

        // Wire the trap registry to the CPU so that traps fire during execution.
        // The MachineBuilder creates and registers the TrapRegistry as a component;
        // we assign it to the CPU here since the TrapRegistry property is on the
        // concrete Cpu65C02 type, not the ICpu interface.
        WireTrapRegistry(machine);

        return machine;
    }

    /// <summary>
    /// Installs guest-OS detection, the boot monitor, or neither, from <paramref name="profile"/>.
    /// </summary>
    /// <param name="builder">The builder that is about to build.</param>
    /// <param name="profile">The profile whose <c>guestOs</c> section is read.</param>
    /// <remarks>
    /// Detection and the boot log both off, with <c>callLog</c> off, registers nothing, so the
    /// instruction loop gains no boot trap. <c>bootLog</c> attaches <see cref="BootSequenceMonitor"/>
    /// with the DOS 3.3 and ProDOS 8 profiles, the ProDOS file-load tracker, and the pre-MLI block tracker that reports into it.
    /// <c>callLog</c> other than <c>off</c> attaches that monitor as well, and an <see cref="OsCallLog"/>
    /// that subscribes to its observe-only hooks.
    /// </remarks>
    private static void AttachGuestOs(MachineBuilder builder, MachineProfile profile)
    {
        bool detect = profile.GuestOs?.Detect == true;
        OsCallLogMode callMode = OsCallLogMode.Off;
        if (OsCallLog.TryParseMode(profile.GuestOs?.CallLog, out OsCallLogMode parsed))
        {
            callMode = parsed;
        }

        bool bootLog = profile.GuestOs?.BootLog == true || callMode != OsCallLogMode.Off;
        if (!detect && !bootLog)
        {
            return;
        }

        builder.AddComponentFactory<object>(machine =>
        {
            ILogger guestLogger = Log.Logger;
            var detector = machine.GetComponent<IGuestOsDetector>()
                ?? BootSequenceMonitor.CreateDetector(machine, guestLogger);
            if (!bootLog)
            {
                return detector;
            }

            if (!machine.HasComponent<IGuestOsDetector>())
            {
                machine.AddComponent(detector);
            }

            var monitor = new BootSequenceMonitor(
                guestLogger,
                detector,
                BootSequenceMonitor.CreateStandardProfiles());
            monitor.Attach(machine);
            ProDosFileLoadTracker.Install(machine, monitor);
            BootLoadTracker.Install(machine, guestLogger, monitor);
            if (callMode != OsCallLogMode.Off)
            {
                var calls = new OsCallLog(guestLogger);
                calls.Attach(machine, callMode, monitor);
                machine.AddComponent(calls);
            }

            return monitor;
        });
    }

    private static void ConfigurePowerOnMemory(IMachine machine, MachineProfile profile)
    {
        if (profile.Boot?.PowerOnMemory is not { } powerOnMemory)
        {
            return;
        }

        machine.PowerOnMemoryPattern = new PowerOnMemoryPattern(
            ParsePowerOnMemoryPatternKind(powerOnMemory.Pattern),
            powerOnMemory.Seed ?? 0);
        machine.PowerOnMemorySeed = powerOnMemory.Seed;
    }

    private static PowerOnMemoryPatternKind ParsePowerOnMemoryPatternKind(string pattern)
    {
        return pattern.Trim().ToLowerInvariant() switch
        {
            "zero" => PowerOnMemoryPatternKind.Zero,
            "alternating-00-ff" => PowerOnMemoryPatternKind.Alternating00FF,
            "random" => PowerOnMemoryPatternKind.Random,
            _ => PowerOnMemoryPatternKind.AppleIIe,
        };
    }

    /// <summary>
    /// Determines if a profile uses the composite-io handler.
    /// </summary>
    /// <param name="profile">The profile to check.</param>
    /// <returns>True if the profile uses composite-io handler; otherwise, false.</returns>
    private static bool RequiresCompositeIOHandler(MachineProfile profile)
    {
        if (profile.Memory?.Regions is null)
        {
            return false;
        }

        return profile.Memory.Regions.Any(region =>
            string.Equals(region.Type, "composite", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(region.Handler, "composite-io", StringComparison.OrdinalIgnoreCase));
    }

    private static Func<IEventContext, ICpu> CreateCpuFactory(CpuProfileSection cpuConfig)
    {
        return cpuConfig.Type.ToUpperInvariant() switch
        {
            "65C02" => context => new Cpu65C02(context),
            "6502" => throw new NotSupportedException("6502 CPU is not yet implemented in the emulator core."),
            "65816" => throw new NotSupportedException("65816 CPU is not yet implemented."),
            "65832" => throw new NotSupportedException("65832 CPU is not yet implemented."),
            _ => throw new NotSupportedException($"CPU type '{cpuConfig.Type}' is not supported."),
        };
    }

    private static OpcodeTable GetOpcodeTable(CpuProfileSection cpuConfig)
    {
        return cpuConfig.Type.ToUpperInvariant() switch
        {
            "65C02" => Cpu65C02OpcodeTableBuilder.Build(),
            "6502" => throw new NotSupportedException("6502 CPU is not yet implemented in the emulator core."),
            "65816" => throw new NotSupportedException("65816 CPU is not yet implemented."),
            "65832" => throw new NotSupportedException("65832 CPU is not yet implemented."),
            _ => throw new NotSupportedException($"CPU type '{cpuConfig.Type}' is not supported."),
        };
    }

    /// <summary>
    /// Wires the trap registry from the machine's component bag to the CPU.
    /// </summary>
    /// <param name="machine">The machine whose CPU should receive the trap registry.</param>
    /// <remarks>
    /// <para>
    /// The <see cref="MachineBuilder"/> creates and registers a <see cref="TrapRegistry"/>
    /// as a machine component during <see cref="MachineBuilder.Build"/>. This method
    /// retrieves that registry and assigns it to the CPU's <see cref="Cpu65C02.TrapRegistry"/>
    /// property so that traps fire during instruction execution.
    /// </para>
    /// <para>
    /// The assignment is done here rather than in the builder because the
    /// <c>TrapRegistry</c> property is on the concrete <see cref="Cpu65C02"/> type,
    /// which is not accessible from the Bus layer where <see cref="MachineBuilder"/> lives.
    /// </para>
    /// <para>
    /// This method is a no-op if the machine's CPU is not a <see cref="Cpu65C02"/>
    /// or if no <see cref="ITrapRegistry"/> component was registered. In those cases,
    /// the CPU retains its default <see cref="NullTrapRegistry"/> instance.
    /// </para>
    /// </remarks>
    private static void WireTrapRegistry(IMachine machine)
    {
        var trapRegistry = machine.GetComponent<ITrapRegistry>();
        if (trapRegistry is not null && machine.Cpu is Cpu65C02 cpu)
        {
            cpu.TrapRegistry = trapRegistry;
        }
    }
}