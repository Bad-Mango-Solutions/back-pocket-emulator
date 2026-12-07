// <copyright file="DiskCheckCommand.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Commands.DeviceCommands;

using BadMango.Emulator.Core.Drives;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Storage.Formats;

using Serilog;
using Serilog.Events;

/// <summary>
/// Reports volume and container header findings for an image or a mounted drive.
/// </summary>
[DeviceDebugCommand]
public sealed class DiskCheckCommand : CommandHandlerBase, ICommandHelp
{
    private readonly IDebugOutputRenderer renderer;
    private readonly ILogger logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="DiskCheckCommand"/> class.
    /// </summary>
    /// <param name="renderer">The output renderer. <see langword="null"/> writes text unless <c>--json</c> is passed.</param>
    /// <param name="logger">Logger for media failures. <see langword="null"/> discards those messages.</param>
    public DiskCheckCommand(IDebugOutputRenderer? renderer, ILogger? logger)
        : base("disk-check", "Report volume and container header findings without changing the image")
    {
        this.renderer = renderer ?? DebugOutputRenderer.PlainText;
        this.logger = logger ?? Serilog.Core.Logger.None;
    }

    /// <inheritdoc/>
    public override IReadOnlyList<string> Aliases { get; } = ["diskcheck"];

    /// <inheritdoc/>
    public override string Usage => "disk-check <image|slot:drive> [--json]";

    /// <inheritdoc/>
    public string Synopsis => this.Usage;

    /// <inheritdoc/>
    public string DetailedDescription =>
        "Reads a ProDOS volume header, a DOS 3.3 VTOC, a Pascal volume header, and a 2MG container " +
        "without writing. Each finding has a severity (error, warning, or info) and a suggested fix. " +
        "The #861 total_blocks value $EAEA (60138) is reported as prodos-eaea-signature. " +
        "The source is a mounted slot:drive or an image path. --image selects a file. " +
        "A mounted drive or a mounted image path is flushed first when it has unflushed changes. " +
        "--json writes one emudbg/v1 envelope. This command does not repair anything.";

    /// <inheritdoc/>
    public IReadOnlyList<CommandOption> Options { get; } =
    [
        new("--image", null, "path", "Read an offline image. A positional path does the same.", null),
        new("--json", null, "flag", "Emit an emudbg/v1 JSON envelope.", null),
    ];

    /// <inheritdoc/>
    public IReadOnlyList<string> Examples { get; } =
    [
        "disk check volume.2mg",
        "disk check 6:1",
        "disk check --image game.hdv --json",
        "disk-check --image blank.po",
    ];

    /// <inheritdoc/>
    public string? SideEffects =>
        "Read-only. The image is not mounted or modified. A mounted drive, or an image path that is " +
        "already mounted, is flushed first when the drive has unflushed changes.";

    /// <inheritdoc/>
    public IReadOnlyList<string> SeeAlso { get; } = ["disk", "disk-repair", "disk-fsinfo", "disk-info"];

    /// <inheritdoc/>
    public override CommandResult Execute(ICommandContext context, string[] args)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(args);
        if (context is not IDebugContext debug)
        {
            return CommandResult.Error("Debug context required.");
        }

        if (!TryParse(args, out var image, out var positional, out var json, out var error))
        {
            return CommandResult.Error(error ?? this.Usage);
        }

        if (image is null && positional is not null && DiskRuntimeHelpers.TryParseDriveTarget(positional, out ControllerAddress? address, out int unit, out _))
        {
            return this.CheckDrive(debug, positional, address, unit, json);
        }

        var rawPath = image ?? positional;
        if (rawPath is null)
        {
            return CommandResult.Error("Usage: disk check <image|slot:drive> [--json]");
        }

        return this.CheckImage(debug, rawPath, json);
    }

    private CommandResult CheckDrive(IDebugContext debug, string slotDrive, ControllerAddress? address, int unit, bool json)
    {
        if (address is null || !debug.MountedDisks.TryGet(address, unit - 1, out DiskImageOpenResult? open) || open is null)
        {
            return CommandResult.Error($"No tracked image for {slotDrive}. Mount it with disk insert, or pass the image path.");
        }

        if (!DiskHeaderAccess.TryFlushMounted(debug, address, unit, this.logger, out var flushError))
        {
            return CommandResult.Error(flushError ?? "Cannot flush the mounted drive.");
        }

        if (!DiskHeaderAccess.TryReadFile(open.Path, out var file, out var readError))
        {
            this.LogReadFailure(open.Path, readError);
            return CommandResult.Error(readError ?? "Cannot read the mounted image.");
        }

        if (this.logger.IsEnabled(LogEventLevel.Debug))
        {
            this.logger.Debug("Disk check read {Bytes} bytes from mounted {Drive}", file.Length, slotDrive);
        }

        var view = DiskHeaderAccess.Build(slotDrive, "drive", open.Path, file, open);
        this.WriteReport(debug, view, json);
        return CommandResult.Ok();
    }

    private CommandResult CheckImage(IDebugContext debug, string rawPath, bool json)
    {
        if (!DiskHeaderAccess.TryResolve(debug, rawPath, out var path, out var resolveError))
        {
            return CommandResult.Error(resolveError ?? "Cannot resolve path.");
        }

        if (!File.Exists(path))
        {
            return CommandResult.Error($"File not found: '{path}'.");
        }

        if (!DiskHeaderAccess.TryFlushMountedPath(debug, path, this.logger, out var flushError))
        {
            return CommandResult.Error(flushError ?? "Cannot flush the mounted drive.");
        }

        if (!DiskHeaderAccess.TryReadFile(path, out var file, out var readError))
        {
            this.LogReadFailure(path, readError);
            return CommandResult.Error(readError ?? "Cannot read the image.");
        }

        if (this.logger.IsEnabled(LogEventLevel.Debug))
        {
            this.logger.Debug("Disk check read {Bytes} bytes from {Path}", file.Length, path);
        }

        DiskImageOpenResult? open = null;
        string? openError = null;
        var factory = debug.DiskImageFactory;
        if (factory is not null)
        {
            // A rejected .hdv length disposes the backend before the message is formatted.
            try
            {
                open = factory.Open(path, forceReadOnly: true);
            }
            catch (Exception ex) when (ex is IOException
                                       or UnauthorizedAccessException
                                       or InvalidDataException
                                       or NotSupportedException
                                       or ArgumentException
                                       or ObjectDisposedException)
            {
                openError = $"Cannot open '{path}': {ex.Message}";
                if (this.logger.IsEnabled(LogEventLevel.Debug))
                {
                    this.logger.Debug(ex, "Disk image did not open for {Path}", path);
                }
            }
        }

        try
        {
            var view = DiskHeaderAccess.Build(path, "image", path, file, open);
            var inspection = DiskHeaderInspector.Inspect(view);
            if (inspection.Check.Findings.Count == 0 && openError is not null)
            {
                return CommandResult.Error(openError);
            }

            var text = DiskHeaderText.FormatCheck(inspection.Check);
            this.renderer.WriteDiskHeaderCheck(debug.Output, inspection.Check, text, json || this.renderer.JsonOutput);
            return CommandResult.Ok();
        }
        finally
        {
            open?.Dispose();
        }
    }

    private void WriteReport(IDebugContext debug, DiskHeaderView view, bool json)
    {
        var inspection = DiskHeaderInspector.Inspect(view);
        var text = DiskHeaderText.FormatCheck(inspection.Check);
        this.renderer.WriteDiskHeaderCheck(debug.Output, inspection.Check, text, json || this.renderer.JsonOutput);
    }

    private void LogReadFailure(string path, string? message)
    {
        this.logger.Warning("Disk check could not read {Path}: {Message}", path, message);
    }

    private bool TryParse(string[] args, out string? image, out string? positional, out bool json, out string? error)
    {
        image = null;
        positional = null;
        json = false;
        error = null;
        for (var index = 0; index < args.Length; index++)
        {
            var arg = args[index];
            if (arg.Equals("--json", StringComparison.OrdinalIgnoreCase))
            {
                json = true;
                continue;
            }

            if (TryOption(args, ref index, arg, "--image", out var value, out error))
            {
                if (value is null)
                {
                    return false;
                }

                if (image is not null)
                {
                    error = "--image was specified more than once.";
                    return false;
                }

                image = value;
                continue;
            }

            if (error is not null)
            {
                return false;
            }

            if (arg.StartsWith('-'))
            {
                error = $"Unknown option: '{arg}'.";
                return false;
            }

            if (positional is not null)
            {
                error = "Usage: disk check <image|slot:drive> [--json]";
                return false;
            }

            positional = arg;
        }

        if (image is not null && positional is not null)
        {
            error = "Specify a mounted drive or --image, not both.";
            return false;
        }

        if (image is null && positional is null)
        {
            error = "Usage: disk check <image|slot:drive> [--json]";
            return false;
        }

        return true;
    }

    private bool TryOption(string[] args, ref int index, string arg, string name, out string? value, out string? error)
    {
        value = null;
        error = null;
        if (arg.Equals(name, StringComparison.OrdinalIgnoreCase))
        {
            if (index + 1 >= args.Length || args[index + 1].StartsWith('-'))
            {
                error = $"{name} requires a value.";
                return false;
            }

            index++;
            value = args[index];
            return true;
        }

        var prefix = name + "=";
        if (arg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            value = arg[prefix.Length..];
            if (value.Length == 0)
            {
                error = $"{name} requires a value.";
                return false;
            }

            return true;
        }

        return false;
    }
}