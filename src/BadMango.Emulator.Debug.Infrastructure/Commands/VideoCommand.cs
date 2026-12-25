// <copyright file="VideoCommand.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Commands;

using System.Text;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;
using BadMango.Emulator.Rendering;

/// <summary>
/// Command to manage the video display window and inspect the video pipeline.
/// </summary>
/// <remarks>
/// <para>
/// This command provides subcommands to open, close, and configure the video
/// display window. The video window shows the emulated display output and
/// accepts keyboard input.
/// </para>
/// <para>
/// Subcommands:
/// </para>
/// <list type="bullet">
/// <item><description>open - Opens the video display window</description></item>
/// <item><description>close - Closes the video display window</description></item>
/// <item><description>scale &lt;n&gt; - Sets the display scale (1-4)</description></item>
/// <item><description>color &lt;mode&gt; - Sets the monitor (green, amber, white, color)</description></item>
/// <item><description>ntsc decoder|text|lores - Sets an NTSC option on the open window</description></item>
/// <item><description>mono mode|text - Sets a monochrome option on the open window</description></item>
/// <item><description>surface - Sets the Display Surface and its dials on the open window</description></item>
/// <item><description>crt - Sets CRT shader presets and per-effect controls on the open window</description></item>
/// <item><description>fps [on|off] - Toggles FPS display overlay</description></item>
/// <item><description>refresh - Captures a frame through <c>RequestFrame()</c></description></item>
/// <item><description>stats - Prints the pipeline counters</description></item>
/// <item><description>screenshot - Writes the latest frame as a PNG</description></item>
/// <item><description>signal - Writes the latest raw signal</description></item>
/// <item><description>switches - Prints the latest captured switch log</description></item>
/// </list>
/// </remarks>
[DeviceDebugCommand]
public sealed class VideoCommand : CommandHandlerBase, ICommandHelp
{
    private const string NtscMonitorId = "ntsc";
    private const string RgbMonitorId = "rgb";
    private const string GreenscaleMonitorId = "greenscale";
    private const string AmberscaleMonitorId = "amberscale";
    private const string GreyscaleMonitorId = "greyscale";

    private readonly IDebugWindowManager? windowManager;
    private readonly ScreenshotAcquireVisitor screenshotVisitor = new();
    private readonly SignalAcquireVisitor signalVisitor = new();
    private readonly CompatibleMonitorsVisitor monitorsVisitor = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="VideoCommand"/> class.
    /// </summary>
    /// <param name="windowManager">
    /// Optional debug window manager for managing the video window.
    /// </param>
    public VideoCommand(IDebugWindowManager? windowManager = null)
        : base("video", "Manage the video display window")
    {
        this.windowManager = windowManager;
    }

    /// <inheritdoc/>
    public string Synopsis =>
        "video [open|close|scale <n>|color <mode>|ntsc decoder <4dot|filtered>|ntsc text <color|crisp>|ntsc lores <plain|crisp>|rgb hires <selective|pair|isolated>|mono mode <raw|shaded>|mono text <crisp|dots>|surface <crt|lcd>|surface gaps <on|off>|surface soften <on|off>|surface brightness <0-100>|surface contrast <0-100>|surface sharpness <0-100>|surface saturation <0-100>|surface tint <-100-100>|surface gamma <0-100>|surface temperature <-100-100>|crt preset <off|subtle|classic|custom>|crt glow <0-100>|crt curvature <0-100>|crt mask <0-100>|crt maskstyle <grille|shadow>|fps [on|off]|refresh|stats|screenshot <path.png> [output] [monitor] [decoder=<4dot|filtered>] [text=<color|crisp>] [lores=<plain|crisp>] [hires=<selective|pair|isolated>] [mode=<raw|shaded>] [monotext=<crisp|dots>] [surface=<crt|lcd|direct>] [gaps=<on|off>] [soften=<on|off>] [brightness=<0-100>] [contrast=<0-100>] [sharpness=<0-100>] [saturation=<0-100>] [tint=<-100-100>] [gamma=<0-100>] [temperature=<-100-100>]|signal <path> [output]|switches]";

    /// <inheritdoc/>
    public string DetailedDescription =>
        "Manages the video display window for viewing emulated graphics output. " +
        "The window shows the current display mode (text, lo-res, or hi-res) " +
        "and accepts keyboard input that is forwarded to the emulated system. " +
        "Pipeline commands work with the window closed and in headless mode.\n\n" +
        "Subcommands:\n" +
        "  open     - Open the video display window\n" +
        "  close    - Close the video display window\n" +
        "  scale n  - Set display scale (1=native, 2=2×, 3=3×, 4=4×)\n" +
        "  color m  - Set monitor: green, amber, white, or color\n" +
        "  ntsc decoder <4dot|filtered> - Set the NTSC decoder on the open window\n" +
        "  ntsc text <color|crisp> - Set mixed-mode text to color fringes or crisp white\n" +
        "  ntsc lores <plain|crisp> - Set lo-res cells to plain or crisp\n" +
        "  rgb hires <selective|pair|isolated> - Set Video-7 6-color hi-res decode\n" +
        "  mono mode <raw|shaded> - Set greyscale-family rendering to raw dots or shaded\n" +
        "  mono text <crisp|dots> - Set mixed-mode text in shaded mode to crisp or shaded dots\n" +
        "  surface <crt|lcd> - Set the Display Surface on the open window\n" +
        "  surface gaps <on|off> - Set CRT scanline gaps\n" +
        "  surface soften <on|off> - Set CRT phosphor softening\n" +
        "  surface brightness <0-100> - Set surface brightness as an integer percent (50 is identity)\n" +
        "  surface contrast <0-100> - Set surface contrast as an integer percent (50 is identity)\n" +
        "  surface sharpness <0-100> - Set surface sharpness as an integer percent (50 is identity)\n" +
        "  surface saturation <0-100> - Set surface saturation as an integer percent (50 is identity)\n" +
        "  surface tint <-100-100> - Set surface tint as a signed integer percent (0 is identity)\n" +
        "  surface gamma <0-100> - Set surface gamma as an integer percent (50 is identity)\n" +
        "  surface temperature <-100-100> - Set surface color temperature as a signed integer percent (0 is identity)\n" +
        "  crt preset <off|subtle|classic|custom> - Set the CRT shader preset\n" +
        "  crt glow <0-100> - Set CRT glow strength as an integer percent\n" +
        "  crt curvature <0-100> - Set CRT curvature strength as an integer percent\n" +
        "  crt mask <0-100> - Set CRT mask strength as an integer percent\n" +
        "  crt maskstyle <grille|shadow> - Set CRT mask style\n" +
        "  fps      - Toggle FPS display, or 'fps on'/'fps off'\n" +
        "  refresh  - Request a frame capture (works with the window closed)\n" +
        "  stats    - Print video pipeline counters\n" +
        "  screenshot <path.png> [output] [monitor] [decoder=<4dot|filtered>] [text=<color|crisp>] [lores=<plain|crisp>] [hires=<selective|pair|isolated>] [mode=<raw|shaded>] [monotext=<crisp|dots>] [surface=<crt|lcd|direct>] [gaps=<on|off>] [soften=<on|off>] [brightness=<0-100>] [contrast=<0-100>] [sharpness=<0-100>] [saturation=<0-100>] [tint=<-100-100>] [gamma=<0-100>] [temperature=<-100-100>] - Write the latest frame as PNG\n" +
        "  signal <path> [output] - Write the latest raw signal\n" +
        "  switches - Print the latest captured switch log";

    /// <inheritdoc/>
    public IReadOnlyList<CommandOption> Options { get; } =
    [
        new("open", null, "subcommand", "Open the video display window", null),
        new("close", null, "subcommand", "Close the video display window", null),
        new("scale <n>", null, "subcommand", "Set display scale factor (1-4)", null),
        new("color <mode>", null, "subcommand", "Set monitor: green, amber, white, or color", null),
        new("ntsc decoder <4dot|filtered>", null, "subcommand", "Set the NTSC decoder on the open window", null),
        new("ntsc text <color|crisp>", null, "subcommand", "Set mixed-mode NTSC text to color or crisp", null),
        new("ntsc lores <plain|crisp>", null, "subcommand", "Set NTSC lo-res cells to plain or crisp", null),
        new("rgb hires <selective|pair|isolated>", null, "subcommand", "Set Video-7 6-color hi-res decode", null),
        new("mono mode <raw|shaded>", null, "subcommand", "Set greyscale-family rendering to raw dots or shaded", null),
        new("mono text <crisp|dots>", null, "subcommand", "Set mixed-mode text in shaded mode to crisp or dots", null),
        new("surface <crt|lcd>", null, "subcommand", "Set the Display Surface on the open window", null),
        new("surface gaps <on|off>", null, "subcommand", "Set CRT scanline gaps", null),
        new("surface soften <on|off>", null, "subcommand", "Set CRT phosphor softening", null),
        new("surface brightness <0-100>", null, "subcommand", "Set surface brightness as an integer percent", null),
        new("surface contrast <0-100>", null, "subcommand", "Set surface contrast as an integer percent", null),
        new("surface sharpness <0-100>", null, "subcommand", "Set surface sharpness as an integer percent", null),
        new("surface saturation <0-100>", null, "subcommand", "Set surface saturation as an integer percent", null),
        new("surface tint <-100-100>", null, "subcommand", "Set surface tint as a signed integer percent", null),
        new("surface gamma <0-100>", null, "subcommand", "Set surface gamma as an integer percent", null),
        new("surface temperature <-100-100>", null, "subcommand", "Set surface color temperature as a signed integer percent", null),
        new("crt preset <off|subtle|classic|custom>", null, "subcommand", "Set the CRT shader preset", null),
        new("crt glow <0-100>", null, "subcommand", "Set CRT glow strength as an integer percent", null),
        new("crt curvature <0-100>", null, "subcommand", "Set CRT curvature strength as an integer percent", null),
        new("crt mask <0-100>", null, "subcommand", "Set CRT mask strength as an integer percent", null),
        new("crt maskstyle <grille|shadow>", null, "subcommand", "Set CRT mask style", null),
        new("fps [on|off]", null, "subcommand", "Toggle or set FPS display overlay", null),
        new("refresh", null, "subcommand", "Request a frame capture", null),
        new("stats", null, "subcommand", "Print video pipeline counters", null),
        new("screenshot <path.png> [output] [monitor] [decoder=] [text=] [lores=] [hires=] [mode=] [monotext=] [surface=] [gaps=] [soften=] [brightness=] [contrast=] [sharpness=] [saturation=] [tint=] [gamma=] [temperature=]", null, "subcommand", "Write the latest frame as a PNG", null),
        new("signal <path> [output]", null, "subcommand", "Write the latest raw signal", null),
        new("switches", null, "subcommand", "Print the latest captured switch log", null),
    ];

    /// <inheritdoc/>
    public IReadOnlyList<string> Examples { get; } =
    [
        "video open              Open the video display window",
        "video close             Close the video display window",
        "video scale 2           Set display scale to 2× (default)",
        "video scale 1           Set display to native resolution",
        "video color green       Set classic green phosphor display",
        "video color amber       Set amber phosphor display",
        "video color white       Set white phosphor display",
        "video color color       Set full color mode for graphics",
        "video ntsc decoder 4dot Set the 4-dot NTSC decoder",
        "video ntsc text color   Draw mixed-mode text with color fringes",
        "video ntsc lores plain  Draw lo-res cells without crisp fill",
        "video rgb hires pair    Use pair-fill 6-color hi-res decode",
        "video mono mode shaded  Draw greyscale-family graphics as shaded luminance",
        "video mono text dots    Draw mixed-mode text as shaded dots",
        "video surface lcd       Present the crisp LCD/LED surface",
        "video surface gaps on   Darken CRT scanline gaps",
        "video surface brightness 25  Dim the open window to 25 percent",
        "video surface tint -20  Shift surface tint toward green",
        "video crt preset classic  Apply the Classic CRT shader preset",
        "video crt glow 45       Set CRT glow to 45 percent",
        "video crt maskstyle shadow  Use the shadow-mask pattern",
        "video fps               Toggle FPS display",
        "video fps on            Enable FPS display",
        "video refresh           Capture a frame",
        "video stats             Print pipeline counters",
        "video screenshot frame.png",
        "video screenshot frame.png composite ntsc",
        "video screenshot frame.png composite ntsc decoder=4dot text=color lores=plain",
        "video screenshot frame.png rgb rgb hires=selective",
        "video screenshot frame.png composite greyscale mode=shaded monotext=crisp",
        "video signal frame.sig",
        "video switches          Print the captured switch log",
    ];

    /// <inheritdoc/>
    public string? SideEffects =>
        "Opens, closes, or modifies the video display window, captures a frame, or writes a screenshot or signal file.";

    /// <inheritdoc/>
    public IReadOnlyList<string> SeeAlso { get; } = ["print", "plot", "hplot", "gr", "hgr", "text"];

    /// <inheritdoc/>
    public override CommandResult Execute(ICommandContext context, string[] args)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (args.Length == 0)
        {
            return ShowStatus(context);
        }

        string subcommand = args[0].ToLowerInvariant();
        string[] subArgs = args.Length > 1 ? args[1..] : [];

        return subcommand switch
        {
            "open" => OpenWindow(context),
            "close" => CloseWindow(context),
            "scale" => SetScale(context, subArgs),
            "color" => SetColorMode(context, subArgs),
            "ntsc" => SetNtscOption(context, subArgs),
            "rgb" => SetRgbOption(context, subArgs),
            "mono" => SetMonoOption(context, subArgs),
            "surface" => SetSurfaceOption(context, subArgs),
            "crt" => SetCrtOption(context, subArgs),
            "fps" => ToggleFps(context, subArgs),
            "refresh" => RefreshDisplay(context),
            "stats" => ShowStats(context),
            "screenshot" => WriteScreenshot(context, subArgs),
            "signal" => WriteSignal(context, subArgs),
            "switches" => ShowSwitches(context),
            _ => CommandResult.Error($"Unknown subcommand: {subcommand}. Use 'help video' for usage."),
        };
    }

    private static bool IsMonochromeMonitor(string? monitorId) =>
        string.Equals(monitorId, GreyscaleMonitorId, StringComparison.Ordinal)
        || string.Equals(monitorId, GreenscaleMonitorId, StringComparison.Ordinal)
        || string.Equals(monitorId, AmberscaleMonitorId, StringComparison.Ordinal);

    private static IMachine? GetMachine(ICommandContext context) =>
        (context as IDebugContext)?.Machine;

    private static IVideoOutput[] GetOutputs(IMachine machine) =>
        [.. machine.GetComponents<IVideoOutput>()];

    private static CommandResult RequireMachine(ICommandContext context, out IMachine machine)
    {
        IMachine? attached = GetMachine(context);
        if (attached is null)
        {
            machine = null!;
            return CommandResult.Error("No machine attached.");
        }

        machine = attached;
        return CommandResult.Ok();
    }

    private static bool TryResolvePath(ICommandContext context, string raw, out string resolved, out string? error)
    {
        IDebugPathResolver? resolver = (context as IDebugContext)?.PathResolver;
        if (resolver is null)
        {
            resolved = raw;
            error = null;
            return true;
        }

        if (!resolver.TryResolve(raw, out string? resolvedPath) || resolvedPath is null)
        {
            resolved = string.Empty;
            error = $"Cannot resolve path: '{raw}'.";
            return false;
        }

        resolved = resolvedPath;
        error = null;
        return true;
    }

    private static CommandResult WriteFile(string path, byte[] bytes)
    {
        string? directory = Path.GetDirectoryName(path);
        string tempPath = Path.Join(
            string.IsNullOrEmpty(directory) ? "." : directory,
            Path.GetFileName(path) + ".tmp");
        try
        {
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllBytes(tempPath, bytes);
            File.Move(tempPath, path, overwrite: true);
            return CommandResult.Ok();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            TryDelete(tempPath);
            return CommandResult.Error($"Failed to write '{path}': {ex.Message}");
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"Failed to delete temporary file '{path}'.", ex);
        }
    }

    private static string FormatSwitches(DisplaySwitchState state)
    {
        var builder = new StringBuilder();
        foreach (DisplaySwitch which in Enum.GetValues<DisplaySwitch>())
        {
            if (!state[which])
            {
                continue;
            }

            if (builder.Length > 0)
            {
                builder.Append(' ');
            }

            builder.Append(which);
        }

        return builder.Length == 0 ? "none" : builder.ToString();
    }

    private static int ScannerLine(uint cycleInFrame) =>
        ((int)cycleInFrame / ScannerAddress.CyclesPerLine) - ScannerAddress.VBlankLines;

    private static int ScannerColumn(uint cycleInFrame) =>
        (int)cycleInFrame % ScannerAddress.CyclesPerLine;

    private static bool TryParseScreenshotArguments(
        string[] args,
        out string? outputName,
        out string? monitorName,
        out NtscOptions options,
        out bool hasNtscOptions,
        out RgbOptions rgbOptions,
        out bool hasRgbOptions,
        out MonochromeOptions monochromeOptions,
        out bool hasMonochromeOptions,
        out DisplaySurfaceOptions surfaceOptions,
        out string? error)
    {
        outputName = null;
        monitorName = null;
        options = new NtscOptions();
        hasNtscOptions = false;
        rgbOptions = new RgbOptions();
        hasRgbOptions = false;
        monochromeOptions = new MonochromeOptions();
        hasMonochromeOptions = false;
        surfaceOptions = DisplaySurfaceOptions.DefaultCrt;
        error = null;

        List<string> positional = [];
        bool sawOption = false;
        bool sawDecoder = false;
        bool sawText = false;
        bool sawLoRes = false;
        bool sawHiRes = false;
        bool sawMode = false;
        bool sawMonoText = false;
        bool sawSurface = false;
        bool sawGaps = false;
        bool sawSoften = false;
        bool sawBrightness = false;
        bool sawContrast = false;
        bool sawSharpness = false;
        bool sawSaturation = false;
        bool sawTint = false;
        bool sawGamma = false;
        bool sawTemperature = false;
        NtscDecoder decoder = NtscDecoder.FilteredYiq;
        bool crispText = true;
        bool crispLoRes = true;
        Video7HiResDecode hiResDecode = Video7HiResDecode.SelectiveFill;
        MonochromeMode monochromeMode = MonochromeMode.RawDots;
        bool monochromeTextLines = true;

        for (int index = 1; index < args.Length; index++)
        {
            string argument = args[index];
            int separator = argument.IndexOf('=');
            if (separator < 0)
            {
                if (sawOption)
                {
                    error = "Screenshot NTSC options must follow the positional arguments.";
                    return false;
                }

                positional.Add(argument);
                continue;
            }

            sawOption = true;
            if (separator == 0 || separator == argument.Length - 1)
            {
                error = $"Malformed screenshot option '{argument}'.";
                return false;
            }

            string key = argument[..separator];
            string value = argument[(separator + 1)..];
            if (key.Equals("decoder", StringComparison.OrdinalIgnoreCase))
            {
                hasNtscOptions = true;
                if (sawDecoder)
                {
                    error = "Screenshot option 'decoder' was repeated.";
                    return false;
                }

                sawDecoder = true;
                if (value.Equals("4dot", StringComparison.OrdinalIgnoreCase))
                {
                    decoder = NtscDecoder.FourDotWindow;
                }
                else if (value.Equals("filtered", StringComparison.OrdinalIgnoreCase))
                {
                    decoder = NtscDecoder.FilteredYiq;
                }
                else
                {
                    error = "Screenshot decoder must be: 4dot or filtered.";
                    return false;
                }
            }
            else if (key.Equals("text", StringComparison.OrdinalIgnoreCase))
            {
                hasNtscOptions = true;
                if (sawText)
                {
                    error = "Screenshot option 'text' was repeated.";
                    return false;
                }

                sawText = true;
                if (value.Equals("color", StringComparison.OrdinalIgnoreCase))
                {
                    crispText = false;
                }
                else if (value.Equals("crisp", StringComparison.OrdinalIgnoreCase))
                {
                    crispText = true;
                }
                else
                {
                    error = "Screenshot text must be: color or crisp.";
                    return false;
                }
            }
            else if (key.Equals("lores", StringComparison.OrdinalIgnoreCase))
            {
                hasNtscOptions = true;
                if (sawLoRes)
                {
                    error = "Screenshot option 'lores' was repeated.";
                    return false;
                }

                sawLoRes = true;
                if (value.Equals("plain", StringComparison.OrdinalIgnoreCase))
                {
                    crispLoRes = false;
                }
                else if (value.Equals("crisp", StringComparison.OrdinalIgnoreCase))
                {
                    crispLoRes = true;
                }
                else
                {
                    error = "Screenshot lores must be: plain or crisp.";
                    return false;
                }
            }
            else if (key.Equals("hires", StringComparison.OrdinalIgnoreCase))
            {
                hasRgbOptions = true;
                if (sawHiRes)
                {
                    error = "Screenshot option 'hires' was repeated.";
                    return false;
                }

                sawHiRes = true;
                Video7HiResDecode? parsed = value.ToLowerInvariant() switch
                {
                    "selective" => Video7HiResDecode.SelectiveFill,
                    "pair" => Video7HiResDecode.PairFill,
                    "isolated" => Video7HiResDecode.IsolatedBit,
                    _ => null,
                };
                if (parsed is null)
                {
                    error = "Screenshot hires must be: selective, pair, or isolated.";
                    return false;
                }

                hiResDecode = parsed.Value;
            }
            else if (key.Equals("mode", StringComparison.OrdinalIgnoreCase))
            {
                hasMonochromeOptions = true;
                if (sawMode)
                {
                    error = "Screenshot option 'mode' was repeated.";
                    return false;
                }

                sawMode = true;
                if (value.Equals("raw", StringComparison.OrdinalIgnoreCase))
                {
                    monochromeMode = MonochromeMode.RawDots;
                }
                else if (value.Equals("shaded", StringComparison.OrdinalIgnoreCase))
                {
                    monochromeMode = MonochromeMode.Shaded;
                }
                else
                {
                    error = "Screenshot mode must be: raw or shaded.";
                    return false;
                }
            }
            else if (IsScreenshotSurfaceOption(key))
            {
                if (!TryApplyScreenshotSurfaceOption(
                    key,
                    value,
                    ref surfaceOptions,
                    ref sawSurface,
                    ref sawGaps,
                    ref sawSoften,
                    ref sawBrightness,
                    ref sawContrast,
                    ref sawSharpness,
                    ref sawSaturation,
                    ref sawTint,
                    ref sawGamma,
                    ref sawTemperature,
                    out error))
                {
                    return false;
                }
            }
            else if (key.Equals("monotext", StringComparison.OrdinalIgnoreCase))
            {
                hasMonochromeOptions = true;
                if (sawMonoText)
                {
                    error = "Screenshot option 'monotext' was repeated.";
                    return false;
                }

                sawMonoText = true;
                if (value.Equals("crisp", StringComparison.OrdinalIgnoreCase))
                {
                    monochromeTextLines = true;
                }
                else if (value.Equals("dots", StringComparison.OrdinalIgnoreCase))
                {
                    monochromeTextLines = false;
                }
                else
                {
                    error = "Screenshot monotext must be: crisp or dots.";
                    return false;
                }
            }
            else
            {
                error = $"Unknown screenshot option '{key}'.";
                return false;
            }
        }

        if (positional.Count > 2)
        {
            error = "Usage: video screenshot <path.png> [output] [monitor] [decoder=<4dot|filtered>] [text=<color|crisp>] [lores=<plain|crisp>] [hires=<selective|pair|isolated>] [mode=<raw|shaded>] [monotext=<crisp|dots>]";
            return false;
        }

        outputName = positional.Count > 0 ? positional[0] : null;
        monitorName = positional.Count > 1 ? positional[1] : null;
        options = new NtscOptions
        {
            Decoder = decoder,
            MonochromeTextLines = crispText,
            CrispLoRes = crispLoRes,
        };
        rgbOptions = new RgbOptions { HiResDecode = hiResDecode };
        monochromeOptions = new MonochromeOptions
        {
            Mode = monochromeMode,
            MonochromeTextLines = monochromeTextLines,
        };
        return true;
    }

    private static bool IsScreenshotSurfaceOption(string key) =>
        key.Equals("surface", StringComparison.OrdinalIgnoreCase)
        || key.Equals("gaps", StringComparison.OrdinalIgnoreCase)
        || key.Equals("soften", StringComparison.OrdinalIgnoreCase)
        || key.Equals("brightness", StringComparison.OrdinalIgnoreCase)
        || key.Equals("contrast", StringComparison.OrdinalIgnoreCase)
        || key.Equals("sharpness", StringComparison.OrdinalIgnoreCase)
        || key.Equals("saturation", StringComparison.OrdinalIgnoreCase)
        || key.Equals("color", StringComparison.OrdinalIgnoreCase)
        || key.Equals("tint", StringComparison.OrdinalIgnoreCase)
        || key.Equals("gamma", StringComparison.OrdinalIgnoreCase)
        || key.Equals("temperature", StringComparison.OrdinalIgnoreCase)
        || key.Equals("colortemperature", StringComparison.OrdinalIgnoreCase);

    private static DisplaySurfaceOptions CopyPictureDials(DisplaySurfaceOptions source, DisplaySurfaceOptions destination) =>
        destination with
        {
            Brightness = source.Brightness,
            Contrast = source.Contrast,
            Sharpness = source.Sharpness,
            Saturation = source.Saturation,
            Tint = source.Tint,
            Gamma = source.Gamma,
            ColorTemperature = source.ColorTemperature,
        };

    private static bool TryApplyScreenshotSurfaceOption(
        string key,
        string value,
        ref DisplaySurfaceOptions surfaceOptions,
        ref bool sawSurface,
        ref bool sawGaps,
        ref bool sawSoften,
        ref bool sawBrightness,
        ref bool sawContrast,
        ref bool sawSharpness,
        ref bool sawSaturation,
        ref bool sawTint,
        ref bool sawGamma,
        ref bool sawTemperature,
        out string? error)
    {
        error = null;
        if (key.Equals("surface", StringComparison.OrdinalIgnoreCase))
        {
            if (sawSurface)
            {
                error = "Screenshot option 'surface' was repeated.";
                return false;
            }

            sawSurface = true;
            DisplaySurfaceKind? kind = value.ToLowerInvariant() switch
            {
                "crt" => DisplaySurfaceKind.Crt,
                "lcd" => DisplaySurfaceKind.LcdLed,
                "direct" => DisplaySurfaceKind.Direct,
                _ => null,
            };
            if (kind is null)
            {
                error = "Screenshot surface must be: crt, lcd, or direct.";
                return false;
            }

            surfaceOptions = kind.Value switch
            {
                DisplaySurfaceKind.LcdLed => CopyPictureDials(surfaceOptions, DisplaySurfaceOptions.DefaultLcdLed),
                DisplaySurfaceKind.Direct => DisplaySurfaceOptions.DefaultDirect,
                _ => CopyPictureDials(
                    surfaceOptions,
                    DisplaySurfaceOptions.DefaultCrt with
                    {
                        ScanlineGaps = surfaceOptions.ScanlineGaps,
                        PhosphorSoftening = surfaceOptions.PhosphorSoftening,
                    }),
            };
            return true;
        }

        if (key.Equals("gaps", StringComparison.OrdinalIgnoreCase))
        {
            if (sawGaps)
            {
                error = "Screenshot option 'gaps' was repeated.";
                return false;
            }

            sawGaps = true;
            if (!TryParseOnOff(value, out bool gaps))
            {
                error = "Screenshot gaps must be: on or off.";
                return false;
            }

            surfaceOptions = surfaceOptions with { ScanlineGaps = gaps };
            return true;
        }

        if (key.Equals("soften", StringComparison.OrdinalIgnoreCase))
        {
            if (sawSoften)
            {
                error = "Screenshot option 'soften' was repeated.";
                return false;
            }

            sawSoften = true;
            if (!TryParseOnOff(value, out bool soften))
            {
                error = "Screenshot soften must be: on or off.";
                return false;
            }

            surfaceOptions = surfaceOptions with { PhosphorSoftening = soften };
            return true;
        }

        return TryApplyScreenshotPictureDial(
            key,
            value,
            ref surfaceOptions,
            ref sawBrightness,
            ref sawContrast,
            ref sawSharpness,
            ref sawSaturation,
            ref sawTint,
            ref sawGamma,
            ref sawTemperature,
            out error);
    }

    private static bool TryApplyScreenshotPictureDial(
        string key,
        string value,
        ref DisplaySurfaceOptions surfaceOptions,
        ref bool sawBrightness,
        ref bool sawContrast,
        ref bool sawSharpness,
        ref bool sawSaturation,
        ref bool sawTint,
        ref bool sawGamma,
        ref bool sawTemperature,
        out string? error)
    {
        error = null;
        if (key.Equals("brightness", StringComparison.OrdinalIgnoreCase))
        {
            if (!TryReadScaleDial(key, value, ref sawBrightness, out int percent, out error))
            {
                return false;
            }

            surfaceOptions = surfaceOptions with { Brightness = DisplaySurfaceOptions.PercentToScale(percent) };
            return true;
        }

        if (key.Equals("contrast", StringComparison.OrdinalIgnoreCase))
        {
            if (!TryReadScaleDial(key, value, ref sawContrast, out int percent, out error))
            {
                return false;
            }

            surfaceOptions = surfaceOptions with { Contrast = DisplaySurfaceOptions.PercentToScale(percent) };
            return true;
        }

        if (key.Equals("sharpness", StringComparison.OrdinalIgnoreCase))
        {
            if (!TryReadScaleDial(key, value, ref sawSharpness, out int percent, out error))
            {
                return false;
            }

            surfaceOptions = surfaceOptions with { Sharpness = DisplaySurfaceOptions.PercentToScale(percent) };
            return true;
        }

        if (key.Equals("saturation", StringComparison.OrdinalIgnoreCase) || key.Equals("color", StringComparison.OrdinalIgnoreCase))
        {
            if (!TryReadScaleDial("saturation", value, ref sawSaturation, out int percent, out error))
            {
                return false;
            }

            surfaceOptions = surfaceOptions with { Saturation = DisplaySurfaceOptions.PercentToScale(percent) };
            return true;
        }

        if (key.Equals("gamma", StringComparison.OrdinalIgnoreCase))
        {
            if (!TryReadScaleDial(key, value, ref sawGamma, out int percent, out error))
            {
                return false;
            }

            surfaceOptions = surfaceOptions with { Gamma = DisplaySurfaceOptions.PercentToGamma(percent) };
            return true;
        }

        if (key.Equals("tint", StringComparison.OrdinalIgnoreCase))
        {
            if (!TryReadSignedDial(key, value, ref sawTint, out int percent, out error))
            {
                return false;
            }

            surfaceOptions = surfaceOptions with { Tint = DisplaySurfaceOptions.SignedPercentToUnit(percent) };
            return true;
        }

        if (!TryReadSignedDial("temperature", value, ref sawTemperature, out int temperaturePercent, out error))
        {
            return false;
        }

        surfaceOptions = surfaceOptions with { ColorTemperature = DisplaySurfaceOptions.SignedPercentToUnit(temperaturePercent) };
        return true;
    }

    private static bool TryReadScaleDial(
        string key,
        string value,
        ref bool seen,
        out int percent,
        out string? error)
    {
        percent = 0;
        if (seen)
        {
            error = $"Screenshot option '{key}' was repeated.";
            return false;
        }

        seen = true;
        if (!TryParseSurfacePercent(value, out percent, out error))
        {
            error = $"Screenshot {key} must be an integer from 0 to 100.";
            return false;
        }

        error = null;
        return true;
    }

    private static bool TryReadSignedDial(
        string key,
        string value,
        ref bool seen,
        out int percent,
        out string? error)
    {
        percent = 0;
        if (seen)
        {
            error = $"Screenshot option '{key}' was repeated.";
            return false;
        }

        seen = true;
        if (!TryParseSurfaceSignedPercent(value, out percent, out error))
        {
            error = $"Screenshot {key} must be an integer from -100 to 100.";
            return false;
        }

        error = null;
        return true;
    }

    private static bool TryParseOnOff(string value, out bool enabled)
    {
        if (value.Equals("on", StringComparison.OrdinalIgnoreCase))
        {
            enabled = true;
            return true;
        }

        if (value.Equals("off", StringComparison.OrdinalIgnoreCase))
        {
            enabled = false;
            return true;
        }

        enabled = false;
        return false;
    }

    private static bool TryParseSurfacePercent(string value, out int percent, out string? error)
    {
        if (!int.TryParse(value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out percent))
        {
            error = $"Surface value '{value}' must be an integer from 0 to 100.";
            percent = 0;
            return false;
        }

        if (percent is < DisplaySurfaceOptions.MinimumPercent or > DisplaySurfaceOptions.MaximumPercent)
        {
            error = $"Surface percent must be an integer from {DisplaySurfaceOptions.MinimumPercent} to {DisplaySurfaceOptions.MaximumPercent}.";
            return false;
        }

        error = null;
        return true;
    }

    private static bool TryParseSurfaceSignedPercent(string value, out int percent, out string? error)
    {
        if (!int.TryParse(value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out percent))
        {
            error = $"Surface value '{value}' must be an integer from -100 to 100.";
            percent = 0;
            return false;
        }

        if (percent is < DisplaySurfaceOptions.MinimumSignedPercent or > DisplaySurfaceOptions.MaximumSignedPercent)
        {
            error = $"Surface signed percent must be an integer from {DisplaySurfaceOptions.MinimumSignedPercent} to {DisplaySurfaceOptions.MaximumSignedPercent}.";
            return false;
        }

        error = null;
        return true;
    }

    private static bool TryParseCrtPercent(string value, out int percent, out string? error)
    {
        if (!int.TryParse(value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out percent))
        {
            error = $"CRT strength '{value}' must be an integer from 0 to 100.";
            percent = 0;
            return false;
        }

        if (percent is < CrtShaderOptions.MinimumPercent or > CrtShaderOptions.MaximumPercent)
        {
            error = $"CRT strength must be an integer from {CrtShaderOptions.MinimumPercent} to {CrtShaderOptions.MaximumPercent}.";
            return false;
        }

        error = null;
        return true;
    }

    private static void WriteCrtShaderStatus(ICommandContext context, CrtShaderOptions options)
    {
        string preset = options.Preset switch
        {
            CrtShaderPreset.Subtle => "subtle",
            CrtShaderPreset.Classic => "classic",
            CrtShaderPreset.Custom => "custom",
            _ => "off",
        };
        string maskStyle = options.MaskStyle == CrtMaskStyle.ShadowMask ? "shadow" : "grille";
        context.Output.WriteLine($"CRT preset: {preset}");
        context.Output.WriteLine($"CRT glow: {CrtShaderOptions.StrengthToPercent(options.GlowStrength)}");
        context.Output.WriteLine($"CRT curvature: {CrtShaderOptions.StrengthToPercent(options.CurvatureStrength)}");
        context.Output.WriteLine($"CRT mask: {CrtShaderOptions.StrengthToPercent(options.MaskStrength)}");
        context.Output.WriteLine($"CRT mask style: {maskStyle}");
    }

    private static void WriteSurfaceStatus(ICommandContext context, DisplaySurfaceOptions options)
    {
        string kind = options.Kind switch
        {
            DisplaySurfaceKind.LcdLed => "lcd",
            DisplaySurfaceKind.Direct => "direct",
            _ => "crt",
        };
        context.Output.WriteLine($"Surface: {kind}");
        context.Output.WriteLine($"Surface brightness: {DisplaySurfaceOptions.ScaleToPercent(options.Brightness)}");
        context.Output.WriteLine($"Surface contrast: {DisplaySurfaceOptions.ScaleToPercent(options.Contrast)}");
        context.Output.WriteLine($"Surface sharpness: {DisplaySurfaceOptions.ScaleToPercent(options.Sharpness)}");
        context.Output.WriteLine($"Surface saturation: {DisplaySurfaceOptions.ScaleToPercent(options.Saturation)}");
        context.Output.WriteLine($"Surface tint: {DisplaySurfaceOptions.UnitToSignedPercent(options.Tint)}");
        context.Output.WriteLine($"Surface gamma: {DisplaySurfaceOptions.GammaToPercent(options.Gamma)}");
        context.Output.WriteLine($"Surface temperature: {DisplaySurfaceOptions.UnitToSignedPercent(options.ColorTemperature)}");
    }

    private CommandResult ShowStatus(ICommandContext context)
    {
        if (windowManager is null)
        {
            context.Output.WriteLine("Video window manager not available (headless mode).");
            return CommandResult.Ok();
        }

        bool isOpen = windowManager.IsWindowOpen("Video");
        context.Output.WriteLine($"Video window: {(isOpen ? "open" : "closed")}");
        if (isOpen && windowManager.TryGetVideoSurfaceOptions(out DisplaySurfaceOptions surfaceOptions))
        {
            WriteSurfaceStatus(context, surfaceOptions);
        }

        if (isOpen && windowManager.TryGetVideoShaderOptions(out CrtShaderOptions shaderOptions))
        {
            WriteCrtShaderStatus(context, shaderOptions);
        }

        return CommandResult.Ok();
    }

    private CommandResult OpenWindow(ICommandContext context)
    {
        if (windowManager is null)
        {
            return CommandResult.Error("Video window not available in headless mode.");
        }

        if (windowManager.IsWindowOpen("Video"))
        {
            context.Output.WriteLine("Video window is already open.");
            return CommandResult.Ok();
        }

        // Fire and forget - don't block the REPL
        _ = windowManager.ShowWindowAsync("Video", CreateWindowContext(context));
        return CommandResult.Ok("Opening video window...");
    }

    private CommandResult CloseWindow(ICommandContext context)
    {
        if (windowManager is null)
        {
            return CommandResult.Error("Video window not available in headless mode.");
        }

        if (!windowManager.IsWindowOpen("Video"))
        {
            context.Output.WriteLine("Video window is not open.");
            return CommandResult.Ok();
        }

        _ = windowManager.CloseWindowAsync("Video");
        return CommandResult.Ok("Closing video window...");
    }

    private CommandResult SetScale(ICommandContext context, string[] args)
    {
        if (args.Length == 0)
        {
            return CommandResult.Error("Usage: video scale <1-4>");
        }

        if (!int.TryParse(args[0], out int scale) || scale < 1 || scale > 4)
        {
            return CommandResult.Error("Scale must be between 1 and 4.");
        }

        if (windowManager is null)
        {
            return CommandResult.Error("Video window not available in headless mode.");
        }

        _ = windowManager.ShowWindowAsync("Video", CreateWindowContext(context, videoContext => videoContext.Scale = scale));
        return CommandResult.Ok($"Setting video scale to {scale}×...");
    }

    private CommandResult SetColorMode(ICommandContext context, string[] args)
    {
        if (args.Length == 0)
        {
            return CommandResult.Error("Usage: video color <green|amber|white|color>");
        }

        string? monitorId = args[0].ToLowerInvariant() switch
        {
            "green" => GreenscaleMonitorId,
            "amber" => AmberscaleMonitorId,
            "white" => GreyscaleMonitorId,
            "color" => NtscMonitorId,
            _ => null,
        };

        if (monitorId is null)
        {
            return CommandResult.Error("Color mode must be: green, amber, white, or color.");
        }

        if (windowManager is null)
        {
            return CommandResult.Error("Video window not available in headless mode.");
        }

        _ = windowManager.ShowWindowAsync("Video", CreateWindowContext(context, videoContext => videoContext.ColorMode = monitorId));
        return CommandResult.Ok($"Setting color mode to {args[0]}...");
    }

    private CommandResult SetNtscOption(ICommandContext context, string[] args)
    {
        if (args.Length != 2)
        {
            return CommandResult.Error("Usage: video ntsc decoder <4dot|filtered> | video ntsc text <color|crisp> | video ntsc lores <plain|crisp>");
        }

        if (windowManager is null)
        {
            return CommandResult.Error("Video window not available in headless mode.");
        }

        string option = args[0].ToLowerInvariant();
        string value = args[1].ToLowerInvariant();
        Action<VideoWindowContext>? configure = option switch
        {
            "decoder" when value == "4dot" => videoContext => videoContext.NtscDecoder = NtscDecoder.FourDotWindow,
            "decoder" when value == "filtered" => videoContext => videoContext.NtscDecoder = NtscDecoder.FilteredYiq,
            "text" when value == "color" => videoContext => videoContext.NtscMonochromeTextLines = false,
            "text" when value == "crisp" => videoContext => videoContext.NtscMonochromeTextLines = true,
            "lores" when value == "plain" => videoContext => videoContext.NtscCrispLoRes = false,
            "lores" when value == "crisp" => videoContext => videoContext.NtscCrispLoRes = true,
            "decoder" => null,
            "text" => null,
            "lores" => null,
            _ => null,
        };

        if (configure is null)
        {
            return option switch
            {
                "decoder" => CommandResult.Error("NTSC decoder must be: 4dot or filtered."),
                "text" => CommandResult.Error("NTSC text must be: color or crisp."),
                "lores" => CommandResult.Error("NTSC lores must be: plain or crisp."),
                _ => CommandResult.Error("Usage: video ntsc decoder <4dot|filtered> | video ntsc text <color|crisp> | video ntsc lores <plain|crisp>"),
            };
        }

        _ = windowManager.ShowWindowAsync("Video", CreateWindowContext(context, configure));
        return CommandResult.Ok($"Setting NTSC {option} to {value}...");
    }

    private CommandResult SetRgbOption(ICommandContext context, string[] args)
    {
        if (args.Length != 2 || !args[0].Equals("hires", StringComparison.OrdinalIgnoreCase))
        {
            return CommandResult.Error("Usage: video rgb hires <selective|pair|isolated>");
        }

        if (windowManager is null)
        {
            return CommandResult.Error("Video window not available in headless mode.");
        }

        Video7HiResDecode? decode = args[1].ToLowerInvariant() switch
        {
            "selective" => Video7HiResDecode.SelectiveFill,
            "pair" => Video7HiResDecode.PairFill,
            "isolated" => Video7HiResDecode.IsolatedBit,
            _ => null,
        };

        if (decode is null)
        {
            return CommandResult.Error("RGB hi-res decode must be: selective, pair, or isolated.");
        }

        _ = windowManager.ShowWindowAsync("Video", CreateWindowContext(context, videoContext => videoContext.RgbHiResDecode = decode));
        return CommandResult.Ok($"Setting RGB hi-res decode to {args[1]}...");
    }

    private CommandResult SetMonoOption(ICommandContext context, string[] args)
    {
        if (args.Length != 2)
        {
            return CommandResult.Error("Usage: video mono mode <raw|shaded> | video mono text <crisp|dots>");
        }

        if (windowManager is null)
        {
            return CommandResult.Error("Video window not available in headless mode.");
        }

        string option = args[0].ToLowerInvariant();
        string value = args[1].ToLowerInvariant();
        Action<VideoWindowContext>? configure = option switch
        {
            "mode" when value == "raw" => videoContext => videoContext.MonochromeMode = MonochromeMode.RawDots,
            "mode" when value == "shaded" => videoContext => videoContext.MonochromeMode = MonochromeMode.Shaded,
            "text" when value == "crisp" => videoContext => videoContext.MonochromeTextLines = true,
            "text" when value == "dots" => videoContext => videoContext.MonochromeTextLines = false,
            "mode" => null,
            "text" => null,
            _ => null,
        };

        if (configure is null)
        {
            return option switch
            {
                "mode" => CommandResult.Error("Monochrome mode must be: raw or shaded."),
                "text" => CommandResult.Error("Monochrome text must be: crisp or dots."),
                _ => CommandResult.Error("Usage: video mono mode <raw|shaded> | video mono text <crisp|dots>"),
            };
        }

        _ = windowManager.ShowWindowAsync("Video", CreateWindowContext(context, configure));
        return CommandResult.Ok($"Setting monochrome {option} to {value}...");
    }

    private CommandResult SetSurfaceOption(ICommandContext context, string[] args)
    {
        const string usage = "Usage: video surface <crt|lcd> | video surface gaps <on|off> | video surface soften <on|off> | video surface brightness <0-100> | video surface contrast <0-100> | video surface sharpness <0-100> | video surface saturation <0-100> | video surface tint <-100-100> | video surface gamma <0-100> | video surface temperature <-100-100>";
        if (args.Length == 0)
        {
            return CommandResult.Error(usage);
        }

        if (windowManager is null)
        {
            return CommandResult.Error("Video window not available in headless mode.");
        }

        if (args.Length == 1)
        {
            DisplaySurfaceKind? kind = args[0].ToLowerInvariant() switch
            {
                "crt" => DisplaySurfaceKind.Crt,
                "lcd" => DisplaySurfaceKind.LcdLed,
                _ => null,
            };
            if (kind is null)
            {
                return CommandResult.Error("Display surface must be: crt or lcd.");
            }

            _ = windowManager.ShowWindowAsync("Video", CreateWindowContext(context, videoContext => videoContext.SurfaceKind = kind));
            return CommandResult.Ok($"Setting display surface to {args[0]}...");
        }

        if (args.Length != 2)
        {
            return CommandResult.Error(usage);
        }

        string option = args[0].ToLowerInvariant();
        string value = args[1].ToLowerInvariant();
        if (option is "gaps" or "soften")
        {
            if (!TryParseOnOff(value, out bool enabled))
            {
                return CommandResult.Error($"Surface {option} must be: on or off.");
            }

            Action<VideoWindowContext> configure = option == "gaps"
                ? videoContext => videoContext.SurfaceScanlineGaps = enabled
                : videoContext => videoContext.SurfacePhosphorSoftening = enabled;
            _ = windowManager.ShowWindowAsync("Video", CreateWindowContext(context, configure));
            return CommandResult.Ok($"Setting surface {option} to {value}...");
        }

        if (option is "brightness" or "contrast" or "sharpness" or "saturation" or "color" or "gamma")
        {
            if (!TryParseSurfacePercent(args[1], out int percent, out string? parseError))
            {
                return CommandResult.Error(parseError ?? $"Surface {option} must be an integer from 0 to 100.");
            }

            Action<VideoWindowContext> configure = option switch
            {
                "brightness" => videoContext => videoContext.SurfaceBrightnessPercent = percent,
                "contrast" => videoContext => videoContext.SurfaceContrastPercent = percent,
                "sharpness" => videoContext => videoContext.SurfaceSharpnessPercent = percent,
                "gamma" => videoContext => videoContext.SurfaceGammaPercent = percent,
                _ => videoContext => videoContext.SurfaceSaturationPercent = percent,
            };
            _ = windowManager.ShowWindowAsync("Video", CreateWindowContext(context, configure));
            return CommandResult.Ok($"Setting surface {option} to {percent}...");
        }

        if (option is "tint" or "temperature" or "colortemperature")
        {
            if (!TryParseSurfaceSignedPercent(args[1], out int percent, out string? parseError))
            {
                return CommandResult.Error(parseError ?? $"Surface {option} must be an integer from -100 to 100.");
            }

            Action<VideoWindowContext> configure = option == "tint"
                ? videoContext => videoContext.SurfaceTintPercent = percent
                : videoContext => videoContext.SurfaceColorTemperaturePercent = percent;
            _ = windowManager.ShowWindowAsync("Video", CreateWindowContext(context, configure));
            return CommandResult.Ok($"Setting surface {option} to {percent}...");
        }

        return CommandResult.Error(usage);
    }

    private CommandResult SetCrtOption(ICommandContext context, string[] args)
    {
        const string usage = "Usage: video crt preset <off|subtle|classic|custom> | video crt glow <0-100> | video crt curvature <0-100> | video crt mask <0-100> | video crt maskstyle <grille|shadow>";
        if (args.Length != 2)
        {
            return CommandResult.Error(usage);
        }

        if (windowManager is null)
        {
            return CommandResult.Error("Video window not available in headless mode.");
        }

        string option = args[0].ToLowerInvariant();
        string value = args[1];
        if (option == "preset")
        {
            CrtShaderPreset? preset = value.ToLowerInvariant() switch
            {
                "off" => CrtShaderPreset.Off,
                "subtle" => CrtShaderPreset.Subtle,
                "classic" => CrtShaderPreset.Classic,
                "custom" => CrtShaderPreset.Custom,
                _ => null,
            };
            if (preset is null)
            {
                return CommandResult.Error("CRT preset must be: off, subtle, classic, or custom.");
            }

            _ = windowManager.ShowWindowAsync("Video", CreateWindowContext(context, videoContext => videoContext.CrtPreset = preset));
            return CommandResult.Ok($"Setting CRT preset to {value.ToLowerInvariant()}...");
        }

        if (option is "glow" or "curvature" or "mask")
        {
            if (!TryParseCrtPercent(value, out int percent, out string? percentError))
            {
                return CommandResult.Error(percentError!);
            }

            Action<VideoWindowContext> configure = option switch
            {
                "glow" => videoContext => videoContext.CrtGlowPercent = percent,
                "curvature" => videoContext => videoContext.CrtCurvaturePercent = percent,
                _ => videoContext => videoContext.CrtMaskPercent = percent,
            };
            _ = windowManager.ShowWindowAsync("Video", CreateWindowContext(context, configure));
            return CommandResult.Ok($"Setting CRT {option} to {percent}...");
        }

        if (option is "maskstyle" or "mask-style")
        {
            CrtMaskStyle? maskStyle = value.ToLowerInvariant() switch
            {
                "grille" => CrtMaskStyle.ApertureGrille,
                "shadow" => CrtMaskStyle.ShadowMask,
                _ => null,
            };
            if (maskStyle is null)
            {
                return CommandResult.Error("CRT mask style must be: grille or shadow.");
            }

            _ = windowManager.ShowWindowAsync("Video", CreateWindowContext(context, videoContext => videoContext.CrtMaskStyle = maskStyle));
            return CommandResult.Ok($"Setting CRT mask style to {value.ToLowerInvariant()}...");
        }

        return CommandResult.Error(usage);
    }

    private CommandResult ToggleFps(ICommandContext context, string[] args)
    {
        if (windowManager is null)
        {
            return CommandResult.Error("Video window not available in headless mode.");
        }

        bool? showFps = null;
        if (args.Length > 0)
        {
            showFps = args[0].ToLowerInvariant() switch
            {
                "on" or "true" or "1" => true,
                "off" or "false" or "0" => false,
                _ => null,
            };

            if (showFps is null)
            {
                return CommandResult.Error("Usage: video fps [on|off]");
            }
        }

        _ = windowManager.ShowWindowAsync("Video", CreateWindowContext(context, videoContext =>
        {
            videoContext.ToggleFps = true;
            videoContext.ShowFps = showFps;
        }));
        return CommandResult.Ok(showFps.HasValue
            ? $"FPS display {(showFps.Value ? "enabled" : "disabled")}."
            : "FPS display toggled.");
    }

    private CommandResult RefreshDisplay(ICommandContext context)
    {
        CommandResult machineResult = RequireMachine(context, out IMachine machine);
        if (!machineResult.Success)
        {
            return machineResult;
        }

        IVideoOutput[] outputs = GetOutputs(machine);
        if (outputs.Length == 0)
        {
            return CommandResult.Error("No video outputs on this machine.");
        }

        outputs[0].RequestFrame();
        return CommandResult.Ok("Display refreshed.");
    }

    private CommandResult ShowStats(ICommandContext context)
    {
        CommandResult machineResult = RequireMachine(context, out IMachine machine);
        if (!machineResult.Success)
        {
            return machineResult;
        }

        IVideoOutput[] outputs = GetOutputs(machine);
        if (outputs.Length == 0)
        {
            return CommandResult.Error("No video outputs on this machine.");
        }

        foreach (string line in VideoPipelineStatsText.Format(outputs[0].GetStats()))
        {
            context.Output.WriteLine(line);
        }

        return CommandResult.Ok();
    }

    private CommandResult WriteScreenshot(ICommandContext context, string[] args)
    {
        if (args.Length == 0)
        {
            return CommandResult.Error("Usage: video screenshot <path.png> [output] [monitor] [decoder=<4dot|filtered>] [text=<color|crisp>] [lores=<plain|crisp>] [hires=<selective|pair|isolated>] [mode=<raw|shaded>] [monotext=<crisp|dots>]");
        }

        if (!TryParseScreenshotArguments(args, out string? outputName, out string? monitorName, out NtscOptions screenshotOptions, out bool hasNtscOptions, out RgbOptions rgbScreenshotOptions, out bool hasRgbOptions, out MonochromeOptions monochromeScreenshotOptions, out bool hasMonochromeOptions, out DisplaySurfaceOptions surfaceOptions, out string? parseError))
        {
            return CommandResult.Error(parseError!);
        }

        CommandResult ready = RequirePublishedFrame(context, out IMachine machine, out IVideoOutput[] outputs);
        if (!ready.Success)
        {
            return ready;
        }

        if (!TryResolvePath(context, args[0], out string path, out string? pathError))
        {
            return CommandResult.Error(pathError!);
        }

        if (!TryChooseOutput(machine, outputs, outputName, out IVideoOutput output, out string? outputError))
        {
            return CommandResult.Error(outputError!);
        }

        if (!TryChooseMonitor(machine, output, monitorName, monitorName is null, out string monitorId, out string? monitorError))
        {
            return CommandResult.Error(monitorError!);
        }

        if (hasNtscOptions && !string.Equals(monitorId, NtscMonitorId, StringComparison.Ordinal))
        {
            return CommandResult.Error("NTSC screenshot options require the ntsc monitor.");
        }

        if (hasRgbOptions && !string.Equals(monitorId, RgbMonitorId, StringComparison.Ordinal))
        {
            return CommandResult.Error("RGB screenshot options require the rgb monitor.");
        }

        if (hasMonochromeOptions && !IsMonochromeMonitor(monitorId))
        {
            return CommandResult.Error("Monochrome screenshot options require a greyscale, greenscale, or amberscale monitor.");
        }

        screenshotVisitor.MonitorId = monitorId;
        screenshotVisitor.NtscOptions = screenshotOptions;
        screenshotVisitor.RgbOptions = rgbScreenshotOptions;
        screenshotVisitor.MonochromeOptions = monochromeScreenshotOptions;
        screenshotVisitor.NeedHints = surfaceOptions.Kind == DisplaySurfaceKind.Crt && surfaceOptions.PhosphorSoftening;
        if (!output.Accept(screenshotVisitor))
        {
            screenshotVisitor.NtscOptions = null;
            screenshotVisitor.RgbOptions = null;
            screenshotVisitor.MonochromeOptions = null;
            return CommandResult.Error("Failed to acquire the latest video frame.");
        }

        screenshotVisitor.NtscOptions = null;
        screenshotVisitor.RgbOptions = null;
        screenshotVisitor.MonochromeOptions = null;

        using VideoFrame frame = screenshotVisitor.Frame;
        IDisplaySurface surface = DisplaySurfaces.Create(surfaceOptions);
        var sourceGeometry = new VideoFrameGeometry(frame.Info.Width, frame.Info.Height, frame.Info.Stride);
        uint[] presented = DisplaySurfaces.Apply(
            surface,
            frame.Pixels.Span,
            sourceGeometry,
            screenshotVisitor.Hints,
            out VideoFrameGeometry presentedGeometry,
            frame.Info.PixelAspectX,
            frame.Info.PixelAspectY);
        byte[] png = PngWriter.Encode(presented, presentedGeometry.Width, presentedGeometry.Height, presentedGeometry.Stride);
        CommandResult written = WriteFile(path, png);
        return written.Success
            ? CommandResult.Ok($"Wrote screenshot '{args[0]}'.")
            : written;
    }

    private CommandResult WriteSignal(ICommandContext context, string[] args)
    {
        if (args.Length == 0 || args.Length > 2)
        {
            return CommandResult.Error("Usage: video signal <path> [output]");
        }

        CommandResult ready = RequirePublishedFrame(context, out IMachine machine, out IVideoOutput[] outputs);
        if (!ready.Success)
        {
            return ready;
        }

        if (!TryResolvePath(context, args[0], out string path, out string? pathError))
        {
            return CommandResult.Error(pathError!);
        }

        string? outputName = args.Length > 1 ? args[1] : null;
        if (!TryChooseOutput(machine, outputs, outputName, out IVideoOutput output, out string? outputError))
        {
            return CommandResult.Error(outputError!);
        }

        if (!output.Accept(signalVisitor) || signalVisitor.FileBytes is null)
        {
            return CommandResult.Error("Failed to acquire the latest video signal.");
        }

        CommandResult written = WriteFile(path, signalVisitor.FileBytes);
        signalVisitor.FileBytes = null;
        return written.Success
            ? CommandResult.Ok($"Wrote signal '{args[0]}'.")
            : written;
    }

    private CommandResult ShowSwitches(ICommandContext context)
    {
        CommandResult machineResult = RequireMachine(context, out IMachine machine);
        if (!machineResult.Success)
        {
            return machineResult;
        }

        IVideoOutput[] outputs = GetOutputs(machine);
        if (outputs.Length == 0)
        {
            return CommandResult.Error("No video outputs on this machine.");
        }

        IVideoDebugSwitchLog? debugLog = machine.GetComponent<IVideoDebugSwitchLog>();
        if (debugLog is null)
        {
            return CommandResult.Error("Video debug switch log is not available.");
        }

        if (outputs[0].LatestSequence == 0)
        {
            return CommandResult.Error("No video frame has been published yet.");
        }

        if (!debugLog.TryCopyLatestSwitchLog(out VideoDebugSwitchLog log))
        {
            return CommandResult.Error("Failed to read the latest video switch log.");
        }

        ReadOnlySpan<DisplaySwitchEvent> events = log.Events.Span;
        string overflowSuffix = log.LogOverflowed ? ", log overflowed" : string.Empty;
        context.Output.WriteLine($"sequence {log.Sequence}, {events.Length} events{overflowSuffix}");
        context.Output.WriteLine($"start: {FormatSwitches(log.StartSwitches)}");
        for (int i = 0; i < events.Length; i++)
        {
            DisplaySwitchEvent change = events[i];
            string value = change.Value ? "on" : "off";
            context.Output.WriteLine(
                $"cycle {change.CycleInFrame} line {ScannerLine(change.CycleInFrame)} column {ScannerColumn(change.CycleInFrame)} {change.Switch} {value}");
        }

        if (log.LogOverflowed)
        {
            uint dropped = log.FirstDroppedCycleInFrame;
            context.Output.WriteLine(
                $"overflow: first dropped at cycle {dropped} line {ScannerLine(dropped)} column {ScannerColumn(dropped)}; end state: {FormatSwitches(log.EndSwitches)}");
        }

        return CommandResult.Ok();
    }

    private CommandResult RequirePublishedFrame(ICommandContext context, out IMachine machine, out IVideoOutput[] outputs)
    {
        CommandResult machineResult = RequireMachine(context, out machine);
        if (!machineResult.Success)
        {
            outputs = [];
            return machineResult;
        }

        outputs = GetOutputs(machine);
        if (outputs.Length == 0)
        {
            return CommandResult.Error("No video outputs on this machine.");
        }

        return outputs[0].LatestSequence == 0
            ? CommandResult.Error("No video frame has been published yet.")
            : CommandResult.Ok();
    }

    private bool TryChooseOutput(
        IMachine machine,
        IVideoOutput[] outputs,
        string? requested,
        out IVideoOutput output,
        out string? error)
    {
        if (requested is not null)
        {
            for (int i = 0; i < outputs.Length; i++)
            {
                if (string.Equals(outputs[i].Name, requested, StringComparison.Ordinal))
                {
                    output = outputs[i];
                    error = null;
                    return true;
                }
            }

            TryChooseOutput(machine, outputs, requested: null, out output, out _);
            error = UnknownOutputMessage(outputs, output, requested);
            return false;
        }

        VideoProfileDefaults? defaults = machine.GetComponent<VideoProfileDefaults>();
        if (defaults is not null)
        {
            for (int i = 0; i < outputs.Length; i++)
            {
                if (string.Equals(outputs[i].Name, defaults.DefaultOutput, StringComparison.Ordinal))
                {
                    output = outputs[i];
                    error = null;
                    return true;
                }
            }
        }

        output = outputs[0];
        error = null;
        return true;
    }

    private bool TryChooseMonitor(
        IMachine machine,
        IVideoOutput output,
        string? requested,
        bool usedDefault,
        out string monitorId,
        out string? error)
    {
        IReadOnlyList<string> compatible = output.Accept(monitorsVisitor);
        if (requested is not null)
        {
            if (ContainsOrdinal(compatible, requested))
            {
                monitorId = requested;
                error = null;
                return true;
            }

            monitorId = string.Empty;
            error = IncompatibleMonitorMessage(output, compatible, requested);
            return false;
        }

        VideoProfileDefaults? defaults = machine.GetComponent<VideoProfileDefaults>();
        if (usedDefault && defaults is not null && ContainsOrdinal(compatible, defaults.DefaultMonitor))
        {
            monitorId = defaults.DefaultMonitor;
            error = null;
            return true;
        }

        monitorId = NaturalDefaultMonitor(output);
        if (ContainsOrdinal(compatible, monitorId))
        {
            error = null;
            return true;
        }

        if (compatible.Count > 0)
        {
            monitorId = compatible[0];
            error = null;
            return true;
        }

        error = $"Output '{output.Name}' has no compatible monitors.";
        monitorId = string.Empty;
        return false;
    }

    private string IncompatibleMonitorMessage(IVideoOutput output, IReadOnlyList<string> compatible, string requested) =>
        $"Monitor '{requested}' is not compatible with output '{output.Name}'. Compatible monitors: {JoinList(compatible)}.";

    private string UnknownOutputMessage(IVideoOutput[] outputs, IVideoOutput chosen, string requested)
    {
        IReadOnlyList<string> compatible = chosen.Accept(monitorsVisitor);
        return $"Unknown video output '{requested}'. Outputs: {JoinNames(outputs)}. Compatible monitors for '{chosen.Name}': {JoinList(compatible)}.";
    }

    private string NaturalDefaultMonitor(IVideoOutput output) =>
        output.SignalType == typeof(IRgbSignal) ? RgbMonitorId : NtscMonitorId;

    private bool ContainsOrdinal(IReadOnlyList<string> values, string candidate)
    {
        for (int i = 0; i < values.Count; i++)
        {
            if (string.Equals(values[i], candidate, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private string JoinNames(IVideoOutput[] outputs)
    {
        var builder = new StringBuilder();
        for (int i = 0; i < outputs.Length; i++)
        {
            if (i > 0)
            {
                builder.Append(", ");
            }

            builder.Append(outputs[i].Name);
        }

        return builder.ToString();
    }

    private string JoinList(IReadOnlyList<string> values)
    {
        var builder = new StringBuilder();
        for (int i = 0; i < values.Count; i++)
        {
            if (i > 0)
            {
                builder.Append(", ");
            }

            builder.Append(values[i]);
        }

        return builder.Length == 0 ? "none" : builder.ToString();
    }

    private VideoWindowContext CreateWindowContext(ICommandContext context, Action<VideoWindowContext>? configure = null)
    {
        var videoContext = new VideoWindowContext
        {
            Machine = GetMachine(context),
        };

        configure?.Invoke(videoContext);
        return videoContext;
    }

    private sealed class CompatibleMonitorsVisitor : IVideoOutputVisitor<IReadOnlyList<string>>
    {
        /// <inheritdoc />
        public IReadOnlyList<string> Visit<TSignal>(IVideoSignalSource<TSignal> output)
            where TSignal : class, IVideoSignal
        {
            _ = output;
            IReadOnlyList<IFrameProvider<TSignal>> providers = FrameProviders.For<TSignal>();
            var ids = new string[providers.Count];
            for (int i = 0; i < providers.Count; i++)
            {
                ids[i] = providers[i].Id;
            }

            return ids;
        }
    }

    private sealed class ScreenshotAcquireVisitor : IVideoOutputVisitor<bool>
    {
        /// <summary>
        /// Gets or sets the provider id to acquire.
        /// </summary>
        public string? MonitorId { get; set; }

        /// <summary>
        /// Gets or sets the NTSC options used when the monitor is <c>ntsc</c>.
        /// </summary>
        public NtscOptions? NtscOptions { get; set; }

        /// <summary>
        /// Gets or sets the RGB options used when the monitor is <c>rgb</c>.
        /// </summary>
        public RgbOptions? RgbOptions { get; set; }

        /// <summary>
        /// Gets or sets the monochrome options used when the monitor is greyscale, greenscale, or amberscale.
        /// </summary>
        public MonochromeOptions? MonochromeOptions { get; set; }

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

            if (string.Equals(MonitorId, "ntsc", StringComparison.Ordinal)
                && typeof(TSignal) == typeof(ICompositeSignal))
            {
                var ntscProvider = (IFrameProvider<TSignal>)(object)new NtscFrameProvider(NtscOptions ?? new NtscOptions());
                return output.TryAcquireLatestFrame(ntscProvider, out VideoFrame ntscFrame) && Assign(ntscFrame);
            }

            if (string.Equals(MonitorId, "rgb", StringComparison.Ordinal)
                && typeof(TSignal) == typeof(IRgbSignal))
            {
                var rgbProvider = (IFrameProvider<TSignal>)(object)new RgbFrameProvider(RgbOptions ?? new RgbOptions());
                if (!output.TryAcquireLatestFrame(rgbProvider, out VideoFrame rgbFrame))
                {
                    return false;
                }

                Frame = rgbFrame;
                if (output is IVideoSignalSource<IRgbSignal> rgbOutput)
                {
                    bool[] buffer = HintBuffer;
                    Hints = DisplayFrameHints.CaptureMatched(rgbOutput, rgbFrame.Info.Sequence, NeedHints, ref buffer);
                    HintBuffer = buffer;
                }

                return true;
            }

            if (IsMonochromeMonitor(MonitorId) && typeof(TSignal) == typeof(ICompositeSignal))
            {
                MonochromeOptions options = MonochromeOptions ?? new MonochromeOptions();
                IFrameProvider<ICompositeSignal> monochrome = MonitorId switch
                {
                    GreenscaleMonitorId => new GreenscaleFrameProvider(options),
                    AmberscaleMonitorId => new AmberscaleFrameProvider(options),
                    _ => new GreyscaleFrameProvider(options),
                };
                var typed = (IFrameProvider<TSignal>)(object)monochrome;
                return output.TryAcquireLatestFrame(typed, out VideoFrame monochromeFrame) && Assign(monochromeFrame);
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
    }

    private sealed class SignalAcquireVisitor : IVideoOutputVisitor<bool>
    {
        /// <summary>
        /// Gets or sets the encoded signal file from the last successful visit.
        /// </summary>
        public byte[]? FileBytes { get; set; }

        /// <inheritdoc />
        public bool Visit<TSignal>(IVideoSignalSource<TSignal> output)
            where TSignal : class, IVideoSignal
        {
            FileBytes = null;
            if (!output.TryAcquireLatestSignal(out SignalLease<TSignal> lease))
            {
                return false;
            }

            using (lease)
            {
                if (lease.Signal is ICompositeSignal composite)
                {
                    FileBytes = VideoSignalFile.Encode(composite);
                    return true;
                }

                if (lease.Signal is IRgbSignal rgb)
                {
                    FileBytes = VideoSignalFile.Encode(rgb);
                    return true;
                }

                return false;
            }
        }
    }
}