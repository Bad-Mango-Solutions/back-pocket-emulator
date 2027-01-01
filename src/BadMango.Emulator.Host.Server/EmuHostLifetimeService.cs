// <copyright file="EmuHostLifetimeService.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Server;

using BadMango.Emulator.Core.Logging;

using Microsoft.Extensions.Hosting;

using Serilog;

/// <summary>
/// Logs emuhost startup and shutdown.
/// </summary>
internal sealed class EmuHostLifetimeService : IHostedService
{
    /// <summary>
    /// Initializes a new instance of the <see cref="EmuHostLifetimeService"/> class.
    /// </summary>
    /// <param name="logger">The host logger.</param>
    /// <param name="options">The parsed startup options.</param>
    /// <param name="settings">The host logging settings.</param>
    public EmuHostLifetimeService(Serilog.ILogger logger, EmuHostOptions options, HostLoggingSettings settings)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(settings);
        this.Logger = logger.ForContext<EmuHostLifetimeService>();
        this.Options = options;
        this.Settings = settings;
    }

    /// <summary>
    /// Gets the host logger.
    /// </summary>
    private Serilog.ILogger Logger { get; }

    /// <summary>
    /// Gets the parsed startup options.
    /// </summary>
    private EmuHostOptions Options { get; }

    /// <summary>
    /// Gets the host logging settings.
    /// </summary>
    private HostLoggingSettings Settings { get; }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        EmuHostLog.Started(this.Logger, this.Options, this.Settings);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        this.Logger.Information("emuhost stopping");
        return Task.CompletedTask;
    }
}