// <copyright file="EmuHostLifetimeService.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Server;

using BadMango.Emulator.Core.Diagnostics;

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
    public EmuHostLifetimeService(Serilog.ILogger logger, EmuHostOptions options)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(options);
        this.Logger = logger.ForContext<EmuHostLifetimeService>();
        this.Options = options;
    }

    /// <summary>
    /// Gets the host logger.
    /// </summary>
    private Serilog.ILogger Logger { get; }

    /// <summary>
    /// Gets the parsed startup options.
    /// </summary>
    private EmuHostOptions Options { get; }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        string version = AssemblyInformationalVersion.Read(typeof(EmuHostLifetimeService).Assembly);
        this.Logger.Information(
            "emuhost started {Version} {ProcessId} {Mode}",
            version,
            Environment.ProcessId,
            this.Options.Mode);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        this.Logger.Information("emuhost stopping");
        return Task.CompletedTask;
    }
}