// <copyright file="GateGit.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Benchmarks.Gate;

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
        return GateProcess.Run("git", arguments, workingDirectory).Trim();
    }
}