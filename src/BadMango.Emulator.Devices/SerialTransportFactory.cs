// <copyright file="SerialTransportFactory.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Devices.Interfaces;

using Serilog;
using Serilog.Core;

/// <summary>
/// Built-in PocketSerial transport factory for <c>null</c>, <c>local-ready</c>, <c>loopback</c>,
/// <c>tcp-listener</c>, <c>tcp-client</c>, <c>hayes</c>, and <c>host-serial</c>.
/// </summary>
/// <remarks>
/// Immutable after construction. Production hosts pass additional kind creators for remaining
/// socket, PTY, or file transports. Each <see cref="Create"/> call returns a new transport instance.
/// </remarks>
public sealed class SerialTransportFactory : ISerialTransportFactory
{
    private readonly Dictionary<string, Func<PocketSerialConfig, ISerialTransport>> creators;

    /// <summary>
    /// Initializes a new instance of the <see cref="SerialTransportFactory"/> class with the built-in transports.
    /// </summary>
    public SerialTransportFactory()
        : this(logger: null, additionalCreators: null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SerialTransportFactory"/> class.
    /// </summary>
    /// <param name="logger">Logger passed to transports that emit lifecycle diagnostics.</param>
    public SerialTransportFactory(ILogger logger)
        : this(logger, additionalCreators: null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SerialTransportFactory"/> class.
    /// </summary>
    /// <param name="additionalCreators">
    /// Optional extra kind creators. Keys are transport kinds. The dictionary is copied.
    /// </param>
    public SerialTransportFactory(
        IReadOnlyDictionary<string, Func<PocketSerialConfig, ISerialTransport>>? additionalCreators)
        : this(logger: null, additionalCreators)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SerialTransportFactory"/> class.
    /// </summary>
    /// <param name="logger">Logger passed to transports that emit lifecycle diagnostics.</param>
    /// <param name="additionalCreators">
    /// Optional extra kind creators. Keys are transport kinds. The dictionary is copied.
    /// </param>
    public SerialTransportFactory(
        ILogger? logger,
        IReadOnlyDictionary<string, Func<PocketSerialConfig, ISerialTransport>>? additionalCreators)
    {
        ILogger transportLogger = logger ?? Logger.None;
        creators = new Dictionary<string, Func<PocketSerialConfig, ISerialTransport>>(StringComparer.OrdinalIgnoreCase)
        {
            ["null"] = static _ => new NullSerialTransport(),
            ["local-ready"] = static _ => new LocalReadySerialTransport(),
            ["loopback"] = static config => new LoopbackSerialTransport(config.Loopback?.CrossLines ?? true),
            ["tcp-listener"] = config => new TcpListenerSerialTransport(config, transportLogger),
            ["tcp-client"] = config => new TcpClientSerialTransport(config, transportLogger),
            ["hayes"] = config => new HayesSerialTransport(config, transportLogger),
            ["host-serial"] = config => new HostSerialSerialTransport(config, transportLogger),
        };

        if (additionalCreators is null)
        {
            return;
        }

        foreach (KeyValuePair<string, Func<PocketSerialConfig, ISerialTransport>> pair in additionalCreators)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(pair.Key);
            ArgumentNullException.ThrowIfNull(pair.Value);
            creators[pair.Key] = pair.Value;
        }
    }

    /// <summary>
    /// Gets a shared built-in factory. The instance is immutable.
    /// </summary>
    public static SerialTransportFactory BuiltIn { get; } = new();

    /// <inheritdoc />
    public bool CanCreate(string kind)
        => !string.IsNullOrWhiteSpace(kind) && creators.ContainsKey(kind);

    /// <inheritdoc />
    public ISerialTransport Create(PocketSerialConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        string kind = config.Transport?.Kind ?? "local-ready";
        if (!creators.TryGetValue(kind, out Func<PocketSerialConfig, ISerialTransport>? creator))
        {
            throw new ArgumentException($"PocketSerial transport kind '{kind}' is not registered.", nameof(config));
        }

        return creator(config);
    }
}