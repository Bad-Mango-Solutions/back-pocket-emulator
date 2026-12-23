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
/// Failures before Avalonia signals that setup is complete are treated as
/// initialization failures: the caller of <see cref="Start"/> is unblocked and
/// a later start can retry. An unhandled exception that escapes the UI loop
/// after startup is unrecoverable, because Avalonia platform singletons cannot
/// be torn down and recreated in-process. That path logs a fatal crash, marks
/// the UI host stopped, and terminates the process with a non-zero exit code.
/// </para>
/// </remarks>
/// <seealso href="https://github.com/Bad-Mango-Solutions/back-pocket-emulator/blob/main/specs/video/Pocket2e%20Debug%20Video%20Window%20(Avalonia)%20%E2%80%94%20Specification.md#8-threading-model">
/// Threading Model Specification
/// </seealso>
public sealed class AvaloniaBootstrapper : IDisposable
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

    private static readonly Lock SyncLock = new();
    private static AvaloniaBootstrapper? instance;
    private static AvaloniaBootstrapper? faultedInstance;
    private static bool isInitialized;

    private readonly ILogger logger;
    private readonly Thread avaloniaThread;
    private readonly ManualResetEventSlim startedEvent = new(false);
    private readonly CancellationTokenSource cancellationTokenSource = new();
    private readonly Action<Action>? startupOverride;
    private readonly Action<int> processExit;
    private Exception? startupFailure;
    private bool uiLoopStarted;
    private volatile bool uiLoopCrashed;
    private bool disposed;

    private AvaloniaBootstrapper(ILogger? logger, Action<Action>? startupOverride, Action<int>? processExit)
    {
        this.logger = logger ?? Serilog.Core.Logger.None;
        this.startupOverride = startupOverride;
        this.processExit = processExit ?? ExitProcess;
        this.avaloniaThread = new Thread(this.RunAvalonia)
        {
            Name = "Avalonia UI Thread",
            IsBackground = true,
        };
    }

    /// <summary>
    /// Gets a value indicating whether Avalonia has been initialized and is running.
    /// </summary>
    public static bool IsRunning => isInitialized && Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime;

    /// <summary>
    /// Ensures Avalonia is initialized and running on a background thread.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This method is thread-safe and can be called multiple times. Subsequent
    /// calls after a successful start return immediately. A failed start leaves
    /// the bootstrapper uninitialized so a later call can retry.
    /// </para>
    /// <para>
    /// The method blocks until Avalonia is fully initialized and ready to
    /// accept UI operations, or until startup fails and the caller is unblocked.
    /// </para>
    /// </remarks>
    public static void EnsureInitialized()
    {
        EnsureInitialized(logger: null);
    }

    /// <summary>
    /// Ensures Avalonia is initialized and running on a background thread.
    /// </summary>
    /// <param name="logger">
    /// Receives startup failures. When <see langword="null"/>, failures are not written to the console.
    /// </param>
    /// <remarks>
    /// <para>
    /// This method is thread-safe and can be called multiple times. Subsequent
    /// calls after a successful start return immediately. A failed start leaves
    /// the bootstrapper uninitialized, so a later call can retry and supply the
    /// logger that records that attempt.
    /// </para>
    /// <para>
    /// The method blocks until Avalonia is fully initialized and ready to
    /// accept UI operations, or until startup fails and the caller is unblocked.
    /// </para>
    /// </remarks>
    public static void EnsureInitialized(ILogger? logger)
    {
        if (isInitialized)
        {
            return;
        }

        TryInitialize(logger, startupOverride: null);
    }

    /// <summary>
    /// Shuts down Avalonia gracefully.
    /// </summary>
    public static void Shutdown()
    {
        lock (SyncLock)
        {
            DisposeBootstrapper(ref instance);
            DisposeBootstrapper(ref faultedInstance);
            isInitialized = false;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (this.disposed)
        {
            return;
        }

        this.disposed = true;

        // Signal shutdown
        this.cancellationTokenSource.Cancel();

        // Request Avalonia to shutdown from the UI thread
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime lifetime)
        {
            Dispatcher.UIThread.InvokeAsync(() => lifetime.Shutdown());
        }

        // Wait for the thread to complete. Join throws if Start never ran.
        if ((this.avaloniaThread.ThreadState & ThreadState.Unstarted) == 0)
        {
            this.avaloniaThread.Join(ShutdownTimeout);
        }

        this.startedEvent.Dispose();
        this.cancellationTokenSource.Dispose();
    }

    /// <summary>
    /// Starts Avalonia, or <paramref name="startupOverride"/> when a test supplies one.
    /// </summary>
    /// <param name="logger">Receives startup failures.</param>
    /// <param name="startupOverride">
    /// Replacement for the Avalonia startup loop. A thrown exception is a failed start.
    /// </param>
    /// <returns><see langword="true"/> when Avalonia is left initialized.</returns>
    internal static bool TryInitialize(ILogger? logger, Action? startupOverride)
    {
        Action<Action>? wrappedOverride = startupOverride is null
            ? null
            : signalStarted =>
            {
                startupOverride();
                signalStarted();
            };

        return TryInitialize(logger, wrappedOverride, processExit: null);
    }

    /// <summary>
    /// Starts Avalonia, or a test substitute that can signal startup and then fail.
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
    /// <returns><see langword="true"/> when Avalonia is left initialized.</returns>
    internal static bool TryInitialize(ILogger? logger, Action<Action>? startupOverride, Action<int>? processExit)
    {
        lock (SyncLock)
        {
            if (isInitialized)
            {
                return true;
            }

            var bootstrapper = new AvaloniaBootstrapper(logger, startupOverride, processExit);
            bootstrapper.Start();
            if (bootstrapper.startupFailure is not null)
            {
                bootstrapper.Dispose();
                return false;
            }

            if (bootstrapper.uiLoopCrashed)
            {
                // The crash handler runs on the UI thread and may be waiting for
                // SyncLock. Disposing here would join that thread and deadlock.
                faultedInstance = bootstrapper;
                instance = null;
                isInitialized = false;
                return false;
            }

            instance = bootstrapper;
            isInitialized = true;
            return true;
        }
    }

    /// <summary>
    /// Disposes any bootstrapper created by tests and clears the initialized flag.
    /// </summary>
    internal static void ResetForTests()
    {
        lock (SyncLock)
        {
            DisposeBootstrapper(ref instance);
            DisposeBootstrapper(ref faultedInstance);
            isInitialized = false;
        }
    }

    /// <summary>
    /// Records an Avalonia startup failure and unblocks <see cref="Start"/>.
    /// </summary>
    /// <param name="logger">The logger that receives the failure.</param>
    /// <param name="exception">The exception thrown while starting Avalonia.</param>
    /// <param name="startedEvent">The event that unblocks the caller waiting for startup.</param>
    internal static void ReportInitializationFailure(ILogger logger, Exception exception, ManualResetEventSlim startedEvent)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentNullException.ThrowIfNull(startedEvent);

        logger.Error(exception, "Avalonia initialization failed: {Message}", exception.Message);
        startedEvent.Set();
    }

    private static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<DebugApp>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

    private static void ExitProcess(int exitCode)
        => Environment.Exit(exitCode);

    private static void DisposeBootstrapper(ref AvaloniaBootstrapper? bootstrapper)
    {
        if (bootstrapper is null)
        {
            return;
        }

        bootstrapper.Dispose();
        bootstrapper = null;
    }

    private static void FlushLogs(ILogger logger)
    {
        // Environment.Exit skips the host finally block that normally flushes Serilog.
        // Disposing a disposable logger flushes its sinks before the process terminates.
        if (logger is IDisposable disposableLogger)
        {
            disposableLogger.Dispose();
        }
    }

    private static void MarkFatalCrashState(AvaloniaBootstrapper crashedInstance)
    {
        lock (SyncLock)
        {
            isInitialized = false;
            if (ReferenceEquals(instance, crashedInstance))
            {
                instance = null;
            }

            faultedInstance = crashedInstance;
        }
    }

    private void Start()
    {
        this.avaloniaThread.Start();

        // Wait for Avalonia to be fully initialized before returning
        if (!this.startedEvent.Wait(InitializationTimeout))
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

            BuildAvaloniaApp()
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
            ReportInitializationFailure(this.logger, ex, this.startedEvent);
        }
    }

    private void SignalStarted()
    {
        this.uiLoopStarted = true;
        this.startedEvent.Set();
    }

    private void HandleFatalUiLoopCrash(Exception exception)
    {
        this.uiLoopCrashed = true;
        this.logger.Fatal(
            exception,
            "Avalonia UI thread crashed after startup: {Message}",
            exception.Message);
        FlushLogs(this.logger);
        MarkFatalCrashState(this);
        this.processExit(FatalUiCrashExitCode);
    }
}