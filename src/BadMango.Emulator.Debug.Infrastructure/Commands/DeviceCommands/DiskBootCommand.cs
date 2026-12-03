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
    private const int Win32SharingViolation = 32;
    private const int Win32LockViolation = 33;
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
        "the command writes through the live mounted media so the emulator sees changes immediately. " +
        "A Disk II drive is flushed before the write and its cached track is dropped afterward. " +
        "A path that is locked because it is mounted but not tracked, or a Disk II unit that was " +
        "not mounted with disk insert, is refused.";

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
        "updated through live controller media and flushed. A failed write restores the previous " +
        "boot region. --dry-run performs no writes.";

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

        var debugContext = context as IDebugContext;
        var factory = debugContext?.DiskImageFactory;
        if (factory is null)
        {
            return CommandResult.Error("DiskImageFactory not available on debug context.");
        }

        using var opened = new OpenedDiskImages();
        try
        {
            EndpointAccess sourceResult;
            EndpointAccess destinationResult;
            bool sourceRoutedFromPath;
            bool destinationRoutedFromPath;
            string? sourceMountedDescription;
            string? destinationMountedDescription;

            if (TryUseSameFile(
                context,
                sourceToken,
                destinationToken,
                factory,
                opened,
                out var sharedSource,
                out var sharedDestination,
                out var sameFileError))
            {
                if (sameFileError is not null || sharedSource is null || sharedDestination is null)
                {
                    return CommandResult.Error(sameFileError ?? "Cannot open the image.");
                }

                sourceResult = sharedSource;
                destinationResult = sharedDestination;
                sourceRoutedFromPath = false;
                destinationRoutedFromPath = false;
                sourceMountedDescription = null;
                destinationMountedDescription = null;
            }
            else
            {
                var resolvedSource = ResolveEndpoint(
                    context,
                    sourceToken,
                    isSource: true,
                    factory,
                    opened,
                    out sourceRoutedFromPath,
                    out sourceMountedDescription,
                    out var sourceError);
                if (resolvedSource is null)
                {
                    return CommandResult.Error(sourceError!);
                }

                var resolvedDestination = ResolveEndpoint(
                    context,
                    destinationToken,
                    isSource: false,
                    factory,
                    opened,
                    out destinationRoutedFromPath,
                    out destinationMountedDescription,
                    out var destinationError);
                if (resolvedDestination is null)
                {
                    return CommandResult.Error(destinationError!);
                }

                sourceResult = resolvedSource;
                destinationResult = resolvedDestination;
            }

            if (destinationResult.IsReadOnly)
            {
                return CommandResult.Error($"Destination '{destinationToken}' is write-protected.");
            }

            if (IsNibbleOnly(sourceResult.Format))
            {
                return CommandResult.Error(NibbleOnlyMessage(isSource: true));
            }

            if (IsNibbleOnly(destinationResult.Format))
            {
                return CommandResult.Error(NibbleOnlyMessage(isSource: false));
            }

            var copyTracks = DetermineMode(destinationResult, blocksSpec, tracksSpec, out var modeError);
            if (modeError is not null)
            {
                return CommandResult.Error(modeError);
            }

            string? rangeError = copyTracks
                ? ValidateTracks(sourceResult, destinationResult, trackRange)
                : ValidateBlocks(sourceResult, destinationResult, blockRange);
            if (rangeError is not null)
            {
                return CommandResult.Error(rangeError);
            }

            // A real copy must read the source after its dirty track is committed.
            // --dry-run does not flush, so it reports the bytes currently on the image.
            if (!dryRun)
            {
                sourceResult.DiskController?.Flush(sourceResult.DriveIndex);
            }

            byte[] bootRegion;
            string regionLabel;
            if (!copyTracks)
            {
                bootRegion = ReadBlocks(sourceResult.BlockMedia!, blockRange);
                regionLabel = $"blocks {FormatRange(blockRange)}";
            }
            else
            {
                bootRegion = ReadTracks(sourceResult.SectorImage!, trackRange);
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

            if (dryRun && sourceResult.DiskController is not null && sourceResult.DiskController.GetDriveSnapshot(sourceResult.DriveIndex).UnflushedChanges)
            {
                context.Output.WriteLine("disk boot: source has unflushed changes; dry-run did not flush them.");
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
    }

    private static bool TryUseSameFile(
        ICommandContext context,
        string sourceToken,
        string destinationToken,
        DiskImageFactory factory,
        OpenedDiskImages opened,
        out EndpointAccess? source,
        out EndpointAccess? destination,
        out string? error)
    {
        source = null;
        destination = null;
        error = null;
        if (DiskRuntimeHelpers.TryParseSlotDrive(sourceToken, out _, out _, out _)
            || DiskRuntimeHelpers.TryParseSlotDrive(destinationToken, out _, out _, out _))
        {
            return false;
        }

        var sourceResolved = ResolvePath((context as IDebugContext)?.PathResolver, sourceToken);
        var destinationResolved = ResolvePath((context as IDebugContext)?.PathResolver, destinationToken);
        if (sourceResolved.Error is not null || destinationResolved.Error is not null || sourceResolved.Path is null || destinationResolved.Path is null)
        {
            return false;
        }

        if (!IsSameFile(sourceResolved.Path, destinationResolved.Path))
        {
            return false;
        }

        var debugContext = context as IDebugContext;
        if (debugContext?.MountedDisks.TryGetByPath(sourceResolved.Path, out int _, out int _, out _) == true)
        {
            return false;
        }

        var open = TryOpenImage(factory, sourceResolved.Path, destinationToken, forceReadOnly: false, out error);
        if (open is null)
        {
            return true;
        }

        opened.Add(open);
        var endpoint = DescribeOpened(open, sourceResolved.Path);
        source = endpoint;
        destination = endpoint;
        return true;
    }

    private static EndpointAccess? ResolveEndpoint(
        ICommandContext context,
        string token,
        bool isSource,
        DiskImageFactory factory,
        OpenedDiskImages opened,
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
        if (debugContext?.MountedDisks.TryGetByPath(resolvedPath, out int mountedSlot, out int mountedDriveIndex, out _) == true)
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

        var open = TryOpenImage(factory, resolvedPath, token, forceReadOnly: isSource, out error);
        if (open is null)
        {
            return null;
        }

        opened.Add(open);
        return DescribeOpened(open, resolvedPath);
    }

    private static DiskImageOpenResult? TryOpenImage(
        DiskImageFactory factory,
        string path,
        string token,
        bool forceReadOnly,
        out string? error)
    {
        try
        {
            error = null;
            return factory.Open(path, forceReadOnly);
        }
        catch (IOException ex) when (IsSharingOrLockViolation(ex))
        {
            error = $"'{token}' appears to be mounted but is not tracked. Target it by slot:drive, or remount it with disk insert.";
            return null;
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or FileNotFoundException or IOException or UnauthorizedAccessException)
        {
            error = $"Cannot open '{token}': {ex.Message}";
            return null;
        }
    }

    private static bool IsSharingOrLockViolation(IOException ex)
        => (ex.HResult & 0xFFFF) is Win32SharingViolation or Win32LockViolation;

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

            if (mountedOpen is not Image525AndBlockResult tracked)
            {
                error = mountedOpen is Image525Result
                    ? $"Slot {slot} drive {driveOneBased} is a nibble-only image. Nibble-only disks (.nib / 2MG-nibble) are not supported."
                    : $"Slot {slot} drive {driveOneBased} is mounted but not tracked. Remount it with disk insert.";
                return null;
            }

            return new EndpointAccess(
                Description: $"slot {slot} drive {driveOneBased}",
                BlockMedia: tracked.BlockMedia,
                SectorImage: tracked.SectorImage,
                DiskController: diskController,
                BlockController: null,
                DriveIndex: driveIndex,
                IsReadOnly: media.IsReadOnly,
                Format: tracked.Format);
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

    private static EndpointAccess DescribeOpened(DiskImageOpenResult open, string description)
        => open switch
        {
            Image525AndBlockResult both => new EndpointAccess(
                Description: description,
                BlockMedia: both.BlockMedia,
                SectorImage: both.SectorImage,
                DiskController: null,
                BlockController: null,
                DriveIndex: -1,
                IsReadOnly: both.IsReadOnly,
                Format: both.Format),
            ImageBlockResult block => new EndpointAccess(
                Description: description,
                BlockMedia: block.Media,
                SectorImage: null,
                DiskController: null,
                BlockController: null,
                DriveIndex: -1,
                IsReadOnly: block.IsReadOnly,
                Format: block.Format),
            Image525Result nibble => new EndpointAccess(
                Description: description,
                BlockMedia: null,
                SectorImage: null,
                DiskController: null,
                BlockController: null,
                DriveIndex: -1,
                IsReadOnly: nibble.IsReadOnly,
                Format: nibble.Format),
            _ => new EndpointAccess(
                Description: description,
                BlockMedia: null,
                SectorImage: null,
                DiskController: null,
                BlockController: null,
                DriveIndex: -1,
                IsReadOnly: open.IsReadOnly,
                Format: open.Format),
        };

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

    private static bool IsSameFile(string left, string right)
    {
        try
        {
            var comparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), comparison);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            return false;
        }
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

    private static bool IsNibbleOnly(DiskImageFormat format)
        => format is DiskImageFormat.NibbleImage or DiskImageFormat.TwoImgNibble;

    private static string NibbleOnlyMessage(bool isSource)
        => isSource
            ? "Nibble-only source images (.nib / 2MG-nibble) are not supported."
            : "Nibble-only destination images (.nib / 2MG-nibble) are not supported.";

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

    private static string? ValidateBlocks(EndpointAccess source, EndpointAccess destination, IReadOnlyList<int> blockRange)
    {
        if (source.BlockMedia is null)
        {
            return "Block boot copy requires a block-capable source. Nibble-only sources are not supported.";
        }

        if (destination.BlockMedia is null)
        {
            return "Block boot copy requires a block-capable destination.";
        }

        foreach (var block in blockRange)
        {
            if (source.BlockMedia.BlockCount <= block)
            {
                return $"Source is too small: missing block {block}.";
            }

            if (destination.BlockMedia.BlockCount <= block)
            {
                return $"Destination is too small: missing block {block}.";
            }
        }

        return null;
    }

    private static string? ValidateTracks(EndpointAccess source, EndpointAccess destination, IReadOnlyList<int> trackRange)
    {
        if (source.SectorImage is null)
        {
            return "DOS track copy requires a 5.25\" sector-image source. Nibble-only and block-only sources are not supported.";
        }

        if (destination.SectorImage is null)
        {
            return "DOS track copy requires a 5.25\" sector-image destination. Nibble-only and block-only destinations are not supported.";
        }

        foreach (var track in trackRange)
        {
            if (source.SectorImage.Geometry.TrackCount <= track)
            {
                return $"Source is too small: missing track {track}.";
            }

            if (destination.SectorImage.Geometry.TrackCount <= track)
            {
                return $"Destination is too small: missing track {track}.";
            }
        }

        return null;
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
        if (destination.DiskController is not null)
        {
            var sectorImage = destination.SectorImage
                ?? throw new InvalidOperationException("Mounted Disk II destination has no tracked sector image. Remount it with disk insert.");
            destination.DiskController.Flush(destination.DriveIndex);
            WriteBlockRange(sectorImage.AsBlockMedia(), blockRange, payload);
            destination.DiskController.InvalidateTrackCache(destination.DriveIndex);
            sectorImage.Flush();
            destination.DiskController.Flush(destination.DriveIndex);
            return;
        }

        var media = destination.BlockMedia
            ?? throw new InvalidOperationException("Destination has no block media.");
        WriteBlockRange(media, blockRange, payload);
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

        WriteSectorRange(sectorImage, trackRange, payload);

        if (destination.DiskController is not null)
        {
            destination.DiskController.InvalidateTrackCache(destination.DriveIndex);
            sectorImage.Flush();
            destination.DiskController.Flush(destination.DriveIndex);
            return;
        }

        sectorImage.Flush();
        destination.BlockController?.Flush(destination.DriveIndex);
    }

    private static void WriteBlockRange(IBlockMedia media, IReadOnlyList<int> blockRange, ReadOnlySpan<byte> payload)
    {
        var previous = new byte[blockRange.Count * BlockSize];
        for (var i = 0; i < blockRange.Count; i++)
        {
            media.ReadBlock(blockRange[i], previous.AsSpan(i * BlockSize, BlockSize));
        }

        try
        {
            for (var i = 0; i < blockRange.Count; i++)
            {
                media.WriteBlock(blockRange[i], payload.Slice(i * BlockSize, BlockSize));
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException or IOException or UnauthorizedAccessException)
        {
            RestoreBlocks(media, blockRange, previous, ex);
            throw;
        }
    }

    private static void RestoreBlocks(IBlockMedia media, IReadOnlyList<int> blockRange, ReadOnlySpan<byte> previous, Exception failure)
    {
        try
        {
            for (var i = 0; i < blockRange.Count; i++)
            {
                media.WriteBlock(blockRange[i], previous.Slice(i * BlockSize, BlockSize));
            }
        }
        catch (Exception restoreFailure) when (restoreFailure is InvalidOperationException or ArgumentOutOfRangeException or IOException or UnauthorizedAccessException)
        {
            throw new IOException(
                $"Boot copy failed ({failure.Message}) and restoring the previous blocks also failed ({restoreFailure.Message}).",
                failure);
        }
    }

    private static void WriteSectorRange(SectorImageMedia sectorImage, IReadOnlyList<int> trackRange, ReadOnlySpan<byte> payload)
    {
        var previous = new byte[trackRange.Count * SectorSkew.SectorsPerTrack * SectorSize];
        var readOffset = 0;
        foreach (var track in trackRange)
        {
            for (var physicalSector = 0; physicalSector < SectorSkew.SectorsPerTrack; physicalSector++)
            {
                sectorImage.ReadSectorPhysical(track, physicalSector, previous.AsSpan(readOffset, SectorSize));
                readOffset += SectorSize;
            }
        }

        var writeOffset = 0;
        try
        {
            foreach (var track in trackRange)
            {
                for (var physicalSector = 0; physicalSector < SectorSkew.SectorsPerTrack; physicalSector++)
                {
                    sectorImage.WriteSectorPhysical(track, physicalSector, payload.Slice(writeOffset, SectorSize));
                    writeOffset += SectorSize;
                }
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException or IOException or UnauthorizedAccessException)
        {
            RestoreSectors(sectorImage, trackRange, previous, ex);
            throw;
        }
    }

    private static void RestoreSectors(SectorImageMedia sectorImage, IReadOnlyList<int> trackRange, ReadOnlySpan<byte> previous, Exception failure)
    {
        var offset = 0;
        try
        {
            foreach (var track in trackRange)
            {
                for (var physicalSector = 0; physicalSector < SectorSkew.SectorsPerTrack; physicalSector++)
                {
                    sectorImage.WriteSectorPhysical(track, physicalSector, previous.Slice(offset, SectorSize));
                    offset += SectorSize;
                }
            }
        }
        catch (Exception restoreFailure) when (restoreFailure is InvalidOperationException or ArgumentOutOfRangeException or IOException or UnauthorizedAccessException)
        {
            throw new IOException(
                $"Boot copy failed ({failure.Message}) and restoring the previous sectors also failed ({restoreFailure.Message}).",
                failure);
        }
    }

    /// <summary>
    /// Owns image opens for one <c>disk boot</c> invocation and disposes them together.
    /// </summary>
    private sealed class OpenedDiskImages : IDisposable
    {
        private readonly List<DiskImageOpenResult> items = [];
        private bool disposed;

        /// <summary>
        /// Tracks <paramref name="open"/> so it is disposed with this tracker.
        /// </summary>
        /// <param name="open">The open result to own.</param>
        public void Add(DiskImageOpenResult open)
        {
            ObjectDisposedException.ThrowIf(this.disposed, this);
            this.items.Add(open);
        }

        /// <summary>
        /// Disposes every tracked open. Safe to call more than once.
        /// </summary>
        public void Dispose()
        {
            if (this.disposed)
            {
                return;
            }

            this.disposed = true;
            foreach (var open in this.items)
            {
                open.Dispose();
            }

            this.items.Clear();
            GC.SuppressFinalize(this);
        }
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