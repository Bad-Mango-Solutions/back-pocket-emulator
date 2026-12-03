// <copyright file="DiskBootCommand.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Commands.DeviceCommands;

using BadMango.Emulator.Debug.Infrastructure.Commands;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Storage.FileSystems;
using BadMango.Emulator.Storage.Formats;
using BadMango.Emulator.Storage.Gcr;
using BadMango.Emulator.Storage.Media;

/// <summary>
/// Copies a boot region from a source image or mounted unit onto an existing destination image or mounted unit.
/// </summary>
[DeviceDebugCommand]
public sealed class DiskBootCommand : CommandHandlerBase, ICommandHelp
{
    private const int BlockSize = 512;
    private const int SectorSize = 256;
    private static readonly int[] DefaultBlockRange = [0, 1];
    private static readonly int[] DefaultTrackRange = [0, 1, 2];

    /// <summary>
    /// Initializes a new instance of the <see cref="DiskBootCommand"/> class.
    /// </summary>
    public DiskBootCommand()
        : base("disk-boot", "Copy a boot region from source media onto an existing disk")
    {
    }

    /// <inheritdoc/>
    public override IReadOnlyList<string> Aliases { get; } = ["diskboot"];

    /// <inheritdoc/>
    public override string Usage => "disk-boot <dest> --from <src> [--blocks 0|1|0-1] [--tracks 0|0-2] [--force] [--dry-run]";

    /// <inheritdoc/>
    public string Synopsis => this.Usage;

    /// <inheritdoc/>
    public string DetailedDescription =>
        "Copies a boot region from <src> onto <dest>. Each endpoint may be a mounted " +
        "<slot>:<drive> target or an image path. By default block/ProDOS destinations copy " +
        "blocks 0-1; DOS 3.3 sector-image destinations copy tracks 0-2 by physical sector. " +
        "Use --blocks or --tracks to override. If the destination path is already mounted, " +
        "the command writes through the live mounted media so the emulator sees changes immediately.";

    /// <inheritdoc/>
    public IReadOnlyList<CommandOption> Options { get; } =
    [
        new CommandOption("--from", null, "src", "Source image path or <slot>:<drive>.", null),
        new CommandOption("--blocks", null, "0|1|0-1", "Copy block 0, block 1, or both blocks 0-1.", "0-1"),
        new CommandOption("--tracks", null, "0|0-2", "Copy DOS boot track 0 or tracks 0-2 by physical sector.", "0-2 for DOS 3.3 destinations"),
        new CommandOption("--force", null, "flag", "Allow copying even when source boot signature is unrecognized or empty.", null),
        new CommandOption("--dry-run", null, "flag", "Print the planned copy and perform no writes.", null),
    ];

    /// <inheritdoc/>
    public IReadOnlyList<string> Examples { get; } =
    [
        "disk-boot 5:3 --from boot.hdv",
        "disk boot 6:1 --from master.dsk",
        "disk boot system.po --from source.po --blocks 0",
        "disk boot game.dsk --from donor.do --tracks 0-2",
        "disk boot mounted.po --from source.po --dry-run",
    ];

    /// <inheritdoc/>
    public string? SideEffects =>
        "Writes only the selected boot region on the destination. Mounted destinations are " +
        "updated through live controller media and flushed. --dry-run performs no writes.";

    /// <inheritdoc/>
    public IReadOnlyList<string> SeeAlso { get; } = ["disk", "disk-create", "disk-info", "disk-insert", "disk-flush"];

    /// <inheritdoc/>
    public override CommandResult Execute(ICommandContext context, string[] args)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(args);

        if (args.Length < 3)
        {
            return CommandResult.Error("Usage: " + this.Usage);
        }

        string destinationToken = args[0];
        string? sourceToken = null;
        string? blocksSpec = null;
        string? tracksSpec = null;
        var force = false;
        var dryRun = false;

        for (var i = 1; i < args.Length; i++)
        {
            var option = args[i];
            switch (option.ToLowerInvariant())
            {
                case "--from":
                    if (++i >= args.Length)
                    {
                        return CommandResult.Error("--from requires a value.");
                    }

                    sourceToken = args[i];
                    break;
                case "--blocks":
                    if (++i >= args.Length)
                    {
                        return CommandResult.Error("--blocks requires a value.");
                    }

                    blocksSpec = args[i];
                    break;
                case "--tracks":
                    if (++i >= args.Length)
                    {
                        return CommandResult.Error("--tracks requires a value.");
                    }

                    tracksSpec = args[i];
                    break;
                case "--force":
                    force = true;
                    break;
                case "--dry-run":
                    dryRun = true;
                    break;
                default:
                    return CommandResult.Error($"Unknown option: '{option}'.");
            }
        }

        if (sourceToken is null)
        {
            return CommandResult.Error("--from is required.");
        }

        if (blocksSpec is not null && tracksSpec is not null)
        {
            return CommandResult.Error("--blocks and --tracks cannot be used together.");
        }

        var debugContext = context as IDebugContext;
        var factory = debugContext?.DiskImageFactory;
        if (factory is null)
        {
            return CommandResult.Error("DiskImageFactory not available on debug context.");
        }

        var opened = new List<DiskImageOpenResult>();
        try
        {
            var sourceResult = ResolveEndpoint(
                context,
                sourceToken,
                isSource: true,
                factory,
                opened,
                out var sourceRoutedFromPath,
                out var sourceMountedDescription,
                out var sourceError);
            if (sourceResult is null)
            {
                return CommandResult.Error(sourceError!);
            }

            var destinationResult = ResolveEndpoint(
                context,
                destinationToken,
                isSource: false,
                factory,
                opened,
                out var destinationRoutedFromPath,
                out var destinationMountedDescription,
                out var destinationError);
            if (destinationResult is null)
            {
                return CommandResult.Error(destinationError!);
            }

            if (destinationResult.IsReadOnly)
            {
                return CommandResult.Error($"Destination '{destinationToken}' is write-protected.");
            }

            var copyTracks = DetermineMode(destinationResult, blocksSpec, tracksSpec, out var modeError);
            if (modeError is not null)
            {
                return CommandResult.Error(modeError);
            }

            string? blockError = null;
            int[] blockRange = blocksSpec is null ? DefaultBlockRange : ParseBlocks(blocksSpec, out blockError);
            if (blockError is not null)
            {
                return CommandResult.Error(blockError);
            }

            string? trackError = null;
            int[] trackRange = tracksSpec is null ? DefaultTrackRange : ParseTracks(tracksSpec, out trackError);
            if (trackError is not null)
            {
                return CommandResult.Error(trackError);
            }

            byte[] bootRegion;
            string regionLabel;
            if (!copyTracks)
            {
                if (sourceResult.BlockMedia is null)
                {
                    return CommandResult.Error("Block boot copy requires a block-capable source. Nibble-only sources are not supported.");
                }

                if (destinationResult.BlockMedia is null)
                {
                    return CommandResult.Error("Block boot copy requires a block-capable destination.");
                }

                foreach (var block in blockRange)
                {
                    if (sourceResult.BlockMedia.BlockCount <= block)
                    {
                        return CommandResult.Error($"Source is too small: missing block {block}.");
                    }

                    if (destinationResult.BlockMedia.BlockCount <= block)
                    {
                        return CommandResult.Error($"Destination is too small: missing block {block}.");
                    }
                }

                bootRegion = ReadBlocks(sourceResult.BlockMedia, blockRange);
                regionLabel = $"blocks {FormatRange(blockRange)}";
            }
            else
            {
                if (sourceResult.SectorImage is null)
                {
                    return CommandResult.Error("DOS track copy requires a 5.25\" sector-image source. Nibble-only and block-only sources are not supported.");
                }

                if (destinationResult.SectorImage is null)
                {
                    return CommandResult.Error("DOS track copy requires a 5.25\" sector-image destination. Nibble-only and block-only destinations are not supported.");
                }

                foreach (var track in trackRange)
                {
                    if (sourceResult.SectorImage.Geometry.TrackCount <= track)
                    {
                        return CommandResult.Error($"Source is too small: missing track {track}.");
                    }

                    if (destinationResult.SectorImage.Geometry.TrackCount <= track)
                    {
                        return CommandResult.Error($"Destination is too small: missing track {track}.");
                    }
                }

                bootRegion = ReadTracks(sourceResult.SectorImage, trackRange);
                regionLabel = $"tracks {FormatRange(trackRange)}";
            }

            var signature = DetectSignature(bootRegion);
            var isEmpty = bootRegion.AsSpan().IndexOfAnyExcept((byte)0x00, (byte)0xFF) < 0;
            if (!force)
            {
                if (isEmpty)
                {
                    return CommandResult.Error("Refusing to copy an empty source boot region (all $00/$FF). Use --force to override.");
                }

                if (signature == "unknown")
                {
                    return CommandResult.Error("Refusing to copy source boot region: unrecognized boot signature. Use --force to override.");
                }
            }

            var sourceDescription = sourceMountedDescription ?? sourceResult.Description;
            var destinationDescription = destinationMountedDescription ?? destinationResult.Description;

            context.Output.WriteLine($"disk boot: source={sourceDescription}");
            context.Output.WriteLine($"disk boot: destination={destinationDescription}");
            context.Output.WriteLine($"disk boot: region={regionLabel}, signature={signature}, force={(force ? "yes" : "no")}, dry-run={(dryRun ? "yes" : "no")}");

            if (sourceRoutedFromPath)
            {
                context.Output.WriteLine("disk boot: source path is mounted; reading through live media.");
            }

            if (destinationRoutedFromPath)
            {
                context.Output.WriteLine("disk boot: destination path is mounted; writing through live media.");
            }

            if (dryRun)
            {
                return CommandResult.Ok();
            }

            if (!copyTracks)
            {
                WriteBlocks(destinationResult, blockRange, bootRegion);
            }
            else
            {
                WriteTracks(destinationResult, trackRange, bootRegion);
            }

            context.Output.WriteLine("disk boot: boot region copied.");
            return CommandResult.Ok();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException or IOException or UnauthorizedAccessException or NotSupportedException or InvalidDataException)
        {
            return CommandResult.Error(ex.Message);
        }
        finally
        {
            foreach (var open in opened)
            {
                open.Dispose();
            }
        }
    }

    private static EndpointAccess? ResolveEndpoint(
        ICommandContext context,
        string token,
        bool isSource,
        DiskImageFactory factory,
        List<DiskImageOpenResult> opened,
        out bool routedFromPath,
        out string? mountedDescription,
        out string? error)
    {
        routedFromPath = false;
        mountedDescription = null;
        error = null;

        if (DiskRuntimeHelpers.TryParseSlotDrive(token, out var slot, out var driveOneBased, out _))
        {
            if (!DiskRuntimeHelpers.TryGetSlotManager(context, out var slotManager, out var managerError))
            {
                error = managerError;
                return null;
            }

            if (!DiskRuntimeHelpers.TryGetDiskOrBlockController(slotManager!, slot, driveOneBased, out var diskController, out var blockController, out var driveIndex, out var controllerError))
            {
                error = controllerError;
                return null;
            }

            return ResolveLiveEndpoint(context, token, slot, driveOneBased, driveIndex, diskController, blockController, out error);
        }

        var resolved = ResolvePath((context as IDebugContext)?.PathResolver, token);
        if (resolved.Error is not null)
        {
            error = resolved.Error;
            return null;
        }

        var resolvedPath = resolved.Path!;
        var debugContext = context as IDebugContext;
        if (debugContext?.MountedDisks.TryGetByPath(resolvedPath, out var mountedSlot, out var mountedDriveIndex, out _) == true)
        {
            if (!DiskRuntimeHelpers.TryGetSlotManager(context, out var slotManager, out var managerError))
            {
                error = managerError;
                return null;
            }

            if (!DiskRuntimeHelpers.TryGetDiskOrBlockController(slotManager!, mountedSlot, mountedDriveIndex + 1, out var mountedDiskController, out var mountedBlockController, out var driveIndex, out var controllerError))
            {
                error = controllerError;
                return null;
            }

            var live = ResolveLiveEndpoint(
                context,
                token,
                mountedSlot,
                mountedDriveIndex + 1,
                driveIndex,
                mountedDiskController,
                mountedBlockController,
                out error);
            if (live is not null)
            {
                routedFromPath = true;
                mountedDescription = $"slot {mountedSlot} drive {mountedDriveIndex + 1} ({resolvedPath})";
            }

            return live;
        }

        DiskImageOpenResult open;
        try
        {
            open = factory.Open(resolvedPath, forceReadOnly: isSource);
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or FileNotFoundException or IOException or UnauthorizedAccessException)
        {
            error = $"Cannot open '{token}': {ex.Message}";
            return null;
        }

        opened.Add(open);

        return open switch
        {
            Image525AndBlockResult both => new EndpointAccess(
                Description: resolvedPath,
                BlockMedia: both.BlockMedia,
                SectorImage: both.SectorImage,
                DiskController: null,
                BlockController: null,
                DriveIndex: -1,
                IsReadOnly: both.IsReadOnly,
                Format: both.Format),
            ImageBlockResult block => new EndpointAccess(
                Description: resolvedPath,
                BlockMedia: block.Media,
                SectorImage: null,
                DiskController: null,
                BlockController: null,
                DriveIndex: -1,
                IsReadOnly: block.IsReadOnly,
                Format: block.Format),
            Image525Result nibble => new EndpointAccess(
                Description: resolvedPath,
                BlockMedia: null,
                SectorImage: null,
                DiskController: null,
                BlockController: null,
                DriveIndex: -1,
                IsReadOnly: nibble.IsReadOnly,
                Format: nibble.Format),
            _ => new EndpointAccess(
                Description: resolvedPath,
                BlockMedia: null,
                SectorImage: null,
                DiskController: null,
                BlockController: null,
                DriveIndex: -1,
                IsReadOnly: open.IsReadOnly,
                Format: open.Format),
        };
    }

    private static EndpointAccess? ResolveLiveEndpoint(
        ICommandContext context,
        string token,
        int slot,
        int driveOneBased,
        int driveIndex,
        IDiskController? diskController,
        IBlockDeviceController? blockController,
        out string? error)
    {
        error = null;
        var debugContext = context as IDebugContext;
        DiskImageOpenResult? mountedOpen = null;
        _ = debugContext?.MountedDisks.TryGet(slot, driveIndex, out mountedOpen);

        if (diskController is not null)
        {
            var media = diskController.GetMedia(driveIndex);
            if (media is null)
            {
                error = $"Slot {slot} drive {driveOneBased} is empty.";
                return null;
            }

            var block = mountedOpen is Image525AndBlockResult both ? both.BlockMedia : null;
            var sector = mountedOpen is Image525AndBlockResult withSector ? withSector.SectorImage : null;
            var format = mountedOpen?.Format ?? DiskImageFormat.Unknown;

            return new EndpointAccess(
                Description: $"slot {slot} drive {driveOneBased}",
                BlockMedia: block,
                SectorImage: sector,
                DiskController: diskController,
                BlockController: null,
                DriveIndex: driveIndex,
                IsReadOnly: media.IsReadOnly,
                Format: format);
        }

        if (blockController is not null)
        {
            var media = blockController.GetMedia(driveIndex);
            if (media is null)
            {
                error = $"Slot {slot} drive {driveOneBased} is empty.";
                return null;
            }

            var sector = mountedOpen is Image525AndBlockResult withSector ? withSector.SectorImage : null;
            var format = mountedOpen?.Format ?? DiskImageFormat.Unknown;
            return new EndpointAccess(
                Description: $"slot {slot} drive {driveOneBased}",
                BlockMedia: media,
                SectorImage: sector,
                DiskController: null,
                BlockController: blockController,
                DriveIndex: driveIndex,
                IsReadOnly: media.IsReadOnly,
                Format: format);
        }

        error = $"Endpoint '{token}' is not a disk controller target.";
        return null;
    }

    private static (string? Path, string? Error) ResolvePath(IDebugPathResolver? resolver, string rawPath)
    {
        if (resolver is null)
        {
            return (rawPath, null);
        }

        if (!resolver.TryResolve(rawPath, out var resolvedPath) || string.IsNullOrWhiteSpace(resolvedPath))
        {
            return (null, $"Cannot resolve path: '{rawPath}'.");
        }

        return (resolvedPath, null);
    }

    private static bool DetermineMode(EndpointAccess destination, string? blocksSpec, string? tracksSpec, out string? error)
    {
        error = null;
        if (blocksSpec is not null)
        {
            return false;
        }

        if (tracksSpec is not null)
        {
            return true;
        }

        return IsDosSectorDestination(destination.Format);
    }

    private static bool IsDosSectorDestination(DiskImageFormat format)
        => format is DiskImageFormat.Dos33SectorImage or DiskImageFormat.TwoImgDos;

    private static int[] ParseBlocks(string blocksSpec, out string? error)
    {
        error = null;
        return blocksSpec.ToLowerInvariant() switch
        {
            "0" => [0],
            "1" => [1],
            "0-1" => [0, 1],
            _ => InvalidBlocks(blocksSpec, out error),
        };

        static int[] InvalidBlocks(string value, out string? parseError)
        {
            parseError = $"--blocks must be one of: 0, 1, 0-1. Got '{value}'.";
            return [];
        }
    }

    private static int[] ParseTracks(string tracksSpec, out string? error)
    {
        error = null;
        return tracksSpec.ToLowerInvariant() switch
        {
            "0" => [0],
            "0-2" => [0, 1, 2],
            _ => InvalidTracks(tracksSpec, out error),
        };

        static int[] InvalidTracks(string value, out string? parseError)
        {
            parseError = $"--tracks must be one of: 0, 0-2. Got '{value}'.";
            return [];
        }
    }

    private static byte[] ReadBlocks(IBlockMedia media, IReadOnlyList<int> blockRange)
    {
        var buffer = new byte[blockRange.Count * BlockSize];
        for (var i = 0; i < blockRange.Count; i++)
        {
            media.ReadBlock(blockRange[i], buffer.AsSpan(i * BlockSize, BlockSize));
        }

        return buffer;
    }

    private static byte[] ReadTracks(SectorImageMedia sectorImage, IReadOnlyList<int> trackRange)
    {
        var buffer = new byte[trackRange.Count * SectorSkew.SectorsPerTrack * SectorSize];
        var offset = 0;
        foreach (var track in trackRange)
        {
            for (var physicalSector = 0; physicalSector < SectorSkew.SectorsPerTrack; physicalSector++)
            {
                sectorImage.ReadSectorPhysical(track, physicalSector, buffer.AsSpan(offset, SectorSize));
                offset += SectorSize;
            }
        }

        return buffer;
    }

    private static string DetectSignature(ReadOnlySpan<byte> bootRegion)
    {
        if (bootRegion.Length < ProdosLayout.BootBlock.Signature.Length)
        {
            return "unknown";
        }

        if (bootRegion.StartsWith(ProdosLayout.BootBlock.Signature))
        {
            return "ProDOS";
        }

        if (bootRegion.StartsWith(Dos33Layout.BootSector.Signature))
        {
            return "DOS 3.3";
        }

        return "unknown";
    }

    private static string FormatRange(IReadOnlyList<int> values)
        => values.Count switch
        {
            0 => string.Empty,
            1 => values[0].ToString(System.Globalization.CultureInfo.InvariantCulture),
            _ => $"{values[0]}-{values[^1]}",
        };

    private static void WriteBlocks(EndpointAccess destination, IReadOnlyList<int> blockRange, ReadOnlySpan<byte> payload)
    {
        var media = destination.BlockMedia
            ?? throw new InvalidOperationException("Destination has no block media.");

        for (var i = 0; i < blockRange.Count; i++)
        {
            media.WriteBlock(blockRange[i], payload.Slice(i * BlockSize, BlockSize));
        }

        if (destination.BlockController is not null)
        {
            destination.BlockController.Flush(destination.DriveIndex);
            return;
        }

        media.Flush();
    }

    private static void WriteTracks(EndpointAccess destination, IReadOnlyList<int> trackRange, ReadOnlySpan<byte> payload)
    {
        var sectorImage = destination.SectorImage
            ?? throw new InvalidOperationException("Destination has no sector image.");

        if (destination.DiskController is not null)
        {
            destination.DiskController.Flush(destination.DriveIndex);
        }

        var offset = 0;
        foreach (var track in trackRange)
        {
            for (var physicalSector = 0; physicalSector < SectorSkew.SectorsPerTrack; physicalSector++)
            {
                sectorImage.WriteSectorPhysical(track, physicalSector, payload.Slice(offset, SectorSize));
                offset += SectorSize;
            }
        }

        if (destination.DiskController is not null)
        {
            destination.DiskController.InvalidateTrackCache(destination.DriveIndex);
            sectorImage.Flush();
            destination.DiskController.Flush(destination.DriveIndex);
            return;
        }

        if (destination.BlockController is not null)
        {
            sectorImage.Flush();
            destination.BlockController.Flush(destination.DriveIndex);
            return;
        }

        sectorImage.Flush();
    }

    private sealed record EndpointAccess(
        string Description,
        IBlockMedia? BlockMedia,
        SectorImageMedia? SectorImage,
        IDiskController? DiskController,
        IBlockDeviceController? BlockController,
        int DriveIndex,
        bool IsReadOnly,
        DiskImageFormat Format);
}