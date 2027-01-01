// <copyright file="HostProcess.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Unit.Components;

using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;

/// <summary>
/// Starts <c>dotnet &lt;dll&gt;</c>, captures stdout and stderr, and kills the process tree on disposal.
/// </summary>
public sealed class HostProcess : IDisposable
{
    private readonly Process process;
    private readonly ConcurrentQueue<string> stdoutLines = new();
    private readonly ConcurrentQueue<string> stderrLines = new();
    private bool disposed;
    private bool started;

    private HostProcess(ProcessStartInfo startInfo)
    {
        this.process = new Process { StartInfo = startInfo };
        this.process.OutputDataReceived += this.OnOutputDataReceived;
        this.process.ErrorDataReceived += this.OnErrorDataReceived;
    }

    /// <summary>
    /// Gets the child process id.
    /// </summary>
    public int Id => this.process.Id;

    /// <summary>
    /// Gets a value indicating whether the child process has exited.
    /// </summary>
    public bool HasExited => this.process.HasExited;

    /// <summary>
    /// Gets the child process exit code.
    /// </summary>
    public int ExitCode => this.process.ExitCode;

    /// <summary>
    /// Gets the redirected standard input, or <see langword="null"/> when stdin was not redirected.
    /// </summary>
    public StreamWriter StandardInput => this.process.StandardInput;

    /// <summary>
    /// Gets the captured standard output.
    /// </summary>
    public string Stdout => JoinLines(this.stdoutLines);

    /// <summary>
    /// Gets the captured standard error.
    /// </summary>
    public string Stderr => JoinLines(this.stderrLines);

    /// <summary>
    /// Starts <c>dotnet</c> with <paramref name="dllPath"/> as the first argument.
    /// </summary>
    /// <param name="dllPath">The assembly to execute.</param>
    /// <param name="arguments">Additional process arguments.</param>
    /// <param name="redirectStandardInput">When <see langword="true"/>, redirects standard input.</param>
    /// <param name="workingDirectory">The working directory, or <see langword="null"/> for the test output directory.</param>
    /// <returns>The started process wrapper.</returns>
    public static HostProcess Start(
        string dllPath,
        IEnumerable<string>? arguments = null,
        bool redirectStandardInput = false,
        string? workingDirectory = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(dllPath);

        var startInfo = new ProcessStartInfo
        {
            FileName = "dotnet",
            WorkingDirectory = workingDirectory ?? AppContext.BaseDirectory,
            UseShellExecute = false,
            RedirectStandardInput = redirectStandardInput,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.ArgumentList.Add(dllPath);
        if (arguments is not null)
        {
            foreach (string argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }
        }

        startInfo.Environment.Remove("DISPLAY");
        startInfo.Environment.Remove("WAYLAND_DISPLAY");

        var host = new HostProcess(startInfo);
        try
        {
            host.StartProcess(dllPath);
            return host;
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            host.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Waits for the process to exit.
    /// </summary>
    /// <param name="milliseconds">The maximum wait, in milliseconds.</param>
    /// <returns><see langword="true"/> when the process exited.</returns>
    public bool WaitForExit(int milliseconds)
    {
        bool exited = this.process.WaitForExit(milliseconds);
        if (exited)
        {
            this.process.WaitForExit();
        }

        return exited;
    }

    /// <summary>
    /// Waits until captured output contains <paramref name="text"/> or the timeout elapses.
    /// </summary>
    /// <param name="text">The text to find in stdout or stderr.</param>
    /// <param name="timeout">The maximum wait.</param>
    /// <returns><see langword="true"/> when the text was found.</returns>
    public bool WaitForOutput(string text, TimeSpan timeout)
    {
        ArgumentException.ThrowIfNullOrEmpty(text);
        var waited = Stopwatch.StartNew();
        while (waited.Elapsed < timeout)
        {
            if (this.ContainsOutput(text))
            {
                return true;
            }

            if (this.process.HasExited)
            {
                this.process.WaitForExit();
                return this.ContainsOutput(text);
            }

            Thread.Sleep(50);
        }

        return this.ContainsOutput(text);
    }

    /// <summary>
    /// Kills the process tree when it is still running.
    /// </summary>
    public void KillTree()
    {
        if (!this.started || this.process.HasExited)
        {
            return;
        }

        this.process.Kill(entireProcessTree: true);
        this.process.WaitForExit();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (this.disposed)
        {
            return;
        }

        this.disposed = true;
        using (this.process)
        {
            this.KillTree();
            this.process.OutputDataReceived -= this.OnOutputDataReceived;
            this.process.ErrorDataReceived -= this.OnErrorDataReceived;
        }
    }

    private static string JoinLines(ConcurrentQueue<string> lines)
    {
        return string.Join(Environment.NewLine, lines);
    }

    private void StartProcess(string dllPath)
    {
        if (!this.process.Start())
        {
            throw new InvalidOperationException($"Failed to start {dllPath}.");
        }

        this.started = true;
        this.process.BeginOutputReadLine();
        this.process.BeginErrorReadLine();
    }

    private bool ContainsOutput(string text)
    {
        return this.Stdout.Contains(text, StringComparison.Ordinal)
            || this.Stderr.Contains(text, StringComparison.Ordinal);
    }

    private void OnOutputDataReceived(object sender, DataReceivedEventArgs e)
    {
        if (e.Data is not null)
        {
            this.stdoutLines.Enqueue(e.Data);
        }
    }

    private void OnErrorDataReceived(object sender, DataReceivedEventArgs e)
    {
        if (e.Data is not null)
        {
            this.stderrLines.Enqueue(e.Data);
        }
    }
}