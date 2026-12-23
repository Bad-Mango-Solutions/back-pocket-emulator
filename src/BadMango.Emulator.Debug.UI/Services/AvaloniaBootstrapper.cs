// <copyright file="AvaloniaBootstrapper.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.UI.Services;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;

using Serilog;

/// <summary>
/// Bootstraps and manages the Avalonia UI thread for the console debugger.
/// </summary>
/// <remarks>
/// <para>
/// This class allows the console REPL to coexist with Avalonia by running
/// the Avalonia UI thread in the background. The REPL continues to run on
/// the main thread while Avalonia handles UI operations on its dedicated thread.
/// </para>
/// <para>
/// The bootstrapper follows the threading model described in the Debug Video
/// Window specification: a dedicated Avalonia UI thread owns all windows and
/// rendering, while the emulator and console run on separate threads.
/// </para>
/// <para>
/// Host state lives on this instance. Production code resolves one
/// <see cref="IAvaloniaBootstrapper"/> singleton from the container.
/// Failures before Avalonia signals that setup is complete are treated as
/// initialization failures: the caller of <see cref="EnsureInitialized"/> is
/// unblocked and a later start can retry. An unhandled exception that escapes
/// the UI loop after startup is unrecoverable, because Avalonia platform
/// singletons cannot be torn down and recreated in-process. That path logs a
/// fatal crash, marks the UI host stopped, and terminates the process with a
/// non-zero exit code.
/// </para>
/// </remarks>
/// <seealso href="https://github.com/Bad-Mango-Solutions/back-pocket-emulator/blob/main/specs/video/Pocket2e%20Debug%20Video%20Window%20(Avalonia)%20%E2%80%94%20Specification.md#8-threading-model">
/// Threading Model Specification
/// </seealso>
public sealed class AvaloniaBootstrapper : IAvaloniaBootstrapper
{
    /// <summary>
    /// Non-zero process exit code used when the Avalonia UI loop crashes after startup.
    /// </summary>
    private const int FatalUiCrashExitCode = 1;

    /// <summary>
    /// Timeout for waiting for Avalonia to fully initialize.
    /// </summary>
    private static readonly TimeSpan InitializationTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Timeout for waiting for the Avalonia thread to complete during shutdown.
    /// </summary>
    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(5);

    private readonly Lock syncLock = new();
    private readonly ILogger logger;
    private readonly Action<Action>? startupOverride;
    private readonly Action<int> processExit;
    private Thread? avaloniaThread;
    private ManualResetEventSlim? startedEvent;
    private CancellationTokenSource? cancellationTokenSource;
    private Exception? startupFailure;
    private bool isInitialized;
    private bool isFaulted;
    private bool uiLoopStarted;
    private volatile bool uiLoopCrashed;
    private bool disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="AvaloniaBootstrapper"/> class.
    /// </summary>
    /// <param name="logger">
    /// Receives startup failures and fatal UI-loop crashes. When <see langword="null"/>,
    /// failures are discarded.
    /// </param>
    public AvaloniaBootstrapper(ILogger? logger)
        : this(logger, startupOverride: null, processExit: null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="AvaloniaBootstrapper"/> class for tests.
    /// </summary>
    /// <param name="logger">Receives startup failures and fatal UI-loop crashes.</param>
    /// <param name="startupOverride">
    /// Replacement for the Avalonia startup loop. The callback receives an action that
    /// marks the UI as started. A throw before that action is an initialization failure.
    /// A throw after that action is a fatal runtime UI-loop crash.
    /// </param>
    /// <param name="processExit">
    /// Invoked with a non-zero exit code after a post-startup UI-loop crash. When
    /// <see langword="null"/>, the process exits through <see cref="Environment.Exit(int)"/>.
    /// </param>
    internal AvaloniaBootstrapper(ILogger? logger, Action<Action>? startupOverride, Action<int>? processExit)
    {
        this.logger = logger ?? Serilog.Core.Logger.None;
        this.startupOverride = startupOverride;
        this.processExit = processExit ?? this.ExitProcess;
    }

    /// <inheritdoc />
    public bool IsRunning => this.isInitialized && Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime;

    /// <inheritdoc />
    public void EnsureInitialized()
    {
        this.TryInitialize();
    }

    /// <inheritdoc />
    public void Shutdown()
    {
        lock (this.syncLock)
        {
            this.DisposeStartAttempt();
            this.isInitialized = false;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (this.disposed)
        {
            return;
        }

        this.Shutdown();
        this.disposed = true;
    }

    /// <summary>
    /// Starts Avalonia, or the test substitute supplied at construction.
    /// </summary>
    /// <returns><see langword="true"/> when Avalonia is left initialized.</returns>
    internal bool TryInitialize()
    {
        lock (this.syncLock)
        {
            ObjectDisposedException.ThrowIf(this.disposed, this);

            if (this.isInitialized)
            {
                return true;
            }

            if (this.isFaulted)
            {
                return false;
            }

            this.PrepareStartAttempt();
            this.Start();
            if (this.startupFailure is not null)
            {
                this.DisposeStartAttempt();
                return false;
            }

            if (this.uiLoopCrashed)
            {
                // The crash handler runs on the UI thread and may be waiting for
                // syncLock. Disposing here would join that thread and deadlock.
                this.isInitialized = false;
                this.isFaulted = true;
                return false;
            }

            this.isInitialized = true;
            return true;
        }
    }

    private void PrepareStartAttempt()
    {
        this.DisposeStartAttempt();
        this.startupFailure = null;
        this.uiLoopStarted = false;
        this.uiLoopCrashed = false;
        this.startedEvent = new ManualResetEventSlim(false);
        this.cancellationTokenSource = new CancellationTokenSource();
        this.avaloniaThread = new Thread(this.RunAvalonia)
        {
            Name = "Avalonia UI Thread",
            IsBackground = true,
        };
    }

    private void Start()
    {
        this.avaloniaThread!.Start();

        // Wait for Avalonia to be fully initialized before returning
        if (!this.startedEvent!.Wait(InitializationTimeout))
        {
            throw new TimeoutException("Avalonia failed to initialize within the timeout period.");
        }
    }

    private void RunAvalonia()
    {
        try
        {
            if (this.startupOverride is not null)
            {
                this.startupOverride(this.SignalStarted);
                if (!this.uiLoopStarted)
                {
                    this.SignalStarted();
                }

                return;
            }

            this.BuildAvaloniaApp()
                .AfterSetup(_ =>
                {
                    // Signal that Avalonia is ready
                    this.SignalStarted();
                })
                .StartWithClassicDesktopLifetime([], ShutdownMode.OnExplicitShutdown);
        }
        catch (Exception ex)
        {
            // Last-chance handler: Avalonia setup and the desktop lifetime can throw any exception.
            if (this.uiLoopStarted)
            {
                this.HandleFatalUiLoopCrash(ex);
                return;
            }

            this.startupFailure = ex;
            this.ReportInitializationFailure(ex);
        }
    }

    private void SignalStarted()
    {
        this.uiLoopStarted = true;
        this.startedEvent!.Set();
    }

    private void HandleFatalUiLoopCrash(Exception exception)
    {
        this.uiLoopCrashed = true;
        this.logger.Fatal(
            exception,
            "Avalonia UI thread crashed after startup: {Message}",
            exception.Message);
        this.FlushLogs(this.logger);
        this.MarkFatalCrashState();
        this.processExit(FatalUiCrashExitCode);
    }

    private void MarkFatalCrashState()
    {
        lock (this.syncLock)
        {
            this.isInitialized = false;
            this.isFaulted = true;
        }
    }

    private void DisposeStartAttempt()
    {
        if (this.avaloniaThread is null && this.startedEvent is null && this.cancellationTokenSource is null)
        {
            return;
        }

        this.cancellationTokenSource?.Cancel();

        // Request Avalonia to shutdown from the UI thread
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime lifetime)
        {
            Dispatcher.UIThread.InvokeAsync(() => lifetime.Shutdown());
        }

        // Wait for the thread to complete. Join throws if Start never ran.
        // Skip the join after a UI-loop crash: the handler may still be on that
        // thread waiting for syncLock, and joining would deadlock.
        if (!this.uiLoopCrashed
            && this.avaloniaThread is not null
            && (this.avaloniaThread.ThreadState & ThreadState.Unstarted) == 0)
        {
            this.avaloniaThread.Join(ShutdownTimeout);
        }

        this.startedEvent?.Dispose();
        this.cancellationTokenSource?.Dispose();
        this.avaloniaThread = null;
        this.startedEvent = null;
        this.cancellationTokenSource = null;
    }

    private void ReportInitializationFailure(Exception exception)
    {
        this.logger.Error(exception, "Avalonia initialization failed: {Message}", exception.Message);
        this.startedEvent!.Set();
    }

    private AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<DebugApp>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

    private void ExitProcess(int exitCode)
        => Environment.Exit(exitCode);

    private void FlushLogs(ILogger logger)
    {
        // Environment.Exit skips the host finally block that normally flushes Serilog.
        // Disposing a disposable logger flushes its sinks before the process terminates.
        if (logger is IDisposable disposableLogger)
        {
            disposableLogger.Dispose();
        }
    }
}