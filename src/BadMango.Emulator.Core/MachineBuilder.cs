// <copyright file="MachineBuilder.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Bus;

using System.Text.Json;

using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Cpu;
using BadMango.Emulator.Core.Drives;
using BadMango.Emulator.Core.Interfaces.Cpu;
using BadMango.Emulator.Core.Signaling;
using BadMango.Emulator.Storage;
using BadMango.Emulator.Storage.Formats;
using BadMango.Emulator.Storage.Media;

using Interfaces;

/// <summary>
/// Builder for constructing machine configurations with a fluent API.
/// </summary>
/// <remarks>
/// <para>
/// The machine builder provides a clean API to construct any machine configuration.
/// The machine abstraction is a component bucket, not a typed hierarchy.
/// Machine-specific configuration lives in extension methods.
/// </para>
/// <para>
/// The builder handles the complex initialization order:
/// </para>
/// <list type="number">
/// <item><description>Create infrastructure (registry, scheduler, signals)</description></item>
/// <item><description>Create memory bus with specified address space</description></item>
/// <item><description>Create physical memory blocks and load ROM images</description></item>
/// <item><description>Wire memory regions to bus (map pages)</description></item>
/// <item><description>Create CPU</description></item>
/// <item><description>Create machine</description></item>
/// <item><description>Initialize devices with event context</description></item>
/// </list>
/// <para>
/// Use <see cref="Create(ProfilePathResolver?, Func{IEventContext, ICpu}?)"/> to create
/// a pre-configured builder instance with system services, or use the default constructor
/// for manual configuration.
/// </para>
/// </remarks>
public sealed partial class MachineBuilder
{
    private const long DefaultProfileCpuClockHz = 1_000_000;

    private readonly List<object> components = [];
    private readonly List<IScheduledDevice> scheduledDevices = [];
    private readonly List<RomDescriptor> romDescriptors = [];
    private readonly List<Action<IMemoryBus, IDeviceRegistry>> memoryConfigurations = [];
    private readonly Dictionary<string, int> layerPriorities = new(StringComparer.Ordinal);
    private readonly List<(string LayerName, Addr VirtualBase, Addr Size, IBusTarget Target, RegionTag Tag, PagePerms Perms)> layeredMappings = [];
    private readonly List<ICompositeLayer> compositeLayers = [];
    private readonly List<Action<IMachine>> postBuildCallbacks = [];
    private readonly List<Action<IMachine>> beforeDeviceInitCallbacks = [];
    private readonly List<Action<IMachine>> afterDeviceInitCallbacks = [];
    private readonly List<Action<IMachine>> beforeSlotCardInstallCallbacks = [];
    private readonly List<Action<IMachine>> afterSlotCardInstallCallbacks = [];
    private readonly List<Action<IMachine>> beforeSoftSwitchHandlerRegistrationCallbacks = [];
    private readonly List<Action<IMachine>> afterSoftSwitchHandlerRegistrationCallbacks = [];
    private readonly List<Func<IMachine, object?>> componentFactories = [];
    private readonly Dictionary<string, Func<MachineBuilder, IBusTarget>> compositeHandlerFactories = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Func<MachineBuilder, IMotherboardDevice>> motherboardDeviceFactories = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Func<MachineBuilder, JsonElement?, ISlotCard>> slotCardFactories = new(StringComparer.OrdinalIgnoreCase);
    private readonly DiskImageFactory profileDiskImageFactory = new();

    // Track physical memory instances created from profile
    private readonly Dictionary<string, PhysicalMemory> physicalMemoryBlocks = new(StringComparer.OrdinalIgnoreCase);

    private int addressSpaceBits = 16;
    private CpuFamily cpuFamily = CpuFamily.Cpu65C02;
    private long clockSpeedHz;
    private long profileCpuClockHz = DefaultProfileCpuClockHz;
    private Func<IEventContext, ICpu>? cpuFactory;
    private ProfilePathResolver? profilePathResolver;
    private Serilog.ILogger? logger;
    private int faultRingCapacity = BusFaultRing.DefaultCapacity;

    /// <summary>
    /// Gets the profile CPU clock in hertz used to convert emulated milliseconds into cycles.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is <c>cpu.clockSpeed</c> from the machine profile. When the profile omits it, or the
    /// builder is not loaded from a profile, the value is 1,000,000 Hz, the default for
    /// cycle-accurate timing.
    /// </para>
    /// <para>
    /// It is not the run-loop throttle. <see cref="IMachine.ClockSpeedHz"/> is 0 when throttling
    /// is off, which is the builder default and the value used when <c>cpu.clockSpeed</c> is absent.
    /// Typing must not use that 0, or every delay becomes 0 cycles and a strobe wait reschedules
    /// on the current cycle forever.
    /// </para>
    /// </remarks>
    public long ProfileCpuClockHz => profileCpuClockHz;

    /// <summary>
    /// Creates a new <see cref="MachineBuilder"/> instance with pre-configured system services.
    /// </summary>
    /// <param name="pathResolver">
    /// The path resolver for loading ROM files and other resources. If <see langword="null"/>,
    /// a default resolver with no library root is used.
    /// </param>
    /// <param name="defaultCpuFactory">
    /// The default CPU factory to use when no specific factory is configured. If <see langword="null"/>,
    /// a CPU factory must be provided via <see cref="WithCpuFactory"/> or through system-specific
    /// extension methods like <c>AsPocket2e()</c>.
    /// </param>
    /// <returns>A pre-configured <see cref="MachineBuilder"/> instance.</returns>
    /// <remarks>
    /// <para>
    /// This factory method is the preferred way to create a <see cref="MachineBuilder"/> when
    /// integrating with a dependency injection container. It allows system services to be
    /// injected once at startup rather than passed to each method call.
    /// </para>
    /// <para>
    /// Example usage with Autofac:
    /// </para>
    /// <code>
    /// // In DI registration
    /// builder.Register(ctx =&gt;
    /// {
    ///     var pathResolver = ctx.Resolve&lt;ProfilePathResolver&gt;();
    ///     var cpuFactory = ctx.Resolve&lt;Func&lt;IEventContext, ICpu&gt;&gt;();
    ///     return MachineBuilder.Create(pathResolver, cpuFactory);
    /// }).AsSelf();
    ///
    /// // Usage
    /// var machine = machineBuilder
    ///     .FromProfile(profile)
    ///     .Build();
    /// </code>
    /// </remarks>
    public static MachineBuilder Create(
        ProfilePathResolver? pathResolver = null,
        Func<IEventContext, ICpu>? defaultCpuFactory = null)
    {
        var builder = new MachineBuilder
        {
            profilePathResolver = pathResolver ?? new ProfilePathResolver(null),
            cpuFactory = defaultCpuFactory,
        };

        return builder;
    }

    /// <summary>
    /// Sets the address space size for the machine.
    /// </summary>
    /// <param name="bits">The number of bits in the address space (12-32).</param>
    /// <returns>This builder instance for method chaining.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when <paramref name="bits"/> is less than 12 or greater than 32.
    /// </exception>
    /// <remarks>
    /// <para>
    /// Common values:
    /// </para>
    /// <list type="bullet">
    /// <item><description>16 bits = 64KB (6502, 65C02)</description></item>
    /// <item><description>24 bits = 16MB (65C816)</description></item>
    /// <item><description>32 bits = 4GB (65832)</description></item>
    /// </list>
    /// </remarks>
    public MachineBuilder WithAddressSpace(int bits)
    {
        if (bits < 12 || bits > 32)
        {
            throw new ArgumentOutOfRangeException(nameof(bits), bits, "Address space bits must be between 12 and 32.");
        }

        addressSpaceBits = bits;
        return this;
    }

    /// <summary>
    /// Injects a Serilog logger that the bus and supporting infrastructure
    /// can use to emit diagnostic messages (e.g. bus fault warnings).
    /// </summary>
    /// <param name="logger">
    /// The logger instance. Passing <see langword="null"/> falls back to a
    /// sink-less logger so the bus never reaches for the static
    /// <c>Log.Logger</c> facade from library code.
    /// </param>
    /// <returns>This builder instance for method chaining.</returns>
    public MachineBuilder WithLogger(Serilog.ILogger? logger)
    {
        this.logger = logger;
        return this;
    }

    /// <summary>
    /// Sets the capacity of the <see cref="BusFaultRing"/> attached to the
    /// memory bus and registered as a machine component.
    /// </summary>
    /// <param name="capacity">
    /// Maximum number of faults retained in the ring. Must be positive.
    /// </param>
    /// <returns>This builder instance for method chaining.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when <paramref name="capacity"/> is less than one.
    /// </exception>
    public MachineBuilder WithBusFaultRingCapacity(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        faultRingCapacity = capacity;
        return this;
    }

    /// <summary>
    /// Sets the CPU family for the machine.
    /// </summary>
    /// <param name="family">The CPU family to use.</param>
    /// <returns>This builder instance for method chaining.</returns>
    /// <remarks>
    /// The CPU factory is selected based on the CPU family. Use <see cref="WithCpuFactory"/>
    /// to provide a custom CPU implementation.
    /// </remarks>
    public MachineBuilder WithCpu(CpuFamily family)
    {
        cpuFamily = family;
        return this;
    }

    /// <summary>
    /// Sets a custom CPU factory for the machine.
    /// </summary>
    /// <param name="factory">A function that creates an <see cref="ICpu"/> given an event context.</param>
    /// <returns>This builder instance for method chaining.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="factory"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// Use this method to provide a custom CPU implementation or to configure
    /// CPU-specific options not exposed through <see cref="WithCpu"/>.
    /// </remarks>
    public MachineBuilder WithCpuFactory(Func<IEventContext, ICpu> factory)
    {
        ArgumentNullException.ThrowIfNull(factory, nameof(factory));
        cpuFactory = factory;
        return this;
    }

    /// <summary>
    /// Adds an arbitrary component to the machine's component bucket.
    /// </summary>
    /// <typeparam name="T">The type of component.</typeparam>
    /// <param name="component">The component instance to add.</param>
    /// <returns>This builder instance for method chaining.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="component"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// Components can be retrieved later via <see cref="IEventContext.GetComponent{T}"/>.
    /// </remarks>
    public MachineBuilder AddComponent<T>(T component)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(component, nameof(component));
        components.Add(component);
        return this;
    }

    /// <summary>
    /// Adds a component factory whose result is created at the end of <see cref="Build"/>.
    /// </summary>
    /// <typeparam name="T">The component type.</typeparam>
    /// <param name="factory">
    /// Receives the built machine and returns the component to add, or <see langword="null"/> to add nothing.
    /// </param>
    /// <returns>This builder instance for method chaining.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="factory"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// Factories run after devices are initialized, slot cards are installed, and post-build
    /// callbacks have run, so they can see a keyboard sink, the scheduler, and the machine
    /// dispatcher. A <see langword="null"/> result is not registered.
    /// </remarks>
    public MachineBuilder AddComponentFactory<T>(Func<IMachine, T?> factory)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(factory);
        componentFactories.Add(machine => factory(machine));
        return this;
    }

    /// <summary>
    /// Adds a scheduled device to the machine.
    /// </summary>
    /// <param name="device">The device to add.</param>
    /// <returns>This builder instance for method chaining.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="device"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// Scheduled devices are initialized with the event context after the machine is built.
    /// They can then schedule events and respond to signals.
    /// </remarks>
    public MachineBuilder AddDevice(IScheduledDevice device)
    {
        ArgumentNullException.ThrowIfNull(device, nameof(device));
        scheduledDevices.Add(device);
        return this;
    }

    /// <summary>
    /// Configures memory mappings through a callback.
    /// </summary>
    /// <param name="configure">A callback that receives the memory bus and device registry for configuration.</param>
    /// <returns>This builder instance for method chaining.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="configure"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// This method allows complex memory configurations that require access to both
    /// the memory bus and device registry. Multiple configuration callbacks can be added;
    /// they are invoked in order during <see cref="Build"/>.
    /// </remarks>
    public MachineBuilder ConfigureMemory(Action<IMemoryBus, IDeviceRegistry> configure)
    {
        ArgumentNullException.ThrowIfNull(configure, nameof(configure));
        memoryConfigurations.Add(configure);
        return this;
    }

    /// <summary>
    /// Maps a memory region to a bus target.
    /// </summary>
    /// <param name="virtualBase">The starting virtual address (must be page-aligned).</param>
    /// <param name="size">The size of the region in bytes (must be page-aligned).</param>
    /// <param name="target">The bus target to handle accesses.</param>
    /// <param name="tag">The region tag for categorization.</param>
    /// <param name="perms">The permissions for the region.</param>
    /// <returns>This builder instance for method chaining.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="target"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// This is a convenience method that adds a memory configuration callback.
    /// For complex mappings or mappings that need device IDs, use <see cref="ConfigureMemory"/>.
    /// </remarks>
    public MachineBuilder MapRegion(
        Addr virtualBase,
        Addr size,
        IBusTarget target,
        RegionTag tag = default,
        PagePerms perms = PagePerms.All)
    {
        ArgumentNullException.ThrowIfNull(target, nameof(target));

        memoryConfigurations.Add((bus, registry) =>
        {
            int deviceId = registry.GenerateId();
            registry.Register(deviceId, "Region", $"Region@{virtualBase:X4}", $"Memory/{virtualBase:X4}");
            bus.MapRegion(virtualBase, size, deviceId, tag, perms, target.Capabilities, target, 0);
        });

        return this;
    }

    /// <summary>
    /// Creates a new mapping layer with the specified name and priority.
    /// </summary>
    /// <param name="name">A unique name for the layer.</param>
    /// <param name="priority">The priority of the layer (higher values override lower).</param>
    /// <returns>This builder instance for method chaining.</returns>
    /// <exception cref="ArgumentException">Thrown when a layer with the same name already exists.</exception>
    /// <remarks>
    /// Layers are used to implement overlays such as vector tables that need to
    /// appear at specific addresses regardless of underlying memory configuration.
    /// </remarks>
    public MachineBuilder CreateLayer(string name, int priority)
    {
        if (layerPriorities.ContainsKey(name))
        {
            throw new ArgumentException($"Layer '{name}' already exists.", nameof(name));
        }

        layerPriorities[name] = priority;
        return this;
    }

    /// <summary>
    /// Adds a mapping to an existing layer.
    /// </summary>
    /// <param name="layerName">The name of the layer to add the mapping to.</param>
    /// <param name="virtualBase">The starting virtual address (must be page-aligned).</param>
    /// <param name="size">The size of the region in bytes (must be page-aligned).</param>
    /// <param name="target">The bus target to handle accesses.</param>
    /// <param name="tag">The region tag for categorization.</param>
    /// <param name="perms">The permissions for the region.</param>
    /// <returns>This builder instance for method chaining.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="target"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="layerName"/> does not exist.</exception>
    public MachineBuilder AddLayeredMapping(
        string layerName,
        Addr virtualBase,
        Addr size,
        IBusTarget target,
        RegionTag tag,
        PagePerms perms)
    {
        ArgumentNullException.ThrowIfNull(target, nameof(target));

        if (!layerPriorities.ContainsKey(layerName))
        {
            throw new ArgumentException($"Layer '{layerName}' does not exist. Create it first with CreateLayer.", nameof(layerName));
        }

        layeredMappings.Add((layerName, virtualBase, size, target, tag, perms));
        return this;
    }

    /// <summary>
    /// Adds a composite layer to the machine.
    /// </summary>
    /// <param name="layer">The composite layer to add.</param>
    /// <returns>This builder instance for method chaining.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="layer"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>
    /// Composite layers provide dynamic target resolution based on address and access type.
    /// They are useful for complex memory overlays like the Language Card which has:
    /// </para>
    /// <list type="bullet">
    /// <item><description>Multiple switchable RAM banks</description></item>
    /// <item><description>Dynamic read/write enable states</description></item>
    /// <item><description>Pre-write state machine for write protection</description></item>
    /// </list>
    /// <para>
    /// The composite layer is also added as a component for retrieval via
    /// <see cref="IEventContext.GetComponent{T}"/>.
    /// </para>
    /// </remarks>
    public MachineBuilder AddCompositeLayer(ICompositeLayer layer)
    {
        ArgumentNullException.ThrowIfNull(layer, nameof(layer));
        compositeLayers.Add(layer);
        components.Add(layer);
        return this;
    }

    /// <summary>
    /// Registers a factory function for creating composite region handlers.
    /// </summary>
    /// <param name="handlerName">The name of the handler (e.g., "composite-io").</param>
    /// <param name="factory">A factory function that creates the <see cref="IBusTarget"/> for the handler.</param>
    /// <returns>This builder instance for method chaining.</returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="handlerName"/> or <paramref name="factory"/> is <see langword="null"/>.
    /// </exception>
    /// <remarks>
    /// <para>
    /// Composite handlers are used by profiles that specify a "composite" region type with a "handler"
    /// property. When <see cref="FromProfile"/> encounters such a region, it looks up the handler
    /// by name and invokes the factory to create the <see cref="IBusTarget"/>.
    /// </para>
    /// <para>
    /// Shipped profiles name the handler <c>composite-io</c>.
    /// <see cref="MachineBuilderExtensions.RegisterCompositeIOHandler"/> registers that
    /// name and creates the dispatcher and slot manager inside the factory.
    /// Call it before <see cref="FromProfile"/>.
    /// </para>
    /// </remarks>
    public MachineBuilder RegisterCompositeHandler(string handlerName, Func<MachineBuilder, IBusTarget> factory)
    {
        ArgumentNullException.ThrowIfNull(handlerName, nameof(handlerName));
        ArgumentNullException.ThrowIfNull(factory, nameof(factory));

        compositeHandlerFactories[handlerName] = factory;
        return this;
    }

    /// <summary>
    /// Registers a factory function for creating motherboard devices from profiles.
    /// </summary>
    /// <param name="deviceType">The device type identifier (e.g., "speaker", "keyboard").</param>
    /// <param name="factory">A factory function that creates the <see cref="IMotherboardDevice"/>.</param>
    /// <returns>This builder instance for method chaining.</returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="deviceType"/> or <paramref name="factory"/> is <see langword="null"/>.
    /// </exception>
    /// <remarks>
    /// <para>
    /// Motherboard device factories are used by <see cref="FromProfile"/> when processing the
    /// <c>devices.motherboard</c> section. Each device entry in the profile specifies a type
    /// that is matched against registered factories.
    /// </para>
    /// <para>
    /// If an enabled profile entry names a device type with no registered factory,
    /// <see cref="FromProfile"/> throws <see cref="InvalidOperationException"/>.
    /// A disabled entry (<c>enabled: false</c>) is skipped without a factory lookup.
    /// </para>
    /// <para>
    /// Example:
    /// </para>
    /// <code>
    /// builder.RegisterMotherboardDeviceFactory("speaker", _ => new SpeakerController());
    /// </code>
    /// </remarks>
    public MachineBuilder RegisterMotherboardDeviceFactory(string deviceType, Func<MachineBuilder, IMotherboardDevice> factory)
    {
        ArgumentNullException.ThrowIfNull(deviceType, nameof(deviceType));
        ArgumentNullException.ThrowIfNull(factory, nameof(factory));

        motherboardDeviceFactories[deviceType] = factory;
        return this;
    }

    /// <summary>
    /// Registers a factory function for creating slot cards from profiles.
    /// </summary>
    /// <param name="cardType">The card type identifier (e.g., "pocketwatch", "disk-ii-compatible").</param>
    /// <param name="factory">
    /// A factory function that creates the <see cref="ISlotCard"/>. The second parameter is the
    /// optional <see cref="JsonElement"/> taken from <see cref="SlotCardProfile.Config"/>; factories
    /// that do not need per-card configuration may simply ignore it.
    /// </param>
    /// <returns>This builder instance for method chaining.</returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="cardType"/> or <paramref name="factory"/> is <see langword="null"/>.
    /// </exception>
    /// <remarks>
    /// <para>
    /// Slot card factories are used by <see cref="FromProfile"/> when processing the
    /// <c>devices.slots.cards</c> section. Each card entry in the profile specifies a type
    /// that is matched against registered factories. The card entry's <c>config</c> JSON blob
    /// is passed through to the factory as the second argument so cards such as Disk II or
    /// SmartPort can consume per-card configuration.
    /// </para>
    /// <para>
    /// If a profile entry names a card type with no registered factory,
    /// <see cref="FromProfile"/> throws <see cref="InvalidOperationException"/>.
    /// </para>
    /// <para>
    /// Example:
    /// </para>
    /// <code>
    /// builder.RegisterSlotCardFactory("pocketwatch", (_, _) =&gt; new PocketWatchCard());
    /// </code>
    /// </remarks>
    public MachineBuilder RegisterSlotCardFactory(string cardType, Func<MachineBuilder, JsonElement?, ISlotCard> factory)
    {
        ArgumentNullException.ThrowIfNull(cardType, nameof(cardType));
        ArgumentNullException.ThrowIfNull(factory, nameof(factory));

        slotCardFactories[cardType] = factory;
        return this;
    }

    /// <summary>
    /// Gets a physical memory block by name.
    /// </summary>
    /// <param name="name">The name of the physical memory block.</param>
    /// <returns>The physical memory block if found; otherwise, <see langword="null"/>.</returns>
    /// <remarks>
    /// <para>
    /// Physical memory blocks are created during profile loading when the
    /// <c>memory.physical</c> section is processed, or added programmatically
    /// via <see cref="AddPhysicalMemory"/>. Each block has a unique name
    /// that can be used to retrieve it.
    /// </para>
    /// <para>
    /// This method is useful for device factories that need access to the
    /// physical memory backing stores, such as the Extended 80-Column Card
    /// which needs to configure a composite target for page 0.
    /// </para>
    /// </remarks>
    public PhysicalMemory? GetPhysicalMemory(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        return physicalMemoryBlocks.TryGetValue(name, out var physical) ? physical : null;
    }

    /// <summary>
    /// Adds a named physical memory block to the builder.
    /// </summary>
    /// <param name="name">The unique name for the physical memory block.</param>
    /// <param name="memory">The physical memory instance to add.</param>
    /// <returns>This builder instance for method chaining.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="name"/> is null, empty, or whitespace.</exception>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="memory"/> is null.</exception>
    /// <exception cref="InvalidOperationException">Thrown when a block with the same name already exists.</exception>
    /// <remarks>
    /// <para>
    /// This method allows programmatic addition of physical memory blocks for use by
    /// device factories and memory configuration callbacks. Physical memory blocks added
    /// this way are equivalent to those created during profile loading.
    /// </para>
    /// <para>
    /// Names are case-insensitive and must be unique within the builder.
    /// </para>
    /// </remarks>
    public MachineBuilder AddPhysicalMemory(string name, PhysicalMemory memory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(memory);

        if (physicalMemoryBlocks.ContainsKey(name))
        {
            throw new InvalidOperationException($"Duplicate physical memory name: '{name}'.");
        }

        physicalMemoryBlocks[name] = memory;
        return this;
    }

    /// <summary>
    /// Adds a ROM image to the machine at the specified address.
    /// </summary>
    /// <param name="data">The ROM data bytes.</param>
    /// <param name="loadAddress">The address at which to load the ROM.</param>
    /// <param name="name">An optional name for the ROM.</param>
    /// <returns>This builder instance for method chaining.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="data"/> is <see langword="null"/>.</exception>
    public MachineBuilder WithRom(byte[] data, Addr loadAddress, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(data, nameof(data));
        romDescriptors.Add(new(data, loadAddress, name));
        return this;
    }

    /// <summary>
    /// Adds a ROM image to the machine using a descriptor.
    /// </summary>
    /// <param name="descriptor">The ROM descriptor containing data and load address.</param>
    /// <returns>This builder instance for method chaining.</returns>
    public MachineBuilder WithRom(RomDescriptor descriptor)
    {
        romDescriptors.Add(descriptor);
        return this;
    }

    /// <summary>
    /// Adds multiple ROM images to the machine.
    /// </summary>
    /// <param name="descriptors">The ROM descriptors to add.</param>
    /// <returns>This builder instance for method chaining.</returns>
    /// <remarks>
    /// ROMs are loaded in order; later ROMs overlay earlier ones at overlapping addresses.
    /// </remarks>
    public MachineBuilder WithRoms(params RomDescriptor[] descriptors)
    {
        foreach (var descriptor in descriptors)
        {
            romDescriptors.Add(descriptor);
        }

        return this;
    }

    /// <summary>
    /// Registers a callback to be invoked after the machine is built but before it is returned.
    /// </summary>
    /// <param name="callback">The callback to invoke with the built machine.</param>
    /// <returns>This builder instance for method chaining.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="callback"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>
    /// Post-build callbacks are invoked in the order they were registered, after:
    /// </para>
    /// <list type="bullet">
    /// <item><description>All components have been added to the machine</description></item>
    /// <item><description>All scheduled devices have been initialized</description></item>
    /// <item><description>All pending slot cards have been installed</description></item>
    /// <item><description>All layers have been activated</description></item>
    /// </list>
    /// <para>
    /// This is useful for extension methods that need to perform additional setup
    /// after the machine is fully assembled, such as registering motherboard devices
    /// with the I/O dispatcher.
    /// </para>
    /// </remarks>
    public MachineBuilder AfterBuild(Action<IMachine> callback)
    {
        ArgumentNullException.ThrowIfNull(callback, nameof(callback));
        postBuildCallbacks.Add(callback);
        return this;
    }

    /// <summary>
    /// Registers a callback to be invoked after the machine is assembled but before devices are initialized.
    /// </summary>
    /// <param name="callback">The callback to invoke with the built machine.</param>
    /// <returns>This builder instance for method chaining.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="callback"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>
    /// Before-device-init callbacks are invoked in the order they were registered, after:
    /// </para>
    /// <list type="bullet">
    /// <item><description>Memory bus is created and configured</description></item>
    /// <item><description>ROMs are mapped</description></item>
    /// <item><description>Layers are created and layered mappings added</description></item>
    /// <item><description>CPU is created</description></item>
    /// <item><description>Machine is assembled with all components</description></item>
    /// </list>
    /// <para>
    /// But before:
    /// </para>
    /// <list type="bullet">
    /// <item><description>Devices are initialized</description></item>
    /// <item><description>Slot cards are installed</description></item>
    /// <item><description>Layers are activated</description></item>
    /// </list>
    /// <para>
    /// This is useful for mapping I/O regions that need to be in place before slot cards
    /// are installed and their handlers registered.
    /// </para>
    /// </remarks>
    public MachineBuilder BeforeDeviceInit(Action<IMachine> callback)
    {
        ArgumentNullException.ThrowIfNull(callback, nameof(callback));
        beforeDeviceInitCallbacks.Add(callback);
        return this;
    }

    /// <summary>
    /// Registers a callback to be invoked after scheduled devices are initialized.
    /// </summary>
    /// <param name="callback">The callback to invoke with the built machine.</param>
    /// <returns>This builder instance for method chaining.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="callback"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>
    /// After-device-init callbacks are invoked in the order they were registered, after:
    /// </para>
    /// <list type="bullet">
    /// <item><description>All scheduled devices have been initialized</description></item>
    /// </list>
    /// <para>
    /// But before:
    /// </para>
    /// <list type="bullet">
    /// <item><description>Slot cards are installed</description></item>
    /// <item><description>AfterBuild callbacks are invoked</description></item>
    /// </list>
    /// <para>
    /// This is useful for configuration that depends on device initialization being complete,
    /// such as verifying device state or setting up inter-device communication.
    /// </para>
    /// </remarks>
    public MachineBuilder AfterDeviceInit(Action<IMachine> callback)
    {
        ArgumentNullException.ThrowIfNull(callback, nameof(callback));
        afterDeviceInitCallbacks.Add(callback);
        return this;
    }

    /// <summary>
    /// Registers a callback to be invoked before slot cards are installed.
    /// </summary>
    /// <param name="callback">The callback to invoke with the built machine.</param>
    /// <returns>This builder instance for method chaining.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="callback"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>
    /// Before-slot-card-install callbacks are invoked in the order they were registered, after:
    /// </para>
    /// <list type="bullet">
    /// <item><description>All scheduled devices have been initialized</description></item>
    /// <item><description>AfterDeviceInit callbacks have been invoked</description></item>
    /// </list>
    /// <para>
    /// But before:
    /// </para>
    /// <list type="bullet">
    /// <item><description>Slot cards are installed</description></item>
    /// </list>
    /// <para>
    /// This is useful for verifying slot manager state before cards are installed,
    /// or for setting up preconditions required by slot cards.
    /// </para>
    /// </remarks>
    public MachineBuilder BeforeSlotCardInstall(Action<IMachine> callback)
    {
        ArgumentNullException.ThrowIfNull(callback, nameof(callback));
        beforeSlotCardInstallCallbacks.Add(callback);
        return this;
    }

    /// <summary>
    /// Registers a callback to be invoked after slot cards are installed.
    /// </summary>
    /// <param name="callback">The callback to invoke with the built machine.</param>
    /// <returns>This builder instance for method chaining.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="callback"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>
    /// After-slot-card-install callbacks are invoked in the order they were registered, after:
    /// </para>
    /// <list type="bullet">
    /// <item><description>All pending slot cards have been installed</description></item>
    /// </list>
    /// <para>
    /// But before:
    /// </para>
    /// <list type="bullet">
    /// <item><description>AfterBuild callbacks are invoked</description></item>
    /// </list>
    /// <para>
    /// This is useful for verifying slot card installation or performing setup that
    /// depends on all cards being installed, such as card-to-card communication setup.
    /// </para>
    /// </remarks>
    public MachineBuilder AfterSlotCardInstall(Action<IMachine> callback)
    {
        ArgumentNullException.ThrowIfNull(callback, nameof(callback));
        afterSlotCardInstallCallbacks.Add(callback);
        return this;
    }

    /// <summary>
    /// Registers a callback to be invoked before motherboard device soft switch handlers are registered.
    /// </summary>
    /// <param name="callback">The callback to invoke with the built machine.</param>
    /// <returns>This builder instance for method chaining.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="callback"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>
    /// Before-soft-switch-handler-registration callbacks are invoked in the order they were registered, after:
    /// </para>
    /// <list type="bullet">
    /// <item><description>All scheduled devices have been initialized</description></item>
    /// <item><description>AfterDeviceInit callbacks have been invoked</description></item>
    /// </list>
    /// <para>
    /// But before:
    /// </para>
    /// <list type="bullet">
    /// <item><description>Motherboard device soft switch handlers are registered</description></item>
    /// <item><description>Slot cards are installed</description></item>
    /// </list>
    /// <para>
    /// This is useful for setting up preconditions required by soft switch handlers,
    /// or for registering custom handlers before the automatic registration.
    /// </para>
    /// </remarks>
    public MachineBuilder BeforeSoftSwitchHandlerRegistration(Action<IMachine> callback)
    {
        ArgumentNullException.ThrowIfNull(callback, nameof(callback));
        beforeSoftSwitchHandlerRegistrationCallbacks.Add(callback);
        return this;
    }

    /// <summary>
    /// Registers a callback to be invoked after motherboard device soft switch handlers are registered.
    /// </summary>
    /// <param name="callback">The callback to invoke with the built machine.</param>
    /// <returns>This builder instance for method chaining.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="callback"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>
    /// After-soft-switch-handler-registration callbacks are invoked in the order they were registered, after:
    /// </para>
    /// <list type="bullet">
    /// <item><description>All motherboard device soft switch handlers have been registered</description></item>
    /// </list>
    /// <para>
    /// But before:
    /// </para>
    /// <list type="bullet">
    /// <item><description>Slot cards are installed</description></item>
    /// <item><description>AfterBuild callbacks are invoked</description></item>
    /// </list>
    /// <para>
    /// This is useful for verifying handler registration or performing setup that
    /// depends on all motherboard soft switches being available.
    /// </para>
    /// </remarks>
    public MachineBuilder AfterSoftSwitchHandlerRegistration(Action<IMachine> callback)
    {
        ArgumentNullException.ThrowIfNull(callback, nameof(callback));
        afterSoftSwitchHandlerRegistrationCallbacks.Add(callback);
        return this;
    }

    /// <summary>
    /// Builds the machine with all configured components.
    /// </summary>
    /// <returns>A fully assembled and initialized <see cref="IMachine"/> instance.</returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the machine cannot be built due to missing or invalid configuration.
    /// </exception>
    /// <remarks>
    /// <para>
    /// The build process and callback order:
    /// </para>
    /// <list type="number">
    /// <item><description>Creates infrastructure (scheduler, signal bus, device registry)</description></item>
    /// <item><description>Creates the memory bus with configured address space</description></item>
    /// <item><description>Applies memory configurations (base RAM, device layers)</description></item>
    /// <item><description>Maps ROMs (overlay on top of RAM)</description></item>
    /// <item><description>Creates mapping layers and layered mappings</description></item>
    /// <item><description>Creates the CPU</description></item>
    /// <item><description>Assembles the machine with all components</description></item>
    /// <item><description>Runs <see cref="BeforeDeviceInit"/> callbacks</description></item>
    /// <item><description>Initializes all scheduled devices</description></item>
    /// <item><description>Runs <see cref="AfterDeviceInit"/> callbacks</description></item>
    /// <item><description>Runs <see cref="BeforeSoftSwitchHandlerRegistration"/> callbacks</description></item>
    /// <item><description>Registers motherboard device soft switch handlers</description></item>
    /// <item><description>Runs <see cref="AfterSoftSwitchHandlerRegistration"/> callbacks</description></item>
    /// <item><description>Runs <see cref="BeforeSlotCardInstall"/> callbacks</description></item>
    /// <item><description>Installs pending slot cards</description></item>
    /// <item><description>Runs <see cref="AfterSlotCardInstall"/> callbacks</description></item>
    /// <item><description>Runs <see cref="AfterBuild"/> callbacks</description></item>
    /// </list>
    /// </remarks>
    public IMachine Build()
    {
        // Create infrastructure. The signal bus is constructed immediately before the
        // memory bus so a latched fault can assert SignalLine.Abort on that instance.
        var scheduler = new Scheduler();
        var devices = new DeviceRegistry();

        // Wire up the bus fault ring + logger so the bus can record and
        // describe faults instead of silently returning floating-bus values.
        var faultRing = new BusFaultRing(faultRingCapacity);
        var signals = new SignalBus();
        var bus = new MainBus(addressSpaceBits, logger, faultRing, signals);

        // Apply memory configurations (base RAM mappings, device layer setup)
        foreach (var configure in memoryConfigurations)
        {
            configure(bus, devices);
        }

        // Create and map ROMs AFTER memory configurations
        // This ensures ROMs overlay on top of base RAM mappings
        foreach (var rom in romDescriptors)
        {
            MapRom(bus, devices, rom);
        }

        // Create layers
        foreach (var (name, priority) in layerPriorities)
        {
            bus.CreateLayer(name, priority);
        }

        // Add layered mappings
        foreach (var (layerName, virtualBase, size, target, tag, perms) in layeredMappings)
        {
            var layer = bus.GetLayer(layerName) ?? throw new InvalidOperationException($"Layer '{layerName}' not found.");
            int deviceId = devices.GenerateId();
            devices.Register(deviceId, "LayeredRegion", $"LayeredRegion@{virtualBase:X4}", $"Layer/{layerName}/{virtualBase:X4}");

            var mapping = new LayeredMapping(
                virtualBase,
                size,
                layer,
                deviceId,
                tag,
                perms,
                target.Capabilities,
                target,
                0); // physicalBase

            bus.AddLayeredMapping(mapping);
        }

        // Create event context for CPU
        var tempContext = new EventContext(scheduler, signals, bus);

        // Create CPU
        ICpu cpu = cpuFactory != null
            ? cpuFactory(tempContext)
            : CreateDefaultCpu(cpuFamily, tempContext);

        // Create machine. Remap snapshots read the soft-switch providers this machine
        // already has. The delegate runs only while mapping trace is on.
        var machine = new Machine(cpu, bus, scheduler, signals, devices, logger);
        bus.SetSoftSwitchSource(() => machine.GetComponents<ISoftSwitchProvider>());

        // Configure clock speed for CPU throttling
        machine.ClockSpeedHz = clockSpeedHz;

        // Add components
        foreach (var component in components)
        {
            machine.AddComponent(component);
        }

        // Hold the logger in a non-disposable component. Registering ILogger directly would
        // make Machine.Dispose dispose the caller's sinks, or the shared Logger.None singleton.
        if (machine.GetComponent<MachineLogger>() is null)
        {
            Serilog.ILogger resolved = machine.GetComponent<Serilog.ILogger>() ?? logger ?? Serilog.Core.Logger.None;
            machine.AddComponent(new MachineLogger(resolved));
        }

        // Register the bus fault ring as a machine component so debug
        // commands (fault, buslog) can resolve it via GetComponent.
        machine.AddComponent(faultRing);

        // Add scheduled devices
        foreach (var device in scheduledDevices)
        {
            machine.AddScheduledDevice(device);
        }

        // Set event context for scheduler
        scheduler.SetEventContext(machine);

        // Create and register a TrapRegistry before device initialization.
        // Peripherals (e.g., disk drive controllers) may register traps during
        // their Initialize() or slot card installation, so the registry must be
        // available before those phases run. The registry is constructed with
        // available components (SlotManager, LanguageCard) so that trap context
        // resolution works automatically.
        //
        // The null check allows callers (e.g., system-specific extension methods)
        // to provide a pre-configured TrapRegistry as a component before Build()
        // is called, in which case their instance is preserved.
        // The same instance is assigned to a trap-aware CPU and to the bus so
        // call traps and read/write traps share one registry.
        ITrapRegistry installedRegistry = EnsureTrapRegistry(machine);
        if (cpu is ITrapAwareCpu trapAwareCpu)
        {
            trapAwareCpu.TrapRegistry = installedRegistry;
        }

        if (installedRegistry is TrapRegistry concreteRegistry)
        {
            bus.AttachTrapDispatch(concreteRegistry, cpu, machine);
        }

        // Run before-device-init callbacks (e.g., I/O page mapping)
        foreach (var callback in beforeDeviceInitCallbacks)
        {
            callback(machine);
        }

        // WithPocket2eIOPage maps CompositeIOTarget during the callback above,
        // after the registry was constructed. Adopt that target as the overlay handler.
        AdoptMappedInternalRomHandler(machine, bus);

        if (machine.GetComponent<IDriveControllerRegistry>() is null)
        {
            machine.AddComponent<IDriveControllerRegistry>(new DriveControllerRegistry());
        }

        // Initialize devices
        machine.InitializeDevices();

        // Run after-device-init callbacks
        foreach (var callback in afterDeviceInitCallbacks)
        {
            callback(machine);
        }

        // Run before-soft-switch-handler-registration callbacks
        foreach (var callback in beforeSoftSwitchHandlerRegistrationCallbacks)
        {
            callback(machine);
        }

        // Register soft switch handlers for all motherboard devices
        RegisterMotherboardDeviceHandlers(machine);

        // Run after-soft-switch-handler-registration callbacks
        foreach (var callback in afterSoftSwitchHandlerRegistrationCallbacks)
        {
            callback(machine);
        }

        // Run before-slot-card-install callbacks
        foreach (var callback in beforeSlotCardInstallCallbacks)
        {
            callback(machine);
        }

        // Install pending slot cards now that SlotManager is available
        InstallPendingSlotCards(machine);
        ApplyPendingStorageMounts(machine, profilePathResolver ?? new ProfilePathResolver(null), profileDiskImageFactory);

        // Run after-slot-card-install callbacks
        foreach (var callback in afterSlotCardInstallCallbacks)
        {
            callback(machine);
        }

        // Run post-build callbacks
        foreach (var callback in postBuildCallbacks)
        {
            callback(machine);
        }

        // Component factories run last so they can see the assembled machine, including any
        // keyboard sink initialized above, and register one instance per machine.
        foreach (Func<IMachine, object?> factory in componentFactories)
        {
            object? created = factory(machine);
            if (created is not null)
            {
                machine.AddComponent(created);
            }
        }

        // Devices initialized before component factories bind to those components here.
        foreach (IMachineBuiltCallback callback in machine.GetComponents<IMachineBuiltCallback>())
        {
            callback.OnMachineBuilt(machine);
        }

        // Every component, including a profile video device and any composite target created
        // while the memory map or the I/O page was built, is registered by this point.
        WireFloatingBus(machine, bus);
        WireDisplaySwitchReceiver(machine);

        // Machines start Off, so startup scheduling from device initialization must not
        // leave runnable work queued until a later power-on.
        scheduler.FlushPending(keepDeferredWork: false);

        return machine;
    }

    /// <summary>
    /// Returns the machine's trap registry, creating the default one when none was supplied.
    /// </summary>
    /// <param name="machine">The machine being built.</param>
    /// <returns>The registry stored on the machine.</returns>
    private static ITrapRegistry EnsureTrapRegistry(Machine machine)
    {
        if (machine.GetComponent<ITrapRegistry>() is ITrapRegistry existing)
        {
            return existing;
        }

        var slotManager = machine.GetComponent<ISlotManager>();
        var languageCard = machine.GetComponent<ILanguageCardState>();
        var romHandler = machine.GetComponent<IInternalRomHandler>();
        var created = new TrapRegistry(
            slotManager,
            languageCard,
            memoryContextResolver: null,
            internalRomHandler: romHandler);
        machine.AddComponent<ITrapRegistry>(created);
        return created;
    }

    /// <summary>
    /// Gives the auxiliary memory controller the display receiver and the $C054-$C057 handlers.
    /// </summary>
    /// <param name="machine">The machine that was just built.</param>
    /// <remarks>
    /// Motherboard registration runs in component order, so a video device added later would
    /// otherwise own PAGE2 and HIRES. Re-registering here leaves the controller as the owner
    /// whenever it is present. It notifies <see cref="IDisplaySwitchReceiver"/> once per change.
    /// </remarks>
    private static void WireDisplaySwitchReceiver(Machine machine)
    {
        if (machine.GetComponent<AuxiliaryMemoryController>() is not AuxiliaryMemoryController controller)
        {
            return;
        }

        controller.BindDisplaySwitchReceiver(machine.GetComponent<IDisplaySwitchReceiver>());
        if (machine.GetComponent<IOPageDispatcher>() is IOPageDispatcher dispatcher)
        {
            controller.RegisterHandlers(dispatcher);
        }
    }

    /// <summary>
    /// Points the bus, the I/O dispatcher, and every mapped composite target at the machine's floating-bus source.
    /// </summary>
    /// <param name="machine">The machine that was just built.</param>
    /// <param name="bus">The machine bus.</param>
    /// <remarks>
    /// Profile loading builds <see cref="CompositeIOTarget"/> and <see cref="DefaultCompositeTarget"/>
    /// before the video device can be handed to them. This runs after component factories, so a
    /// <see cref="IFloatingBusSource"/> registered by then is visible. Machines without one keep <c>$FF</c>.
    /// </remarks>
    private static void WireFloatingBus(Machine machine, MainBus bus)
    {
        IFloatingBusSource? source = machine.GetComponent<IFloatingBusSource>();
        bus.SetFloatingBusSource(source);
        foreach (IOPageDispatcher dispatcher in machine.GetComponents<IOPageDispatcher>())
        {
            dispatcher.SetFloatingBusSource(source);
        }
    }

    /// <summary>
    /// Registers an internal-ROM handler mapped at <c>$C000</c> after the trap registry exists.
    /// </summary>
    /// <param name="machine">The machine being built.</param>
    /// <param name="bus">The machine bus.</param>
    /// <remarks>
    /// Profile builds register <see cref="IInternalRomHandler"/> during memory configuration,
    /// before the registry is constructed. The Pocket2e I/O page is mapped later, in a
    /// before-device-init callback, so the registry would otherwise keep a null handler.
    /// </remarks>
    private static void AdoptMappedInternalRomHandler(Machine machine, MainBus bus)
    {
        if (machine.GetComponent<IInternalRomHandler>() is not null)
        {
            return;
        }

        if (bus.GetPageEntry(0xC000).Target is not IInternalRomHandler mappedHandler)
        {
            return;
        }

        machine.AddComponent<IInternalRomHandler>(mappedHandler);
        if (machine.GetComponent<ITrapRegistry>() is TrapRegistry registry && registry.InternalRomHandler is null)
        {
            registry.InternalRomHandler = mappedHandler;
        }
    }

    private static void InstallPendingSlotCards(Machine machine)
    {
        // Get the slot manager from the component bag
        var slotManager = machine.GetComponent<ISlotManager>();
        if (slotManager == null)
        {
            return;
        }

        // Find and install all pending slot cards using the interface (no reflection needed)
        foreach (var pendingCard in machine.GetComponents<IPendingSlotCard>())
        {
            slotManager.Install(pendingCard.Slot, pendingCard.Card);
        }
    }

    private static void ApplyPendingStorageMounts(
        Machine machine,
        ProfilePathResolver pathResolver,
        DiskImageFactory profileDiskImageFactory)
    {
        var pendingMounts = machine.GetComponents<PendingStorageMountFromProfile>().ToList();
        if (pendingMounts.Count == 0)
        {
            return;
        }

        var slotManager = machine.GetComponent<ISlotManager>();
        if (slotManager is null)
        {
            throw new InvalidOperationException("Slot manager is required to apply profile storage mounts.");
        }

        var openedImages = new List<DiskImageOpenResult>();

        try
        {
            foreach (PendingStorageMountFromProfile pendingMount in pendingMounts)
            {
                if (pendingMount.CardType.Equals("disk-ii-compatible", StringComparison.OrdinalIgnoreCase))
                {
                    ApplyDiskIiMounts(slotManager, pathResolver, profileDiskImageFactory, pendingMount, openedImages);
                    continue;
                }

                ApplyProfileStorageMounts(slotManager, pathResolver, profileDiskImageFactory, pendingMount, openedImages);
            }
        }
        catch
        {
            foreach (DiskImageOpenResult open in openedImages)
            {
                open.Dispose();
            }

            throw;
        }

        foreach (DiskImageOpenResult open in openedImages)
        {
            machine.AddComponent(open);
        }
    }

    private static void ApplyDiskIiMounts(
        ISlotManager slotManager,
        ProfilePathResolver pathResolver,
        DiskImageFactory profileDiskImageFactory,
        PendingStorageMountFromProfile pendingMount,
        List<DiskImageOpenResult> openedImages)
    {
        if (slotManager.GetCard(pendingMount.Slot) is not IDiskController controller)
        {
            throw new InvalidOperationException(
                $"Slot {pendingMount.Slot} ({pendingMount.CardType}) is not a disk controller.");
        }

        foreach (DriveDeclaration drive in pendingMount.Drives)
        {
            if (string.IsNullOrWhiteSpace(drive.Image))
            {
                continue;
            }

            string imagePath = drive.Image;
            if (ProfilePathResolver.IsEmbeddedResource(imagePath))
            {
                throw new InvalidOperationException(
                    $"Slot {pendingMount.Slot} drive {drive.Unit} image '{imagePath}' is invalid: embedded:// is not supported for disk images.");
            }

            string resolvedPath = pathResolver.Resolve(imagePath);
            if (!File.Exists(resolvedPath))
            {
                throw new InvalidOperationException(
                    $"Slot {pendingMount.Slot} drive {drive.Unit} image '{imagePath}' was not found at '{resolvedPath}'.");
            }

            DiskImageOpenResult open;
            try
            {
                open = profileDiskImageFactory.Open(resolvedPath, forceReadOnly: drive.WriteProtect);
            }
            catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or IOException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException(
                    $"Slot {pendingMount.Slot} drive {drive.Unit} image '{imagePath}' failed to open: {ex.Message}",
                    ex);
            }

            I525Media? media = open switch
            {
                Image525AndBlockResult both => both.TrackMedia,
                Image525Result trackOnly => trackOnly.Media,
                _ => null,
            };

            if (media is null)
            {
                open.Dispose();
                throw new InvalidOperationException(
                    $"Slot {pendingMount.Slot} drive {drive.Unit} image '{imagePath}' has no 5.25\" track view required by disk-ii-compatible.");
            }

            try
            {
                controller.Mount(drive.Unit - 1, media, resolvedPath);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                open.Dispose();
                throw new InvalidOperationException(
                    $"Slot {pendingMount.Slot} drive {drive.Unit} image '{imagePath}' mount failed: {ex.Message}",
                    ex);
            }

            openedImages.Add(open);
        }
    }

    private static void ApplyProfileStorageMounts(
        ISlotManager slotManager,
        ProfilePathResolver pathResolver,
        DiskImageFactory profileDiskImageFactory,
        PendingStorageMountFromProfile pendingMount,
        List<DiskImageOpenResult> openedImages)
    {
        var card = slotManager.GetCard(pendingMount.Slot);
        if (card is null)
        {
            throw new InvalidOperationException($"Slot {pendingMount.Slot} ({pendingMount.CardType}) has no installed card.");
        }

        if (card is not IProfileStorageCard storageCard)
        {
            throw new InvalidOperationException(
                $"Slot {pendingMount.Slot} ({pendingMount.CardType}) does not implement IProfileStorageCard.");
        }

        foreach (DriveDeclaration drive in pendingMount.Drives)
        {
            if (pendingMount.CardType.Equals("scsi", StringComparison.OrdinalIgnoreCase)
                && drive.Kind == VolumeKind.Network)
            {
                throw new InvalidOperationException(
                    $"Slot {pendingMount.Slot} unit {drive.Unit} mount failed: kind 'network' is not supported on scsi cards.");
            }

            if (drive.Backing == VolumeBacking.Ram || drive.Kind == VolumeKind.Ram)
            {
                var (ramMedia, resolvedImagePath) = BuildRamMedia(pathResolver, pendingMount.Slot, drive);
                try
                {
                    InvokeAddUnit(storageCard, drive, ramMedia, trackMedia: null, mediaFormat: null, resolvedImagePath, pendingMount.Slot);
                }
                catch
                {
                    ramMedia.Dispose();
                    throw;
                }

                continue;
            }

            if (drive.Backing == VolumeBacking.Image && string.IsNullOrWhiteSpace(drive.Image))
            {
                if (!drive.Removable)
                {
                    throw new InvalidOperationException(
                        $"Slot {pendingMount.Slot} unit {drive.Unit} is non-removable but has no image.");
                }

                InvokeAddUnit(storageCard, drive, media: null, trackMedia: null, mediaFormat: null, imagePath: null, pendingMount.Slot);
                continue;
            }

            string imagePath = drive.Image!;
            if (ProfilePathResolver.IsEmbeddedResource(imagePath))
            {
                throw new InvalidOperationException(
                    $"Slot {pendingMount.Slot} unit {drive.Unit} image '{imagePath}' is invalid: embedded:// is not supported for disk images.");
            }

            string resolvedPath = pathResolver.Resolve(imagePath);
            if (!File.Exists(resolvedPath))
            {
                throw new InvalidOperationException(
                    $"Slot {pendingMount.Slot} unit {drive.Unit} image '{imagePath}' was not found at '{resolvedPath}'.");
            }

            DiskImageOpenResult open;
            try
            {
                open = profileDiskImageFactory.Open(resolvedPath, forceReadOnly: drive.WriteProtect);
            }
            catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or IOException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException(
                    $"Slot {pendingMount.Slot} unit {drive.Unit} image '{imagePath}' failed to open: {ex.Message}",
                    ex);
            }

            IBlockMedia? media = open switch
            {
                ImageBlockResult block => block.Media,
                Image525AndBlockResult both => both.BlockMedia,
                _ => null,
            };

            I525Media? trackMedia = open switch
            {
                Image525Result trackOnly => trackOnly.Media,
                Image525AndBlockResult both => both.TrackMedia,
                _ => null,
            };

            if (drive.Kind != VolumeKind.Floppy525 && media is null)
            {
                open.Dispose();
                throw new InvalidOperationException(
                    $"Slot {pendingMount.Slot} unit {drive.Unit} image '{imagePath}' has no block-media view required by {pendingMount.CardType}.");
            }

            try
            {
                InvokeAddUnit(storageCard, drive, media, trackMedia, open.MediaFormat, resolvedPath, pendingMount.Slot);
            }
            catch
            {
                open.Dispose();
                throw;
            }

            openedImages.Add(open);
        }
    }

    private static (RamVolumeMedia Media, string? ResolvedImagePath) BuildRamMedia(
        ProfilePathResolver pathResolver,
        int slot,
        DriveDeclaration drive)
    {
        if (drive.Kind != VolumeKind.Ram || drive.Backing != VolumeBacking.Ram)
        {
            throw new InvalidOperationException(
                $"Slot {slot} unit {drive.Unit} mount failed: RAM volumes require kind 'ram' and backing 'ram'.");
        }

        if (drive.Removable)
        {
            throw new InvalidOperationException(
                $"Slot {slot} unit {drive.Unit} mount failed: RAM volumes cannot be removable.");
        }

        string? resolvedSavePath = ResolveRamSavePath(pathResolver, slot, drive);
        if (!string.IsNullOrWhiteSpace(drive.Image))
        {
            string resolvedImagePath = ResolveRamImagePath(pathResolver, slot, drive);
            if (!File.Exists(resolvedImagePath))
            {
                throw new InvalidOperationException(
                    $"Slot {slot} unit {drive.Unit} image '{drive.Image}' was not found at '{resolvedImagePath}'.");
            }

            RamVolumeMedia media;
            try
            {
                media = RamVolumeMedia.Load(resolvedImagePath, drive.WriteProtect, resolvedSavePath);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException(
                    $"Slot {slot} unit {drive.Unit} image '{drive.Image}' failed to open: {ex.Message}",
                    ex);
            }

            try
            {
                ValidateBlockDeclaration(slot, drive, media.BlockCount);
            }
            catch (Exception ex) when (ex is InvalidOperationException)
            {
                media.Dispose();
                throw;
            }

            return (media, resolvedImagePath);
        }

        if (!drive.Blocks.HasValue)
        {
            throw new InvalidOperationException(
                $"Slot {slot} unit {drive.Unit} mount failed: RAM volumes require blocks when image is omitted.");
        }

        ValidateBlockDeclaration(slot, drive, actualBlockCount: null);
        return (new RamVolumeMedia(drive.Blocks.Value, drive.WriteProtect, resolvedSavePath), null);
    }

    private static void ValidateBlockDeclaration(int slot, DriveDeclaration drive, int? actualBlockCount)
    {
        if (drive.Blocks.HasValue && drive.Blocks.Value is < 1 or > BlockVolumeLimits.MaxBlocks)
        {
            throw new InvalidOperationException(
                $"Slot {slot} unit {drive.Unit} mount failed: blocks {drive.Blocks.Value} is out of range (1..{BlockVolumeLimits.MaxBlocks}).");
        }

        if (actualBlockCount.HasValue && drive.Blocks.HasValue && drive.Blocks.Value != actualBlockCount.Value)
        {
            throw new InvalidOperationException(
                $"Slot {slot} unit {drive.Unit} mount failed: image block count {actualBlockCount.Value} does not match blocks {drive.Blocks.Value}.");
        }
    }

    private static string ResolveRamImagePath(ProfilePathResolver pathResolver, int slot, DriveDeclaration drive)
    {
        string imagePath = drive.Image!;
        if (ProfilePathResolver.IsEmbeddedResource(imagePath))
        {
            throw new InvalidOperationException(
                $"Slot {slot} unit {drive.Unit} image '{imagePath}' is invalid: embedded:// is not supported for disk images.");
        }

        return ResolvePath(pathResolver, imagePath, slot, drive.Unit, "image");
    }

    private static string? ResolveRamSavePath(ProfilePathResolver pathResolver, int slot, DriveDeclaration drive)
    {
        if (string.IsNullOrWhiteSpace(drive.SaveImage))
        {
            return null;
        }

        string saveImage = drive.SaveImage!;
        if (ProfilePathResolver.IsEmbeddedResource(saveImage))
        {
            throw new InvalidOperationException(
                $"Slot {slot} unit {drive.Unit} saveImage '{saveImage}' is invalid: embedded:// is not supported for disk images.");
        }

        RejectUnsupportedRamImageExtension(slot, drive.Unit, saveImage, "saveImage");
        return ResolvePath(pathResolver, saveImage, slot, drive.Unit, "saveImage");
    }

    private static string ResolvePath(ProfilePathResolver pathResolver, string rawPath, int slot, int unit, string pathType)
    {
        try
        {
            return pathResolver.Resolve(rawPath);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            throw new InvalidOperationException(
                $"Slot {slot} unit {unit} {pathType} '{rawPath}' failed to resolve: {ex.Message}",
                ex);
        }
    }

    private static void RejectUnsupportedRamImageExtension(int slot, int unit, string path, string fieldName)
    {
        string extension = Path.GetExtension(path);
        if (extension.Equals(".nib", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".woz", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".d13", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".do", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".dsk", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Slot {slot} unit {unit} {fieldName} '{path}' must be a headerless block image (.po or .hdv), a format-1 2IMG (.2mg / .2img), or a DiskCopy 4.2 image ({DiskCopy42Image.ContainerExtensionList()}). A .img file is DiskCopy 4.2 when its header validates; a 143360- or 147456-byte .img is a 5.25\" sector image.");
        }
    }

    private static void InvokeAddUnit(
        IProfileStorageCard storageCard,
        DriveDeclaration drive,
        IBlockMedia? media,
        I525Media? trackMedia,
        MediaFormat? mediaFormat,
        string? imagePath,
        int slot)
    {
        try
        {
            if (storageCard is IProfileStorageCardWithTrackMedia storageCardWithTrackMedia)
            {
                storageCardWithTrackMedia.AddUnit(drive, media, trackMedia, mediaFormat, imagePath);
                return;
            }

            storageCard.AddUnit(drive, media, imagePath);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            throw new InvalidOperationException(
                $"Slot {slot} unit {drive.Unit} mount failed: {ex.Message}",
                ex);
        }
    }

    private static void RegisterMotherboardDeviceHandlers(Machine machine)
    {
        // Get the I/O page dispatcher from the component bag
        var dispatcher = machine.GetComponent<IOPageDispatcher>();
        if (dispatcher == null)
        {
            return;
        }

        // Find and register handlers for all motherboard devices
        foreach (var device in machine.GetComponents<IMotherboardDevice>())
        {
            device.RegisterHandlers(dispatcher);
        }
    }

    private static void MapRom(MainBus bus, DeviceRegistry devices, RomDescriptor rom)
    {
        var physical = new PhysicalMemory(rom.Data, rom.Name ?? $"ROM@{rom.LoadAddress:X4}");

        // Use Slice (writable) instead of ReadOnlySlice to allow debug writes (Poke8) to ROM
        var target = new RomTarget(physical.Slice(0, (uint)rom.Data.Length), physical.Name);

        int deviceId = devices.GenerateId();
        devices.Register(deviceId, "ROM", rom.Name ?? $"ROM@{rom.LoadAddress:X4}", $"ROM/{rom.LoadAddress:X4}");

        bus.MapRegion(
            rom.LoadAddress,
            (uint)rom.Data.Length,
            deviceId,
            RegionTag.Rom,
            PagePerms.ReadExecute,
            target.Capabilities,
            target,
            0);
    }

    private static ICpu CreateDefaultCpu(CpuFamily family, IEventContext context)
    {
        return family switch
        {
            CpuFamily.Cpu65C02 => throw new InvalidOperationException(
                "No CPU factory configured. Use WithCpuFactory() to provide a 65C02 implementation, " +
                "or use AsPocket2e() which includes a CPU factory."),
            CpuFamily.Cpu65C816 => throw new NotSupportedException("65C816 CPU is not yet implemented."),
            CpuFamily.Cpu65832 => throw new NotSupportedException("65832 CPU is not yet implemented."),
            _ => throw new NotSupportedException($"CPU family '{family}' is not supported."),
        };
    }
}