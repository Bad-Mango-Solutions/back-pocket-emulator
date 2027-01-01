// <copyright file="D64HostBootHostedService.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host;

using Microsoft.Extensions.Hosting;

using Serilog;

/// <summary>
/// Boots the D64 hypervisor firmware when the process starts.
/// </summary>
public sealed class D64HostBootHostedService : IHostedService
{
    private readonly D64Host host;
    private readonly ILogger logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="D64HostBootHostedService"/> class.
    /// </summary>
    /// <param name="host">The D64 host singleton.</param>
    /// <param name="logger">The host logger.</param>
    public D64HostBootHostedService(D64Host host, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(logger);
        this.host = host;
        this.logger = logger.ForContext<D64HostBootHostedService>();
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        host.Boot();
        host.WaitForBoot(TimeSpan.FromSeconds(2));
        if (host.IsReady)
        {
            logger.Information("hypervisor ready");
        }
        else
        {
            logger.Error("D64 firmware boot failed: {Failure}.", host.Failure);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        return Task.CompletedTask;
    }
}