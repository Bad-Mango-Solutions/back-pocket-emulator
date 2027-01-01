// <copyright file="EmuHostLoggingTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Server.Tests;

using System.Globalization;

using BadMango.Emulator.Core.Diagnostics;
using BadMango.Emulator.Core.Logging;
using BadMango.Unit.Components;

using Serilog.Events;

/// <summary>
/// Ordered emuhost startup, boot and shutdown logging.
/// </summary>
[TestFixture]
public sealed class EmuHostLoggingTests
{
    /// <summary>
    /// A default run logs startup, firmware, machine, services, ready, stopping, hypervisor shutdown and stopped, in that order.
    /// </summary>
    /// <returns>A task that completes when the host has shut down.</returns>
    [Test]
    public async Task RunAsync_DefaultRun_LogsOrderedStartupBootAndShutdown()
    {
        var sink = new CollectingLogSink(CultureInfo.InvariantCulture);
        using var started = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var runCts = new CancellationTokenSource();
        Task<int> run = EmuHostApplication.RunAsync([], runCts.Token, sink);

        await WaitForMessageAsync(sink, "hypervisor ready", started.Token);
        await runCts.CancelAsync();
        int exitCode = await run.WaitAsync(TimeSpan.FromSeconds(30));

        IReadOnlyList<string> information = InformationMessages(sink);
        Assert.Multiple(() =>
        {
            Assert.That(exitCode, Is.EqualTo(0));
            AssertOrderedOnce(information, "emuhost started");
            AssertOrderedOnce(information, "hypervisor firmware loaded");
            AssertOrderedOnce(information, "hypervisor machine:");
            AssertOrderedOnce(information, "hypervisor services:");
            AssertOrderedOnce(information, "hypervisor ready");
            AssertOrderedOnce(information, "emuhost stopping");
            AssertOrderedOnce(information, "hypervisor shutdown complete partitionsStopped=0");
            AssertOrderedOnce(information, "emuhost stopped");
            Assert.That(IndexOf(information, "emuhost started"), Is.LessThan(IndexOf(information, "hypervisor firmware loaded")));
            Assert.That(IndexOf(information, "hypervisor firmware loaded"), Is.LessThan(IndexOf(information, "hypervisor machine:")));
            Assert.That(IndexOf(information, "hypervisor machine:"), Is.LessThan(IndexOf(information, "hypervisor services:")));
            Assert.That(IndexOf(information, "hypervisor services:"), Is.LessThan(IndexOf(information, "hypervisor ready")));
            Assert.That(IndexOf(information, "hypervisor ready"), Is.LessThan(IndexOf(information, "emuhost stopping")));
            Assert.That(IndexOf(information, "emuhost stopping"), Is.LessThan(IndexOf(information, "hypervisor shutdown complete partitionsStopped=0")));
            Assert.That(IndexOf(information, "hypervisor shutdown complete partitionsStopped=0"), Is.LessThan(IndexOf(information, "emuhost stopped")));
            Assert.That(sink.Messages[^1], Does.StartWith("emuhost stopped exitCode=0 uptimeMs="));
            Assert.That(ParseUptimeMs(sink.Messages[^1]), Is.GreaterThanOrEqualTo(0));
        });
    }

    /// <summary>
    /// The startup event contains the informational version, current PID, attached mode and actual log path.
    /// </summary>
    /// <returns>A task that completes when the host has shut down.</returns>
    [Test]
    public async Task RunAsync_DefaultRun_LogsStartupVersionPidAndLogPath()
    {
        await AssertStartupAsync([], daemon: false);
    }

    /// <summary>
    /// A <c>--daemon</c> run reports <c>daemon=true</c>.
    /// </summary>
    /// <returns>A task that completes when the host has shut down.</returns>
    [Test]
    public async Task RunAsync_Daemon_LogsDaemonTrue()
    {
        await AssertStartupAsync(["--daemon"], daemon: true);
    }

    /// <summary>
    /// Help, version and invalid-argument runs keep their existing output and do not write the stopped line.
    /// </summary>
    /// <returns>A task that completes when the usage paths have finished.</returns>
    [Test]
    public async Task RunAsync_HelpVersionAndInvalidArgument_KeepExistingOutput()
    {
        using var helpOut = new StringWriter();
        using var helpErr = new StringWriter();
        using var versionOut = new StringWriter();
        using var versionErr = new StringWriter();
        using var invalidOut = new StringWriter();
        using var invalidErr = new StringWriter();
        var sink = new CollectingLogSink();

        int help = await EmuHostApplication.RunAsync(["--help"], additionalSink: sink, output: helpOut, error: helpErr);
        int version = await EmuHostApplication.RunAsync(["--version"], additionalSink: sink, output: versionOut, error: versionErr);
        int invalid = await EmuHostApplication.RunAsync(["--bogus"], additionalSink: sink, output: invalidOut, error: invalidErr);

        Assert.Multiple(() =>
        {
            Assert.That(help, Is.EqualTo(0));
            Assert.That(helpOut.ToString(), Does.Contain("emuhost [options]"));
            Assert.That(helpErr.ToString(), Is.Empty);
            Assert.That(version, Is.EqualTo(0));
            Assert.That(versionOut.ToString().Trim(), Is.Not.Empty);
            Assert.That(versionErr.ToString(), Is.Empty);
            Assert.That(invalid, Is.EqualTo(2));
            Assert.That(invalidErr.ToString(), Does.Contain("unknown option"));
            Assert.That(sink.Messages, Is.Empty);
        });
    }

    private static async Task AssertStartupAsync(string[] args, bool daemon)
    {
        var sink = new CollectingLogSink(CultureInfo.InvariantCulture);
        using var started = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var runCts = new CancellationTokenSource();
        Task<int> run = EmuHostApplication.RunAsync(args, runCts.Token, sink);

        await WaitForMessageAsync(sink, "emuhost started", started.Token);
        await runCts.CancelAsync();
        int exitCode = await run.WaitAsync(TimeSpan.FromSeconds(30));

        string version = AssemblyInformationalVersion.Read(typeof(EmuHostApplication).Assembly);
        string logPath = HostLogging.DailyLogFilePath(HostLogging.LogFilePath(AppContext.BaseDirectory, "emuhost-"));
        string expected = EmuHostLog.StartedLine(version, Environment.ProcessId, daemon, logPath);
        Assert.Multiple(() =>
        {
            Assert.That(exitCode, Is.EqualTo(0));
            Assert.That(sink.Contains(expected), Is.True, string.Join(Environment.NewLine, sink.Messages));
            Assert.That(sink.Contains(daemon ? "daemon=true" : "daemon=false"), Is.True);
        });
    }

    private static IReadOnlyList<string> InformationMessages(CollectingLogSink sink) =>
        [.. sink.Events.Where(static logEvent => logEvent.Level == LogEventLevel.Information).Select(static logEvent => logEvent.RenderMessage(CultureInfo.InvariantCulture))];

    private static void AssertOrderedOnce(IReadOnlyList<string> messages, string prefix)
    {
        Assert.That(messages.Count(message => message.StartsWith(prefix, StringComparison.Ordinal) || message.Contains(prefix, StringComparison.Ordinal)), Is.EqualTo(1), string.Join(Environment.NewLine, messages));
    }

    private static int IndexOf(IReadOnlyList<string> messages, string prefix)
    {
        for (int i = 0; i < messages.Count; i++)
        {
            if (messages[i].Contains(prefix, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    private static long ParseUptimeMs(string message)
    {
        const string marker = "uptimeMs=";
        int index = message.IndexOf(marker, StringComparison.Ordinal);
        Assert.That(index, Is.GreaterThanOrEqualTo(0), message);
        return long.Parse(message[(index + marker.Length)..], CultureInfo.InvariantCulture);
    }

    private static async Task WaitForMessageAsync(CollectingLogSink sink, string text, CancellationToken cancellationToken)
    {
        while (!sink.Contains(text))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(20, cancellationToken);
        }
    }
}