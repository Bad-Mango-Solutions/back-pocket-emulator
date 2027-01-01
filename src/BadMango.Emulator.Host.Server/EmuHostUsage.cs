// <copyright file="EmuHostUsage.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Server;

/// <summary>
/// Usage text for emuhost.
/// </summary>
internal static class EmuHostUsage
{
    /// <summary>
    /// Help text printed by <c>--help</c> and usage errors.
    /// </summary>
    public const string Text = """
        emuhost - Headless emulator host

        Usage:
          emuhost [options]

        Options:
          --daemon                  Run as a daemon
          --log-level <level>       Console log level: Verbose, Debug, Information, Warning, Error
          --dump-assemblies         Log loaded assembly names after startup
          --version                 Print the informational version and exit
          -h, --help                Show this help and exit
        """;
}