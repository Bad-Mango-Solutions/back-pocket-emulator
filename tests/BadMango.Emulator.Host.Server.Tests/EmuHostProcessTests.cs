// <copyright file="EmuHostProcessTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Server.Tests;

using System.Diagnostics;

using BadMango.Unit.Components;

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
        HostProcessRun run = RunHost(["--help"]);
        Assert.Multiple(() =>
        {
            Assert.That(run.Exited, Is.True, "emuhost --help did not exit. stderr: " + run.Stderr);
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
        HostProcessRun run = RunHost(["--version"]);
        Assert.Multiple(() =>
        {
            Assert.That(run.Exited, Is.True, "emuhost --version did not exit. stderr: " + run.Stderr);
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
        HostProcessRun run = RunHost(["--not-an-option"]);
        Assert.Multiple(() =>
        {
            Assert.That(run.Exited, Is.True, "emuhost did not exit after an unknown option. stdout: " + run.Stdout);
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

    /// <summary>
    /// <c>--log-level Error</c> hides console lifetime messages and still writes them to the file.
    /// </summary>
    [Test]
    public void LogLevelError_SuppressesConsoleLifetimeMessagesAndWritesFile()
    {
        Assume.That(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS(), "Unix shutdown signals are sent with kill.");

        string previousLog = ReadLogFiles();
        using HostProcess process = HostProcess.Start(HostDllPath(), ["--log-level", "Error"]);
        try
        {
            bool started = WaitForLogFile("emuhost started", previousLog, TimeSpan.FromSeconds(30));
            Assert.That(started, Is.True, "emuhost did not write startup to the log file. stderr: " + process.Stderr);

            SendSignal(process.Id, "-TERM");
            bool exited = process.WaitForExit(30_000);
            Assert.That(process.HasExited, Is.True, "emuhost did not exit after SIGTERM. stderr: " + process.Stderr);
            string addedLog = AddedLogText(previousLog);
            Assert.Multiple(() =>
            {
                Assert.That(exited, Is.True, process.Stderr);
                Assert.That(process.ExitCode, Is.EqualTo(0), process.Stderr + process.Stdout);
                Assert.That(process.Stdout + process.Stderr, Does.Not.Contain("emuhost started"));
                Assert.That(process.Stdout + process.Stderr, Does.Not.Contain("emuhost stopping"));
                Assert.That(addedLog, Does.Contain("emuhost started"));
                Assert.That(addedLog, Does.Contain("emuhost stopping"));
            });
        }
        finally
        {
            process.KillTree();
        }
    }

    private static void ShutdownOnSignal(string signal)
    {
        Assume.That(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS(), "Unix shutdown signals are sent with kill.");

        using HostProcess process = HostProcess.Start(HostDllPath());
        try
        {
            bool started = process.WaitForOutput("emuhost started", TimeSpan.FromSeconds(30));
            Assert.That(started, Is.True, "emuhost did not log startup. stderr: " + process.Stderr);

            SendSignal(process.Id, signal);
            bool exited = process.WaitForExit(30_000);
            Assert.That(process.HasExited, Is.True, "emuhost did not exit after " + signal + ". stderr: " + process.Stderr);
            Assert.Multiple(() =>
            {
                Assert.That(exited, Is.True, process.Stderr);
                Assert.That(process.ExitCode, Is.EqualTo(0), process.Stderr + process.Stdout);
                Assert.That(process.Stdout + process.Stderr, Does.Contain("emuhost started"));
                Assert.That(process.Stdout + process.Stderr, Does.Contain("emuhost stopping"));
            });
        }
        finally
        {
            process.KillTree();
        }
    }

    private static HostProcessRun RunHost(IReadOnlyList<string> arguments)
    {
        HostProcessRun run = HostProcessRunner.Run(HostDllPath(), arguments, 30_000);
        Assert.That(run.Exited, Is.True, "emuhost did not exit. stderr: " + run.Stderr);
        return run;
    }

    private static string HostDllPath()
    {
        string dll = Path.Join(AppContext.BaseDirectory, "emuhost.dll");
        Assert.That(File.Exists(dll), Is.True, $"emuhost was not copied to {dll}.");
        return dll;
    }

    private static void SendSignal(int processId, string signal)
    {
        using var kill = Process.Start(new ProcessStartInfo
        {
            FileName = "kill",
            ArgumentList = { signal, processId.ToString() },
            UseShellExecute = false,
        });
        Assert.That(kill, Is.Not.Null);
        kill!.WaitForExit(5_000);
    }

    private static bool WaitForLogFile(string text, string previousLog, TimeSpan timeout)
    {
        var waited = Stopwatch.StartNew();
        while (waited.Elapsed < timeout)
        {
            if (AddedLogText(previousLog).Contains(text, StringComparison.Ordinal))
            {
                return true;
            }

            Thread.Sleep(50);
        }

        return AddedLogText(previousLog).Contains(text, StringComparison.Ordinal);
    }

    private static string AddedLogText(string previousLog)
    {
        string current = ReadLogFiles();
        return current.StartsWith(previousLog, StringComparison.Ordinal)
            ? current[previousLog.Length..]
            : current;
    }

    private static string ReadLogFiles()
    {
        string directory = Path.Join(AppContext.BaseDirectory, "logs");
        if (!Directory.Exists(directory))
        {
            return string.Empty;
        }

        var builder = new System.Text.StringBuilder();
        foreach (string path in Directory.GetFiles(directory, "emuhost-*.log").OrderBy(static path => path, StringComparer.Ordinal))
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            builder.Append(reader.ReadToEnd());
        }

        return builder.ToString();
    }
}