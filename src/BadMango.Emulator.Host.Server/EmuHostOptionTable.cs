// <copyright file="EmuHostOptionTable.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Server;

using BadMango.Emulator.Core.CommandLine;

/// <summary>
/// The single table of emuhost startup options.
/// </summary>
internal static class EmuHostOptionTable
{
    /// <summary>
    /// Comparison used for every startup option name.
    /// </summary>
    public const StringComparison Comparison = CommandLineOptionTable.Comparison;

    /// <summary>
    /// Shared matcher for emuhost flags and value options.
    /// </summary>
    public static CommandLineOptionTable Table { get; } = new(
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
}