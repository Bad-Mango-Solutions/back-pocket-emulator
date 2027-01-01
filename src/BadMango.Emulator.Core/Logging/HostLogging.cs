// <copyright file="HostLogging.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Logging;

using Serilog;
using Serilog.Core;
using Serilog.Events;

/// <summary>
/// Builds the Serilog console and daily rolling-file pipeline used by host executables.
/// </summary>
public static class HostLogging
{
    /// <summary>
    /// Console output template shared by the host executables.
    /// </summary>
    public const string ConsoleOutputTemplate = "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}";

    /// <summary>
    /// File output template shared by the host executables.
    /// </summary>
    public const string FileOutputTemplate = "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Message:lj}{NewLine}{Exception}";

    /// <summary>
    /// Applies the shared console and file sinks to <paramref name="configuration"/>.
    /// </summary>
    /// <param name="configuration">The logger configuration to extend.</param>
    /// <param name="settings">The host logging settings.</param>
    /// <returns>The same configuration, so a host can add extra sinks.</returns>
    public static LoggerConfiguration Configure(LoggerConfiguration configuration, HostLoggingSettings settings)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentException.ThrowIfNullOrEmpty(settings.LogFilePath);

        configuration = configuration
            .MinimumLevel.Is(settings.MinimumLevel)
            .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
            .Enrich.FromLogContext()
            .WriteTo.Console(
                outputTemplate: ConsoleOutputTemplate,
                restrictedToMinimumLevel: settings.ConsoleMinimumLevel,
                standardErrorFromLevel: settings.ConsoleStandardErrorFromLevel)
            .WriteTo.File(
                settings.LogFilePath,
                rollingInterval: RollingInterval.Day,
                shared: settings.SharedFile,
                restrictedToMinimumLevel: settings.FileMinimumLevel,
                outputTemplate: FileOutputTemplate);

        return settings.OverrideSystemToWarning
            ? configuration.MinimumLevel.Override("System", LogEventLevel.Warning)
            : configuration;
    }

    /// <summary>
    /// Creates a logger from <paramref name="settings"/>.
    /// </summary>
    /// <param name="settings">The host logging settings.</param>
    /// <param name="additionalSink">An optional extra sink, used by tests.</param>
    /// <returns>The configured logger.</returns>
    public static ILogger CreateLogger(HostLoggingSettings settings, ILogEventSink? additionalSink = null)
    {
        LoggerConfiguration configuration = Configure(new LoggerConfiguration(), settings);
        if (additionalSink is not null)
        {
            configuration = configuration.WriteTo.Sink(additionalSink);
        }

        return configuration.CreateLogger();
    }

    /// <summary>
    /// Builds a rolling log path under <c>logs</c>.
    /// </summary>
    /// <param name="directory">The directory that contains the <c>logs</c> folder.</param>
    /// <param name="filePrefix">The file prefix, such as <c>emuhost-</c>.</param>
    /// <returns>The rolling file path.</returns>
    public static string LogFilePath(string directory, string filePrefix)
    {
        ArgumentException.ThrowIfNullOrEmpty(directory);
        ArgumentException.ThrowIfNullOrEmpty(filePrefix);
        return Path.Join(directory, "logs", filePrefix + ".log");
    }
}