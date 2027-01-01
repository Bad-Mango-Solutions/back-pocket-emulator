// <copyright file="EmuHostProcessTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Server.Tests;

using System.Diagnostics;

/// <summary>
/// Process-level checks for the emuhost executable.
/// </summary>
[TestFixture]
public sealed class EmuHostProcessTests
{
    /// <summary>
    /// <c>--help</c> exits 0.
    /// </summary>
    [Test]
    public void Help_ExitsZero()
    {
        HostRun run = RunHost(["--help"]);
        Assert.Multiple(() =>
        {
            Assert.That(run.Exited, Is.True, run.Stderr);
            Assert.That(run.ExitCode, Is.EqualTo(0), run.Stderr + run.Stdout);
            Assert.That(run.Stdout, Does.Contain("emuhost [options]"));
        });
    }

    /// <summary>
    /// <c>--version</c> exits 0.
    /// </summary>
    [Test]
    public void Version_ExitsZero()
    {
        HostRun run = RunHost(["--version"]);
        Assert.Multiple(() =>
        {
            Assert.That(run.Exited, Is.True, run.Stderr);
            Assert.That(run.ExitCode, Is.EqualTo(0), run.Stderr + run.Stdout);
            Assert.That(run.Stdout.Trim(), Is.Not.Empty);
        });
    }

    /// <summary>
    /// An unknown option exits 2 and prints usage to stderr.
    /// </summary>
    [Test]
    public void UnknownOption_ExitsTwoAndPrintsUsageToStderr()
    {
        HostRun run = RunHost(["--not-an-option"]);
        Assert.Multiple(() =>
        {
            Assert.That(run.Exited, Is.True, run.Stderr);
            Assert.That(run.ExitCode, Is.EqualTo(2), run.Stdout);
            Assert.That(run.Stderr, Does.Contain("unknown option"));
            Assert.That(run.Stderr, Does.Contain("emuhost [options]"));
        });
    }

    /// <summary>
    /// The process starts, logs startup, and exits 0 after SIGTERM.
    /// </summary>
    [Test]
    public void Sigterm_LogsStoppingAndExitsZero()
    {
        ShutdownOnSignal("-TERM");
    }

    /// <summary>
    /// The process starts, logs startup, and exits 0 after SIGINT, the Ctrl+C signal.
    /// </summary>
    [Test]
    public void Sigint_LogsStoppingAndExitsZero()
    {
        ShutdownOnSignal("-INT");
    }

    private static void ShutdownOnSignal(string signal)
    {
        Assume.That(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS(), "Unix shutdown signals are sent with kill.");

        string dll = HostDllPath();
        using var process = new Process();
        process.StartInfo.FileName = "dotnet";
        process.StartInfo.WorkingDirectory = AppContext.BaseDirectory;
        process.StartInfo.ArgumentList.Add(dll);
        process.StartInfo.UseShellExecute = false;
        process.StartInfo.RedirectStandardOutput = true;
        process.StartInfo.RedirectStandardError = true;
        process.StartInfo.Environment.Remove("DISPLAY");
        process.StartInfo.Environment.Remove("WAYLAND_DISPLAY");

        var stdout = new System.Text.StringBuilder();
        var stderr = new System.Text.StringBuilder();
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                stdout.AppendLine(e.Data);
            }
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                stderr.AppendLine(e.Data);
            }
        };

        Assert.That(process.Start(), Is.True);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        bool started = WaitForOutput(process, stdout, "emuhost started", TimeSpan.FromSeconds(30));
        if (!started)
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
        }

        Assert.That(started, Is.True, "emuhost did not log startup. stderr: " + stderr);

        using var kill = Process.Start(new ProcessStartInfo
        {
            FileName = "kill",
            ArgumentList = { signal, process.Id.ToString() },
            UseShellExecute = false,
        });
        Assert.That(kill, Is.Not.Null);
        kill!.WaitForExit(5_000);

        bool exited = process.WaitForExit(30_000);
        if (!exited)
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
        }

        process.WaitForExit();
        string stdoutText = stdout.ToString();
        string stderrText = stderr.ToString();
        Assert.Multiple(() =>
        {
            Assert.That(exited, Is.True, stderrText);
            Assert.That(process.ExitCode, Is.EqualTo(0), stderrText + stdoutText);
            Assert.That(stdoutText + stderrText, Does.Contain("emuhost started"));
            Assert.That(stdoutText + stderrText, Does.Contain("emuhost stopping"));
        });
    }

    private static HostRun RunHost(IReadOnlyList<string> arguments)
    {
        string dll = HostDllPath();
        using var process = new Process();
        process.StartInfo.FileName = "dotnet";
        process.StartInfo.WorkingDirectory = AppContext.BaseDirectory;
        process.StartInfo.ArgumentList.Add(dll);
        foreach (string argument in arguments)
        {
            process.StartInfo.ArgumentList.Add(argument);
        }

        process.StartInfo.UseShellExecute = false;
        process.StartInfo.RedirectStandardOutput = true;
        process.StartInfo.RedirectStandardError = true;

        Assert.That(process.Start(), Is.True);
        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();
        bool exited = process.WaitForExit(30_000);
        if (!exited)
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
        }

        return new HostRun(exited, process.ExitCode, stdoutTask.GetAwaiter().GetResult(), stderrTask.GetAwaiter().GetResult());
    }

    private static string HostDllPath()
    {
        string dll = Path.Join(AppContext.BaseDirectory, "emuhost.dll");
        Assert.That(File.Exists(dll), Is.True, $"emuhost was not copied to {dll}.");
        return dll;
    }

    private static bool WaitForOutput(Process process, System.Text.StringBuilder stdout, string text, TimeSpan timeout)
    {
        var waited = Stopwatch.StartNew();
        while (waited.Elapsed < timeout)
        {
            if (stdout.ToString().Contains(text, StringComparison.Ordinal))
            {
                return true;
            }

            if (process.HasExited)
            {
                return stdout.ToString().Contains(text, StringComparison.Ordinal);
            }

            Thread.Sleep(50);
        }

        return stdout.ToString().Contains(text, StringComparison.Ordinal);
    }

    private readonly record struct HostRun(bool Exited, int ExitCode, string Stdout, string Stderr);
}