// <copyright file="D64HostBootHostedService.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host;

using BadMango.Emulator.Systems;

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
    /// <param name="d64Host">The D64 host singleton.</param>
    /// <param name="serviceLogger">The host logger.</param>
    public D64HostBootHostedService(D64Host d64Host, ILogger serviceLogger)
    {
        ArgumentNullException.ThrowIfNull(d64Host);
        ArgumentNullException.ThrowIfNull(serviceLogger);
        host = d64Host;
        logger = serviceLogger.ForContext<D64HostBootHostedService>();
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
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
        }
        catch (Exception ex)
        {
            // A crash is P0: startup logs the failure and keeps the process alive.
            logger.Error(ex, "D64 firmware boot failed: {Failure}.", host.Failure);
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