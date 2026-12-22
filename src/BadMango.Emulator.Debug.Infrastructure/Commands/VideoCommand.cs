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
        "video [open|close|scale <n>|color <mode>|fps [on|off]|refresh|stats|screenshot <path.png> [output] [monitor]|signal <path> [output]|switches]";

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
        "  fps      - Toggle FPS display, or 'fps on'/'fps off'\n" +
        "  refresh  - Request a frame capture (works with the window closed)\n" +
        "  stats    - Print video pipeline counters\n" +
        "  screenshot <path.png> [output] [monitor] - Write the latest frame as PNG\n" +
        "  signal <path> [output] - Write the latest raw signal\n" +
        "  switches - Print the latest captured switch log";

    /// <inheritdoc/>
    public IReadOnlyList<CommandOption> Options { get; } =
    [
        new("open", null, "subcommand", "Open the video display window", null),
        new("close", null, "subcommand", "Close the video display window", null),
        new("scale <n>", null, "subcommand", "Set display scale factor (1-4)", null),
        new("color <mode>", null, "subcommand", "Set monitor: green, amber, white, or color", null),
        new("fps [on|off]", null, "subcommand", "Toggle or set FPS display overlay", null),
        new("refresh", null, "subcommand", "Request a frame capture", null),
        new("stats", null, "subcommand", "Print video pipeline counters", null),
        new("screenshot <path.png> [output] [monitor]", null, "subcommand", "Write the latest frame as a PNG", null),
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
        "video fps               Toggle FPS display",
        "video fps on            Enable FPS display",
        "video refresh           Capture a frame",
        "video stats             Print pipeline counters",
        "video screenshot frame.png",
        "video screenshot frame.png composite ntsc",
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
            "fps" => ToggleFps(context, subArgs),
            "refresh" => RefreshDisplay(context),
            "stats" => ShowStats(context),
            "screenshot" => WriteScreenshot(context, subArgs),
            "signal" => WriteSignal(context, subArgs),
            "switches" => ShowSwitches(context),
            _ => CommandResult.Error($"Unknown subcommand: {subcommand}. Use 'help video' for usage."),
        };
    }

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

    private CommandResult ShowStatus(ICommandContext context)
    {
        if (windowManager is null)
        {
            context.Output.WriteLine("Video window manager not available (headless mode).");
            return CommandResult.Ok();
        }

        bool isOpen = windowManager.IsWindowOpen("Video");
        context.Output.WriteLine($"Video window: {(isOpen ? "open" : "closed")}");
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
        if (args.Length == 0 || args.Length > 3)
        {
            return CommandResult.Error("Usage: video screenshot <path.png> [output] [monitor]");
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
        string? monitorName = args.Length > 2 ? args[2] : null;
        if (!TryChooseOutput(machine, outputs, outputName, out IVideoOutput output, out string? outputError))
        {
            return CommandResult.Error(outputError!);
        }

        if (!TryChooseMonitor(machine, output, monitorName, monitorName is null, out string monitorId, out string? monitorError))
        {
            return CommandResult.Error(monitorError!);
        }

        screenshotVisitor.MonitorId = monitorId;
        if (!output.Accept(screenshotVisitor))
        {
            return CommandResult.Error("Failed to acquire the latest video frame.");
        }

        using VideoFrame frame = screenshotVisitor.Frame;
        byte[] png = PngWriter.Encode(frame.Pixels.Span, frame.Info.Width, frame.Info.Height, frame.Info.Stride);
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