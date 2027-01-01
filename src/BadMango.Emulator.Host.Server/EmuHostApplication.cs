// <copyright file="EmuHostApplication.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Server;

using System.Diagnostics;

using BadMango.Emulator.Core.Diagnostics;
using BadMango.Emulator.Core.Logging;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using Serilog;
using Serilog.Core;
using Serilog.Events;

/// <summary>
/// Starts, runs, and shuts down the emuhost process.
/// </summary>
public static class EmuHostApplication
{
    /// <summary>
    /// Runs emuhost until the host stopping token or <paramref name="cancellationToken"/> fires.
    /// </summary>
    /// <param name="args">The process arguments.</param>
    /// <param name="cancellationToken">A token that requests a clean shutdown, used by in-process tests.</param>
    /// <param name="additionalSink">An optional extra log sink, used by tests.</param>
    /// <param name="output">Standard output. Defaults to <see cref="Console.Out"/>.</param>
    /// <param name="error">Standard error. Defaults to <see cref="Console.Error"/>.</param>
    /// <returns>The process exit code.</returns>
    public static async Task<int> RunAsync(
        string[] args,
        CancellationToken cancellationToken = default,
        ILogEventSink? additionalSink = null,
        TextWriter? output = null,
        TextWriter? error = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        TextWriter stdout = output ?? Console.Out;
        TextWriter stderr = error ?? Console.Error;

        try
        {
            if (!EmuHostOptions.TryParse(args, out EmuHostOptions? parsed, out string? usageError))
            {
                await stderr.WriteLineAsync(usageError).ConfigureAwait(false);
                await stderr.WriteLineAsync(EmuHostUsage.Text).ConfigureAwait(false);
                return 2;
            }

            EmuHostOptions options = parsed!;
            if (options.ShowHelp)
            {
                await stdout.WriteLineAsync(EmuHostUsage.Text).ConfigureAwait(false);
                return 0;
            }

            if (options.ShowVersion)
            {
                string version = AssemblyInformationalVersion.Read(typeof(EmuHostApplication).Assembly);
                await stdout.WriteLineAsync(version).ConfigureAwait(false);
                return 0;
            }

            return await RunHostAsync(args, options, cancellationToken, additionalSink).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return 0;
        }
        catch (Exception ex) when (HostProcessExceptions.IsHostFailure(ex) || ex is HostAbortedException)
        {
            await stderr.WriteLineAsync($"Fatal error: {ex.Message}").ConfigureAwait(false);
            return 1;
        }
    }

    private static async Task<int> RunHostAsync(
        string[] args,
        EmuHostOptions options,
        CancellationToken cancellationToken,
        ILogEventSink? additionalSink)
    {
        LogEventLevel fileMinimumLevel = LogEventLevel.Information;
        var settings = new HostLoggingSettings
        {
            LogFilePath = HostLogging.LogFilePath(AppContext.BaseDirectory, "emuhost-"),
            MinimumLevel = options.LogLevel < fileMinimumLevel ? options.LogLevel : fileMinimumLevel,
            ConsoleMinimumLevel = options.LogLevel,
            FileMinimumLevel = fileMinimumLevel,
            SharedFile = true,
        };
        var uptime = Stopwatch.StartNew();
        using Logger logger = HostLogging.CreateLogger(settings, additionalSink);
        int exitCode = 0;
        IHost? host = null;
        CancellationTokenRegistration registration = default;

        try
        {
            var builderSettings = new HostApplicationBuilderSettings
            {
                Args = args,
                ContentRootPath = AppContext.BaseDirectory,
            };

            HostApplicationBuilder builder = Host.CreateApplicationBuilder(builderSettings);
            builder.Logging.ClearProviders();
            builder.Services.AddSerilog(logger, dispose: false);
            builder.Services.AddSingleton(options);
            builder.Services.AddSingleton(settings);
            builder.Services.AddSingleton<Serilog.ILogger>(logger);
            builder.Services.AddHostedService<EmuHostLifetimeService>();
            EmuHostServices.Register(builder.Services);

            host = builder.Build();
            IHostApplicationLifetime lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
            registration = cancellationToken.Register(lifetime.StopApplication);

            await host.StartAsync().ConfigureAwait(false);
            if (options.DumpAssemblies)
            {
                foreach (string assemblyName in LoadedAssemblyNames.Read())
                {
                    logger.Information("Loaded assembly {AssemblyName}", assemblyName);
                }
            }

            await host.WaitForShutdownAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            exitCode = 0;
        }
        catch (Exception ex) when (HostProcessExceptions.IsHostFailure(ex) || ex is HostAbortedException)
        {
            logger.Fatal(ex, "emuhost failed to start");
            exitCode = 1;
        }
        finally
        {
            await registration.DisposeAsync().ConfigureAwait(false);
            if (host is not null)
            {
                try
                {
                    host.Dispose();
                }
                catch (Exception ex) when (HostProcessExceptions.IsHostFailure(ex))
                {
                    logger.Error(ex, "emuhost failed to stop");
                    exitCode = 1;
                }
            }

            EmuHostLog.Stopped(logger, exitCode, uptime.ElapsedMilliseconds);
        }

        return exitCode;
    }
}