// <copyright file="EmuHostOptions.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Server;

using BadMango.Emulator.Core.CommandLine;

using Serilog.Events;

/// <summary>
/// Parsed startup options for emuhost.
/// </summary>
public sealed class EmuHostOptions
{
    private static readonly CommandLineOptionTable OptionTable = new(
        [
            "--daemon",
            "--dump-assemblies",
            "--help",
            "-h",
            "--version",
        ],
        [
            "--log-level",
        ]);

    private static readonly (string Name, LogEventLevel Level)[] SupportedLogLevels =
    [
        ("Verbose", LogEventLevel.Verbose),
        ("Debug", LogEventLevel.Debug),
        ("Information", LogEventLevel.Information),
        ("Warning", LogEventLevel.Warning),
        ("Error", LogEventLevel.Error),
    ];

    /// <summary>
    /// Gets a value indicating whether usage should be printed.
    /// </summary>
    public bool ShowHelp { get; init; }

    /// <summary>
    /// Gets a value indicating whether the informational version should be printed.
    /// </summary>
    public bool ShowVersion { get; init; }

    /// <summary>
    /// Gets a value indicating whether the process was started as a daemon.
    /// </summary>
    public bool Daemon { get; init; }

    /// <summary>
    /// Gets a value indicating whether loaded assembly names are logged after startup.
    /// </summary>
    public bool DumpAssemblies { get; init; }

    /// <summary>
    /// Gets the console log level.
    /// </summary>
    public LogEventLevel LogLevel { get; init; } = LogEventLevel.Information;

    /// <summary>
    /// Gets the lifetime mode reported at startup.
    /// </summary>
    public string Mode => this.Daemon ? "daemon" : "attached";

    /// <summary>
    /// Parses process arguments.
    /// </summary>
    /// <param name="args">The process arguments.</param>
    /// <param name="options">The parsed options when the method returns <see langword="true"/>.</param>
    /// <param name="error">The usage error when the method returns <see langword="false"/>.</param>
    /// <returns><see langword="true"/> when <paramref name="args"/> is valid usage.</returns>
    public static bool TryParse(string[] args, out EmuHostOptions? options, out string? error)
    {
        ArgumentNullException.ThrowIfNull(args);
        options = null;
        error = null;

        bool showHelp = false;
        bool showVersion = false;
        bool daemon = false;
        bool dumpAssemblies = false;
        LogEventLevel logLevel = LogEventLevel.Information;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (OptionTable.TryMatchValueOption(arg, out string name, out string? inline))
            {
                if (!CommandLineOptionTable.TryTakeValue(
                    args,
                    ref i,
                    name,
                    inline,
                    numeric: false,
                    out string? value,
                    out error))
                {
                    return false;
                }

                if (!TryParseLogLevel(value, out logLevel))
                {
                    error = $"error: invalid --log-level value '{value}'. Expected Verbose, Debug, Information, Warning, or Error.";
                    return false;
                }

                continue;
            }

            if (OptionTable.IsFlag(arg))
            {
                if (CommandLineOptionTable.IsName(arg, "--help") || CommandLineOptionTable.IsName(arg, "-h"))
                {
                    showHelp = true;
                }
                else if (CommandLineOptionTable.IsName(arg, "--version"))
                {
                    showVersion = true;
                }
                else if (CommandLineOptionTable.IsName(arg, "--daemon"))
                {
                    daemon = true;
                }
                else if (CommandLineOptionTable.IsName(arg, "--dump-assemblies"))
                {
                    dumpAssemblies = true;
                }

                continue;
            }

            if (arg.StartsWith('-'))
            {
                error = $"error: unknown option '{arg}'.";
                return false;
            }

            error = $"error: unexpected argument '{arg}'.";
            return false;
        }

        options = new EmuHostOptions
        {
            ShowHelp = showHelp,
            ShowVersion = showVersion,
            Daemon = daemon,
            DumpAssemblies = dumpAssemblies,
            LogLevel = logLevel,
        };
        return true;
    }

    private static bool TryParseLogLevel(string? value, out LogEventLevel logLevel)
    {
        logLevel = LogEventLevel.Information;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        foreach ((string name, LogEventLevel level) in SupportedLogLevels)
        {
            if (CommandLineOptionTable.IsName(value, name))
            {
                logLevel = level;
                return true;
            }
        }

        return false;
    }
}