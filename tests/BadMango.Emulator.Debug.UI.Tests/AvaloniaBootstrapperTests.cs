// <copyright file="AvaloniaBootstrapperTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.UI.Tests;

using Serilog;
using Serilog.Core;
using Serilog.Events;

/// <summary>
/// Unit tests for <see cref="AvaloniaBootstrapper"/> startup and UI-loop crash handling.
/// </summary>
[TestFixture]
public class AvaloniaBootstrapperTests
{
    /// <summary>
    /// A failure before startup completes is reported as initialization failure,
    /// unblocks the caller, and does not terminate the process.
    /// </summary>
    [Test]
    public void TryInitialize_FailureBeforeStartup_ReportsInitializationFailureAndDoesNotExit()
    {
        var sink = new TestLogEventSink();
        using var logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();
        var exitCodes = new List<int>();
        using var bootstrapper = new AvaloniaBootstrapper(
            logger,
            signalStarted => throw new InvalidOperationException("display missing"),
            exitCodes.Add);

        var succeeded = bootstrapper.TryInitialize();

        Assert.Multiple(() =>
        {
            Assert.That(succeeded, Is.False);
            Assert.That(bootstrapper.IsRunning, Is.False);
            Assert.That(exitCodes, Is.Empty);
            Assert.That(sink.Events, Has.Count.EqualTo(1));
            Assert.That(sink.Events[0].Level, Is.EqualTo(LogEventLevel.Error));
            Assert.That(sink.Events[0].RenderMessage(), Does.Contain("Avalonia initialization failed"));
            Assert.That(sink.Events[0].RenderMessage(), Does.Contain("display missing"));
            Assert.That(sink.Events[0].Exception, Is.TypeOf<InvalidOperationException>());
        });
    }

    /// <summary>
    /// An unhandled exception after startup is logged as a fatal UI crash, marks
    /// the host stopped, and invokes the non-zero process-exit hook.
    /// </summary>
    [Test]
    public void TryInitialize_CrashAfterStartup_LogsFatalCrashMarksStoppedAndExitsNonZero()
    {
        var sink = new TestLogEventSink();
        using var logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();
        using var exited = new ManualResetEventSlim(false);
        var exitCodes = new List<int>();
        using var bootstrapper = new AvaloniaBootstrapper(
            logger,
            signalStarted =>
            {
                signalStarted();
                throw new InvalidOperationException("dispatcher died");
            },
            exitCode =>
            {
                exitCodes.Add(exitCode);
                exited.Set();
            });

        bootstrapper.TryInitialize();

        Assert.That(exited.Wait(TimeSpan.FromSeconds(5)), Is.True);

        Assert.Multiple(() =>
        {
            Assert.That(exitCodes, Is.EqualTo(new[] { 1 }));
            Assert.That(bootstrapper.IsRunning, Is.False);
            Assert.That(sink.Events, Has.Count.EqualTo(1));
            Assert.That(sink.Events[0].Level, Is.EqualTo(LogEventLevel.Fatal));
            Assert.That(sink.Events[0].RenderMessage(), Does.Contain("Avalonia UI thread crashed after startup"));
            Assert.That(sink.Events[0].RenderMessage(), Does.Contain("dispatcher died"));
            Assert.That(sink.Events[0].RenderMessage(), Does.Not.Contain("Avalonia initialization failed"));
            Assert.That(sink.Events[0].Exception, Is.TypeOf<InvalidOperationException>());
        });
    }

    /// <summary>
    /// After a post-startup crash, the UI host is no longer reported as running.
    /// </summary>
    [Test]
    public void TryInitialize_AfterPostStartupCrash_DoesNotLeaveHostInitialized()
    {
        using var logger = new LoggerConfiguration().CreateLogger();
        using var exited = new ManualResetEventSlim(false);
        using var bootstrapper = new AvaloniaBootstrapper(
            logger,
            signalStarted =>
            {
                signalStarted();
                throw new InvalidOperationException("dispatcher died");
            },
            _ => exited.Set());

        bootstrapper.TryInitialize();

        Assert.That(exited.Wait(TimeSpan.FromSeconds(5)), Is.True);
        Assert.That(bootstrapper.IsRunning, Is.False);
    }

    private sealed class TestLogEventSink : ILogEventSink
    {
        private readonly List<LogEvent> events = [];
        private readonly Lock eventsLock = new();

        public IReadOnlyList<LogEvent> Events
        {
            get
            {
                lock (eventsLock)
                {
                    return events.ToList();
                }
            }
        }

        public void Emit(LogEvent logEvent)
        {
            lock (eventsLock)
            {
                events.Add(logEvent);
            }
        }
    }
}