// <copyright file="EmuHostApplicationTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Server.Tests;

using BadMango.Unit.Components;

/// <summary>
/// In-process lifetime tests for <see cref="EmuHostApplication"/>.
/// </summary>
[TestFixture]
public sealed class EmuHostApplicationTests
{
    /// <summary>
    /// Startup logs <c>emuhost started</c>, cancellation logs <c>emuhost stopping</c>, and the run returns 0.
    /// </summary>
    /// <returns>A task that completes when the host has shut down.</returns>
    [Test]
    public async Task RunAsync_CancelAfterStartup_LogsStartAndStopAndReturnsZero()
    {
        var sink = new CollectingLogSink();
        using var started = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var runCts = new CancellationTokenSource();
        Task<int> run = EmuHostApplication.RunAsync([], runCts.Token, sink);

        await sink.WaitForMessageAsync("emuhost started", started.Token);
        await runCts.CancelAsync();
        int exitCode = await run.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Multiple(() =>
        {
            Assert.That(sink.Contains("emuhost started"), Is.True, string.Join(Environment.NewLine, sink.Messages));
            Assert.That(sink.Contains("emuhost stopping"), Is.True, string.Join(Environment.NewLine, sink.Messages));
            Assert.That(exitCode, Is.EqualTo(0));
        });
    }

    /// <summary>
    /// <c>--dump-assemblies</c> logs loaded assembly names after startup.
    /// </summary>
    /// <returns>A task that completes when the host has shut down.</returns>
    [Test]
    public async Task RunAsync_DumpAssemblies_LogsLoadedNames()
    {
        var sink = new CollectingLogSink();
        using var started = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var runCts = new CancellationTokenSource();
        Task<int> run = EmuHostApplication.RunAsync(["--dump-assemblies"], runCts.Token, sink);

        await sink.WaitForMessageAsync("Loaded assembly", started.Token);
        await runCts.CancelAsync();
        int exitCode = await run.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Multiple(() =>
        {
            Assert.That(sink.Messages.Any(static message => message.Contains("Loaded assembly", StringComparison.Ordinal) && message.Contains("emuhost", StringComparison.Ordinal)), Is.True, string.Join(Environment.NewLine, sink.Messages));
            Assert.That(exitCode, Is.EqualTo(0));
        });
    }

    /// <summary>
    /// <c>--help</c> writes usage and returns 0.
    /// </summary>
    /// <returns>A task that completes when help has been written.</returns>
    [Test]
    public async Task RunAsync_Help_WritesUsageAndReturnsZero()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var sink = new CollectingLogSink();

        int exitCode = await EmuHostApplication.RunAsync(["--help"], additionalSink: sink, output: stdout, error: stderr);

        Assert.Multiple(() =>
        {
            Assert.That(exitCode, Is.EqualTo(0));
            Assert.That(stdout.ToString(), Does.Contain("emuhost [options]"));
            Assert.That(stderr.ToString(), Is.Empty);
            Assert.That(sink.Events, Is.Empty);
        });
    }

    /// <summary>
    /// <c>--version</c> writes the informational version and returns 0.
    /// </summary>
    /// <returns>A task that completes when the version has been written.</returns>
    [Test]
    public async Task RunAsync_Version_WritesInformationalVersionAndReturnsZero()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var sink = new CollectingLogSink();

        int exitCode = await EmuHostApplication.RunAsync(["--version"], additionalSink: sink, output: stdout, error: stderr);

        Assert.Multiple(() =>
        {
            Assert.That(exitCode, Is.EqualTo(0));
            Assert.That(stdout.ToString().Trim(), Is.Not.Empty);
            Assert.That(stderr.ToString(), Is.Empty);
            Assert.That(sink.Events, Is.Empty);
        });
    }

    /// <summary>
    /// An unknown option writes the error and usage to stderr and returns 2.
    /// </summary>
    /// <returns>A task that completes when the usage error has been written.</returns>
    [Test]
    public async Task RunAsync_UnknownOption_WritesUsageToStderrAndReturnsTwo()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var sink = new CollectingLogSink();

        int exitCode = await EmuHostApplication.RunAsync(["--bogus"], additionalSink: sink, output: stdout, error: stderr);

        Assert.Multiple(() =>
        {
            Assert.That(exitCode, Is.EqualTo(2));
            Assert.That(stderr.ToString(), Does.Contain("unknown option"));
            Assert.That(stderr.ToString(), Does.Contain("emuhost [options]"));
            Assert.That(stdout.ToString(), Is.Empty);
            Assert.That(sink.Events, Is.Empty);
        });
    }
}