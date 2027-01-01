// <copyright file="HostProcessRunner.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Unit.Components;

/// <summary>
/// Runs a host assembly to completion and captures its output.
/// </summary>
public static class HostProcessRunner
{
    /// <summary>
    /// Starts <paramref name="dllPath"/>, waits for exit, and returns the captured result.
    /// </summary>
    /// <param name="dllPath">The assembly to execute.</param>
    /// <param name="arguments">Additional process arguments.</param>
    /// <param name="timeoutMilliseconds">The maximum wait, in milliseconds.</param>
    /// <param name="redirectStandardInput">When <see langword="true"/>, redirects and closes standard input.</param>
    /// <returns>The captured process result. <see cref="HostProcessRun.ExitCode"/> is <c>-1</c> when the process did not exit.</returns>
    public static HostProcessRun Run(
        string dllPath,
        IEnumerable<string>? arguments,
        int timeoutMilliseconds,
        bool redirectStandardInput = false)
    {
        using HostProcess process = HostProcess.Start(dllPath, arguments, redirectStandardInput);
        try
        {
            if (redirectStandardInput)
            {
                process.StandardInput.Close();
            }

            bool exited = process.WaitForExit(timeoutMilliseconds);
            int exitCode = process.HasExited ? process.ExitCode : -1;
            return new HostProcessRun(exited && process.HasExited, exitCode, process.Stdout, process.Stderr);
        }
        finally
        {
            process.KillTree();
        }
    }
}