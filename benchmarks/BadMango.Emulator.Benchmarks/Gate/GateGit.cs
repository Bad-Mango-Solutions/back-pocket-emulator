// <copyright file="GateGit.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Benchmarks.Gate;

using System.Diagnostics;

/// <summary>
/// Git queries used by recording preconditions and the baseline commit field.
/// </summary>
internal static class GateGit
{
    /// <summary>
    /// Runs <c>git</c> in <paramref name="workingDirectory"/> and returns trimmed standard output.
    /// </summary>
    /// <param name="workingDirectory">The directory that contains the checkout.</param>
    /// <param name="arguments">The git arguments.</param>
    /// <returns>The trimmed standard output.</returns>
    /// <exception cref="InvalidOperationException">Thrown when git fails.</exception>
    public static string Run(string workingDirectory, string arguments)
    {
        var start = new ProcessStartInfo
        {
            FileName = "git",
            Arguments = arguments,
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        using Process process = Process.Start(start)
            ?? throw new InvalidOperationException("git could not be started.");
        string output = process.StandardOutput.ReadToEnd();
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"git {arguments} failed: {error.Trim()}");
        }

        return output.Trim();
    }
}