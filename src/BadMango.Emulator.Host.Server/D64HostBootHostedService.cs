// <copyright file="D64HostBootHostedService.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Server;

using BadMango.Emulator.Core.Diagnostics;
using BadMango.Emulator.Systems;

using Microsoft.Extensions.Hosting;

using Serilog;

/// <summary>
/// Boots the D64 hypervisor firmware when emuhost starts.
/// </summary>
public sealed class D64HostBootHostedService : IHostedService
{
    /// <summary>
    /// Initializes a new instance of the <see cref="D64HostBootHostedService"/> class.
    /// </summary>
    /// <param name="d64Host">The D64 host singleton.</param>
    /// <param name="serviceLogger">The host logger.</param>
    public D64HostBootHostedService(D64Host d64Host, ILogger serviceLogger)
    {
        ArgumentNullException.ThrowIfNull(d64Host);
        ArgumentNullException.ThrowIfNull(serviceLogger);
        Host = d64Host;
        Logger = serviceLogger.ForContext<D64HostBootHostedService>();
    }

    /// <summary>
    /// Gets the D64 host singleton.
    /// </summary>
    private D64Host Host { get; }

    /// <summary>
    /// Gets the host logger.
    /// </summary>
    private ILogger Logger { get; }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        try
        {
            Host.Boot();
            Host.WaitForBoot(TimeSpan.FromSeconds(2));
            if (Host.IsReady)
            {
                Logger.Information("hypervisor ready");
            }
        }
        catch (Exception ex) when (HostProcessExceptions.IsHostFailure(ex))
        {
            // A crash is P0: startup logs the failure and keeps emuhost alive.
            Logger.Error(ex, "D64 firmware boot failed: {Failure}.", Host.Failure);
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