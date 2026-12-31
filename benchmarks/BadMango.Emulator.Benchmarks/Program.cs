// <copyright file="Program.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Benchmarks;

using BadMango.Emulator.Benchmarks.Gate;

using BenchmarkDotNet.Reports;
using BenchmarkDotNet.Running;

/// <summary>
/// Entry point for the emulator benchmarks.
/// </summary>
public static class Program
{
    /// <summary>
    /// Runs the Milestone 1 gate when the first argument is <c>gate</c>; otherwise
    /// runs the benchmarks selected by the command line.
    /// </summary>
    /// <param name="args">
    /// <c>gate</c> subcommand arguments, or BenchmarkDotNet arguments including <c>--filter</c>.
    /// </param>
    /// <returns>
    /// The gate exit code, zero when every selected benchmark completed, otherwise one.
    /// </returns>
    public static int Main(string[] args)
    {
        if (args.Length > 0 && string.Equals(args[0], "gate", StringComparison.Ordinal))
        {
            return Gate.GateCli.Run(args);
        }

        foreach (Summary summary in BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args))
        {
            if (summary.HasCriticalValidationErrors)
            {
                return 1;
            }
        }

        return 0;
    }
}