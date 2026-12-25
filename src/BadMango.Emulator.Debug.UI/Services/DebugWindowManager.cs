// <copyright file="DebugWindowManager.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.UI.Services;

using System.Collections.Concurrent;

using Avalonia.Controls;
using Avalonia.Threading;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Debug.Infrastructure;
using BadMango.Emulator.Debug.Infrastructure.Commands;
using BadMango.Emulator.Debug.UI.Editor.Views;
using BadMango.Emulator.Debug.UI.StatusMonitor;
using BadMango.Emulator.Debug.UI.Views;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;
using BadMango.Emulator.Rendering;
using BadMango.Emulator.Storage.Media;
using BadMango.Emulator.TextEditor;

using Serilog;

/// <summary>
/// Manages debug popup windows for the console debugger REPL.
/// </summary>
/// <remarks>
/// <para>
/// This implementation handles the Avalonia threading model by dispatching all UI
/// operations to the Avalonia UI thread. Windows are tracked in a thread-safe
/// dictionary to support the non-blocking async pattern required by the REPL.
/// </para>
/// <para>
/// The manager automatically initializes Avalonia on a background thread when
/// a window is requested, allowing the console REPL to continue running on the
/// main thread while UI windows are managed separately.
/// </para>
/// <para>
/// The manager supports creating different types of debug windows based on a
/// string identifier, making it extensible for future window types like video
/// displays, text editors, and memory viewers.
/// </para>
/// </remarks>
/// <seealso href="https://github.com/Bad-Mango-Solutions/back-pocket-emulator/blob/main/specs/video/Pocket2e%20Debug%20Video%20Window%20(Avalonia)%20%E2%80%94%20Specification.md#8-threading-model">
/// Threading Model Specification
/// </seealso>
public class DebugWindowManager : IDebugWindowManager, IDisposable
{
    private static readonly string[] AvailableTypes =
    [
        nameof(DebugWindowComponent.About),
        nameof(DebugWindowComponent.CharacterPreview),
        nameof(DebugWindowComponent.GlyphEditor),
        nameof(DebugWindowComponent.Log),
        nameof(DebugWindowComponent.ScheduleMonitor),
        nameof(DebugWindowComponent.StatusMonitor),
        nameof(DebugWindowComponent.TextEditor),
        nameof(DebugWindowComponent.TrapMonitor),
        nameof(DebugWindowComponent.Video),
    ];

    private readonly IDebugLogEventStream? logEventStream;
    private readonly IDebugContext? debugContext;
    private readonly ConcurrentDictionary<string, Window> openWindows = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim showWindowGate = new(1, 1);
    private readonly ILogger logger;
    private readonly IAvaloniaBootstrapper bootstrapper;
    private readonly bool ownsBootstrapper;
    private int textEditorCounter;
    private bool disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="DebugWindowManager"/> class.
    /// </summary>
    public DebugWindowManager()
        : this(null, null, null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="DebugWindowManager"/> class.
    /// </summary>
    /// <param name="logger">The logger used for debug-window failures.</param>
    public DebugWindowManager(ILogger? logger)
        : this(logger, null, null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="DebugWindowManager"/> class.
    /// </summary>
    /// <param name="logEventStream">Optional stream for forwarding runtime log events to the log window.</param>
    public DebugWindowManager(IDebugLogEventStream? logEventStream)
        : this(null, logEventStream, null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="DebugWindowManager"/> class.
    /// </summary>
    /// <param name="logger">The logger used for debug-window failures.</param>
    /// <param name="logEventStream">Optional stream for forwarding runtime log events to the log window.</param>
    public DebugWindowManager(ILogger? logger, IDebugLogEventStream? logEventStream)
        : this(logger, logEventStream, null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="DebugWindowManager"/> class.
    /// </summary>
    /// <param name="logger">The logger used for debug-window failures.</param>
    /// <param name="logEventStream">Optional stream for forwarding runtime log events to the log window.</param>
    /// <param name="debugContext">
    /// Optional debug context. When present, an open video window reattaches after a profile reload.
    /// </param>
    public DebugWindowManager(ILogger? logger, IDebugLogEventStream? logEventStream, IDebugContext? debugContext)
        : this(logger, logEventStream, debugContext, bootstrapper: null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="DebugWindowManager"/> class.
    /// </summary>
    /// <param name="logger">The logger used for debug-window failures.</param>
    /// <param name="logEventStream">Optional stream for forwarding runtime log events to the log window.</param>
    /// <param name="debugContext">
    /// Optional debug context. When present, an open video window reattaches after a profile reload.
    /// </param>
    /// <param name="bootstrapper">
    /// Optional Avalonia host. Production resolution supplies the container singleton.
    /// When <see langword="null"/>, the manager creates and owns a bootstrapper for tests.
    /// </param>
    public DebugWindowManager(
        ILogger? logger,
        IDebugLogEventStream? logEventStream,
        IDebugContext? debugContext,
        IAvaloniaBootstrapper? bootstrapper)
    {
        this.logger = logger ?? Serilog.Core.Logger.None;
        this.logEventStream = logEventStream;
        this.debugContext = debugContext;
        this.ownsBootstrapper = bootstrapper is null;
        this.bootstrapper = bootstrapper ?? new AvaloniaBootstrapper(this.logger);
        if (this.debugContext is not null)
        {
            this.debugContext.MachineChanged += OnDebugMachineChanged;
        }
    }

    /// <inheritdoc />
    public bool IsAvaloniaRunning => this.bootstrapper.IsRunning;

    /// <inheritdoc />
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        if (this.debugContext is not null)
        {
            this.debugContext.MachineChanged -= OnDebugMachineChanged;
        }

        if (this.ownsBootstrapper)
        {
            this.bootstrapper.Dispose();
        }

        this.showWindowGate.Dispose();
        disposed = true;
    }

    /// <inheritdoc />
    public Task<bool> ShowWindowAsync(string windowType)
    {
        return this.ShowWindowAsync(windowType, null);
    }

    /// <inheritdoc />
    public async Task<bool> ShowWindowAsync(string windowType, object? context)
    {
        await this.showWindowGate.WaitAsync().ConfigureAwait(false);
        try
        {
            return await this.ShowWindowCoreAsync(windowType, context).ConfigureAwait(false);
        }
        finally
        {
            this.showWindowGate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<bool> CloseWindowAsync(string windowType)
    {
        await this.showWindowGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!this.openWindows.TryRemove(windowType, out var window))
            {
                return false;
            }

            await Dispatcher.UIThread.InvokeAsync(() => window.Close());
            return true;
        }
        finally
        {
            this.showWindowGate.Release();
        }
    }

    /// <inheritdoc />
    public bool IsWindowOpen(string windowType)
    {
        return this.openWindows.ContainsKey(windowType);
    }

    /// <inheritdoc />
    public bool TryGetVideoShaderOptions(out CrtShaderOptions options)
    {
        options = CrtShaderOptions.Off;
        if (!this.openWindows.TryGetValue("Video", out Window? window) || window is not VideoWindow videoWindow)
        {
            return false;
        }

        options = Dispatcher.UIThread.CheckAccess()
            ? videoWindow.ShaderOptions
            : Dispatcher.UIThread.InvokeAsync(() => videoWindow.ShaderOptions).GetAwaiter().GetResult();
        return true;
    }

    /// <inheritdoc />
    public bool TryGetVideoSurfaceOptions(out DisplaySurfaceOptions options)
    {
        options = DisplaySurfaceOptions.DefaultCrt;
        if (!this.openWindows.TryGetValue("Video", out Window? window) || window is not VideoWindow videoWindow)
        {
            return false;
        }

        options = Dispatcher.UIThread.CheckAccess()
            ? videoWindow.SurfaceOptions
            : Dispatcher.UIThread.InvokeAsync(() => videoWindow.SurfaceOptions).GetAwaiter().GetResult();
        return true;
    }

    /// <inheritdoc />
    public IEnumerable<string> GetAvailableWindowTypes()
    {
        return AvailableTypes;
    }

    /// <inheritdoc />
    public async Task CloseAllWindowsAsync()
    {
        await this.showWindowGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var windowsToClose = this.openWindows.Values.ToList();
            this.openWindows.Clear();

            foreach (var window in windowsToClose)
            {
                await Dispatcher.UIThread.InvokeAsync(() => window.Close());
            }
        }
        finally
        {
            this.showWindowGate.Release();
        }
    }

    private static CharacterPreviewWindow CreateCharacterPreviewWindow(object? context)
    {
        var window = new CharacterPreviewWindow();

        // If context is ICharacterRomProvider (e.g., IVideoDevice), set it on the window
        if (context is ICharacterRomProvider provider)
        {
            window.SetCharacterRomProvider(provider);
        }

        return window;
    }

    private static StatusMonitorWindow CreateStatusMonitorWindow(object? context)
    {
        var window = new StatusMonitorWindow();

        // If context is IMachine, create a stats provider for it
        if (context is IMachine machine)
        {
            var statsProvider = new MachineStatsProvider(machine);

            // Look for device extensions to register
            var clockDevice = machine.GetComponent<IClockDevice>();
            if (clockDevice != null)
            {
                var pocketWatchExtension = new PocketWatchStatusExtension(clockDevice);
                statsProvider.RegisterExtension(pocketWatchExtension);
            }

            // Register one extension per disk controller installed on the machine.
            // This surfaces motor / head / phase activity alongside the live
            // address-field stream parsed from each drive, mirroring the
            // text-mode `diskmon` command in the status window. The same
            // pattern can be extended for block-device controllers through
            // their own status extensions.
            var slotManager = machine.GetComponent<ISlotManager>();
            if (slotManager is not null)
            {
                for (var slot = 1; slot <= 7; slot++)
                {
                    if (slotManager.GetCard(slot) is IDiskController disk)
                    {
                        statsProvider.RegisterExtension(new DiskIIStatusExtension(disk, slot));
                    }
                }
            }

            window.SetStatsProvider(statsProvider);
        }

        return window;
    }

    private static TextEditorWindow CreateTextEditorWindow(object? context)
    {
        var window = new TextEditorWindow();

        // If context is a file path string, open the file
        if (context is string filePath && !string.IsNullOrWhiteSpace(filePath))
        {
            // Schedule the file open to happen after the window is shown
            _ = Dispatcher.UIThread.InvokeAsync(async () =>
            {
                await window.OpenFileAsync(filePath);
            });
        }

        return window;
    }

    private static void AttachVideoWindow(VideoWindow window, IMachine machine)
    {
        IVideoOutput[] outputs = machine.GetComponents<IVideoOutput>() is { } found
            ? [.. found]
            : [];
        window.AttachMachine(machine, outputs, machine.GetComponent<VideoProfileDefaults>());
    }

    /// <summary>
    /// Applies context data to an existing window.
    /// </summary>
    /// <param name="window">The window to apply context to.</param>
    /// <param name="context">The context data.</param>
    private static void ApplyContextToWindow(Window window, object? context)
    {
        if (window is VideoWindow videoWindow)
        {
            var machine = ResolveMachineFromContext(context);
            if (machine is not null)
            {
                AttachVideoWindow(videoWindow, machine);
            }

            ApplyVideoWindowContext(videoWindow, context);
        }
    }

    private static void ApplyVideoWindowContext(VideoWindow window, object? context)
    {
        if (context is not VideoWindowContext videoContext)
        {
            return;
        }

        // Apply scale if specified
        if (videoContext.Scale.HasValue)
        {
            window.Scale = videoContext.Scale.Value;
        }

        // Apply monitor id if specified
        if (!string.IsNullOrEmpty(videoContext.ColorMode))
        {
            window.ColorMode = videoContext.ColorMode;
        }

        if (videoContext.NtscDecoder is { } decoder)
        {
            window.SetNtscDecoder(decoder);
        }

        if (videoContext.NtscMonochromeTextLines is { } crispText)
        {
            window.SetNtscMonochromeTextLines(crispText);
        }

        if (videoContext.NtscCrispLoRes is { } crispLoRes)
        {
            window.SetNtscCrispLoRes(crispLoRes);
        }

        if (videoContext.RgbHiResDecode is { } hiResDecode)
        {
            window.SetRgbHiResDecode(hiResDecode);
        }

        if (videoContext.MonochromeMode is { } monochromeMode)
        {
            window.SetMonochromeMode(monochromeMode);
        }

        if (videoContext.MonochromeTextLines is { } monochromeText)
        {
            window.SetMonochromeTextLines(monochromeText);
        }

        if (videoContext.SurfaceKind is { } surfaceKind)
        {
            window.SetSurfaceKind(surfaceKind);
        }

        if (videoContext.SurfaceScanlineGaps is { } scanlineGaps)
        {
            window.SetSurfaceScanlineGaps(scanlineGaps);
        }

        if (videoContext.SurfacePhosphorSoftening is { } phosphorSoftening)
        {
            window.SetSurfacePhosphorSoftening(phosphorSoftening);
        }

        if (videoContext.SurfaceBrightnessPercent is { } brightnessPercent)
        {
            window.SetSurfaceBrightnessPercent(brightnessPercent);
        }

        if (videoContext.SurfaceContrastPercent is { } contrastPercent)
        {
            window.SetSurfaceContrastPercent(contrastPercent);
        }

        if (videoContext.SurfaceSharpnessPercent is { } sharpnessPercent)
        {
            window.SetSurfaceSharpnessPercent(sharpnessPercent);
        }

        if (videoContext.SurfaceSaturationPercent is { } saturationPercent)
        {
            window.SetSurfaceSaturationPercent(saturationPercent);
        }

        if (videoContext.SurfaceTintPercent is { } tintPercent)
        {
            window.SetSurfaceTintPercent(tintPercent);
        }

        if (videoContext.SurfaceGammaPercent is { } gammaPercent)
        {
            window.SetSurfaceGammaPercent(gammaPercent);
        }

        if (videoContext.SurfaceColorTemperaturePercent is { } temperaturePercent)
        {
            window.SetSurfaceColorTemperaturePercent(temperaturePercent);
        }

        if (videoContext.CrtPreset is { } crtPreset)
        {
            window.SetShaderPreset(crtPreset);
        }

        if (videoContext.CrtGlowPercent is { } glowPercent)
        {
            window.SetShaderGlowPercent(glowPercent);
        }

        if (videoContext.CrtCurvaturePercent is { } curvaturePercent)
        {
            window.SetShaderCurvaturePercent(curvaturePercent);
        }

        if (videoContext.CrtMaskPercent is { } maskPercent)
        {
            window.SetShaderMaskPercent(maskPercent);
        }

        if (videoContext.CrtMaskStyle is { } maskStyle)
        {
            window.SetShaderMaskStyle(maskStyle);
        }

        // Toggle or set FPS display
        if (videoContext.ToggleFps)
        {
            window.ShowFps = videoContext.ShowFps ?? !window.ShowFps;
        }
        else if (videoContext.ShowFps.HasValue)
        {
            window.ShowFps = videoContext.ShowFps.Value;
        }

        // Force refresh if requested
        if (videoContext.ForceRefresh)
        {
            window.ForceRedraw();
        }
    }

    private static IMachine? ResolveMachineFromContext(object? context)
    {
        return context switch
        {
            IMachine machine => machine,
            VideoWindowContext { Machine: not null } videoContext => videoContext.Machine,
            _ => null,
        };
    }

    private static ScheduleMonitorWindow CreateScheduleMonitorWindow(object? context)
    {
        var window = new ScheduleMonitorWindow();

        // If context is IMachine, set it on the window for scheduler access
        if (context is IMachine machine)
        {
            window.SetMachine(machine);
        }

        return window;
    }

    private static TrapMonitorWindow CreateTrapMonitorWindow(object? context)
    {
        var window = new TrapMonitorWindow();

        // If context is IMachine, set it on the window for trap registry access
        if (context is IMachine machine)
        {
            window.SetMachine(machine);
        }

        return window;
    }

    private GlyphEditorWindow CreateGlyphEditorWindow(object? context)
    {
        if (context is ICharacterDevice characterDevice)
        {
            return GlyphEditorWindow.Create(characterDevice, this.logger);
        }

        return GlyphEditorWindow.Create(this.logger);
    }

    private VideoWindow CreateVideoWindow(object? context)
    {
        var window = new VideoWindow(this.logger);

        // If context provides a machine, attach it to the window.
        var machine = ResolveMachineFromContext(context);
        if (machine is not null)
        {
            AttachVideoWindow(window, machine);
        }

        // Apply VideoWindowContext settings if provided
        ApplyVideoWindowContext(window, context);

        return window;
    }

    private void OnDebugMachineChanged(IMachine? machine)
    {
        if (disposed)
        {
            return;
        }

        if (!this.openWindows.TryGetValue("Video", out Window? window) || window is not VideoWindow videoWindow)
        {
            return;
        }

        _ = Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (machine is null)
            {
                videoWindow.DetachMachine();
                return;
            }

            AttachVideoWindow(videoWindow, machine);
        });
    }

    private LogWindow CreateLogWindow()
    {
        return new LogWindow(this.logEventStream);
    }

    /// <summary>
    /// Shows a new text editor window, allowing multiple instances.
    /// </summary>
    /// <param name="context">Optional file path to open.</param>
    /// <returns>True if the window was shown; otherwise, false.</returns>
    private async Task<bool> ShowTextEditorWindowAsync(object? context)
    {
        var windowId = $"TextEditor_{Interlocked.Increment(ref this.textEditorCounter)}";

        var window = await Dispatcher.UIThread.InvokeAsync(() => CreateTextEditorWindow(context));
        if (window is null)
        {
            return false;
        }

        // Track the window and handle its closing
        this.openWindows[windowId] = window;
        window.Closed += (_, _) => this.openWindows.TryRemove(windowId, out _);

        // Show the window
        await Dispatcher.UIThread.InvokeAsync(() => window.Show());
        return true;
    }

    private async Task<bool> ShowWindowCoreAsync(string windowType, object? context)
    {
        // Ensure Avalonia is initialized
        this.bootstrapper.EnsureInitialized();

        if (!this.IsAvaloniaRunning)
        {
            return false;
        }

        // TextEditor windows support multiple instances
        if (windowType.Equals("TextEditor", StringComparison.OrdinalIgnoreCase))
        {
            return await this.ShowTextEditorWindowAsync(context);
        }

        // If window is already open, apply context and bring it to front
        if (this.openWindows.TryGetValue(windowType, out var existingWindow))
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                // Apply context to existing window
                ApplyContextToWindow(existingWindow, context);

                existingWindow.Activate();
                if (existingWindow.WindowState == WindowState.Minimized)
                {
                    existingWindow.WindowState = WindowState.Normal;
                }
            });
            return true;
        }

        // Create the window on the UI thread
        var window = await Dispatcher.UIThread.InvokeAsync(() => this.CreateWindow(windowType, context));
        if (window is null)
        {
            return false;
        }

        // Track the window and handle its closing
        this.openWindows[windowType] = window;
        window.Closed += (_, _) => this.openWindows.TryRemove(windowType, out _);

        // Show the window
        await Dispatcher.UIThread.InvokeAsync(() => window.Show());
        return true;
    }

    /// <summary>
    /// Creates a window of the specified type.
    /// </summary>
    /// <param name="windowType">The type of window to create.</param>
    /// <param name="context">Optional context data to pass to the window.</param>
    /// <returns>The created window, or null if the type is not supported.</returns>
    /// <remarks>
    /// This method must be called on the Avalonia UI thread.
    /// </remarks>
    private Window? CreateWindow(string windowType, object? context)
    {
        return windowType.ToUpperInvariant() switch
        {
            "ABOUT" => new AboutWindow(),
            "CHARACTERPREVIEW" => CreateCharacterPreviewWindow(context),
            "GLYPHEDITOR" => this.CreateGlyphEditorWindow(context),
            "LOG" => this.CreateLogWindow(),
            "SCHEDULEMONITOR" => CreateScheduleMonitorWindow(context),
            "STATUSMONITOR" => CreateStatusMonitorWindow(context),
            "TEXTEDITOR" => CreateTextEditorWindow(context),
            "TRAPMONITOR" => CreateTrapMonitorWindow(context),
            "VIDEO" => CreateVideoWindow(context),
            _ => null,
        };
    }
}