// <copyright file="GateProcess.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Benchmarks.Gate;

using System.Diagnostics;

/// <summary>
/// Runs one external process and returns its standard output.
/// </summary>
internal static class GateProcess
{
    /// <summary>
    /// Starts <paramref name="fileName"/> and returns standard output.
    /// </summary>
    /// <param name="fileName">The executable to start.</param>
    /// <param name="arguments">The argument string.</param>
    /// <param name="workingDirectory">The working directory for the process.</param>
    /// <returns>The process standard output.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the process cannot start or exits nonzero.</exception>
    public static string Run(string fileName, string arguments, string workingDirectory)
    {
        ArgumentException.ThrowIfNullOrEmpty(fileName);
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentException.ThrowIfNullOrEmpty(workingDirectory);

        var start = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        using Process process = Process.Start(start)
            ?? throw new InvalidOperationException($"{fileName} could not be started.");
        string output = process.StandardOutput.ReadToEnd();
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"{fileName} {arguments} failed: {error.Trim()}");
        }

        return output;
    }
}