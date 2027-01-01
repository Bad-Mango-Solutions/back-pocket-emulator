// <copyright file="EmuHostRunSession.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Server;

using System.Diagnostics;

using BadMango.Emulator.Core.Diagnostics;

using Microsoft.Extensions.Hosting;

using Serilog;

/// <summary>
/// Owns one emuhost run: dispose the cancellation registration and host, then log the stopped line.
/// </summary>
internal sealed class EmuHostRunSession : IDisposable
{
    private readonly ILogger logger;
    private readonly Stopwatch uptime;
    private IHost? host;
    private CancellationTokenRegistration registration;
    private bool disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="EmuHostRunSession"/> class.
    /// </summary>
    /// <param name="logger">The host logger.</param>
    /// <param name="uptime">The monotonic uptime clock started at logger creation.</param>
    public EmuHostRunSession(ILogger logger, Stopwatch uptime)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(uptime);
        this.logger = logger;
        this.uptime = uptime;
    }

    /// <summary>
    /// Gets or sets the process exit code written on the stopped line.
    /// </summary>
    public int ExitCode { get; set; }

    /// <summary>
    /// Takes ownership of the built host and its cancellation registration.
    /// </summary>
    /// <param name="ownedHost">The host to dispose at the end of the run.</param>
    /// <param name="ownedRegistration">The cancellation registration to dispose before the host.</param>
    public void Attach(IHost ownedHost, CancellationTokenRegistration ownedRegistration)
    {
        ArgumentNullException.ThrowIfNull(ownedHost);
        this.host = ownedHost;
        this.registration = ownedRegistration;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (this.disposed)
        {
            return;
        }

        this.disposed = true;
        this.registration.Dispose();
        if (this.host is not null)
        {
            try
            {
                this.host.Dispose();
            }
            catch (Exception ex) when (HostProcessExceptions.IsHostFailure(ex))
            {
                this.logger.Error(ex, "emuhost failed to stop");
                this.ExitCode = 1;
            }
        }

        EmuHostLog.Stopped(this.logger, this.ExitCode, this.uptime.ElapsedMilliseconds);
    }
}