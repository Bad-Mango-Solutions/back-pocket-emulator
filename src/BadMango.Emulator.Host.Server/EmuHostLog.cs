// <copyright file="EmuHostLog.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Server;

using System.Globalization;

using BadMango.Emulator.Core.Diagnostics;
using BadMango.Emulator.Core.Logging;

using Serilog;

/// <summary>
/// Formats emuhost lifetime log lines. Startup stays in one method so later fields can be appended.
/// </summary>
internal static class EmuHostLog
{
    /// <summary>
    /// Logs the emuhost startup line.
    /// </summary>
    /// <param name="logger">The host logger.</param>
    /// <param name="options">The parsed startup options.</param>
    /// <param name="settings">The host logging settings.</param>
    public static void Started(ILogger logger, EmuHostOptions options, HostLoggingSettings settings)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(settings);
        string version = AssemblyInformationalVersion.Read(typeof(EmuHostApplication).Assembly);
        string logPath = HostLogging.DailyLogFilePath(settings.LogFilePath);
        HostStructuredLog.Information(
            logger,
            "emuhost started",
            ("version", version),
            ("pid", HostStructuredLog.FormatInt(Environment.ProcessId)),
            ("daemon", options.Daemon ? "true" : "false"),
            ("log", logPath));
    }

    /// <summary>
    /// Builds the emuhost startup line. Later stories append fields to this method.
    /// </summary>
    /// <param name="version">The assembly informational version.</param>
    /// <param name="processId">The process id.</param>
    /// <param name="daemon">Whether the process was started as a daemon.</param>
    /// <param name="logPath">The absolute path of that day's rolling log file.</param>
    /// <returns>The startup log line.</returns>
    public static string StartedLine(string version, int processId, bool daemon, string logPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(version);
        ArgumentException.ThrowIfNullOrEmpty(logPath);
        string daemonText = daemon ? "true" : "false";
        return string.Create(
            CultureInfo.InvariantCulture,
            $"emuhost started version={version} pid={processId} daemon={daemonText} log={logPath}");
    }

    /// <summary>
    /// Logs the emuhost stopped line.
    /// </summary>
    /// <param name="logger">The host logger.</param>
    /// <param name="exitCode">The process exit code.</param>
    /// <param name="uptimeMs">The monotonic uptime in milliseconds.</param>
    public static void Stopped(ILogger logger, int exitCode, long uptimeMs)
    {
        ArgumentNullException.ThrowIfNull(logger);
        HostStructuredLog.Information(
            logger,
            "emuhost stopped",
            ("exitCode", HostStructuredLog.FormatInt(exitCode)),
            ("uptimeMs", HostStructuredLog.FormatInt(uptimeMs)));
    }

    /// <summary>
    /// Builds the emuhost stopped line.
    /// </summary>
    /// <param name="exitCode">The process exit code.</param>
    /// <param name="uptimeMs">The monotonic uptime in milliseconds.</param>
    /// <returns>The stopped log line.</returns>
    public static string StoppedLine(int exitCode, long uptimeMs) =>
        string.Create(CultureInfo.InvariantCulture, $"emuhost stopped exitCode={exitCode} uptimeMs={uptimeMs}");
}