// <copyright file="EmuHostApplication.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Server;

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
        catch (Exception ex)
        {
            // Process boundary: no unhandled exception may escape Main. Cancellation still exits 0.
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
        Serilog.ILogger? logger = null;
        try
        {
            LogEventLevel fileMinimumLevel = LogEventLevel.Information;
            logger = HostLogging.CreateLogger(
                new HostLoggingSettings
                {
                    LogFilePath = HostLogging.LogFilePath(AppContext.BaseDirectory, "emuhost-"),
                    MinimumLevel = options.LogLevel < fileMinimumLevel ? options.LogLevel : fileMinimumLevel,
                    ConsoleMinimumLevel = options.LogLevel,
                    FileMinimumLevel = fileMinimumLevel,
                    SharedFile = true,
                },
                additionalSink);

            var settings = new HostApplicationBuilderSettings
            {
                Args = args,
                ContentRootPath = AppContext.BaseDirectory,
            };

            HostApplicationBuilder builder = Host.CreateApplicationBuilder(settings);
            builder.Logging.ClearProviders();
            builder.Services.AddSerilog(logger, dispose: false);
            builder.Services.AddSingleton(options);
            builder.Services.AddSingleton(logger);
            builder.Services.AddHostedService<EmuHostLifetimeService>();
            EmuHostServices.Register(builder.Services);

            using IHost host = builder.Build();
            IHostApplicationLifetime lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
            await using CancellationTokenRegistration registration = cancellationToken.Register(lifetime.StopApplication);

            await host.StartAsync().ConfigureAwait(false);
            if (options.DumpAssemblies)
            {
                foreach (string assemblyName in LoadedAssemblyNames.Read())
                {
                    logger.Information("Loaded assembly {AssemblyName}", assemblyName);
                }
            }

            await host.WaitForShutdownAsync(CancellationToken.None).ConfigureAwait(false);
            return 0;
        }
        catch (Exception ex) when (ex is OperationCanceledException && cancellationToken.IsCancellationRequested)
        {
            return 0;
        }
        catch (Exception ex)
        {
            // Startup and runtime failures must be reported. If the logger was never created,
            // rethrow so RunAsync writes the exception to stderr and returns 1.
            if (logger is null)
            {
                throw;
            }

            logger.Fatal(ex, "emuhost failed to start");
            return 1;
        }
        finally
        {
            // The logger is created inside the try, and it must be flushed only after the
            // host and its services are disposed.
            if (logger is IAsyncDisposable asyncDisposable)
            {
                await asyncDisposable.DisposeAsync().ConfigureAwait(false);
            }
            else if (logger is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
    }
}