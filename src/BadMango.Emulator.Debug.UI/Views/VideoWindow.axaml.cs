// <copyright file="VideoWindow.axaml.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.UI.Views;

using System.Diagnostics;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;
using BadMango.Emulator.Rendering;
using BadMango.Emulator.Rendering.Avalonia;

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
    private const int TopControlBarHeight = 38;
    private const int DisplayOptionsPanelWidth = 270;
    private const uint BlankPixel = DisplayColors.Black;
    private const uint OpaqueBlackBorder = 0xFF000000;
    private const string NtscMonitorId = "ntsc";
    private const string RgbMonitorId = "rgb";
    private const string FilteredDecoderLabel = "Filtered";
    private const string FourDotDecoderLabel = "4-dot";
    private const string SelectiveFillLabel = "Selective fill";
    private const string PairFillLabel = "Pair fill";
    private const string IsolatedBitLabel = "Isolated bit";
    private const string GreyscaleMonitorId = "greyscale";
    private const string GreenscaleMonitorId = "greenscale";
    private const string AmberscaleMonitorId = "amberscale";
    private const string RawDotsLabel = "Raw dots";
    private const string ShadedLabel = "Shaded";
    private const string CrtSurfaceLabel = "CRT";
    private const string LcdSurfaceLabel = "LCD/LED";
    private const string CrtPresetOffLabel = "Off";
    private const string CrtPresetSubtleLabel = "Subtle";
    private const string CrtPresetClassicLabel = "Classic CRT";
    private const string CrtPresetCustomLabel = "Custom";
    private const string CrtMaskGrilleLabel = "Aperture grille";
    private const string CrtMaskShadowLabel = "Shadow mask";

    private readonly ILogger logger;
    private readonly DispatcherTimer fpsTimer;
    private readonly Stopwatch fpsStopwatch;
    private readonly HashSet<KeyboardKey> heldHostKeys = [];
    private readonly HashSet<KeyboardKey> heldLegacyKeys = [];
    private readonly Action<ulong> frameReadyHandler;
    private readonly CompatibleMonitorsVisitor compatibleMonitorsVisitor = new();
    private readonly AcquireFrameVisitor acquireFrameVisitor = new();
    private readonly NtscFrameProvider defaultNtscProvider = new();

    private readonly IWriteableBitmapPresenter presenter;
    private readonly CrtShaderRuntime shaderRuntime;
    private readonly SolidColorBrush screenContainerBrush = new(Colors.Black);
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
    private bool displayIsBlank = true;

    private int scale = DefaultScale;
    private bool showFps;
    private bool displayOptionsOpen;
    private bool suppressPanelSync;
    private int frameCount;
    private ulong lastPresentedSequence;
    private double lastFps;
    private NtscDecoder ntscDecoder = NtscDecoder.FilteredYiq;
    private bool ntscMonochromeTextLines = true;
    private bool ntscCrispLoRes = true;
    private NtscOptions cachedNtscOptions = new();
    private NtscFrameProvider? cachedNtscProvider;
    private Video7HiResDecode rgbHiResDecode = Video7HiResDecode.SelectiveFill;
    private RgbOptions cachedRgbOptions = new();
    private RgbFrameProvider? cachedRgbProvider;
    private MonochromeMode monochromeMode = MonochromeMode.RawDots;
    private bool monochromeTextLines = true;
    private MonochromeOptions cachedMonochromeOptions = new();
    private IFrameProvider<ICompositeSignal>? cachedMonochromeProvider;
    private string? cachedMonochromeMonitorId;
    private DisplaySurfaceKind surfaceKind = DisplaySurfaceKind.Crt;
    private bool surfaceScanlineGaps;
    private bool surfacePhosphorSoftening = true;
    private float surfaceBrightness = 1.0f;
    private float surfaceContrast = 1.0f;
    private float surfaceSharpness = 1.0f;
    private float surfaceSaturation = 1.0f;
    private float surfaceTint;
    private float surfaceGamma = 1.0f;
    private float surfaceColorTemperature;
    private DisplaySurfaceOptions cachedSurfaceOptions = DisplaySurfaceOptions.DefaultCrt;
    private IDisplaySurface? cachedSurface;
    private uint[] surfaceBuffer = [];
    private int presentedPixelCount;
    private bool[] hintBuffer = [];
    private int presentedPictureWidth = CanonicalWidth;
    private int presentedPictureHeight = CanonicalHeight;
    private CrtShaderOptions shaderOptions = CrtShaderOptions.Off;
    private bool shaderFallbackActive;
    private uint appliedScreenContainerColor = OpaqueBlackBorder;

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

        presenter = new WriteableBitmapPresenter(CanonicalWidth, CanonicalHeight);
        shaderRuntime = new CrtShaderRuntime(this.logger);
        fpsStopwatch = new Stopwatch();

        VideoImage.Source = presenter.Bitmap;
        presenter.Clear(BlankPixel);
        ScreenContainer.Background = screenContainerBrush;
        CrtShaderPicture.AttachRuntime(shaderRuntime);
        CrtShaderPicture.FallbackRequested += OnCrtShaderFallback;
        InitializeDisplayOptionsPanel();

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
            SyncScaleCombo();
            UpdateWindowSize();
            PresentLatestFrame();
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
    /// Gets or sets the selected monitor id.
    /// </summary>
    /// <value>A provider id such as <c>greenscale</c>, <c>amberscale</c>, <c>greyscale</c>, or <c>ntsc</c>.</value>
    /// <remarks>
    /// Setting this value selects the matching monitor. <c>video color</c> maps green, amber,
    /// white, and color onto those ids.
    /// </remarks>
    public string ColorMode
    {
        get => selectedMonitorId ?? NtscMonitorId;
        set
        {
            ArgumentException.ThrowIfNullOrEmpty(value);
            SelectMonitor(value);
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
    /// <c>InvalidateVisual</c> after the presenter copies the frame.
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
    /// Gets the output names currently listed in the Display port dropdown.
    /// </summary>
    internal IReadOnlyList<string> DisplayPortNames => ReadComboTags(DisplayPortCombo);

    /// <summary>
    /// Gets the monitor ids currently listed in the Monitor dropdown.
    /// </summary>
    internal IReadOnlyList<string> MonitorDropdownIds => ReadComboTags(MonitorCombo);

    /// <summary>
    /// Gets a value indicating whether the Display Options panel is open.
    /// </summary>
    internal bool IsDisplayOptionsOpen => displayOptionsOpen;

    /// <summary>
    /// Gets the current NTSC decoder.
    /// </summary>
    internal NtscDecoder NtscDecoder => ntscDecoder;

    /// <summary>
    /// Gets a value indicating whether mixed-mode text lines are drawn crisp.
    /// </summary>
    internal bool NtscMonochromeTextLines => ntscMonochromeTextLines;

    /// <summary>
    /// Gets a value indicating whether lo-res cells are drawn crisp.
    /// </summary>
    internal bool NtscCrispLoRes => ntscCrispLoRes;

    /// <summary>
    /// Gets the current monochrome rendering mode.
    /// </summary>
    internal MonochromeMode MonochromeMode => monochromeMode;

    /// <summary>
    /// Gets a value indicating whether mixed-mode text lines are drawn crisp in shaded mode.
    /// </summary>
    internal bool MonochromeTextLines => monochromeTextLines;

    /// <summary>
    /// Gets the current display surface kind.
    /// </summary>
    internal DisplaySurfaceKind SurfaceKind => surfaceKind;

    /// <summary>
    /// Gets a value indicating whether CRT scanline gaps are enabled.
    /// </summary>
    internal bool SurfaceScanlineGaps => surfaceScanlineGaps;

    /// <summary>
    /// Gets a value indicating whether CRT phosphor softening is enabled.
    /// </summary>
    internal bool SurfacePhosphorSoftening => surfacePhosphorSoftening;

    /// <summary>
    /// Gets the current surface brightness.
    /// </summary>
    internal float SurfaceBrightness => surfaceBrightness;

    /// <summary>
    /// Gets the current surface contrast.
    /// </summary>
    internal float SurfaceContrast => surfaceContrast;

    /// <summary>
    /// Gets the current surface sharpness.
    /// </summary>
    internal float SurfaceSharpness => surfaceSharpness;

    /// <summary>
    /// Gets the current surface saturation.
    /// </summary>
    internal float SurfaceSaturation => surfaceSaturation;

    /// <summary>
    /// Gets the current surface tint.
    /// </summary>
    internal float SurfaceTint => surfaceTint;

    /// <summary>
    /// Gets the current surface gamma.
    /// </summary>
    internal float SurfaceGamma => surfaceGamma;

    /// <summary>
    /// Gets the current surface color temperature.
    /// </summary>
    internal float SurfaceColorTemperature => surfaceColorTemperature;

    /// <summary>
    /// Gets the current subscriber-owned surface options.
    /// </summary>
    internal DisplaySurfaceOptions SurfaceOptions => BuildSurfaceOptions();

    /// <summary>
    /// Gets the CRT shader options owned by this window.
    /// </summary>
    internal CrtShaderOptions ShaderOptions => shaderOptions;

    /// <summary>
    /// Gets a value indicating whether the CRT shader picture control is visible.
    /// </summary>
    internal bool IsShaderPassVisible => CrtShaderPicture.IsVisible;

    /// <summary>
    /// Gets the NTSC provider instance used for the current options, or <see langword="null"/>
    /// when NTSC has not been acquired yet.
    /// </summary>
    internal NtscFrameProvider? CachedNtscProvider => cachedNtscProvider;

    /// <summary>
    /// Gets the width of the video image in device-independent pixels.
    /// </summary>
    internal double PictureWidth => VideoImage.Width;

    /// <summary>
    /// Gets the height of the video image in device-independent pixels.
    /// </summary>
    internal double PictureHeight => VideoImage.Height;

    /// <summary>
    /// Gets the width of the last presented or blanked frame.
    /// </summary>
    internal int PresentedWidth => presenter.Width;

    /// <summary>
    /// Gets the height of the last presented or blanked frame.
    /// </summary>
    internal int PresentedHeight => presenter.Height;

    /// <summary>
    /// Gets the sequence of the last presented frame, or 0 when the display is blank.
    /// </summary>
    internal ulong LastPresentedSequence => lastPresentedSequence;

    /// <summary>
    /// Gets a value indicating whether the display is currently blank.
    /// </summary>
    internal bool IsDisplayBlank => displayIsBlank;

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
        RebuildDisplayOptionItems();
        SubscribeSelectedOutput();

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
        RebuildDisplayOptionItems();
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

        bool outputChanged = !ReferenceEquals(selectedOutput, match);
        if (outputChanged)
        {
            UnsubscribeSelectedOutput();
            selectedOutput = match;
            selectedOutputName = match.Name;
            SubscribeSelectedOutput();
        }

        EnsureCompatibleMonitor();
        if (outputChanged)
        {
            PopulateMonitorCombo();
        }

        SyncDisplayOptionsPanel();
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
        SyncDisplayOptionsPanel();
        PresentLatestFrame();
    }

    /// <summary>
    /// Sets the Video-7 6-color hi-res decode and re-presents the latest frame.
    /// </summary>
    /// <param name="decode">The decode to use when the RGB monitor is selected.</param>
    internal void SetRgbHiResDecode(Video7HiResDecode decode)
    {
        if (isClosed)
        {
            return;
        }

        rgbHiResDecode = decode;
        SyncDisplayOptionsPanel();
        PresentLatestFrame();
    }

    /// <summary>
    /// Sets the NTSC decoder and re-presents the latest frame.
    /// </summary>
    /// <param name="decoder">The decoder to use when the NTSC monitor is selected.</param>
    internal void SetNtscDecoder(NtscDecoder decoder)
    {
        if (isClosed)
        {
            return;
        }

        ntscDecoder = decoder;
        SyncDisplayOptionsPanel();
        PresentLatestFrame();
    }

    /// <summary>
    /// Sets whether mixed-mode text lines are drawn crisp and re-presents the latest frame.
    /// </summary>
    /// <param name="crisp"><see langword="true"/> for crisp white text lines.</param>
    internal void SetNtscMonochromeTextLines(bool crisp)
    {
        if (isClosed)
        {
            return;
        }

        ntscMonochromeTextLines = crisp;
        SyncDisplayOptionsPanel();
        PresentLatestFrame();
    }

    /// <summary>
    /// Sets whether lo-res cells are drawn crisp and re-presents the latest frame.
    /// </summary>
    /// <param name="crisp"><see langword="true"/> for crisp lo-res cells.</param>
    internal void SetNtscCrispLoRes(bool crisp)
    {
        if (isClosed)
        {
            return;
        }

        ntscCrispLoRes = crisp;
        SyncDisplayOptionsPanel();
        PresentLatestFrame();
    }

    /// <summary>
    /// Sets the monochrome rendering mode and re-presents the latest frame.
    /// </summary>
    /// <param name="mode">The mode to use when a greyscale-family monitor is selected.</param>
    internal void SetMonochromeMode(MonochromeMode mode)
    {
        if (isClosed)
        {
            return;
        }

        monochromeMode = mode;
        SyncDisplayOptionsPanel();
        PresentLatestFrame();
    }

    /// <summary>
    /// Sets whether mixed-mode text lines are drawn crisp in shaded mode and re-presents the latest frame.
    /// </summary>
    /// <param name="crisp"><see langword="true"/> for crisp phosphor text lines.</param>
    internal void SetMonochromeTextLines(bool crisp)
    {
        if (isClosed)
        {
            return;
        }

        monochromeTextLines = crisp;
        SyncDisplayOptionsPanel();
        PresentLatestFrame();
    }

    /// <summary>
    /// Sets the display surface and re-presents the latest frame.
    /// </summary>
    /// <param name="kind">The surface technology to present.</param>
    internal void SetSurfaceKind(DisplaySurfaceKind kind)
    {
        if (isClosed)
        {
            return;
        }

        surfaceKind = kind;
        SyncDisplayOptionsPanel();
        PresentLatestFrame();
    }

    /// <summary>
    /// Sets CRT scanline gaps and re-presents the latest frame.
    /// </summary>
    /// <param name="enabled"><see langword="true"/> to darken the second copy of each CRT line.</param>
    internal void SetSurfaceScanlineGaps(bool enabled)
    {
        if (isClosed)
        {
            return;
        }

        surfaceScanlineGaps = enabled;
        SyncDisplayOptionsPanel();
        PresentLatestFrame();
    }

    /// <summary>
    /// Sets CRT phosphor softening and re-presents the latest frame.
    /// </summary>
    /// <param name="enabled"><see langword="true"/> to soften RGB text black and white.</param>
    internal void SetSurfacePhosphorSoftening(bool enabled)
    {
        if (isClosed)
        {
            return;
        }

        surfacePhosphorSoftening = enabled;
        SyncDisplayOptionsPanel();
        PresentLatestFrame();
    }

    /// <summary>
    /// Sets surface brightness and re-presents the latest frame.
    /// </summary>
    /// <param name="brightness">The brightness scale. <c>1.0</c> is identity.</param>
    internal void SetSurfaceBrightness(float brightness)
    {
        if (isClosed || !float.IsFinite(brightness))
        {
            return;
        }

        surfaceBrightness = brightness < 0.0f ? 0.0f : brightness;
        SyncDisplayOptionsPanel();
        PresentLatestFrame();
    }

    /// <summary>
    /// Sets surface contrast and re-presents the latest frame.
    /// </summary>
    /// <param name="contrast">The contrast scale. <c>1.0</c> is identity.</param>
    internal void SetSurfaceContrast(float contrast)
    {
        if (isClosed || !float.IsFinite(contrast))
        {
            return;
        }

        surfaceContrast = contrast < 0.0f ? 0.0f : contrast;
        SyncDisplayOptionsPanel();
        PresentLatestFrame();
    }

    /// <summary>
    /// Sets surface sharpness and re-presents the latest frame.
    /// </summary>
    /// <param name="sharpness">The sharpness scale. <c>1.0</c> is identity.</param>
    internal void SetSurfaceSharpness(float sharpness)
    {
        if (isClosed || !float.IsFinite(sharpness))
        {
            return;
        }

        surfaceSharpness = sharpness < 0.0f ? 0.0f : sharpness;
        SyncDisplayOptionsPanel();
        PresentLatestFrame();
    }

    /// <summary>
    /// Sets surface saturation and re-presents the latest frame.
    /// </summary>
    /// <param name="saturation">The saturation scale. <c>1.0</c> is identity.</param>
    internal void SetSurfaceSaturation(float saturation)
    {
        if (isClosed || !float.IsFinite(saturation))
        {
            return;
        }

        surfaceSaturation = saturation < 0.0f ? 0.0f : saturation;
        SyncDisplayOptionsPanel();
        PresentLatestFrame();
    }

    /// <summary>
    /// Sets surface tint and re-presents the latest frame.
    /// </summary>
    /// <param name="tint">The tint unit in <c>[-1, 1]</c>. <c>0.0</c> is identity.</param>
    internal void SetSurfaceTint(float tint)
    {
        if (isClosed || !float.IsFinite(tint))
        {
            return;
        }

        surfaceTint = tint < -1.0f ? -1.0f : tint > 1.0f ? 1.0f : tint;
        SyncDisplayOptionsPanel();
        PresentLatestFrame();
    }

    /// <summary>
    /// Sets surface gamma and re-presents the latest frame.
    /// </summary>
    /// <param name="gamma">The gamma exponent. <c>1.0</c> is identity.</param>
    internal void SetSurfaceGamma(float gamma)
    {
        if (isClosed || !float.IsFinite(gamma) || gamma <= 0.0f)
        {
            return;
        }

        surfaceGamma = gamma;
        SyncDisplayOptionsPanel();
        PresentLatestFrame();
    }

    /// <summary>
    /// Sets surface color temperature and re-presents the latest frame.
    /// </summary>
    /// <param name="colorTemperature">The temperature unit in <c>[-1, 1]</c>. <c>0.0</c> is identity.</param>
    internal void SetSurfaceColorTemperature(float colorTemperature)
    {
        if (isClosed || !float.IsFinite(colorTemperature))
        {
            return;
        }

        surfaceColorTemperature = colorTemperature < -1.0f ? -1.0f : colorTemperature > 1.0f ? 1.0f : colorTemperature;
        SyncDisplayOptionsPanel();
        PresentLatestFrame();
    }

    /// <summary>
    /// Sets surface brightness from a user-facing integer percent in <c>0…100</c>.
    /// </summary>
    /// <param name="percent">Brightness percent. <c>50</c> is identity.</param>
    internal void SetSurfaceBrightnessPercent(int percent) =>
        SetSurfaceBrightness(DisplaySurfaceOptions.PercentToScale(percent));

    /// <summary>
    /// Sets surface contrast from a user-facing integer percent in <c>0…100</c>.
    /// </summary>
    /// <param name="percent">Contrast percent. <c>50</c> is identity.</param>
    internal void SetSurfaceContrastPercent(int percent) =>
        SetSurfaceContrast(DisplaySurfaceOptions.PercentToScale(percent));

    /// <summary>
    /// Sets surface sharpness from a user-facing integer percent in <c>0…100</c>.
    /// </summary>
    /// <param name="percent">Sharpness percent. <c>50</c> is identity.</param>
    internal void SetSurfaceSharpnessPercent(int percent) =>
        SetSurfaceSharpness(DisplaySurfaceOptions.PercentToScale(percent));

    /// <summary>
    /// Sets surface saturation from a user-facing integer percent in <c>0…100</c>.
    /// </summary>
    /// <param name="percent">Saturation percent. <c>50</c> is identity.</param>
    internal void SetSurfaceSaturationPercent(int percent) =>
        SetSurfaceSaturation(DisplaySurfaceOptions.PercentToScale(percent));

    /// <summary>
    /// Sets surface tint from a user-facing signed percent in <c>-100…100</c>.
    /// </summary>
    /// <param name="percent">Tint percent. <c>0</c> is identity.</param>
    internal void SetSurfaceTintPercent(int percent) =>
        SetSurfaceTint(DisplaySurfaceOptions.SignedPercentToUnit(percent));

    /// <summary>
    /// Sets surface gamma from a user-facing integer percent in <c>0…100</c>.
    /// </summary>
    /// <param name="percent">Gamma percent. <c>50</c> is identity.</param>
    internal void SetSurfaceGammaPercent(int percent) =>
        SetSurfaceGamma(DisplaySurfaceOptions.PercentToGamma(percent));

    /// <summary>
    /// Sets surface color temperature from a user-facing signed percent in <c>-100…100</c>.
    /// </summary>
    /// <param name="percent">Color-temperature percent. <c>0</c> is identity.</param>
    internal void SetSurfaceColorTemperaturePercent(int percent) =>
        SetSurfaceColorTemperature(DisplaySurfaceOptions.SignedPercentToUnit(percent));

    /// <summary>
    /// Restores every surface picture dial to its neutral default and re-presents the latest frame.
    /// </summary>
    internal void ResetSurfaceDials()
    {
        if (isClosed)
        {
            return;
        }

        surfaceBrightness = 1.0f;
        surfaceContrast = 1.0f;
        surfaceSharpness = 1.0f;
        surfaceSaturation = 1.0f;
        surfaceTint = 0.0f;
        surfaceGamma = 1.0f;
        surfaceColorTemperature = 0.0f;
        SyncDisplayOptionsPanel();
        PresentLatestFrame();
    }

    /// <summary>
    /// Sets the CRT shader options for this window and re-presents the latest frame.
    /// </summary>
    /// <param name="options">The subscriber-owned shader options.</param>
    /// <remarks>
    /// Display Options and <c>video crt</c> (#1060) call this method. LCD/LED keeps the
    /// stored options and does not run the pass. Integer <c>0…100</c> user-facing strengths
    /// map through <see cref="CrtShaderOptions.PercentToStrength"/>.
    /// </remarks>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="options"/> is <see langword="null"/>.</exception>
    internal void SetShaderOptions(CrtShaderOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (isClosed)
        {
            return;
        }

        shaderOptions = options.EnsureConsistent();
        shaderFallbackActive = false;
        SyncDisplayOptionsPanel();
        PresentLatestFrame();
    }

    /// <summary>
    /// Applies a named CRT shader preset, or marks the current strengths Custom.
    /// </summary>
    /// <param name="preset">The preset to apply.</param>
    internal void SetShaderPreset(CrtShaderPreset preset) =>
        SetShaderOptions(shaderOptions.WithPreset(preset));

    /// <summary>
    /// Sets glow from a user-facing integer percent in <c>0…100</c>.
    /// </summary>
    /// <param name="percent">Glow percent.</param>
    internal void SetShaderGlowPercent(int percent) =>
        SetShaderOptions(shaderOptions.WithGlowPercent(percent));

    /// <summary>
    /// Sets curvature from a user-facing integer percent in <c>0…100</c>.
    /// </summary>
    /// <param name="percent">Curvature percent.</param>
    internal void SetShaderCurvaturePercent(int percent) =>
        SetShaderOptions(shaderOptions.WithCurvaturePercent(percent));

    /// <summary>
    /// Sets mask strength from a user-facing integer percent in <c>0…100</c>.
    /// </summary>
    /// <param name="percent">Mask percent.</param>
    internal void SetShaderMaskPercent(int percent) =>
        SetShaderOptions(shaderOptions.WithMaskPercent(percent));

    /// <summary>
    /// Sets the CRT mask style.
    /// </summary>
    /// <param name="maskStyle">The mask pattern.</param>
    internal void SetShaderMaskStyle(CrtMaskStyle maskStyle) =>
        SetShaderOptions(shaderOptions.WithMaskStyle(maskStyle));

    /// <summary>
    /// Copies the current presenter bitmap into a tightly packed BGRA buffer.
    /// </summary>
    /// <returns>The presented pixels.</returns>
    internal uint[] CopyPresentedPixels() =>
        presenter is WriteableBitmapPresenter bitmapPresenter
            ? bitmapPresenter.CopyPresentedPixels()
            : [];

    /// <summary>
    /// Opens or closes the Display Options panel and resizes the window so the picture keeps its size.
    /// </summary>
    /// <param name="open"><see langword="true"/> to open the panel.</param>
    internal void SetDisplayOptionsOpen(bool open)
    {
        displayOptionsOpen = open;
        DisplayOptionsPanel.IsVisible = open;
        DisplayOptionsToggle.Classes.Set("open", open);
        UpdateWindowSize();
        ReturnFocusToWindow();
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

    /// <summary>
    /// Sizes the logical picture from presented pixels and the presented PAR pair.
    /// </summary>
    /// <param name="presentedWidth">The presented frame width in pixels.</param>
    /// <param name="presentedHeight">The presented frame height in pixels.</param>
    /// <param name="presentedPixelAspectX">Horizontal term of the presented pixel aspect ratio.</param>
    /// <param name="presentedPixelAspectY">Vertical term of the presented pixel aspect ratio.</param>
    /// <returns>The logical picture width and height before window scale.</returns>
    /// <remarks>
    /// The shorter-scaled axis stays at native size. The other axis stretches by the
    /// PAR ratio, so a 320×200 frame at 5:6 becomes 320×240 rather than 1600×1200.
    /// </remarks>
    private static (int Width, int Height) ComputePictureSize(
        int presentedWidth,
        int presentedHeight,
        int presentedPixelAspectX,
        int presentedPixelAspectY)
    {
        return presentedPixelAspectX <= presentedPixelAspectY
            ? (presentedWidth, RoundScaled(presentedHeight, presentedPixelAspectY, presentedPixelAspectX))
            : (RoundScaled(presentedWidth, presentedPixelAspectX, presentedPixelAspectY), presentedHeight);
    }

    private static int RoundScaled(int native, int numerator, int denominator) =>
        (int)Math.Round(native * (double)numerator / denominator, MidpointRounding.AwayFromZero);

    private static IReadOnlyList<string> ReadComboTags(ComboBox combo)
    {
        List<string> ids = [];
        foreach (object? item in combo.Items)
        {
            if (item is ComboBoxItem comboItem && comboItem.Tag is string id)
            {
                ids.Add(id);
            }
        }

        return ids;
    }

    private static void SyncSelectedIndex(ComboBox combo, int selectedIndex)
    {
        if (combo.SelectedIndex != selectedIndex)
        {
            combo.SelectedIndex = selectedIndex;
        }
    }

    private static bool IsMonochromeMonitor(string? monitorId) =>
        string.Equals(monitorId, GreyscaleMonitorId, StringComparison.Ordinal)
        || string.Equals(monitorId, GreenscaleMonitorId, StringComparison.Ordinal)
        || string.Equals(monitorId, AmberscaleMonitorId, StringComparison.Ordinal);

    private static int SliderPercent(Slider slider)
    {
        int percent = (int)Math.Round(slider.Value, MidpointRounding.AwayFromZero);
        return percent < DisplaySurfaceOptions.MinimumPercent
            ? DisplaySurfaceOptions.MinimumPercent
            : percent > DisplaySurfaceOptions.MaximumPercent
                ? DisplaySurfaceOptions.MaximumPercent
                : percent;
    }

    private static int SliderSignedPercent(Slider slider)
    {
        int percent = (int)Math.Round(slider.Value, MidpointRounding.AwayFromZero);
        return percent < DisplaySurfaceOptions.MinimumSignedPercent
            ? DisplaySurfaceOptions.MinimumSignedPercent
            : percent > DisplaySurfaceOptions.MaximumSignedPercent
                ? DisplaySurfaceOptions.MaximumSignedPercent
                : percent;
    }

    private static int IndexOfComboTag(ComboBox combo, string? tag)
    {
        if (tag is null)
        {
            return -1;
        }

        for (int index = 0; index < combo.Items.Count; index++)
        {
            if (combo.Items[index] is ComboBoxItem { Tag: string itemTag }
                && string.Equals(itemTag, tag, StringComparison.Ordinal))
            {
                return index;
            }
        }

        return -1;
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
        fpsTimer.Stop();
        fpsStopwatch.Stop();
        CrtShaderPicture.FallbackRequested -= OnCrtShaderFallback;
        presenter.Dispose();
        shaderRuntime.Dispose();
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
    /// Updates FPS overlay values using presented sequences.
    /// </summary>
    /// <param name="elapsedSeconds">The elapsed interval in seconds.</param>
    private void UpdateFpsDisplay(double elapsedSeconds)
    {
        if (elapsedSeconds <= 0)
        {
            return;
        }

        lastFps = frameCount / elapsedSeconds;
        FpsDisplay.Text = $"{lastFps:F1} FPS";
        frameCount = 0;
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
        acquireFrameVisitor.NtscProvider = ResolveNtscProvider();
        acquireFrameVisitor.RgbProvider = ResolveRgbProvider();
        acquireFrameVisitor.MonochromeProvider = ResolveMonochromeProvider();
        acquireFrameVisitor.NeedHints = surfaceKind == DisplaySurfaceKind.Crt && surfacePhosphorSoftening;
        acquireFrameVisitor.HintBuffer = hintBuffer;
        if (!selectedOutput.Accept(acquireFrameVisitor))
        {
            return;
        }

        using VideoFrame frame = acquireFrameVisitor.Frame;
        IDisplaySurface surface = ResolveSurface();
        DisplayFrameHints hints = acquireFrameVisitor.Hints;
        hintBuffer = acquireFrameVisitor.HintBuffer;
        var sourceGeometry = new VideoFrameGeometry(frame.Info.Width, frame.Info.Height, frame.Info.Stride);
        int sourcePixelAspectX = frame.Info.PixelAspectX;
        int sourcePixelAspectY = frame.Info.PixelAspectY;
        VideoFrameGeometry presentedGeometry = surface.GetOutputGeometry(sourceGeometry, sourcePixelAspectX, sourcePixelAspectY);
        int presentedLength = checked(presentedGeometry.Stride * presentedGeometry.Height);
        if (surfaceBuffer.Length < presentedLength)
        {
            surfaceBuffer = new uint[presentedLength];
        }

        surface.Present(frame.Pixels.Span, sourceGeometry, hints, surfaceBuffer, sourcePixelAspectX, sourcePixelAspectY);
        EnsurePresenterSize(presentedGeometry.Width, presentedGeometry.Height);
        (int presentedPixelAspectX, int presentedPixelAspectY) =
            surface.GetPresentedPixelAspect(sourcePixelAspectX, sourcePixelAspectY);
        (int pictureWidth, int pictureHeight) = ComputePictureSize(
            presentedGeometry.Width,
            presentedGeometry.Height,
            presentedPixelAspectX,
            presentedPixelAspectY);
        if (pictureWidth != presentedPictureWidth || pictureHeight != presentedPictureHeight)
        {
            presentedPictureWidth = pictureWidth;
            presentedPictureHeight = pictureHeight;
            UpdateWindowSize();
        }

        presenter.Present(surfaceBuffer.AsSpan(0, presentedLength), presentedGeometry.Stride);
        presentedPixelCount = presentedLength;
        displayIsBlank = false;
        ApplyScreenContainerBackground(frame.Info.BorderColor);
        PresentShaderOrPlainSurface();
        if (frame.Info.Sequence != lastPresentedSequence)
        {
            lastPresentedSequence = frame.Info.Sequence;
            frameCount++;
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

        presenter.Clear(BlankPixel);
        presentedPixelCount = 0;
        lastPresentedSequence = 0;
        displayIsBlank = true;
        ApplyScreenContainerBackground(OpaqueBlackBorder);
        PresentShaderOrPlainSurface();
    }

    /// <summary>
    /// Paints the screen container with <paramref name="bgra"/> when that color differs
    /// from the last applied value. Reuses one brush so a present allocates nothing.
    /// </summary>
    /// <param name="bgra">Opaque BGRA8888 border color.</param>
    private void ApplyScreenContainerBackground(uint bgra)
    {
        if (bgra == appliedScreenContainerColor)
        {
            return;
        }

        appliedScreenContainerColor = bgra;
        screenContainerBrush.Color = Color.FromArgb(
            (byte)(bgra >> 24),
            (byte)(bgra >> 16),
            (byte)(bgra >> 8),
            (byte)bgra);
    }

    private void UpdateWindowSize()
    {
        int width = presentedPictureWidth * scale;
        int height = presentedPictureHeight * scale;

        int panelWidth = displayOptionsOpen ? DisplayOptionsPanelWidth : 0;
        Width = width + WindowChromeWidth + panelWidth;
        Height = height + WindowChromeHeight + TopControlBarHeight;
        MinWidth = (presentedPictureWidth * MinScale) + WindowChromeWidth + panelWidth;
        MinHeight = (presentedPictureHeight * MinScale) + WindowChromeHeight + TopControlBarHeight;

        VideoImage.Width = width;
        VideoImage.Height = height;
        CrtShaderPicture.Width = width;
        CrtShaderPicture.Height = height;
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

    private void InitializeDisplayOptionsPanel()
    {
        DisplayOptionsToggle.Click += OnDisplayOptionsToggleClick;
        DisplayOptionsCollapse.Click += OnDisplayOptionsCollapseClick;
        DisplayPortCombo.SelectionChanged += OnDisplayPortChanged;
        MonitorCombo.SelectionChanged += OnMonitorChanged;
        ScaleCombo.SelectionChanged += OnScaleChanged;
        SurfaceCombo.SelectionChanged += OnSurfaceChanged;
        ScanlineGapsCheckBox.IsCheckedChanged += OnScanlineGapsChanged;
        PhosphorSofteningCheckBox.IsCheckedChanged += OnPhosphorSofteningChanged;
        BrightnessSlider.PropertyChanged += OnSurfaceSliderChanged;
        ContrastSlider.PropertyChanged += OnSurfaceSliderChanged;
        SharpnessSlider.PropertyChanged += OnSurfaceSliderChanged;
        SaturationSlider.PropertyChanged += OnSurfaceSliderChanged;
        TintSlider.PropertyChanged += OnSurfaceSliderChanged;
        GammaSlider.PropertyChanged += OnSurfaceSliderChanged;
        ColorTemperatureSlider.PropertyChanged += OnSurfaceSliderChanged;
        ResetSurfaceDialsButton.Click += OnResetSurfaceDialsClick;
        CrtPresetCombo.SelectionChanged += OnCrtPresetChanged;
        CrtGlowSlider.PropertyChanged += OnCrtSliderChanged;
        CrtCurvatureSlider.PropertyChanged += OnCrtSliderChanged;
        CrtMaskSlider.PropertyChanged += OnCrtSliderChanged;
        CrtMaskStyleCombo.SelectionChanged += OnCrtMaskStyleChanged;
        NtscDecoderCombo.SelectionChanged += OnNtscDecoderChanged;
        RgbHiResDecodeCombo.SelectionChanged += OnRgbHiResDecodeChanged;
        MonochromeModeCombo.SelectionChanged += OnMonochromeModeChanged;
        CrispTextCheckBox.IsCheckedChanged += OnCrispTextChanged;
        CrispLoResCheckBox.IsCheckedChanged += OnCrispLoResChanged;
        MonochromeCrispTextCheckBox.IsCheckedChanged += OnMonochromeCrispTextChanged;
        DisplayPortCombo.DropDownClosed += OnPanelDropDownClosed;
        MonitorCombo.DropDownClosed += OnPanelDropDownClosed;
        ScaleCombo.DropDownClosed += OnPanelDropDownClosed;
        SurfaceCombo.DropDownClosed += OnPanelDropDownClosed;
        CrtPresetCombo.DropDownClosed += OnPanelDropDownClosed;
        CrtMaskStyleCombo.DropDownClosed += OnPanelDropDownClosed;
        NtscDecoderCombo.DropDownClosed += OnPanelDropDownClosed;
        RgbHiResDecodeCombo.DropDownClosed += OnPanelDropDownClosed;
        MonochromeModeCombo.DropDownClosed += OnPanelDropDownClosed;
        NtscOptionsExpander.Expanded += OnNtscOptionsExpanderToggled;
        NtscOptionsExpander.Collapsed += OnNtscOptionsExpanderToggled;
        RgbOptionsExpander.Expanded += OnNtscOptionsExpanderToggled;
        RgbOptionsExpander.Collapsed += OnNtscOptionsExpanderToggled;
        MonochromeOptionsExpander.Expanded += OnNtscOptionsExpanderToggled;
        MonochromeOptionsExpander.Collapsed += OnNtscOptionsExpanderToggled;
        SurfaceOptionsExpander.Expanded += OnNtscOptionsExpanderToggled;
        SurfaceOptionsExpander.Collapsed += OnNtscOptionsExpanderToggled;
        CrtEffectsExpander.Expanded += OnNtscOptionsExpanderToggled;
        CrtEffectsExpander.Collapsed += OnNtscOptionsExpanderToggled;

        NtscDecoderCombo.Items.Add(new ComboBoxItem { Content = FilteredDecoderLabel, Tag = NtscDecoder.FilteredYiq, Focusable = false });
        NtscDecoderCombo.Items.Add(new ComboBoxItem { Content = FourDotDecoderLabel, Tag = NtscDecoder.FourDotWindow, Focusable = false });
        RgbHiResDecodeCombo.Items.Add(new ComboBoxItem { Content = SelectiveFillLabel, Tag = Video7HiResDecode.SelectiveFill, Focusable = false });
        RgbHiResDecodeCombo.Items.Add(new ComboBoxItem { Content = PairFillLabel, Tag = Video7HiResDecode.PairFill, Focusable = false });
        RgbHiResDecodeCombo.Items.Add(new ComboBoxItem { Content = IsolatedBitLabel, Tag = Video7HiResDecode.IsolatedBit, Focusable = false });
        MonochromeModeCombo.Items.Add(new ComboBoxItem { Content = RawDotsLabel, Tag = MonochromeMode.RawDots, Focusable = false });
        MonochromeModeCombo.Items.Add(new ComboBoxItem { Content = ShadedLabel, Tag = MonochromeMode.Shaded, Focusable = false });
        SurfaceCombo.Items.Add(new ComboBoxItem { Content = CrtSurfaceLabel, Tag = DisplaySurfaceKind.Crt, Focusable = false });
        SurfaceCombo.Items.Add(new ComboBoxItem { Content = LcdSurfaceLabel, Tag = DisplaySurfaceKind.LcdLed, Focusable = false });
        CrtPresetCombo.Items.Add(new ComboBoxItem { Content = CrtPresetOffLabel, Tag = CrtShaderPreset.Off, Focusable = false });
        CrtPresetCombo.Items.Add(new ComboBoxItem { Content = CrtPresetSubtleLabel, Tag = CrtShaderPreset.Subtle, Focusable = false });
        CrtPresetCombo.Items.Add(new ComboBoxItem { Content = CrtPresetClassicLabel, Tag = CrtShaderPreset.Classic, Focusable = false });
        CrtPresetCombo.Items.Add(new ComboBoxItem { Content = CrtPresetCustomLabel, Tag = CrtShaderPreset.Custom, Focusable = false });
        CrtMaskStyleCombo.Items.Add(new ComboBoxItem { Content = CrtMaskGrilleLabel, Tag = CrtMaskStyle.ApertureGrille, Focusable = false });
        CrtMaskStyleCombo.Items.Add(new ComboBoxItem { Content = CrtMaskShadowLabel, Tag = CrtMaskStyle.ShadowMask, Focusable = false });

        for (int value = MinScale; value <= MaxScale; value++)
        {
            int pictureWidth = CanonicalWidth * value;
            int pictureHeight = CanonicalHeight * value;
            ScaleCombo.Items.Add(new ComboBoxItem
            {
                Content = $"{value}× ({pictureWidth}×{pictureHeight})",
                Tag = value,
                Focusable = false,
            });
        }

        RebuildDisplayOptionItems();
        UpdateWindowSize();
    }

    private void RebuildDisplayOptionItems()
    {
        PopulateDisplayPortCombo();
        PopulateMonitorCombo();
        SyncDisplayOptionsPanel();
    }

    private void PopulateDisplayPortCombo()
    {
        bool previous = suppressPanelSync;
        suppressPanelSync = true;
        try
        {
            DisplayPortCombo.Items.Clear();
            for (int index = 0; index < outputs.Length; index++)
            {
                IVideoOutput output = outputs[index];
                DisplayPortCombo.Items.Add(new ComboBoxItem
                {
                    Content = output.Name,
                    Tag = output.Name,
                    Focusable = false,
                });
            }
        }
        finally
        {
            suppressPanelSync = previous;
        }
    }

    private void PopulateMonitorCombo()
    {
        bool previous = suppressPanelSync;
        suppressPanelSync = true;
        try
        {
            MonitorCombo.Items.Clear();
            IReadOnlyList<(string Id, string DisplayName)> monitors = CompatibleMonitors();
            for (int index = 0; index < monitors.Count; index++)
            {
                (string id, string displayName) = monitors[index];
                MonitorCombo.Items.Add(new ComboBoxItem
                {
                    Content = displayName,
                    Tag = id,
                    Focusable = false,
                });
            }
        }
        finally
        {
            suppressPanelSync = previous;
        }
    }

    private void SyncDisplayOptionsPanel()
    {
        bool previous = suppressPanelSync;
        suppressPanelSync = true;
        try
        {
            SyncSelectedIndex(DisplayPortCombo, IndexOfComboTag(DisplayPortCombo, selectedOutputName));
            SyncSelectedIndex(MonitorCombo, IndexOfComboTag(MonitorCombo, selectedMonitorId));
            SyncSelectedIndex(ScaleCombo, scale - MinScale);
            SyncSurfaceControls();
            SyncCrtShaderControls();
            SyncNtscControls();
            SyncRgbControls();
            SyncMonochromeControls();
        }
        finally
        {
            suppressPanelSync = previous;
        }
    }

    private void SyncSurfaceControls()
    {
        SyncSelectedIndex(SurfaceCombo, surfaceKind == DisplaySurfaceKind.LcdLed ? 1 : 0);
        bool crtSelected = surfaceKind == DisplaySurfaceKind.Crt;
        ScanlineGapsCheckBox.IsEnabled = crtSelected;
        PhosphorSofteningCheckBox.IsEnabled = crtSelected;
        ScanlineGapsCheckBox.IsChecked = surfaceScanlineGaps;
        PhosphorSofteningCheckBox.IsChecked = surfacePhosphorSoftening;
        int brightnessPercent = DisplaySurfaceOptions.ScaleToPercent(surfaceBrightness);
        int contrastPercent = DisplaySurfaceOptions.ScaleToPercent(surfaceContrast);
        int sharpnessPercent = DisplaySurfaceOptions.ScaleToPercent(surfaceSharpness);
        int saturationPercent = DisplaySurfaceOptions.ScaleToPercent(surfaceSaturation);
        int tintPercent = DisplaySurfaceOptions.UnitToSignedPercent(surfaceTint);
        int gammaPercent = DisplaySurfaceOptions.GammaToPercent(surfaceGamma);
        int temperaturePercent = DisplaySurfaceOptions.UnitToSignedPercent(surfaceColorTemperature);
        BrightnessSlider.Value = brightnessPercent;
        ContrastSlider.Value = contrastPercent;
        SharpnessSlider.Value = sharpnessPercent;
        SaturationSlider.Value = saturationPercent;
        TintSlider.Value = tintPercent;
        GammaSlider.Value = gammaPercent;
        ColorTemperatureSlider.Value = temperaturePercent;
        BrightnessValueText.Text = brightnessPercent.ToString(System.Globalization.CultureInfo.InvariantCulture);
        ContrastValueText.Text = contrastPercent.ToString(System.Globalization.CultureInfo.InvariantCulture);
        SharpnessValueText.Text = sharpnessPercent.ToString(System.Globalization.CultureInfo.InvariantCulture);
        SaturationValueText.Text = saturationPercent.ToString(System.Globalization.CultureInfo.InvariantCulture);
        TintValueText.Text = tintPercent.ToString(System.Globalization.CultureInfo.InvariantCulture);
        GammaValueText.Text = gammaPercent.ToString(System.Globalization.CultureInfo.InvariantCulture);
        ColorTemperatureValueText.Text = temperaturePercent.ToString(System.Globalization.CultureInfo.InvariantCulture);
        BrightnessSlider.IsEnabled = true;
        ContrastSlider.IsEnabled = true;
        SharpnessSlider.IsEnabled = true;
        SaturationSlider.IsEnabled = true;
        TintSlider.IsEnabled = true;
        GammaSlider.IsEnabled = true;
        ColorTemperatureSlider.IsEnabled = true;
        ResetSurfaceDialsButton.IsEnabled = true;
    }

    private void SyncCrtShaderControls()
    {
        bool crtSelected = surfaceKind == DisplaySurfaceKind.Crt;
        CrtEffectsExpander.IsVisible = crtSelected;
        int presetIndex = shaderOptions.Preset switch
        {
            CrtShaderPreset.Subtle => 1,
            CrtShaderPreset.Classic => 2,
            CrtShaderPreset.Custom => 3,
            _ => 0,
        };
        SyncSelectedIndex(CrtPresetCombo, presetIndex);
        int glowPercent = CrtShaderOptions.StrengthToPercent(shaderOptions.GlowStrength);
        int curvaturePercent = CrtShaderOptions.StrengthToPercent(shaderOptions.CurvatureStrength);
        int maskPercent = CrtShaderOptions.StrengthToPercent(shaderOptions.MaskStrength);
        CrtGlowSlider.Value = glowPercent;
        CrtCurvatureSlider.Value = curvaturePercent;
        CrtMaskSlider.Value = maskPercent;
        CrtGlowValueText.Text = glowPercent.ToString(System.Globalization.CultureInfo.InvariantCulture);
        CrtCurvatureValueText.Text = curvaturePercent.ToString(System.Globalization.CultureInfo.InvariantCulture);
        CrtMaskValueText.Text = maskPercent.ToString(System.Globalization.CultureInfo.InvariantCulture);
        SyncSelectedIndex(CrtMaskStyleCombo, shaderOptions.MaskStyle == CrtMaskStyle.ShadowMask ? 1 : 0);
    }

    private DisplaySurfaceOptions BuildSurfaceOptions() =>
        surfaceKind switch
        {
            DisplaySurfaceKind.LcdLed => DisplaySurfaceOptions.DefaultLcdLed with
            {
                Brightness = surfaceBrightness,
                Contrast = surfaceContrast,
                Sharpness = surfaceSharpness,
                Saturation = surfaceSaturation,
                Tint = surfaceTint,
                Gamma = surfaceGamma,
                ColorTemperature = surfaceColorTemperature,
            },
            DisplaySurfaceKind.Direct => DisplaySurfaceOptions.DefaultDirect,
            _ => new DisplaySurfaceOptions
            {
                Kind = DisplaySurfaceKind.Crt,
                ScanlineGaps = surfaceScanlineGaps,
                PhosphorSoftening = surfacePhosphorSoftening,
                Brightness = surfaceBrightness,
                Contrast = surfaceContrast,
                Sharpness = surfaceSharpness,
                Saturation = surfaceSaturation,
                Tint = surfaceTint,
                Gamma = surfaceGamma,
                ColorTemperature = surfaceColorTemperature,
            },
        };

    private IDisplaySurface ResolveSurface()
    {
        DisplaySurfaceOptions options = BuildSurfaceOptions();

        if (cachedSurface is not null && cachedSurfaceOptions.Equals(options))
        {
            return cachedSurface;
        }

        cachedSurfaceOptions = options;
        cachedSurface = DisplaySurfaces.Create(options);
        return cachedSurface;
    }

    private void SyncScaleCombo()
    {
        bool previous = suppressPanelSync;
        suppressPanelSync = true;
        try
        {
            SyncSelectedIndex(ScaleCombo, scale - MinScale);
        }
        finally
        {
            suppressPanelSync = previous;
        }
    }

    private void SyncNtscControls()
    {
        bool ntscSelected = string.Equals(selectedMonitorId, NtscMonitorId, StringComparison.Ordinal);
        bool rgbSelected = string.Equals(selectedMonitorId, RgbMonitorId, StringComparison.Ordinal);
        bool monochromeSelected = IsMonochromeMonitor(selectedMonitorId);
        NtscOptionsExpander.IsVisible = ntscSelected;
        NoMonitorOptionsNote.IsVisible = !ntscSelected && !rgbSelected && !monochromeSelected;
        SyncSelectedIndex(NtscDecoderCombo, ntscDecoder == NtscDecoder.FourDotWindow ? 1 : 0);
        CrispTextCheckBox.IsChecked = ntscMonochromeTextLines;
        CrispLoResCheckBox.IsChecked = ntscCrispLoRes;
    }

    private NtscFrameProvider ResolveNtscProvider()
    {
        var options = new NtscOptions
        {
            Decoder = ntscDecoder,
            MonochromeTextLines = ntscMonochromeTextLines,
            CrispLoRes = ntscCrispLoRes,
        };

        if (cachedNtscProvider is not null && cachedNtscOptions.Equals(options))
        {
            return cachedNtscProvider;
        }

        cachedNtscOptions = options;
        cachedNtscProvider = defaultNtscProvider.With(options);
        return cachedNtscProvider;
    }

    private void SyncRgbControls()
    {
        bool rgbSelected = string.Equals(selectedMonitorId, RgbMonitorId, StringComparison.Ordinal);
        RgbOptionsExpander.IsVisible = rgbSelected;
        int index = rgbHiResDecode switch
        {
            Video7HiResDecode.PairFill => 1,
            Video7HiResDecode.IsolatedBit => 2,
            _ => 0,
        };
        SyncSelectedIndex(RgbHiResDecodeCombo, index);
    }

    private RgbFrameProvider ResolveRgbProvider()
    {
        var options = new RgbOptions { HiResDecode = rgbHiResDecode };
        if (cachedRgbProvider is not null && cachedRgbOptions.Equals(options))
        {
            return cachedRgbProvider;
        }

        cachedRgbOptions = options;
        cachedRgbProvider = new RgbFrameProvider(options);
        return cachedRgbProvider;
    }

    private void SyncMonochromeControls()
    {
        bool monochromeSelected = IsMonochromeMonitor(selectedMonitorId);
        MonochromeOptionsExpander.IsVisible = monochromeSelected;
        SyncSelectedIndex(MonochromeModeCombo, monochromeMode == MonochromeMode.Shaded ? 1 : 0);
        MonochromeCrispTextCheckBox.IsChecked = monochromeTextLines;
        MonochromeCrispTextCheckBox.IsEnabled = monochromeMode == MonochromeMode.Shaded;
    }

    private IFrameProvider<ICompositeSignal>? ResolveMonochromeProvider()
    {
        if (!IsMonochromeMonitor(selectedMonitorId))
        {
            return cachedMonochromeProvider;
        }

        var options = new MonochromeOptions
        {
            Mode = monochromeMode,
            MonochromeTextLines = monochromeTextLines,
        };

        if (cachedMonochromeProvider is not null
            && cachedMonochromeOptions.Equals(options)
            && string.Equals(cachedMonochromeMonitorId, selectedMonitorId, StringComparison.Ordinal))
        {
            return cachedMonochromeProvider;
        }

        cachedMonochromeOptions = options;
        cachedMonochromeMonitorId = selectedMonitorId;
        cachedMonochromeProvider = selectedMonitorId switch
        {
            GreenscaleMonitorId => new GreenscaleFrameProvider(options),
            AmberscaleMonitorId => new AmberscaleFrameProvider(options),
            _ => new GreyscaleFrameProvider(options),
        };
        return cachedMonochromeProvider;
    }

    private void OnDisplayOptionsToggleClick(object? sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        SetDisplayOptionsOpen(!displayOptionsOpen);
    }

    private void OnDisplayOptionsCollapseClick(object? sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        SetDisplayOptionsOpen(false);
    }

    private void OnDisplayPortChanged(object? sender, SelectionChangedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (suppressPanelSync)
        {
            return;
        }

        if (DisplayPortCombo.SelectedItem is ComboBoxItem { Tag: string outputName })
        {
            SelectOutput(outputName);
        }

        ReturnFocusToWindow();
    }

    private void OnMonitorChanged(object? sender, SelectionChangedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (suppressPanelSync)
        {
            return;
        }

        if (MonitorCombo.SelectedItem is ComboBoxItem { Tag: string monitorId })
        {
            SelectMonitor(monitorId);
        }

        ReturnFocusToWindow();
    }

    private void OnScaleChanged(object? sender, SelectionChangedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (suppressPanelSync)
        {
            return;
        }

        if (ScaleCombo.SelectedItem is ComboBoxItem { Tag: int selectedScale } && selectedScale != scale)
        {
            Scale = selectedScale;
        }

        ReturnFocusToWindow();
    }

    private void OnRgbHiResDecodeChanged(object? sender, SelectionChangedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (suppressPanelSync)
        {
            return;
        }

        if (RgbHiResDecodeCombo.SelectedItem is ComboBoxItem { Tag: Video7HiResDecode decode })
        {
            SetRgbHiResDecode(decode);
        }

        ReturnFocusToWindow();
    }

    private void OnSurfaceChanged(object? sender, SelectionChangedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (suppressPanelSync)
        {
            return;
        }

        if (SurfaceCombo.SelectedItem is ComboBoxItem { Tag: DisplaySurfaceKind kind })
        {
            SetSurfaceKind(kind);
        }

        ReturnFocusToWindow();
    }

    private void OnScanlineGapsChanged(object? sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (suppressPanelSync)
        {
            return;
        }

        SetSurfaceScanlineGaps(ScanlineGapsCheckBox.IsChecked == true);
        ReturnFocusToWindow();
    }

    private void OnPhosphorSofteningChanged(object? sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (suppressPanelSync)
        {
            return;
        }

        SetSurfacePhosphorSoftening(PhosphorSofteningCheckBox.IsChecked == true);
        ReturnFocusToWindow();
    }

    private void OnSurfaceSliderChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (suppressPanelSync || e.Property != Slider.ValueProperty)
        {
            return;
        }

        if (ReferenceEquals(sender, BrightnessSlider))
        {
            SetSurfaceBrightnessPercent(SliderPercent(BrightnessSlider));
        }
        else if (ReferenceEquals(sender, ContrastSlider))
        {
            SetSurfaceContrastPercent(SliderPercent(ContrastSlider));
        }
        else if (ReferenceEquals(sender, SharpnessSlider))
        {
            SetSurfaceSharpnessPercent(SliderPercent(SharpnessSlider));
        }
        else if (ReferenceEquals(sender, SaturationSlider))
        {
            SetSurfaceSaturationPercent(SliderPercent(SaturationSlider));
        }
        else if (ReferenceEquals(sender, TintSlider))
        {
            SetSurfaceTintPercent(SliderSignedPercent(TintSlider));
        }
        else if (ReferenceEquals(sender, GammaSlider))
        {
            SetSurfaceGammaPercent(SliderPercent(GammaSlider));
        }
        else if (ReferenceEquals(sender, ColorTemperatureSlider))
        {
            SetSurfaceColorTemperaturePercent(SliderSignedPercent(ColorTemperatureSlider));
        }

        ReturnFocusToWindow();
    }

    private void OnResetSurfaceDialsClick(object? sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (suppressPanelSync)
        {
            return;
        }

        ResetSurfaceDials();
        ReturnFocusToWindow();
    }

    private void OnCrtPresetChanged(object? sender, SelectionChangedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (suppressPanelSync)
        {
            return;
        }

        if (CrtPresetCombo.SelectedItem is ComboBoxItem { Tag: CrtShaderPreset preset })
        {
            SetShaderPreset(preset);
        }

        ReturnFocusToWindow();
    }

    private void OnCrtMaskStyleChanged(object? sender, SelectionChangedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (suppressPanelSync)
        {
            return;
        }

        if (CrtMaskStyleCombo.SelectedItem is ComboBoxItem { Tag: CrtMaskStyle maskStyle })
        {
            SetShaderMaskStyle(maskStyle);
        }

        ReturnFocusToWindow();
    }

    private void OnCrtSliderChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (suppressPanelSync || e.Property != Slider.ValueProperty)
        {
            return;
        }

        if (ReferenceEquals(sender, CrtGlowSlider))
        {
            SetShaderGlowPercent(SliderPercent(CrtGlowSlider));
        }
        else if (ReferenceEquals(sender, CrtCurvatureSlider))
        {
            SetShaderCurvaturePercent(SliderPercent(CrtCurvatureSlider));
        }
        else if (ReferenceEquals(sender, CrtMaskSlider))
        {
            SetShaderMaskPercent(SliderPercent(CrtMaskSlider));
        }
    }

    private void OnNtscDecoderChanged(object? sender, SelectionChangedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (suppressPanelSync)
        {
            return;
        }

        if (NtscDecoderCombo.SelectedItem is ComboBoxItem { Tag: NtscDecoder decoder })
        {
            SetNtscDecoder(decoder);
        }

        ReturnFocusToWindow();
    }

    private void OnMonochromeModeChanged(object? sender, SelectionChangedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (suppressPanelSync)
        {
            return;
        }

        if (MonochromeModeCombo.SelectedItem is ComboBoxItem { Tag: MonochromeMode mode })
        {
            SetMonochromeMode(mode);
        }

        ReturnFocusToWindow();
    }

    private void OnCrispTextChanged(object? sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (suppressPanelSync)
        {
            return;
        }

        SetNtscMonochromeTextLines(CrispTextCheckBox.IsChecked == true);
        ReturnFocusToWindow();
    }

    private void OnCrispLoResChanged(object? sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (suppressPanelSync)
        {
            return;
        }

        SetNtscCrispLoRes(CrispLoResCheckBox.IsChecked == true);
        ReturnFocusToWindow();
    }

    private void OnMonochromeCrispTextChanged(object? sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (suppressPanelSync)
        {
            return;
        }

        SetMonochromeTextLines(MonochromeCrispTextCheckBox.IsChecked == true);
        ReturnFocusToWindow();
    }

    private void OnPanelDropDownClosed(object? sender, EventArgs e)
    {
        _ = sender;
        _ = e;
        ReturnFocusToWindow();
    }

    private void OnNtscOptionsExpanderToggled(object? sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        ReturnFocusToWindow();
    }

    private void ReturnFocusToWindow()
    {
        if (!isClosed)
        {
            Focus();
        }
    }

    private void EnsurePresenterSize(int width, int height)
    {
        if (presenter.Width == width && presenter.Height == height)
        {
            return;
        }

        presenter.Resize(width, height);
        VideoImage.Source = presenter.Bitmap;
        CrtShaderPicture.Source = presenter.Bitmap;
    }

    private void PresentShaderOrPlainSurface()
    {
        bool useShader = surfaceKind == DisplaySurfaceKind.Crt
            && !shaderOptions.IsOff
            && !shaderFallbackActive
            && !displayIsBlank;
        VideoImage.IsVisible = true;
        CrtShaderPicture.IsVisible = useShader;
        if (useShader)
        {
            CrtShaderPicture.Source = presenter.Bitmap;
            CrtShaderPicture.Options = shaderOptions;
            CrtShaderPicture.Monochrome = IsMonochromeMonitor(selectedMonitorId);
            CrtShaderPicture.InvalidateVisual();
            return;
        }

        VideoImage.InvalidateVisual();
    }

    private void OnCrtShaderFallback(object? sender, CrtShaderDrawStatus status)
    {
        _ = sender;
        if (isClosed || status is CrtShaderDrawStatus.DrawnGpu or CrtShaderDrawStatus.DrawnRaster)
        {
            return;
        }

        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => OnCrtShaderFallback(sender, status));
            return;
        }

        shaderFallbackActive = true;
        PresentShaderOrPlainSurface();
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
        /// Gets or sets the configured NTSC provider used when <see cref="MonitorId"/> is <c>ntsc</c>.
        /// </summary>
        public NtscFrameProvider? NtscProvider { get; set; }

        /// <summary>
        /// Gets or sets the configured RGB provider used when <see cref="MonitorId"/> is <c>rgb</c>.
        /// </summary>
        public RgbFrameProvider? RgbProvider { get; set; }

        /// <summary>
        /// Gets or sets the configured monochrome provider used when <see cref="MonitorId"/> is a greyscale-family monitor.
        /// </summary>
        public IFrameProvider<ICompositeSignal>? MonochromeProvider { get; set; }

        /// <summary>
        /// Gets the leased frame when <see cref="Visit{TSignal}"/> returns <see langword="true"/>.
        /// </summary>
        public VideoFrame Frame { get; private set; }

        /// <summary>
        /// Gets the presentation hints captured with the leased frame.
        /// </summary>
        public DisplayFrameHints Hints { get; private set; } = DisplayFrameHints.None;

        /// <summary>
        /// Gets or sets a value indicating whether RGB text-fetch hints should be captured.
        /// </summary>
        public bool NeedHints { get; set; }

        /// <summary>
        /// Gets or sets reusable storage for RGB text-fetch hints.
        /// </summary>
        public bool[] HintBuffer { get; set; } = [];

        /// <inheritdoc />
        public bool Visit<TSignal>(IVideoSignalSource<TSignal> output)
            where TSignal : class, IVideoSignal
        {
            Frame = default;
            Hints = DisplayFrameHints.None;
            if (MonitorId is null)
            {
                return false;
            }

            if (string.Equals(MonitorId, NtscMonitorId, StringComparison.Ordinal)
                && NtscProvider is IFrameProvider<TSignal> ntscProvider)
            {
                return output.TryAcquireLatestFrame(ntscProvider, out VideoFrame ntscFrame) && Assign(ntscFrame);
            }

            if (string.Equals(MonitorId, RgbMonitorId, StringComparison.Ordinal)
                && RgbProvider is IFrameProvider<TSignal> rgbProvider)
            {
                if (!output.TryAcquireLatestFrame(rgbProvider, out VideoFrame rgbFrame))
                {
                    return false;
                }

                return output is IVideoSignalSource<IRgbSignal> rgbOutput
                    ? AssignRgb(rgbOutput, rgbFrame)
                    : Assign(rgbFrame);
            }

            if (IsMonochromeMonitor(MonitorId)
                && MonochromeProvider is IFrameProvider<TSignal> monochromeProvider)
            {
                return output.TryAcquireLatestFrame(monochromeProvider, out VideoFrame monochromeFrame) && Assign(monochromeFrame);
            }

            if (!FrameProviders.TryGet(MonitorId, out IFrameProvider<TSignal>? provider))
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

        private bool AssignRgb(IVideoSignalSource<IRgbSignal> output, VideoFrame frame)
        {
            Frame = frame;
            bool[] buffer = HintBuffer;
            Hints = DisplayFrameHints.CaptureMatched(output, frame.Info.Sequence, NeedHints, ref buffer);
            HintBuffer = buffer;
            return true;
        }
    }
}