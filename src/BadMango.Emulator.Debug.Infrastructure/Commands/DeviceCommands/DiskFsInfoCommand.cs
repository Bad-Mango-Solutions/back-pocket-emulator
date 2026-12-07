// <copyright file="DiskFsInfoCommand.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Commands.DeviceCommands;

using BadMango.Emulator.Debug.Abstractions;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Storage.FileSystems;

using Serilog;

/// <summary>
/// Reports the container, volume identity, and used, free, and total space of a mounted drive or an offline image.
/// </summary>
[DeviceDebugCommand]
public sealed class DiskFsInfoCommand : CommandHandlerBase, ICommandHelp
{
    private readonly IAppleFileSystemDetector detector;
    private readonly IDebugOutputRenderer renderer;
    private readonly ILogger logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="DiskFsInfoCommand"/> class.
    /// </summary>
    /// <param name="detector">The shared file-system detector. Not <see langword="null"/>.</param>
    /// <param name="renderer">The output renderer. <see langword="null"/> writes text unless <c>--json</c> is passed.</param>
    /// <param name="logger">Logger for media failures. <see langword="null"/> discards those messages.</param>
    /// <exception cref="ArgumentNullException">If <paramref name="detector"/> is <see langword="null"/>.</exception>
    public DiskFsInfoCommand(IAppleFileSystemDetector detector, IDebugOutputRenderer? renderer, ILogger? logger)
        : base("disk-fsinfo", "Report container, volume, and space for a mounted drive or an offline image")
    {
        ArgumentNullException.ThrowIfNull(detector);
        this.detector = detector;
        this.renderer = renderer ?? DebugOutputRenderer.PlainText;
        this.logger = logger ?? Serilog.Core.Logger.None;
    }

    /// <inheritdoc/>
    public override IReadOnlyList<string> Aliases { get; } = ["diskfsinfo"];

    /// <inheritdoc/>
    public override string Usage => "disk-fsinfo <slot:drive> | disk-fsinfo --image <path> [--json]";

    /// <inheritdoc/>
    public string Synopsis => this.Usage;

    /// <inheritdoc/>
    public string DetailedDescription =>
        "Reports the container, the DOS 3.3, ProDOS, or Pascal volume, and used, free, and total " +
        "space. A 2IMG image prints the full header. A DiskCopy 4.2 image prints its header. A " +
        "headerless image prints the kind, size, and, for a 5.25\" image, the sector order. ProDOS " +
        "adds the volume creation stamp and header file count. Pascal adds the header file count. " +
        "Space comes from the volume bitmap and is a friendly size plus a block or sector count. " +
        "An unrecognized image lists every probe and omits space. The source is a mounted slot:drive " +
        "or --image. A path that is already mounted is read from that live image. Names that contain " +
        "inverse or flashing catalog characters are escaped. JSON is an emudbg/v1 envelope.";

    /// <inheritdoc/>
    public IReadOnlyList<CommandOption> Options { get; } =
    [
        new("--image", null, "path", "Read an offline image instead of a mounted drive.", null),
        new("--json", null, "flag", "Emit an emudbg/v1 JSON envelope.", null),
    ];

    /// <inheritdoc/>
    public IReadOnlyList<string> Examples { get; } =
    [
        "disk fsinfo 6:1",
        "disk fsinfo --image game.dsk --json",
        "disk-fsinfo --image volume.2mg",
    ];

    /// <inheritdoc/>
    public string? SideEffects =>
        "Read-only. The command does not edit the image, the header, or the volume. A dirty mounted drive, or an --image path that is mounted, is flushed first so the report matches the guest.";

    /// <inheritdoc/>
    public IReadOnlyList<string> SeeAlso { get; } = ["disk", "disk-cat", "disk-read", "disk-info"];

    /// <inheritdoc/>
    public override CommandResult Execute(ICommandContext context, string[] args)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(args);
        if (!DiskFileSystemSupport.TryParse(args, DiskFileSystemSupport.Verb.Info, out var request, out var error) || request is null)
        {
            return CommandResult.Error(error ?? "Usage: disk fsinfo <slot:drive> | disk fsinfo --image <path>");
        }

        if (!DiskFileSystemSupport.TryOpen(context, this.detector, this.logger, request, out var session, out error) || session is null)
        {
            return CommandResult.Error(error ?? "Cannot read the file system.");
        }

        using (session)
        {
            DiskFileSystemInfoPayload payload;
            try
            {
                payload = DiskFileSystemSupport.DescribeInfo(session);
            }
            catch (Exception ex) when (ex is IOException
                                       or UnauthorizedAccessException
                                       or InvalidDataException
                                       or ArgumentException
                                       or InvalidOperationException)
            {
                this.logger.Warning(ex, "disk fsinfo could not describe {Location}", session.Location);
                return CommandResult.Error($"Cannot read the file system: {ex.Message}");
            }

            var text = DiskFileSystemSupport.FormatInfo(payload);
            this.renderer.WriteDiskFileSystemInfo(context.Output, payload, text, request.Json || this.renderer.JsonOutput);
            return CommandResult.Ok();
        }
    }
}