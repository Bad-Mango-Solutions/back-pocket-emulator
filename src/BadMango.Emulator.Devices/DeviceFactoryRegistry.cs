// <copyright file="DeviceFactoryRegistry.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using System.Collections.ObjectModel;
using System.Reflection;
using System.Text.Json;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;

using Serilog;

/// <summary>
/// Auto-discovers and registers device factories based on <see cref="DeviceTypeAttribute"/>.
/// </summary>
/// <remarks>
/// <para>
/// This registry scans assemblies for device types marked with <see cref="DeviceTypeAttribute"/>
/// and automatically creates factory registrations. This eliminates the need to manually
/// register each device factory.
/// </para>
/// <para>
/// Device classes must:
/// </para>
/// <list type="bullet">
/// <item><description>Have the <see cref="DeviceTypeAttribute"/> applied.</description></item>
/// <item><description>Implement <see cref="IMotherboardDevice"/> or <see cref="ISlotCard"/>.</description></item>
/// <item><description>
/// Expose a public constructor whose parameters are all either resolvable by the registry
/// (currently <see cref="ILogger"/> via <see cref="LoggerFactory"/>) or have default values.
/// A public parameterless constructor is the simplest such case. When a type exposes several
/// resolvable constructors, the one with the most parameters is used, so a device that offers
/// both a parameterless and an <see cref="ILogger"/> constructor (for example
/// <see cref="Speaker.SpeakerController"/>) receives the configured logger.
/// </description></item>
/// </list>
/// <para>
/// To accommodate device controllers that take constructor dependencies (the canonical
/// example is <see cref="DiskIIController"/>, which requires an injected
/// <see cref="ILogger"/>), the registry resolves each constructor argument at factory
/// invocation time:
/// </para>
/// <list type="bullet">
/// <item><description>
/// Parameters of type <see cref="ILogger"/> are resolved via the
/// <see cref="LoggerFactory"/> supplied to the registry constructor. When the constructor
/// receives no factory, or the factory returns <see langword="null"/>, the registry falls
/// back to a sink-less Serilog logger so unit tests and bootstrap-light callers still get
/// a working factory.
/// </description></item>
/// <item><description>
/// Parameters with default values fall back to those defaults.
/// </description></item>
/// <item><description>
/// Types annotated with <see cref="DeviceTypeAttribute"/> whose constructors cannot be
/// satisfied by either of the rules above are recorded in <see cref="SkippedDeviceTypes"/>
/// so that callers can log a clear diagnostic instead of silently dropping the device.
/// </description></item>
/// </list>
/// <para>
/// Two classes must not declare the same <see cref="DeviceTypeAttribute.DeviceTypeId"/>;
/// the registry refuses to overwrite an existing registration and records the duplicate
/// in <see cref="SkippedDeviceTypes"/>.
/// </para>
/// <para>
/// The discovered <c>pocketwatch</c> and <c>pocketserial</c> factories pass the profile card
/// <c>config</c> object to <see cref="PocketWatchCard.FromProfileConfig"/> and
/// <see cref="PocketSerialCard.FromProfileConfig(JsonElement?, ILogger?)"/>. A null, non-object, or unreadable config
/// keeps the card defaults. Other discovered slot cards still ignore the config element.
/// </para>
/// </remarks>
public sealed class DeviceFactoryRegistry
{
    private readonly Lock syncLock = new();

    private readonly Dictionary<string, Func<MachineBuilder, IMotherboardDevice>> motherboardFactories
        = new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, Func<MachineBuilder, JsonElement?, ISlotCard>> slotCardFactories
        = new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, string> skippedDeviceTypes
        = new(StringComparer.Ordinal);

    /// <summary>
    /// Lazily-constructed sink-less Serilog logger used as a fallback when
    /// <see cref="LoggerFactory"/> is absent or returns <see langword="null"/>. It silently
    /// discards all events, which keeps device construction working in tests and
    /// bootstrap-light callers without the registry ever touching the global
    /// <c>Log.Logger</c> facade.
    /// </summary>
    private readonly Lazy<ILogger> silentLogger = new(
        () => new LoggerConfiguration().CreateLogger(),
        LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>
    /// Initializes a new instance of the <see cref="DeviceFactoryRegistry"/> class
    /// and discovers built-in device factories.
    /// </summary>
    /// <param name="deviceLoggerFactory">
    /// Optional factory used to obtain a <see cref="ILogger"/> when constructing a
    /// discovered device that takes one as a constructor parameter. When
    /// <see langword="null"/>, or when the factory returns <see langword="null"/>,
    /// device construction uses a sink-less Serilog logger.
    /// </param>
    public DeviceFactoryRegistry(Func<Type, Serilog.ILogger>? deviceLoggerFactory = null)
    {
        this.LoggerFactory = deviceLoggerFactory;
        this.DiscoverDevices();
    }

    /// <summary>
    /// Gets the factory used to obtain a <see cref="ILogger"/> when constructing
    /// a discovered device that takes one as a constructor parameter.
    /// </summary>
    /// <value>
    /// A delegate that returns an <see cref="ILogger"/> for the given device <see cref="Type"/>.
    /// The factory is supplied to the registry constructor, for example
    /// <c>deviceType =&gt; Log.Logger.ForContext(deviceType)</c>. When
    /// <see langword="null"/>, the registry falls back to a sink-less Serilog logger so
    /// device construction never throws solely because no logger has been configured —
    /// useful for unit tests and command-line tools that don't wire up Serilog.
    /// </value>
    public Func<Type, Serilog.ILogger>? LoggerFactory { get; }

    /// <summary>
    /// Gets a snapshot of the discovered motherboard device factories.
    /// </summary>
    /// <value>A dictionary mapping type IDs to device factory functions.</value>
    public IReadOnlyDictionary<string, Func<MachineBuilder, IMotherboardDevice>> MotherboardDeviceFactories
    {
        get
        {
            lock (this.syncLock)
            {
                return CopyReadOnlyDictionary(this.motherboardFactories);
            }
        }
    }

    /// <summary>
    /// Gets a snapshot of the discovered slot card factories.
    /// </summary>
    /// <value>
    /// A dictionary mapping type IDs to slot card factory delegates of shape
    /// <c>Func&lt;MachineBuilder, JsonElement?, ISlotCard&gt;</c>. The second argument is the
    /// optional per-card <see cref="JsonElement"/> taken from
    /// <see cref="Core.Configuration.SlotCardProfile.Config"/>. The pocketwatch and
    /// pocketserial factories deserialize that object and keep the defaults when the
    /// object cannot be read. Other auto-discovered factories ignore it.
    /// </value>
    public IReadOnlyDictionary<string, Func<MachineBuilder, JsonElement?, ISlotCard>> SlotCardFactories
    {
        get
        {
            lock (this.syncLock)
            {
                return CopyReadOnlyDictionary(this.slotCardFactories);
            }
        }
    }

    /// <summary>
    /// Gets a snapshot of the device types that were discovered (annotated with
    /// <see cref="DeviceTypeAttribute"/>) but excluded from auto-registration, together
    /// with a human-readable reason.
    /// </summary>
    /// <value>
    /// A dictionary keyed by the assembly-qualified-ish display name of the skipped device
    /// type (<see cref="Type.FullName"/>), mapping to the diagnostic reason — for example
    /// <c>"no public constructor whose parameters can be resolved"</c> or
    /// <c>"duplicate slot card type id 'foo'; another type is already registered"</c>.
    /// Callers that have an <see cref="ILogger"/> available (for example, the application
    /// bootstrap or an Autofac module) should iterate this collection after constructing
    /// the registry and emit a warning per entry so that misconfigured devices fail loudly
    /// rather than silently.
    /// </value>
    public IReadOnlyDictionary<string, string> SkippedDeviceTypes
    {
        get
        {
            lock (this.syncLock)
            {
                return CopyReadOnlyDictionary(this.skippedDeviceTypes);
            }
        }
    }

    /// <summary>
    /// Adds a motherboard device factory to this registry.
    /// </summary>
    /// <param name="deviceType">The device type identifier.</param>
    /// <param name="factory">The factory that creates the device.</param>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="deviceType"/> is null or whitespace, or when this
    /// registry already contains a motherboard factory with the same identifier,
    /// ignoring case.
    /// </exception>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="factory"/> is <see langword="null"/>.
    /// </exception>
    public void RegisterMotherboardDeviceFactory(
        string deviceType,
        Func<MachineBuilder, IMotherboardDevice> factory)
    {
        this.RegisterFactory(
            this.motherboardFactories,
            deviceType,
            factory,
            nameof(deviceType),
            $"A motherboard device factory for '{deviceType}' is already registered.");
    }

    /// <summary>
    /// Adds a slot-card factory to this registry.
    /// </summary>
    /// <param name="cardType">The slot-card type identifier.</param>
    /// <param name="factory">The factory that creates the card.</param>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="cardType"/> is null or whitespace, or when this
    /// registry already contains a slot-card factory with the same identifier,
    /// ignoring case.
    /// </exception>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="factory"/> is <see langword="null"/>.
    /// </exception>
    public void RegisterSlotCardFactory(
        string cardType,
        Func<MachineBuilder, JsonElement?, ISlotCard> factory)
    {
        this.RegisterFactory(
            this.slotCardFactories,
            cardType,
            factory,
            nameof(cardType),
            $"A slot card factory for '{cardType}' is already registered.");
    }

    /// <summary>
    /// Copies one consistent snapshot of this registry's factories onto
    /// <paramref name="builder"/> and returns the builder.
    /// </summary>
    /// <param name="builder">The machine builder to register factories with.</param>
    /// <returns>The builder for method chaining.</returns>
    internal MachineBuilder CopyTo(MachineBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        Dictionary<string, Func<MachineBuilder, IMotherboardDevice>> motherboardSnapshot;
        Dictionary<string, Func<MachineBuilder, JsonElement?, ISlotCard>> slotCardSnapshot;
        lock (this.syncLock)
        {
            motherboardSnapshot = CopyDictionary(this.motherboardFactories);
            slotCardSnapshot = CopyDictionary(this.slotCardFactories);
        }

        foreach (var (typeId, factory) in motherboardSnapshot)
        {
            builder.RegisterMotherboardDeviceFactory(typeId, factory);
        }

        foreach (var (typeId, factory) in slotCardSnapshot)
        {
            builder.RegisterSlotCardFactory(typeId, factory);
        }

        return builder;
    }

    /// <summary>
    /// Copies <paramref name="source"/> into a new dictionary that keeps the source comparer.
    /// </summary>
    /// <typeparam name="T">The dictionary value type.</typeparam>
    /// <param name="source">The dictionary to copy.</param>
    /// <returns>A mutable copy of <paramref name="source"/>.</returns>
    private static Dictionary<string, T> CopyDictionary<T>(Dictionary<string, T> source)
        => new(source, source.Comparer);

    /// <summary>
    /// Copies <paramref name="source"/> into a read-only dictionary that keeps the source comparer.
    /// </summary>
    /// <typeparam name="T">The dictionary value type.</typeparam>
    /// <param name="source">The dictionary to copy.</param>
    /// <returns>A read-only snapshot of <paramref name="source"/>.</returns>
    private static ReadOnlyDictionary<string, T> CopyReadOnlyDictionary<T>(Dictionary<string, T> source)
        => new(CopyDictionary(source));

    /// <summary>
    /// Finds a public constructor the registry can satisfy, selecting the resolvable public
    /// constructor with the most parameters. A parameterless constructor is always resolvable,
    /// so it is chosen only when no richer resolvable constructor exists.
    /// </summary>
    private static ConstructorInfo? FindResolvableConstructor(Type deviceType)
    {
        // Pick the public constructor with the most parameters that we can fully resolve, so
        // devices that also offer a logger-taking constructor receive the configured logger.
        ConstructorInfo? best = null;
        var bestParamCount = -1;
        foreach (var candidate in deviceType.GetConstructors(BindingFlags.Public | BindingFlags.Instance))
        {
            var parameters = candidate.GetParameters();
            if (!parameters.All(CanResolveParameter))
            {
                continue;
            }

            if (parameters.Length > bestParamCount)
            {
                best = candidate;
                bestParamCount = parameters.Length;
            }
        }

        return best;
    }

    private static bool CanResolveParameter(ParameterInfo parameter)
        => parameter.ParameterType == typeof(ILogger) || parameter.HasDefaultValue;

    private void RegisterFactory<TFactory>(
        Dictionary<string, TFactory> factories,
        string id,
        TFactory factory,
        string idParameterName,
        string duplicateMessage)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id, idParameterName);
        ArgumentNullException.ThrowIfNull(factory);

        lock (this.syncLock)
        {
            if (factories.ContainsKey(id))
            {
                throw new ArgumentException(duplicateMessage, idParameterName);
            }

            factories[id] = factory;
        }
    }

    /// <summary>
    /// Resolves the logger handed to a device constructed by a registry or extension factory.
    /// </summary>
    /// <param name="deviceType">The type of the device being constructed.</param>
    /// <returns>
    /// The logger returned by <see cref="LoggerFactory"/>, or a sink-less logger when no
    /// factory is configured (or it returns <see langword="null"/>).
    /// </returns>
    private ILogger ResolveLogger(Type deviceType)
    {
        ArgumentNullException.ThrowIfNull(deviceType);
        return this.LoggerFactory?.Invoke(deviceType) ?? this.silentLogger.Value;
    }

    /// <summary>
    /// Scans for device types and creates factory registrations.
    /// </summary>
    private void DiscoverDevices()
    {
        // Get the Devices assembly
        var devicesAssembly = typeof(DeviceFactoryRegistry).Assembly;

        // Scan for types with DeviceTypeAttribute
        foreach (var type in devicesAssembly.GetTypes())
        {
            var attribute = type.GetCustomAttribute<DeviceTypeAttribute>();
            if (attribute is null)
            {
                continue;
            }

            // Check if it's a motherboard device
            if (typeof(IMotherboardDevice).IsAssignableFrom(type))
            {
                this.RegisterDiscoveredMotherboardFactory(attribute.DeviceTypeId, type);
            }

            // Check if it's a slot card
            if (typeof(ISlotCard).IsAssignableFrom(type))
            {
                this.RegisterDiscoveredSlotCardFactory(attribute.DeviceTypeId, type);
            }
        }
    }

    private void RegisterDiscoveredMotherboardFactory(string typeId, Type deviceType)
    {
        var constructor = FindResolvableConstructor(deviceType);
        if (constructor is null)
        {
            this.RecordSkip(deviceType, "no public constructor whose parameters can all be resolved (expected a parameterless ctor or one whose non-default parameters are all of type Serilog.ILogger)");
            return;
        }

        if (this.motherboardFactories.ContainsKey(typeId))
        {
            this.RecordSkip(deviceType, $"duplicate motherboard device type id '{typeId}'; another type is already registered");
            return;
        }

        this.motherboardFactories[typeId] = _ => (IMotherboardDevice)this.InvokeConstructor(constructor, deviceType);
    }

    private void RegisterDiscoveredSlotCardFactory(string typeId, Type deviceType)
    {
        var constructor = FindResolvableConstructor(deviceType);
        if (constructor is null)
        {
            this.RecordSkip(deviceType, "no public constructor whose parameters can all be resolved (expected a parameterless ctor or one whose non-default parameters are all of type Serilog.ILogger)");
            return;
        }

        if (this.slotCardFactories.ContainsKey(typeId))
        {
            this.RecordSkip(deviceType, $"duplicate slot card type id '{typeId}'; another type is already registered");
            return;
        }

        if (deviceType == typeof(PocketWatchCard))
        {
            this.slotCardFactories[typeId] = (_, cardConfig) => PocketWatchCard.FromProfileConfig(
                cardConfig,
                this.ResolveLogger(typeof(PocketWatchCard)));
            return;
        }

        if (deviceType == typeof(PocketSerialCard))
        {
            this.slotCardFactories[typeId] = (builder, cardConfig) => PocketSerialCard.FromProfileConfig(
                cardConfig,
                this.ResolveLogger(typeof(PocketSerialCard)),
                factory: null,
                builder?.ProfileCpuClockHz ?? PocketSerialCard.DefaultCpuClockHz);
            return;
        }

        if (deviceType == typeof(SmartPortCard))
        {
            this.slotCardFactories[typeId] = (_, cardConfig) => SmartPortCard.FromProfileConfig(
                cardConfig,
                this.ResolveLogger(typeof(SmartPortCard)));
            return;
        }

        if (deviceType == typeof(ScsiCard))
        {
            this.slotCardFactories[typeId] = (_, cardConfig) => ScsiCard.FromProfileConfig(
                cardConfig,
                this.ResolveLogger(typeof(ScsiCard)));
            return;
        }

        if (deviceType == typeof(DrivePortCard))
        {
            this.slotCardFactories[typeId] = (_, cardConfig) => DrivePortCard.FromProfileConfig(
                cardConfig,
                this.ResolveLogger(typeof(DrivePortCard)));
            return;
        }

        this.slotCardFactories[typeId] = (_, _) => (ISlotCard)this.InvokeConstructor(constructor, deviceType);
    }

    private object InvokeConstructor(ConstructorInfo constructor, Type deviceType)
    {
        var parameters = constructor.GetParameters();
        if (parameters.Length == 0)
        {
            return constructor.Invoke(null);
        }

        var args = new object?[parameters.Length];
        for (var i = 0; i < parameters.Length; i++)
        {
            args[i] = this.ResolveParameter(parameters[i], deviceType);
        }

        return constructor.Invoke(args);
    }

    private object? ResolveParameter(ParameterInfo parameter, Type deviceType)
    {
        if (parameter.ParameterType == typeof(ILogger))
        {
            return this.ResolveLogger(deviceType);
        }

        return parameter.DefaultValue;
    }

    private void RecordSkip(Type deviceType, string reason)
    {
        // Prefer FullName (namespace + nested-type chain). Fall back to
        // AssemblyQualifiedName to avoid collisions for distinct types that happen to
        // share a simple name; only fall back to Name as a last resort.
        var key = deviceType.FullName
                  ?? deviceType.AssemblyQualifiedName
                  ?? deviceType.Name;
        this.skippedDeviceTypes[key] = reason;
    }
}