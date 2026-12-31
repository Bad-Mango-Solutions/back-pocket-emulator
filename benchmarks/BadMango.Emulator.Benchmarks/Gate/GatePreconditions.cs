// <copyright file="GatePreconditions.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Benchmarks.Gate;

/// <summary>
/// Recording checks that must pass before any benchmark runs.
/// </summary>
internal static class GatePreconditions
{
    private static readonly string[] ForbiddenEnvironmentVariables =
    [
        "DOTNET_TieredCompilation",
        "DOTNET_TieredPGO",
        "DOTNET_ReadyToRun",
        "DOTNET_gcServer",
        "DOTNET_GCServer",
        "COMPlus_TieredCompilation",
        "COMPlus_TieredPGO",
        "COMPlus_ReadyToRun",
        "COMPlus_gcServer",
        "COMPlus_GCServer",
    ];

    /// <summary>
    /// Throws when recording is not allowed.
    /// </summary>
    /// <param name="outputPath">The requested output file.</param>
    /// <exception cref="InvalidOperationException">Thrown when a precondition fails.</exception>
    public static void EnsureCanRecord(string outputPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(outputPath);

        string configuration = GateEnvironmentCapture.ReadBuildConfiguration();
        if (!string.Equals(configuration, "Release", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("gate record requires a Release build.");
        }

        RequireLogicalProcessors(Environment.ProcessorCount);

        string cwd = Path.GetFullPath(Environment.CurrentDirectory);
        if (!File.Exists(Path.Join(cwd, GateConstants.SolutionFileName)))
        {
            throw new InvalidOperationException("gate record must run from the repository root.");
        }

        string topLevel = Path.GetFullPath(GateGit.Run(cwd, "rev-parse --show-toplevel"));
        if (!string.Equals(cwd, topLevel, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("gate record must run from the repository root.");
        }

        string status = GateGit.Run(cwd, "status --porcelain");
        if (status.Length > 0)
        {
            throw new InvalidOperationException("gate record requires a clean checkout.");
        }

        if (File.Exists(outputPath))
        {
            throw new InvalidOperationException($"Output file already exists: {outputPath}");
        }

        foreach (string name in ForbiddenEnvironmentVariables)
        {
            if (Environment.GetEnvironmentVariable(name) is not null)
            {
                throw new InvalidOperationException($"Environment variable {name} must not be set.");
            }
        }
    }

    /// <summary>
    /// Throws when <paramref name="processorCount"/> is too small to pin the gate job to CPU 2.
    /// </summary>
    /// <param name="processorCount">The logical processor count to check.</param>
    /// <exception cref="InvalidOperationException">Thrown when fewer than 3 logical CPUs are available.</exception>
    public static void RequireLogicalProcessors(int processorCount)
    {
        if (processorCount < GateConstants.MinimumLogicalProcessors)
        {
            throw new InvalidOperationException(
                $"gate record requires at least {GateConstants.MinimumLogicalProcessors} logical CPUs so the job can be pinned to CPU {GateConstants.AffinityCpuIndex}.");
        }
    }
}