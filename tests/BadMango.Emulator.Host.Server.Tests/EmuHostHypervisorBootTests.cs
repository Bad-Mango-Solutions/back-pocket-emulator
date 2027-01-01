// <copyright file="EmuHostHypervisorBootTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Server.Tests;

using BadMango.Unit.Components;

/// <summary>
/// In-process emuhost boot of the D64 hypervisor firmware.
/// </summary>
[TestFixture]
public sealed class EmuHostHypervisorBootTests
{
    /// <summary>
    /// Starting emuhost logs <c>hypervisor ready</c> for this run and shuts down cleanly.
    /// </summary>
    /// <returns>A task that completes when the host has shut down.</returns>
    [Test]
    public async Task RunAsync_StartsHypervisorAndLogsReady()
    {
        var sink = new CollectingLogSink();
        using var started = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var runCts = new CancellationTokenSource();
        Task<int> run = EmuHostApplication.RunAsync([], runCts.Token, sink);

        await WaitForMessageAsync(sink, "hypervisor ready", started.Token);
        await runCts.CancelAsync();
        int exitCode = await run.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Multiple(() =>
        {
            Assert.That(sink.Contains("emuhost started"), Is.True, string.Join(Environment.NewLine, sink.Messages));
            Assert.That(sink.Contains("hypervisor ready"), Is.True, string.Join(Environment.NewLine, sink.Messages));
            Assert.That(sink.Contains("emuhost stopping"), Is.True, string.Join(Environment.NewLine, sink.Messages));
            Assert.That(exitCode, Is.EqualTo(0));
        });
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