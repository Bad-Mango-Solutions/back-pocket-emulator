// <copyright file="DiskHeaderAccess.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Commands.DeviceCommands;

using BadMango.Emulator.Core.Drives;
using BadMango.Emulator.Debug.Infrastructure.Drives;
using BadMango.Emulator.Storage.Formats;
using BadMango.Emulator.Storage.Media;

using Serilog;
using Serilog.Events;

/// <summary>
/// Reads an image file and builds the view the header checker uses.
/// </summary>
internal static class DiskHeaderAccess
{
    /// <summary>Largest image <c>disk check</c> loads, in bytes.</summary>
    internal const int MaxImageBytes = 64 * 1024 * 1024;

    /// <summary>Resolves <paramref name="rawPath"/> through the debug path resolver.</summary>
    /// <param name="debug">The command context.</param>
    /// <param name="rawPath">The path from the command line.</param>
    /// <param name="path">The resolved path when the method returns <see langword="true"/>.</param>
    /// <param name="error">The error when the method returns <see langword="false"/>.</param>
    /// <returns><see langword="true"/> when <paramref name="path"/> can be used.</returns>
    internal static bool TryResolve(IDebugContext debug, string rawPath, out string path, out string? error)
    {
        ArgumentNullException.ThrowIfNull(debug);
        path = rawPath;
        var resolver = debug.PathResolver;
        if (resolver is null)
        {
            error = null;
            return true;
        }

        if (!resolver.TryResolve(rawPath, out var resolved) || resolved is null)
        {
            error = $"Cannot resolve path: '{rawPath}'.";
            return false;
        }

        path = resolved;
        error = null;
        return true;
    }

    /// <summary>Reads a whole image, sharing the file with a mounted drive.</summary>
    /// <param name="path">The image path.</param>
    /// <param name="bytes">The file bytes when the method returns <see langword="true"/>.</param>
    /// <param name="error">The error when the method returns <see langword="false"/>.</param>
    /// <returns><see langword="false"/> when the file cannot be read or is larger than <see cref="MaxImageBytes"/>.</returns>
    internal static bool TryReadFile(string path, out byte[] bytes, out string? error)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (stream.Length > MaxImageBytes)
            {
                bytes = [];
                error = $"'{path}' is larger than 64 MiB.";
                return false;
            }

            bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            bytes = [];
            error = $"Cannot read '{path}': {ex.Message}";
            return false;
        }
    }

    /// <summary>Returns <c>&lt;name&gt;.repaired.&lt;ext&gt;</c> beside <paramref name="path"/>.</summary>
    /// <param name="path">The original image path.</param>
    /// <returns>The default repair destination.</returns>
    internal static string RepairedSibling(string path)
    {
        var directory = Path.GetDirectoryName(path);
        var fileName = string.Concat(Path.GetFileNameWithoutExtension(path), ".repaired", Path.GetExtension(path));
        return string.IsNullOrEmpty(directory) ? fileName : Path.Join(directory, fileName);
    }

    /// <summary>Builds the checker view from file bytes and an optional open image.</summary>
    /// <param name="location">The path or <c>slot:drive</c> shown in the report.</param>
    /// <param name="source"><c>image</c> or <c>drive</c>.</param>
    /// <param name="path">The file path, used for the extension when the image did not open.</param>
    /// <param name="file">The whole file.</param>
    /// <param name="open">The factory open result, or <see langword="null"/>.</param>
    /// <returns>The view passed to <see cref="DiskHeaderInspector"/>.</returns>
    internal static DiskHeaderView Build(string location, string source, string? path, byte[] file, DiskImageOpenResult? open)
    {
        ArgumentNullException.ThrowIfNull(file);
        TwoImgHeader? container = null;
        if (file.Length >= 64 && file.AsSpan(0, 4).SequenceEqual(TwoImgHeader.Magic))
        {
            container = TwoImgHeader.Parse(file);
        }

        var payloadOffset = PayloadOffset(container, open, file.Length);
        IBlockMedia? media = open switch
        {
            Image525AndBlockResult both => both.BlockMedia,
            ImageBlockResult block => block.Media,
            _ => null,
        };
        var blockSize = media?.BlockSize ?? 512;
        var blockCount = media?.BlockCount ?? LinearBlockCount(file, payloadOffset, container, blockSize);
        SectorOrder? order = open is Image525AndBlockResult sector ? sector.SectorOrder : null;
        var tracks = 0;
        var sectorsPerTrack = 0;
        var bytesPerSector = 0;
        if (open is Image525AndBlockResult geometry)
        {
            tracks = geometry.TrackMedia.Geometry.TrackCount;
            sectorsPerTrack = geometry.TrackMedia.Geometry.SectorsPerTrack;
            bytesPerSector = geometry.TrackMedia.Geometry.BytesPerSector;
        }

        return new DiskHeaderView(
            location,
            source,
            file,
            payloadOffset,
            blockCount,
            blockSize,
            order,
            tracks,
            sectorsPerTrack,
            bytesPerSector,
            container,
            UnitFor(path, open, container),
            open is not null,
            index => ReadBlock(file, payloadOffset, blockSize, blockCount, media, index));
    }

    /// <summary>
    /// Opens an image read-only. A rejected file returns <see langword="null"/> and <paramref name="error"/>.
    /// </summary>
    /// <param name="factory">The image factory, or <see langword="null"/> when the context has none.</param>
    /// <param name="path">The image path.</param>
    /// <param name="logger">Logger for the rejection.</param>
    /// <param name="error">The open error when the method returns <see langword="null"/> after a rejection.</param>
    /// <returns>The open image, or <see langword="null"/> when it cannot be opened.</returns>
    internal static DiskImageOpenResult? TryOpenReadOnly(DiskImageFactory? factory, string path, ILogger logger, out string? error)
    {
        ArgumentNullException.ThrowIfNull(logger);
        error = null;
        if (factory is null)
        {
            return null;
        }

        // A rejected .hdv length disposes the backend before the message is formatted.
        try
        {
            return factory.Open(path, forceReadOnly: true);
        }
        catch (Exception ex) when (ex is IOException
                                   or UnauthorizedAccessException
                                   or InvalidDataException
                                   or NotSupportedException
                                   or ArgumentException
                                   or ObjectDisposedException)
        {
            error = $"Cannot open '{path}': {ex.Message}";
            if (logger.IsEnabled(LogEventLevel.Debug))
            {
                logger.Debug(ex, "Disk image did not open for {Path}", path);
            }

            return null;
        }
    }

    /// <summary>
    /// Flushes a mounted drive when the machine reports unflushed changes.
    /// </summary>
    /// <param name="debug">The command context. A missing machine is not an error.</param>
    /// <param name="address">The controller address.</param>
    /// <param name="unit">The 1-based profile unit.</param>
    /// <param name="logger">Logger for snapshot and flush failures.</param>
    /// <param name="error">The error when the method returns <see langword="false"/>.</param>
    /// <returns><see langword="false"/> when the drive is dirty and the flush fails.</returns>
    internal static bool TryFlushMounted(IDebugContext debug, ControllerAddress address, int unit, ILogger logger, out string? error)
    {
        ArgumentNullException.ThrowIfNull(debug);
        ArgumentNullException.ThrowIfNull(address);
        ArgumentNullException.ThrowIfNull(logger);
        error = null;
        if (debug.Machine is null)
        {
            return true;
        }

        if (!DriveControllerLookup.TryMatch(debug.Machine, address, unit, out IDiskController? controller, out _, out _, out _, out _)
            || controller is null)
        {
            return true;
        }

        var driveIndex = unit - 1;
        DriveSnapshot snapshot;
        try
        {
            snapshot = controller.GetDriveSnapshot(driveIndex);
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or InvalidOperationException or IOException)
        {
            logger.Warning(ex, "Drive snapshot failed for {Address} unit {Unit}", address.PhraseLabel, unit);
            error = $"Cannot read drive state for {address.PhraseLabel} drive {unit}: {ex.Message}";
            return false;
        }

        if (snapshot.WriteProtect || !snapshot.UnflushedChanges)
        {
            return true;
        }

        try
        {
            controller.Flush(driveIndex);
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            logger.Warning(ex, "Flush failed for {Address} unit {Unit}", address.PhraseLabel, unit);
            error = $"{address.SentenceLabel} drive {unit} has unflushed changes and flush failed: {ex.Message}";
            return false;
        }

        return true;
    }

    /// <summary>
    /// Flushes the drive that has <paramref name="path"/> mounted, when that drive is dirty.
    /// </summary>
    /// <param name="debug">The command context.</param>
    /// <param name="path">The resolved image path.</param>
    /// <param name="logger">Logger for snapshot and flush failures.</param>
    /// <param name="error">The error when the method returns <see langword="false"/>.</param>
    /// <returns><see langword="false"/> when the mounted drive is dirty and the flush fails.</returns>
    internal static bool TryFlushMountedPath(IDebugContext debug, string path, ILogger logger, out string? error)
    {
        ArgumentNullException.ThrowIfNull(debug);
        error = null;
        if (!debug.MountedDisks.TryGetByPath(path, out ControllerAddress? address, out int driveIndex, out _) || address is null)
        {
            return true;
        }

        return TryFlushMounted(debug, address, driveIndex + 1, logger, out error);
    }

    /// <summary>Verifies each patch against the file, then writes the new bytes.</summary>
    /// <param name="destination">The image to modify.</param>
    /// <param name="edits">The patches. Each old-byte sequence must still be present.</param>
    /// <param name="error">The error when the method returns <see langword="false"/>.</param>
    /// <returns><see langword="false"/> when a patch does not match or the file cannot be written.</returns>
    internal static bool TryWritePatches(string destination, IReadOnlyList<DiskHeaderEdit> edits, out string? error)
    {
        ArgumentNullException.ThrowIfNull(edits);
        try
        {
            using var stream = new FileStream(destination, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
            foreach (var edit in edits)
            {
                if (edit.FileOffset < 0 || edit.OldBytes.Length != edit.NewBytes.Length || edit.FileOffset + edit.OldBytes.Length > stream.Length)
                {
                    error = "A byte patch does not fit in the image.";
                    return false;
                }

                stream.Position = edit.FileOffset;
                var found = new byte[edit.OldBytes.Length];
                var read = stream.Read(found);
                if (read != found.Length || !found.AsSpan().SequenceEqual(edit.OldBytes))
                {
                    error = "The image bytes do not match the planned patch.";
                    return false;
                }
            }

            foreach (var edit in edits)
            {
                stream.Position = edit.FileOffset;
                stream.Write(edit.NewBytes);
            }

            error = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = $"Cannot write '{destination}': {ex.Message}";
            return false;
        }
    }

    private static int PayloadOffset(TwoImgHeader? container, DiskImageOpenResult? open, int fileLength)
    {
        if (container is TwoImgHeader header && header.DataOffset >= 0 && header.DataOffset <= fileLength)
        {
            return header.DataOffset;
        }

        return open?.Format == DiskImageFormat.DiskCopy42 ? DiskCopy42Image.HeaderLength : 0;
    }

    private static int LinearBlockCount(byte[] file, int payloadOffset, TwoImgHeader? container, int blockSize)
    {
        if (blockSize <= 0 || payloadOffset < 0 || payloadOffset > file.Length)
        {
            return 0;
        }

        var available = file.Length - payloadOffset;
        if (container is TwoImgHeader header
            && header.DataLength >= 0
            && header.DataOffset == payloadOffset
            && (long)header.DataOffset + header.DataLength <= file.Length)
        {
            available = header.DataLength;
        }

        return available / blockSize;
    }

    private static DiskHeaderUnit UnitFor(string? path, DiskImageOpenResult? open, TwoImgHeader? container)
    {
        if (container is TwoImgHeader header)
        {
            return header.Format switch
            {
                0 => DiskHeaderUnit.Sectors,
                1 => DiskHeaderUnit.Blocks,
                2 => DiskHeaderUnit.Nibbles,
                _ => DiskHeaderUnit.Unknown,
            };
        }

        if (open is Image525Result)
        {
            return DiskHeaderUnit.Nibbles;
        }

        if (open is Image525AndBlockResult)
        {
            return DiskHeaderUnit.Sectors;
        }

        if (open is ImageBlockResult)
        {
            return DiskHeaderUnit.Blocks;
        }

        var extension = path is null ? string.Empty : Path.GetExtension(path);
        return extension.ToLowerInvariant() switch
        {
            ".do" or ".dsk" => DiskHeaderUnit.Sectors,
            ".po" or ".hdv" => DiskHeaderUnit.Blocks,
            ".nib" => DiskHeaderUnit.Nibbles,
            _ => DiskHeaderUnit.Unknown,
        };
    }

    private static byte[]? ReadBlock(byte[] file, int payloadOffset, int blockSize, int blockCount, IBlockMedia? media, int index)
    {
        if (index < 0 || blockSize <= 0 || index >= blockCount)
        {
            return null;
        }

        if (media is not null)
        {
            if ((uint)index >= (uint)media.BlockCount || media.BlockSize < blockSize)
            {
                return null;
            }

            var buffer = new byte[media.BlockSize];
            try
            {
                media.ReadBlock(index, buffer);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
            {
                return null;
            }

            return buffer;
        }

        var offset = payloadOffset + (index * blockSize);
        if (offset < 0 || offset + blockSize > file.Length)
        {
            return null;
        }

        return file.AsSpan(offset, blockSize).ToArray();
    }
}