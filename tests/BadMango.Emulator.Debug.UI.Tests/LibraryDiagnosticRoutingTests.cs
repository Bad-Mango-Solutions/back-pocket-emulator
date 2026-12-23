// <copyright file="LibraryDiagnosticRoutingTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.UI.Tests;

using Avalonia.Controls;
using Avalonia.Headless.NUnit;

using BadMango.Emulator.Debug.UI.Editor.Services;
using BadMango.Emulator.Debug.UI.Services;

using Serilog;
using Serilog.Core;
using Serilog.Events;

/// <summary>
/// Verifies library code reports diagnostics through the injected logger
/// instead of writing them to the console.
/// </summary>
[TestFixture]
public class LibraryDiagnosticRoutingTests
{
    /// <summary>
    /// Glyph-editor errors are user-facing diagnostics, not console debug prints.
    /// </summary>
    /// <returns>A task representing the asynchronous test operation.</returns>
    [AvaloniaTest]
    public async Task ShowErrorDialogAsync_DoesNotWriteTheMessageToTheConsole()
    {
        var window = new Window();
        var service = new GlyphFileService(window);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var originalOut = Console.Out;
        var originalError = Console.Error;

        try
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);

            await service.ShowErrorDialogAsync("disk slipped");
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }

        Assert.Multiple(() =>
        {
            Assert.That(stdout.ToString(), Does.Not.Contain("disk slipped"));
            Assert.That(stderr.ToString(), Does.Not.Contain("disk slipped"));
        });
    }

    /// <summary>
    /// A supplied logger receives the glyph-editor error, and the console stays quiet.
    /// </summary>
    /// <returns>A task representing the asynchronous test operation.</returns>
    [AvaloniaTest]
    public async Task ShowErrorDialogAsync_LogsTheMessageAndDoesNotWriteTheConsole()
    {
        var sink = new TestLogEventSink();
        using var logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();
        var window = new Window();
        var service = new GlyphFileService(window, logger);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var originalOut = Console.Out;
        var originalError = Console.Error;

        try
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);

            await service.ShowErrorDialogAsync("disk slipped");
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }

        Assert.Multiple(() =>
        {
            Assert.That(stdout.ToString(), Does.Not.Contain("disk slipped"));
            Assert.That(stderr.ToString(), Does.Not.Contain("disk slipped"));
            Assert.That(sink.Events, Has.Count.EqualTo(1));
            Assert.That(sink.Events[0].Level, Is.EqualTo(LogEventLevel.Error));
            Assert.That(sink.Events[0].RenderMessage(), Does.Contain("disk slipped"));
        });
    }

    /// <summary>
    /// Avalonia startup failures are logged and do not write the process console.
    /// </summary>
    [Test]
    public void ReportInitializationFailure_LogsTheExceptionAndDoesNotWriteTheConsole()
    {
        var sink = new TestLogEventSink();
        using var logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();
        using var bootstrapper = new AvaloniaBootstrapper(
            logger,
            signalStarted => throw new InvalidOperationException("display missing"),
            processExit: null);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var originalOut = Console.Out;
        var originalError = Console.Error;
        bool succeeded;

        try
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);

            succeeded = bootstrapper.TryInitialize();
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }

        Assert.Multiple(() =>
        {
            Assert.That(succeeded, Is.False);
            Assert.That(stdout.ToString(), Does.Not.Contain("display missing"));
            Assert.That(stderr.ToString(), Does.Not.Contain("display missing"));
            Assert.That(sink.Events, Has.Count.EqualTo(1));
            Assert.That(sink.Events[0].Level, Is.EqualTo(LogEventLevel.Error));
            Assert.That(sink.Events[0].Exception, Is.TypeOf<InvalidOperationException>());
            Assert.That(sink.Events[0].RenderMessage(), Does.Contain("display missing"));
        });
    }

    /// <summary>
    /// A failed Avalonia start stays uninitialized so a later call can retry.
    /// </summary>
    [Test]
    public void TryInitialize_FailedStartup_AllowsALaterCallToRetry()
    {
        var attempts = 0;
        using var bootstrapper = new AvaloniaBootstrapper(
            Serilog.Core.Logger.None,
            signalStarted =>
            {
                attempts++;
                if (attempts == 1)
                {
                    throw new InvalidOperationException("display missing");
                }

                signalStarted();
            },
            processExit: null);

        var firstSucceeded = bootstrapper.TryInitialize();
        var secondSucceeded = bootstrapper.TryInitialize();

        Assert.Multiple(() =>
        {
            Assert.That(firstSucceeded, Is.False);
            Assert.That(bootstrapper.IsRunning, Is.False);
            Assert.That(attempts, Is.EqualTo(2));
            Assert.That(secondSucceeded, Is.True);
        });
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