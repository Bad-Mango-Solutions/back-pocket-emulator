// <copyright file="HostLoggingSettings.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Logging;

using Serilog.Events;

/// <summary>
/// Console and rolling-file settings shared by host executables.
/// </summary>
public sealed class HostLoggingSettings
{
    /// <summary>
    /// Gets the rolling log file path, including the Serilog date placeholder.
    /// </summary>
    public required string LogFilePath { get; init; }

    /// <summary>
    /// Gets the logger minimum level.
    /// </summary>
    public LogEventLevel MinimumLevel { get; init; } = LogEventLevel.Information;

    /// <summary>
    /// Gets the console sink minimum level.
    /// </summary>
    public LogEventLevel ConsoleMinimumLevel { get; init; } = LogEventLevel.Information;

    /// <summary>
    /// Gets the file sink minimum level.
    /// </summary>
    public LogEventLevel FileMinimumLevel { get; init; } = LogEventLevel.Verbose;

    /// <summary>
    /// Gets the level at which console output switches to standard error, or <see langword="null"/> to keep stdout.
    /// </summary>
    public LogEventLevel? ConsoleStandardErrorFromLevel { get; init; }

    /// <summary>
    /// Gets a value indicating whether <c>System</c> logging is overridden to Warning.
    /// </summary>
    public bool OverrideSystemToWarning { get; init; }

    /// <summary>
    /// Gets a value indicating whether the rolling file is opened with shared access.
    /// </summary>
    public bool SharedFile { get; init; }
}