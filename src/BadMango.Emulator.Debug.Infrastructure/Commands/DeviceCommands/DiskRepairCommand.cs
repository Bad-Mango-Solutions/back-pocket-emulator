// <copyright file="DiskRepairCommand.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Commands.DeviceCommands;

using BadMango.Emulator.Core.Drives;
using BadMango.Emulator.Debug.Abstractions;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Storage.Formats;

using Serilog;
using Serilog.Events;

/// <summary>
/// Applies data-safe header byte patches: an oversized ProDOS <c>total_blocks</c>,
/// bitmap bits at or past that size, a 2MG block count, and <c>file_count</c>.
/// </summary>
[DeviceDebugCommand]
public sealed class DiskRepairCommand : CommandHandlerBase, ICommandHelp
{
    private readonly IDebugOutputRenderer renderer;
    private readonly ILogger logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="DiskRepairCommand"/> class.
    /// </summary>
    /// <param name="renderer">The output renderer. <see langword="null"/> writes text unless <c>--json</c> is passed.</param>
    /// <param name="logger">Logger for media failures. <see langword="null"/> discards those messages.</param>
    public DiskRepairCommand(IDebugOutputRenderer? renderer, ILogger? logger)
        : base("disk-repair", "Patch safe volume and container header fields, leaving other findings as a report")
    {
        this.renderer = renderer ?? DebugOutputRenderer.PlainText;
        this.logger = logger ?? Serilog.Core.Logger.None;
    }

    /// <inheritdoc/>
    public override IReadOnlyList<string> Aliases { get; } = ["diskrepair"];

    /// <inheritdoc/>
    public override string Usage => "disk-repair <image> [--in-place] [--to <path>] [--dry-run] [--json]";

    /// <inheritdoc/>
    public string Synopsis => this.Usage;

    /// <inheritdoc/>
    public string DetailedDescription =>
        "Patches only bytes that cannot drop file data. An oversized ProDOS total_blocks, including the " +
        "#861 value $EAEA (60138), is set to the media size and every bitmap bit at or past that size is cleared. " +
        "Bitmap blocks the old total reserved stay allocated. A 2MG block count is recomputed from the data length. " +
        "file_count is recomputed from the live directory entries. Every other finding is report-only. " +
        "Without --in-place the original is not modified: the result is --to, or <name>.repaired.<ext> beside the original. " +
        "--dry-run prints each short byte patch as block, offset, and old → new. A patch longer than 8 bytes " +
        "is summarized as the offset and the number of bytes changed. --dry-run writes nothing. " +
        "A slot:drive target is refused. A mounted image path is refused, including --in-place and --dry-run: unmount it first. " +
        "--json writes one emudbg/v1 envelope.";

    /// <inheritdoc/>
    public IReadOnlyList<CommandOption> Options { get; } =
    [
        new("--in-place", null, "flag", "Patch the original image path. Refused while that path is mounted.", null),
        new("--to", null, "path", "Write the repaired image to this path. The original is not modified.", null),
        new("--dry-run", null, "flag", "Print the byte patches and write nothing.", null),
        new("--json", null, "flag", "Emit an emudbg/v1 JSON envelope.", null),
    ];

    /// <inheritdoc/>
    public IReadOnlyList<string> Examples { get; } =
    [
        "disk repair volume.2mg",
        "disk repair volume.2mg --dry-run",
        "disk repair volume.hdv --to fixed.hdv",
        "disk repair volume.2mg --in-place",
        "disk-repair game.po --json",
    ];

    /// <inheritdoc/>
    public string? SideEffects =>
        "Without --in-place, writes a new file at --to or <name>.repaired.<ext> and does not modify the original. " +
        "--in-place writes the patches into the original file. --dry-run writes nothing. " +
        "A mounted drive or a mounted image path is refused, including --in-place and --dry-run. Unmount the image first.";

    /// <inheritdoc/>
    public IReadOnlyList<string> SeeAlso { get; } = ["disk", "disk-check", "disk-fsinfo", "disk-cat", "disk-read"];

    /// <inheritdoc/>
    public override CommandResult Execute(ICommandContext context, string[] args)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(args);
        if (context is not IDebugContext debug)
        {
            return CommandResult.Error("Debug context required.");
        }

        if (!TryParse(args, out var rawPath, out var toPath, out var inPlace, out var dryRun, out var json, out var error))
        {
            return CommandResult.Error(error ?? this.Usage);
        }

        if (rawPath is null)
        {
            return CommandResult.Error("Usage: disk repair <image> [--in-place] [--to <path>] [--dry-run] [--json]");
        }

        if (DiskRuntimeHelpers.TryParseDriveTarget(rawPath, out _, out _, out _))
        {
            return CommandResult.Error(
                "disk repair does not modify a mounted drive. Unmount it and pass the image path.");
        }

        if (!DiskHeaderAccess.TryResolve(debug, rawPath, out var path, out var resolveError))
        {
            return CommandResult.Error(resolveError ?? "Cannot resolve path.");
        }

        if (!File.Exists(path))
        {
            return CommandResult.Error($"File not found: '{path}'.");
        }

        if (this.IsMounted(debug, path))
        {
            return CommandResult.Error($"'{path}' is mounted. Unmount it before disk repair.");
        }

        string? destination = null;
        if (inPlace)
        {
            destination = path;
        }
        else if (toPath is not null)
        {
            if (!DiskHeaderAccess.TryResolve(debug, toPath, out destination, out resolveError))
            {
                return CommandResult.Error(resolveError ?? "Cannot resolve --to.");
            }
        }
        else
        {
            destination = DiskHeaderAccess.RepairedSibling(path);
        }

        if (!dryRun && !inPlace && File.Exists(destination))
        {
            return CommandResult.Error($"Refusing to overwrite '{destination}'.");
        }

        if (!DiskHeaderAccess.TryReadFile(path, out var file, out var readError))
        {
            this.logger.Warning("Disk repair could not read {Path}: {Message}", path, readError);
            return CommandResult.Error(readError ?? "Cannot read the image.");
        }

        if (this.logger.IsEnabled(LogEventLevel.Debug))
        {
            this.logger.Debug("Disk repair read {Bytes} bytes from {Path}", file.Length, path);
        }

        DiskImageOpenResult? open = null;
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
                if (this.logger.IsEnabled(LogEventLevel.Debug))
                {
                    this.logger.Debug(ex, "Disk image did not open for repair of {Path}", path);
                }
            }
        }

        try
        {
            var view = DiskHeaderAccess.Build(path, "image", path, file, open);
            var inspection = DiskHeaderInspector.Inspect(view);
            var wrote = false;
            string? outputPath = inspection.Edits.Count == 0 ? null : destination;
            if (inspection.Edits.Count > 0 && !dryRun)
            {
                if (!inPlace)
                {
                    try
                    {
                        File.Copy(path, destination, overwrite: false);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        return CommandResult.Error($"Cannot copy '{path}' to '{destination}': {ex.Message}");
                    }
                }

                if (!DiskHeaderAccess.TryWritePatches(destination, inspection.Edits, out var writeError))
                {
                    this.logger.Warning("Disk repair failed while writing {Path}: {Message}", destination, writeError);
                    if (!inPlace)
                    {
                        this.DeletePartial(destination);
                    }

                    return CommandResult.Error(writeError ?? "Cannot write the repaired image.");
                }

                wrote = true;
                this.logger.Information("Disk repair wrote {Count} byte patches to {Path}", inspection.Edits.Count, destination);
            }

            var patches = inspection.Edits.Select(DiskHeaderText.ToPayload).ToArray();
            var payload = new DiskHeaderRepairPayload(
                "image",
                path,
                outputPath,
                dryRun,
                inPlace,
                wrote,
                patches.Length,
                patches,
                inspection.Notes,
                inspection.Check);
            var text = DiskHeaderText.FormatRepair(payload);
            this.renderer.WriteDiskHeaderRepair(debug.Output, payload, text, json || this.renderer.JsonOutput);
            return CommandResult.Ok();
        }
        finally
        {
            open?.Dispose();
        }
    }

    private bool IsMounted(IDebugContext debug, string path)
        => debug.MountedDisks.TryGetByPath(path, out ControllerAddress? _, out _, out DiskImageOpenResult? _);

    private void DeletePartial(string path)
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
            this.logger.Warning(ex, "Disk repair could not delete the partial copy {Path}", path);
        }
    }

    private bool TryParse(
        string[] args,
        out string? image,
        out string? toPath,
        out bool inPlace,
        out bool dryRun,
        out bool json,
        out string? error)
    {
        image = null;
        toPath = null;
        inPlace = false;
        dryRun = false;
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

            if (arg.Equals("--in-place", StringComparison.OrdinalIgnoreCase))
            {
                inPlace = true;
                continue;
            }

            if (arg.Equals("--dry-run", StringComparison.OrdinalIgnoreCase))
            {
                dryRun = true;
                continue;
            }

            if (TryValue(args, ref index, arg, "--to", out var value, out error))
            {
                if (value is null)
                {
                    return false;
                }

                if (toPath is not null)
                {
                    error = "--to was specified more than once.";
                    return false;
                }

                toPath = value;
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

            if (image is not null)
            {
                error = "Usage: disk repair <image> [--in-place] [--to <path>] [--dry-run] [--json]";
                return false;
            }

            image = arg;
        }

        if (inPlace && toPath is not null)
        {
            error = "Pass either --in-place or --to.";
            return false;
        }

        if (image is null)
        {
            error = "Usage: disk repair <image> [--in-place] [--to <path>] [--dry-run] [--json]";
            return false;
        }

        return true;
    }

    private bool TryValue(string[] args, ref int index, string arg, string name, out string? value, out string? error)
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