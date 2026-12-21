// <copyright file="VideoWindow.axaml.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.UI.Views;

using System.Diagnostics;
using System.Runtime.CompilerServices;

using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;
using BadMango.Emulator.Rendering;

using Serilog;

using EmulatorKeyboardDevice = BadMango.Emulator.Devices.Interfaces.IKeyboardDevice;

/// <summary>
/// Video display window for the debugger console.
/// </summary>
/// <remarks>
/// <para>
/// This window presents frames leased from a machine <see cref="IVideoOutput"/> through a
/// compatible frame provider. It keeps no references to the video device, character device,
/// RAM, or character ROM.
/// </para>
/// <para>
/// The window captures keyboard input and forwards it to the emulated
/// keyboard device according to the Keyboard Mapping Specification.
/// </para>
/// <para>
/// Apple key mappings:
/// <list type="bullet">
/// <item><description>Left Alt → Open Apple (PB0 at $C061)</description></item>
/// <item><description>Right Alt → Closed Apple (PB1 at $C062)</description></item>
/// </list>
/// </para>
/// </remarks>
public partial class VideoWindow : Window
{
    /// <summary>
    /// Canonical framebuffer width in pixels.
    /// </summary>
    private const int CanonicalWidth = 560;

    /// <summary>
    /// Canonical framebuffer height in pixels.
    /// </summary>
    private const int CanonicalHeight = 384;

    private const int MinScale = 1;
    private const int MaxScale = 4;
    private const int DefaultScale = 2;
    private const int WindowChromeWidth = 20;
    private const int WindowChromeHeight = 40;
    private const int MenuBarHeight = 28;
    private const uint BlankPixel = DisplayColors.Black;
    private const string GreenscaleMonitorId = "greenscale";
    private const string AmberscaleMonitorId = "amberscale";
    private const string GreyscaleMonitorId = "greyscale";
    private const string NtscMonitorId = "ntsc";

    private readonly ILogger logger;
    private readonly DispatcherTimer fpsTimer;
    private readonly Stopwatch fpsStopwatch;
    private readonly HashSet<KeyboardKey> heldHostKeys = [];
    private readonly HashSet<KeyboardKey> heldLegacyKeys = [];
    private readonly Action<ulong> frameReadyHandler;
    private readonly CompatibleMonitorsVisitor compatibleMonitorsVisitor = new();
    private readonly AcquireFrameVisitor acquireFrameVisitor = new();

    private PixelBuffer pixelBuffer;
    private IMachine? machine;
    private IVideoOutput[] outputs = [];
    private VideoProfileDefaults? profileDefaults;
    private IVideoOutput? selectedOutput;
    private IKeyboardInput? keyboardInput;
    private EmulatorKeyboardDevice? keyboardDevice;
    private string? selectedOutputName;
    private string? selectedMonitorId;
    private int presentPending;
    private volatile bool machineIsOff;
    private volatile bool isClosed;

    private int scale = DefaultScale;
    private bool showFps;
    private DisplayColorMode colorMode = DisplayColorMode.Color;
    private int frameCount;
    private int frameReadyCount;
    private int uiFrameCount;
    private ulong lastPresentedSequence;
    private double lastFps;
    private string attachmentDiagnostic = "ATT detached";

    // Track Left/Right Alt state separately since Avalonia's KeyModifiers.Alt doesn't distinguish
    private bool leftAltPressed;
    private bool rightAltPressed;
    private bool capsLockActive;
    private bool capsLockPressed;

    /// <summary>
    /// Initializes a new instance of the <see cref="VideoWindow"/> class.
    /// </summary>
    public VideoWindow()
        : this(null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="VideoWindow"/> class.
    /// </summary>
    /// <param name="logger">The logger to use for video-window errors.</param>
    public VideoWindow(ILogger? logger)
    {
        this.logger = logger ?? Serilog.Core.Logger.None;
        frameReadyHandler = OnFrameReady;

        InitializeComponent();

        pixelBuffer = new PixelBuffer(CanonicalWidth, CanonicalHeight);
        fpsStopwatch = new Stopwatch();

        VideoImage.Source = pixelBuffer.Bitmap;

        fpsTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(1),
        };
        fpsTimer.Tick += OnFpsTimer;

        Opened += OnWindowOpened;
        Closed += OnWindowClosed;
        Activated += OnWindowActivated;
        Deactivated += OnWindowDeactivated;
        GotFocus += OnWindowGotFocus;
        LostFocus += OnWindowLostFocus;
    }

    /// <summary>
    /// Gets or sets the display scale factor.
    /// </summary>
    /// <value>The integer scale factor (1-4). Default is 2.</value>
    public int Scale
    {
        get => scale;
        set
        {
            if (value < MinScale || value > MaxScale)
            {
                throw new ArgumentOutOfRangeException(nameof(value), "Scale must be between 1 and 4.");
            }

            scale = value;
            UpdateWindowSize();
            ForceRedraw();
        }
    }

    /// <summary>
    /// Gets or sets a value indicating whether FPS display is shown.
    /// </summary>
    public bool ShowFps
    {
        get => showFps;
        set
        {
            showFps = value;
            FpsDisplay.IsVisible = value;
        }
    }

    /// <summary>
    /// Gets or sets the display color mode.
    /// </summary>
    /// <value>The color mode (Green, Amber, White, or Color). Default is Color.</value>
    /// <remarks>
    /// Setting this value selects the matching monitor: green → greenscale, amber → amberscale,
    /// white → greyscale, color → ntsc.
    /// </remarks>
    public DisplayColorMode ColorMode
    {
        get => colorMode;
        set
        {
            colorMode = value;
            SelectMonitor(MonitorIdForColorMode(value));
        }
    }

    /// <summary>
    /// Dispatcher priority used to marshal FrameReady presents onto the UI thread.
    /// </summary>
    /// <remarks>
    /// Avalonia 12.1.5 introduced a dedicated render-priority band
    /// (<c>UiThreadRender</c> / <c>AfterRender</c> / <c>BeforeRender</c>).
    /// Posting at <see cref="DispatcherPriority.Render"/> was observed to leave
    /// <c>PresentPendingFrame</c> unrun (FPS overlay stuck at 0.0 from the Background
    /// timer) while the CPU, disk, and speaker kept running. <see cref="DispatcherPriority.Normal"/>
    /// is processed on a regular dispatcher pump. The frame still presents via
    /// <c>InvalidateVisual</c> after <see cref="PixelBuffer.CopyFrom"/>.
    /// </remarks>
    internal static DispatcherPriority VBlankUiPriority { get; } = DispatcherPriority.Normal;

    /// <summary>
    /// Gets the selected output name, or <see langword="null"/> when none is selected.
    /// </summary>
    internal string? SelectedOutputName => selectedOutputName;

    /// <summary>
    /// Gets the selected monitor id, or <see langword="null"/> when none is selected.
    /// </summary>
    internal string? SelectedMonitorId => selectedMonitorId;

    /// <summary>
    /// Gets the output names currently listed in the Output menu.
    /// </summary>
    internal IReadOnlyList<string> OutputMenuNames => ReadMenuHeaders(OutputMenu);

    /// <summary>
    /// Gets the monitor ids currently listed in the Monitor menu.
    /// </summary>
    internal IReadOnlyList<string> MonitorMenuIds => ReadMenuTags(MonitorMenu);

    /// <summary>
    /// Attaches the video window to a machine instance.
    /// </summary>
    /// <param name="machine">The machine to attach to.</param>
    /// <remarks>
    /// Resolves the machine's outputs and profile defaults, then attaches keyboard input.
    /// A reload keeps the previously selected output and monitor when they remain available.
    /// </remarks>
    public void AttachMachine(IMachine machine)
    {
        ArgumentNullException.ThrowIfNull(machine);
        IVideoOutput[] machineOutputs = machine.GetComponents<IVideoOutput>() is { } found
            ? [.. found]
            : [];
        AttachMachine(machine, machineOutputs, machine.GetComponent<VideoProfileDefaults>());
    }

    /// <summary>
    /// Attaches the video window to a machine and the outputs the window manager resolved.
    /// </summary>
    /// <param name="machine">The machine to attach to.</param>
    /// <param name="machineOutputs">The machine's video outputs.</param>
    /// <param name="defaults">The profile defaults, or <see langword="null"/> when the machine has no video device.</param>
    public void AttachMachine(
        IMachine machine,
        IReadOnlyList<IVideoOutput> machineOutputs,
        VideoProfileDefaults? defaults)
    {
        ArgumentNullException.ThrowIfNull(machine);
        ArgumentNullException.ThrowIfNull(machineOutputs);
        if (isClosed)
        {
            return;
        }

        IVideoOutput? previousOutput = selectedOutput;
        string? keptOutputName = selectedOutputName;
        string? keptMonitorId = selectedMonitorId;
        bool keepSelection = keptOutputName is not null || keptMonitorId is not null;

        DetachMachine();

        this.machine = machine;
        outputs = [.. machineOutputs];
        profileDefaults = defaults;
        keyboardInput = machine.GetComponent<IKeyboardInput>();
        keyboardDevice = machine.GetComponent<EmulatorKeyboardDevice>();

        this.machine.StateChanged += OnMachineStateChanged;
        machineIsOff = this.machine.State == MachineState.Off;

        ResolveSelection(keepSelection, keptOutputName, keptMonitorId);
        RebuildMenus();
        SubscribeSelectedOutput();

        attachmentDiagnostic = CreateAttachmentDiagnostic(previousOutput, selectedOutput);

        if (machineIsOff || selectedOutput is null)
        {
            BlankDisplay();
            return;
        }

        selectedOutput.RequestFrame();
        PresentLatestFrame();
    }

    /// <summary>
    /// Detaches the video window from the current machine.
    /// </summary>
    public void DetachMachine()
    {
        UnsubscribeSelectedOutput();

        if (machine is not null)
        {
            machine.StateChanged -= OnMachineStateChanged;
        }

        machine = null;
        outputs = [];
        profileDefaults = null;
        selectedOutput = null;
        keyboardInput = null;
        keyboardDevice = null;
        heldHostKeys.Clear();
        heldLegacyKeys.Clear();
        machineIsOff = false;
        Interlocked.Exchange(ref presentPending, 0);
        attachmentDiagnostic = "ATT detached";
        RebuildMenus();
    }

    /// <summary>
    /// Forces an immediate redraw of the video display.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Calls <see cref="IVideoOutput.RequestFrame"/> on the selected output, then presents
    /// the latest frame.
    /// </para>
    /// <para>
    /// When already on the UI thread (for example <c>video refresh</c>, which calls
    /// this from inside <c>Dispatcher.UIThread.InvokeAsync</c>), the request and
    /// present run inline. Off the UI thread the work is marshaled with
    /// <c>InvokeAsync</c>.
    /// </para>
    /// </remarks>
    public void ForceRedraw()
    {
        if (isClosed)
        {
            return;
        }

        if (machineIsOff)
        {
            BlankDisplay();
            return;
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            RequestAndPresent();
            return;
        }

        _ = Dispatcher.UIThread.InvokeAsync(RequestAndPresent);
    }

    /// <summary>
    /// Selects an output by name and re-presents the latest frame.
    /// </summary>
    /// <param name="outputName">The output <see cref="IVideoOutput.Name"/>.</param>
    internal void SelectOutput(string outputName)
    {
        ArgumentException.ThrowIfNullOrEmpty(outputName);
        if (isClosed)
        {
            return;
        }

        IVideoOutput? match = FindOutput(outputName);
        if (match is null)
        {
            return;
        }

        if (!ReferenceEquals(selectedOutput, match))
        {
            UnsubscribeSelectedOutput();
            selectedOutput = match;
            selectedOutputName = match.Name;
            SubscribeSelectedOutput();
        }

        EnsureCompatibleMonitor();
        RebuildMenus();
        PresentLatestFrame();
    }

    /// <summary>
    /// Selects a monitor by provider id and re-presents the latest frame.
    /// </summary>
    /// <param name="monitorId">The provider id, such as <c>ntsc</c>.</param>
    internal void SelectMonitor(string monitorId)
    {
        ArgumentException.ThrowIfNullOrEmpty(monitorId);
        if (isClosed)
        {
            return;
        }

        if (!IsMonitorCompatible(monitorId))
        {
            return;
        }

        selectedMonitorId = monitorId;
        colorMode = ColorModeForMonitor(monitorId);
        RebuildMenus();
        PresentLatestFrame();
    }

    /// <inheritdoc/>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        HandleHostKeyDown(e.Key, e.KeyModifiers, out bool handled);
        e.Handled = handled;
    }

    /// <inheritdoc/>
    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        HandleHostKeyUp(e.Key, e.KeyModifiers, out bool handled);
        e.Handled = handled;
    }

    private static DisplayColorMode ColorModeForMonitor(string monitorId) =>
        monitorId switch
        {
            GreenscaleMonitorId => DisplayColorMode.Green,
            AmberscaleMonitorId => DisplayColorMode.Amber,
            GreyscaleMonitorId => DisplayColorMode.White,
            _ => DisplayColorMode.Color,
        };

    private static string MonitorIdForColorMode(DisplayColorMode mode) =>
        mode switch
        {
            DisplayColorMode.Green => GreenscaleMonitorId,
            DisplayColorMode.Amber => AmberscaleMonitorId,
            DisplayColorMode.White => GreyscaleMonitorId,
            _ => NtscMonitorId,
        };

    private static IReadOnlyList<string> ReadMenuHeaders(MenuItem menu)
    {
        List<string> names = [];
        foreach (object? item in menu.Items)
        {
            if (item is MenuItem menuItem && menuItem.Header is string header)
            {
                names.Add(header);
            }
        }

        return names;
    }

    private static IReadOnlyList<string> ReadMenuTags(MenuItem menu)
    {
        List<string> ids = [];
        foreach (object? item in menu.Items)
        {
            if (item is MenuItem menuItem && menuItem.Tag is string id)
            {
                ids.Add(id);
            }
        }

        return ids;
    }

    private void HandleHostKeyDown(Key key, KeyModifiers modifiers, out bool handled)
    {
        handled = false;

        if (keyboardInput is null && keyboardDevice is null)
        {
            logger.Debug("Dropped key-down {Key}: no keyboard device attached.", key);
            return;
        }

        UpdateTrackedModifierState(key, modifiers, isKeyDown: true);

        KeyboardKey keyboardKey = MapToKeyboardKey(key);
        if (keyboardKey == KeyboardKey.None)
        {
            logger.Debug("Dropped key-down {Key}: no keyboard mapping.", key);
            return;
        }

        KeyboardModifiers keyboardModifiers = BuildKeyboardModifiers(modifiers);
        keyboardDevice?.SetModifiers(keyboardModifiers);

        if (keyboardInput is not null)
        {
            keyboardInput.KeyDown(keyboardKey, keyboardModifiers);
            heldHostKeys.Add(keyboardKey);
        }
        else if (TranslateKey(key, modifiers, capsLockActive) is byte keyCode)
        {
            keyboardDevice?.KeyDown(keyCode);
            heldLegacyKeys.Add(keyboardKey);
        }

        handled = true;
    }

    private void HandleHostKeyUp(Key key, KeyModifiers modifiers, out bool handled)
    {
        handled = false;

        if (keyboardInput is null && keyboardDevice is null)
        {
            logger.Debug("Dropped key-up {Key}: no keyboard device attached.", key);
            return;
        }

        UpdateTrackedModifierState(key, modifiers, isKeyDown: false);

        KeyboardKey keyboardKey = MapToKeyboardKey(key);
        if (keyboardKey == KeyboardKey.None)
        {
            logger.Debug("Dropped key-up {Key}: no keyboard mapping.", key);
            return;
        }

        KeyboardModifiers keyboardModifiers = BuildKeyboardModifiers(modifiers);
        keyboardDevice?.SetModifiers(keyboardModifiers);

        if (keyboardInput is not null)
        {
            keyboardInput.KeyUp(keyboardKey, keyboardModifiers);
            heldHostKeys.Remove(keyboardKey);
        }
        else
        {
            keyboardDevice?.KeyUp();
            heldLegacyKeys.Remove(keyboardKey);
        }

        handled = true;
    }

    private void RefreshHostModifierState(KeyModifiers hostModifiers)
    {
        leftAltPressed = false;
        rightAltPressed = false;
        capsLockPressed = false;
        capsLockActive = false;
        UpdateTrackedModifierState(null, hostModifiers, isKeyDown: false);
        keyboardDevice?.SetModifiers(BuildKeyboardModifiers(hostModifiers));
    }

    private void OnWindowActivated(object? sender, EventArgs e)
    {
        logger.Debug("Video window activated.");
        RefreshHostModifierState(KeyModifiers.None);
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        logger.Debug("Video window deactivated.");
        ClearLiveKeyboardState();
    }

    private void OnWindowGotFocus(object? sender, FocusChangedEventArgs e)
    {
        logger.Debug("Video window got keyboard focus.");
        RefreshHostModifierState(e.KeyModifiers);
    }

    private void OnWindowLostFocus(object? sender, object e)
    {
        logger.Debug("Video window lost keyboard focus.");
        ClearLiveKeyboardState();
    }

    private bool IsCriticalException(Exception ex)
    {
        return ex is OutOfMemoryException
            or AccessViolationException
            or InvalidProgramException
            or BadImageFormatException;
    }

    /// <summary>
    /// Maps an Avalonia key to the shared <see cref="KeyboardKey"/> value it represents.
    /// </summary>
    /// <param name="key">The Avalonia key code.</param>
    /// <returns>The shared <see cref="KeyboardKey"/> value, or <see cref="KeyboardKey.None"/> if the key has no equivalent.</returns>
    private KeyboardKey MapToKeyboardKey(Key key)
    {
        if (key is >= Key.A and <= Key.Z)
        {
            return KeyboardKey.A + (key - Key.A);
        }

        if (key is >= Key.D0 and <= Key.D9)
        {
            return KeyboardKey.D0 + (key - Key.D0);
        }

        return key switch
        {
            Key.OemMinus => KeyboardKey.Minus,
            Key.OemPlus => KeyboardKey.Equals,
            Key.OemOpenBrackets => KeyboardKey.OpenBracket,
            Key.OemCloseBrackets => KeyboardKey.CloseBracket,
            Key.OemBackslash or Key.OemPipe => KeyboardKey.Backslash,
            Key.OemSemicolon => KeyboardKey.Semicolon,
            Key.OemQuotes => KeyboardKey.Quote,
            Key.OemComma => KeyboardKey.Comma,
            Key.OemPeriod => KeyboardKey.Period,
            Key.OemQuestion => KeyboardKey.Slash,
            Key.OemTilde => KeyboardKey.Backtick,
            Key.Space => KeyboardKey.Space,
            Key.Return => KeyboardKey.Return,
            Key.Tab => KeyboardKey.Tab,
            Key.Escape => KeyboardKey.Escape,
            Key.Back => KeyboardKey.Backspace,
            Key.Delete => KeyboardKey.ForwardDelete,
            Key.Left => KeyboardKey.Left,
            Key.Right => KeyboardKey.Right,
            Key.Up => KeyboardKey.Up,
            Key.Down => KeyboardKey.Down,
            Key.LeftShift => KeyboardKey.LeftShift,
            Key.RightShift => KeyboardKey.RightShift,
            Key.LeftCtrl => KeyboardKey.LeftControl,
            Key.RightCtrl => KeyboardKey.RightControl,
            Key.LeftAlt => KeyboardKey.LeftOption,
            Key.RightAlt => KeyboardKey.RightOption,
            Key.CapsLock => KeyboardKey.CapsLock,
            _ => KeyboardKey.None,
        };
    }

    /// <summary>
    /// Translates an Avalonia key press into the attached keyboard's key code.
    /// </summary>
    /// <param name="key">The Avalonia key code.</param>
    /// <param name="modifiers">The active Avalonia key modifiers.</param>
    /// <param name="capsLock">Whether Caps Lock is active.</param>
    /// <returns>The key code, or <see langword="null"/> if the key produces no code.</returns>
    private byte? TranslateKey(Key key, KeyModifiers modifiers, bool capsLock)
    {
        if (keyboardDevice is null)
        {
            return null;
        }

        KeyboardKey keyboardKey = MapToKeyboardKey(key);
        if (keyboardKey == KeyboardKey.None)
        {
            return null;
        }

        var keyboardModifiers = KeyboardModifiers.None;
        if (modifiers.HasFlag(KeyModifiers.Shift))
        {
            keyboardModifiers |= KeyboardModifiers.Shift;
        }

        if (modifiers.HasFlag(KeyModifiers.Control))
        {
            keyboardModifiers |= KeyboardModifiers.Control;
        }

        if (capsLock)
        {
            keyboardModifiers |= KeyboardModifiers.CapsLock;
        }

        return keyboardDevice.Translator.Translate(keyboardKey, keyboardModifiers);
    }

    private void OnWindowOpened(object? sender, EventArgs e)
    {
        UpdateWindowSize();
        fpsStopwatch.Start();
        fpsTimer.Start();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        isClosed = true;
        UnsubscribeSelectedOutput();
        DetachMachine();
        fpsTimer.Stop();
        fpsStopwatch.Stop();
        pixelBuffer.Dispose();
    }

    /// <summary>
    /// Coalesces <see cref="IVideoOutput.FrameReady"/> onto the UI thread.
    /// </summary>
    /// <param name="sequence">The published sequence. Unused; the present path acquires the latest frame.</param>
    private void OnFrameReady(ulong sequence)
    {
        _ = sequence;
        if (isClosed || machineIsOff)
        {
            return;
        }

        Interlocked.Increment(ref frameReadyCount);

        if (Interlocked.CompareExchange(ref presentPending, 1, 0) == 0)
        {
            Dispatcher.UIThread.InvokeAsync(PresentPendingFrame, VBlankUiPriority);
        }
    }

    /// <summary>
    /// Presents the latest leased frame on the UI thread.
    /// </summary>
    private void PresentPendingFrame()
    {
        Interlocked.Exchange(ref presentPending, 0);
        if (isClosed)
        {
            return;
        }

        if (machineIsOff)
        {
            RenderBlankFrame();
            return;
        }

        try
        {
            PresentLatestFrame();
        }
        catch (Exception ex) when (!IsCriticalException(ex))
        {
            logger.Error(ex, "Video window failed to present a FrameReady frame");
        }
        finally
        {
            uiFrameCount++;
        }
    }

    private void RequestAndPresent()
    {
        if (isClosed)
        {
            return;
        }

        try
        {
            selectedOutput?.RequestFrame();
            PresentLatestFrame();
        }
        catch (Exception ex)
        {
            logger.Error(ex, "Video window redraw failed");
            throw;
        }
    }

    private void OnFpsTimer(object? sender, EventArgs e)
    {
        if (fpsStopwatch.ElapsedMilliseconds >= 1000)
        {
            UpdateFpsDisplay(fpsStopwatch.ElapsedMilliseconds / 1000.0);
            fpsStopwatch.Restart();
        }
    }

    /// <summary>
    /// Updates FPS overlay values using presented sequences and FrameReady/UI counters.
    /// </summary>
    /// <param name="elapsedSeconds">The elapsed interval in seconds.</param>
    private void UpdateFpsDisplay(double elapsedSeconds)
    {
        if (elapsedSeconds <= 0)
        {
            return;
        }

        lastFps = frameCount / elapsedSeconds;
        var readyFrames = Interlocked.Exchange(ref frameReadyCount, 0);
        var readyRate = (int)Math.Round(readyFrames / elapsedSeconds, MidpointRounding.AwayFromZero);
        var uiFrameRate = (int)Math.Round(uiFrameCount / elapsedSeconds, MidpointRounding.AwayFromZero);
        FpsDisplay.Text = $"{lastFps:F1} FPS  vb:{readyRate} ui:{uiFrameRate} {attachmentDiagnostic}";
        frameCount = 0;
        uiFrameCount = 0;
    }

    private void PresentLatestFrame()
    {
        if (isClosed)
        {
            return;
        }

        if (machineIsOff || selectedOutput is null || selectedMonitorId is null)
        {
            RenderBlankFrame();
            return;
        }

        acquireFrameVisitor.MonitorId = selectedMonitorId;
        if (!selectedOutput.Accept(acquireFrameVisitor))
        {
            return;
        }

        VideoFrame frame = acquireFrameVisitor.Frame;
        try
        {
            EnsurePixelBuffer(frame.Info.Width, frame.Info.Height);
            pixelBuffer.CopyFrom(frame);
            VideoImage.InvalidateVisual();
            if (frame.Info.Sequence != lastPresentedSequence)
            {
                lastPresentedSequence = frame.Info.Sequence;
                frameCount++;
            }
        }
        finally
        {
            frame.Dispose();
        }
    }

    private void OnMachineStateChanged(MachineState newState)
    {
        if (isClosed)
        {
            return;
        }

        machineIsOff = newState == MachineState.Off;
        if (machineIsOff)
        {
            BlankDisplay();
            return;
        }

        ForceRedraw();
    }

    private void BlankDisplay()
    {
        if (isClosed)
        {
            return;
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            RenderBlankFrame();
            return;
        }

        _ = Dispatcher.UIThread.InvokeAsync(RenderBlankFrame);
    }

    private void RenderBlankFrame()
    {
        if (isClosed)
        {
            return;
        }

        pixelBuffer.Fill(BlankPixel);
        pixelBuffer.Commit();
        VideoImage.InvalidateVisual();
        lastPresentedSequence = 0;
    }

    private void UpdateWindowSize()
    {
        int width = CanonicalWidth * scale;
        int height = CanonicalHeight * scale;

        Width = width + WindowChromeWidth;
        Height = height + WindowChromeHeight + MenuBarHeight;

        VideoImage.Width = width;
        VideoImage.Height = height;
    }

    private void UpdateTrackedModifierState(Key? key, KeyModifiers modifiers, bool isKeyDown)
    {
        if (key == Key.LeftAlt)
        {
            leftAltPressed = isKeyDown;
            return;
        }
        else if (key == Key.RightAlt)
        {
            rightAltPressed = isKeyDown;
            return;
        }
        else if (key == Key.CapsLock)
        {
            if (isKeyDown)
            {
                if (!capsLockPressed)
                {
                    capsLockActive = !capsLockActive;
                }

                capsLockPressed = true;
            }
            else
            {
                capsLockPressed = false;
            }

            return;
        }

        if (!modifiers.HasFlag(KeyModifiers.Alt))
        {
            leftAltPressed = false;
            rightAltPressed = false;
        }
    }

    private KeyboardModifiers BuildKeyboardModifiers(KeyModifiers modifiers)
    {
        var keyboardModifiers = KeyboardModifiers.None;

        if (modifiers.HasFlag(KeyModifiers.Shift))
        {
            keyboardModifiers |= KeyboardModifiers.Shift;
        }

        if (modifiers.HasFlag(KeyModifiers.Control))
        {
            keyboardModifiers |= KeyboardModifiers.Control;
        }

        // Left Alt → Open Apple (PB0)
        // Right Alt → Closed Apple (PB1)
        // Use our tracked state since Avalonia's KeyModifiers.Alt doesn't distinguish left/right
        if (leftAltPressed)
        {
            keyboardModifiers |= KeyboardModifiers.OpenApple;
        }

        if (rightAltPressed)
        {
            keyboardModifiers |= KeyboardModifiers.ClosedApple;
        }

        // Track Caps Lock state
        if (capsLockActive)
        {
            keyboardModifiers |= KeyboardModifiers.CapsLock;
        }

        return keyboardModifiers;
    }

    private void ClearLiveKeyboardState()
    {
        capsLockActive = false;
        capsLockPressed = false;
        leftAltPressed = false;
        rightAltPressed = false;
        keyboardDevice?.SetModifiers(KeyboardModifiers.None);

        if (keyboardInput is not null)
        {
            foreach (KeyboardKey key in heldHostKeys)
            {
                keyboardInput.KeyUp(key, KeyboardModifiers.None);
            }
        }

        heldHostKeys.Clear();

        // KeyDown(ascii) is tracked here because that path does not fill heldHostKeys.
        if (heldLegacyKeys.Count > 0)
        {
            keyboardDevice?.KeyUp();
            heldLegacyKeys.Clear();
        }
    }

    private string CreateAttachmentDiagnostic(IVideoOutput? previousOutput, IVideoOutput? currentOutput)
    {
        int windowId = RuntimeHelpers.GetHashCode(this);
        int outputId = currentOutput is null ? 0 : RuntimeHelpers.GetHashCode(currentOutput);
        bool hasOutput = currentOutput is not null;
        bool replacedOutput = previousOutput is not null && !ReferenceEquals(previousOutput, currentOutput);
        return $"ATT vw:{windowId} vo:{outputId} hasvo:{hasOutput} replaced:{replacedOutput}";
    }

    private void ResolveSelection(bool keepSelection, string? keptOutputName, string? keptMonitorId)
    {
        selectedOutput = null;
        selectedOutputName = null;
        selectedMonitorId = null;

        if (outputs.Length == 0)
        {
            return;
        }

        IVideoOutput? output = keepSelection ? FindOutput(keptOutputName) : null;
        output ??= FindOutput(profileDefaults?.DefaultOutput);
        output ??= outputs[0];
        selectedOutput = output;
        selectedOutputName = output.Name;

        string? monitor = keepSelection ? keptMonitorId : null;
        if (monitor is not null && IsMonitorCompatible(monitor))
        {
            selectedMonitorId = monitor;
        }
        else if (profileDefaults is { } defaults && IsMonitorCompatible(defaults.DefaultMonitor))
        {
            selectedMonitorId = defaults.DefaultMonitor;
        }
        else
        {
            IReadOnlyList<(string Id, string DisplayName)> compatible = CompatibleMonitors();
            selectedMonitorId = compatible.Count > 0 ? compatible[0].Id : null;
        }

        if (selectedMonitorId is not null)
        {
            colorMode = ColorModeForMonitor(selectedMonitorId);
        }
    }

    private void EnsureCompatibleMonitor()
    {
        if (selectedMonitorId is not null && IsMonitorCompatible(selectedMonitorId))
        {
            return;
        }

        if (profileDefaults is { } defaults && IsMonitorCompatible(defaults.DefaultMonitor))
        {
            selectedMonitorId = defaults.DefaultMonitor;
        }
        else
        {
            IReadOnlyList<(string Id, string DisplayName)> compatible = CompatibleMonitors();
            selectedMonitorId = compatible.Count > 0 ? compatible[0].Id : null;
        }

        if (selectedMonitorId is not null)
        {
            colorMode = ColorModeForMonitor(selectedMonitorId);
        }
    }

    private IVideoOutput? FindOutput(string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }

        for (int index = 0; index < outputs.Length; index++)
        {
            if (string.Equals(outputs[index].Name, name, StringComparison.Ordinal))
            {
                return outputs[index];
            }
        }

        return null;
    }

    private bool IsMonitorCompatible(string monitorId)
    {
        IReadOnlyList<(string Id, string DisplayName)> compatible = CompatibleMonitors();
        for (int index = 0; index < compatible.Count; index++)
        {
            if (string.Equals(compatible[index].Id, monitorId, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private IReadOnlyList<(string Id, string DisplayName)> CompatibleMonitors()
    {
        return selectedOutput is null
            ? []
            : selectedOutput.Accept(compatibleMonitorsVisitor);
    }

    private void SubscribeSelectedOutput()
    {
        if (selectedOutput is not null)
        {
            selectedOutput.FrameReady += frameReadyHandler;
        }
    }

    private void UnsubscribeSelectedOutput()
    {
        if (selectedOutput is not null)
        {
            selectedOutput.FrameReady -= frameReadyHandler;
        }
    }

    private void RebuildMenus()
    {
        OutputMenu.Items.Clear();
        for (int index = 0; index < outputs.Length; index++)
        {
            IVideoOutput output = outputs[index];
            var item = new MenuItem
            {
                Header = output.Name,
                Tag = output.Name,
                ToggleType = MenuItemToggleType.Radio,
                IsChecked = string.Equals(output.Name, selectedOutputName, StringComparison.Ordinal),
            };
            item.Click += OnOutputMenuClick;
            OutputMenu.Items.Add(item);
        }

        MonitorMenu.Items.Clear();
        IReadOnlyList<(string Id, string DisplayName)> monitors = CompatibleMonitors();
        for (int index = 0; index < monitors.Count; index++)
        {
            (string id, string displayName) = monitors[index];
            var item = new MenuItem
            {
                Header = displayName,
                Tag = id,
                ToggleType = MenuItemToggleType.Radio,
                IsChecked = string.Equals(id, selectedMonitorId, StringComparison.Ordinal),
            };
            item.Click += OnMonitorMenuClick;
            MonitorMenu.Items.Add(item);
        }
    }

    private void OnOutputMenuClick(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string outputName })
        {
            SelectOutput(outputName);
        }
    }

    private void OnMonitorMenuClick(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string monitorId })
        {
            SelectMonitor(monitorId);
        }
    }

    private void EnsurePixelBuffer(int width, int height)
    {
        if (pixelBuffer.Width == width && pixelBuffer.Height == height)
        {
            return;
        }

        pixelBuffer.Dispose();
        pixelBuffer = new PixelBuffer(width, height);
        VideoImage.Source = pixelBuffer.Bitmap;
    }

    private sealed class CompatibleMonitorsVisitor : IVideoOutputVisitor<IReadOnlyList<(string Id, string DisplayName)>>
    {
        /// <inheritdoc />
        public IReadOnlyList<(string Id, string DisplayName)> Visit<TSignal>(IVideoSignalSource<TSignal> output)
            where TSignal : class, IVideoSignal
        {
            _ = output;
            IReadOnlyList<IFrameProvider<TSignal>> providers = FrameProviders.For<TSignal>();
            var monitors = new (string Id, string DisplayName)[providers.Count];
            for (int index = 0; index < providers.Count; index++)
            {
                IFrameProvider<TSignal> provider = providers[index];
                monitors[index] = (provider.Id, provider.DisplayName);
            }

            return monitors;
        }
    }

    private sealed class AcquireFrameVisitor : IVideoOutputVisitor<bool>
    {
        /// <summary>
        /// Gets or sets the provider id to acquire.
        /// </summary>
        public string? MonitorId { get; set; }

        /// <summary>
        /// Gets the leased frame when <see cref="Visit{TSignal}"/> returns <see langword="true"/>.
        /// </summary>
        public VideoFrame Frame { get; private set; }

        /// <inheritdoc />
        public bool Visit<TSignal>(IVideoSignalSource<TSignal> output)
            where TSignal : class, IVideoSignal
        {
            Frame = default;
            if (MonitorId is null || !FrameProviders.TryGet(MonitorId, out IFrameProvider<TSignal>? provider))
            {
                return false;
            }

            return output.TryAcquireLatestFrame(provider, out VideoFrame frame) && Assign(frame);
        }

        private bool Assign(VideoFrame frame)
        {
            Frame = frame;
            return true;
        }
    }
}