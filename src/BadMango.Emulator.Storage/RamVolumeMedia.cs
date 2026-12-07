// <copyright file="RamVolumeMedia.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Storage;

using System.Buffers.Binary;
using System.Text;

using BadMango.Emulator.Storage.Backends;
using BadMango.Emulator.Storage.Formats;
using BadMango.Emulator.Storage.Media;

/// <summary>
/// In-memory block media for a host-backed RAM volume.
/// </summary>
/// <remarks>
/// The live store is a <see cref="RamStorageBackend"/>. An optional load file is copied in and
/// closed. An optional save path is written on <see cref="Flush"/> as a headerless block image
/// or a format-1 2IMG. See PRD §14.4. 2IMG layout follows the
/// <see href="https://ciderpress2.com/formatdoc/TwoIMG-notes.html">CiderPress 2IMG notes</see>
/// and <see href="http://www.textfiles.com/apple/a2img.fmt">a2img.fmt</see>.
/// </remarks>
public sealed class RamVolumeMedia : IBlockMedia, IDisposable
{
    private const int BlockSizeBytes = 512;
    private const int MinTwoImgHeaderLength = 64;
    private const int TwoImgProDosFormat = 1;
    private const int TwoImgVersion = 1;
    private const uint TwoImgLockedFlag = 0x8000_0000;
    private const string NewTwoImgCreator = "BMSL";
    private const string ContainerMessage =
        "must be a headerless block image (.po or .hdv), a format-1 2IMG (.2mg / .2img), or a DiskCopy 4.2 image (.dc42 / .image / .img). A .img file is DiskCopy 4.2 when its header validates; otherwise it stays a raw image, and a 143360- or 147456-byte .img is a 5.25\" sector image.";

    private readonly RamStorageBackend backend;
    private readonly BlockImageMedia blockMedia;
    private readonly string? saveImagePath;
    private readonly string? sourceTwoImgPath;
    private readonly TwoImgSnapshot? twoImg;
    private readonly string? sourceDiskCopyPath;
    private readonly string? sourceHeaderlessPath;
    private readonly byte[]? diskCopyHeader;
    private readonly byte[]? diskCopyTags;

    private bool disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="RamVolumeMedia"/> class.
    /// </summary>
    /// <param name="blockCount">The number of 512-byte blocks, from 1 through <see cref="BlockVolumeLimits.MaxBlocks"/>.</param>
    /// <param name="writeProtected">Whether guest writes are rejected.</param>
    /// <param name="saveImagePath">The optional resolved save-image path.</param>
    public RamVolumeMedia(int blockCount, bool writeProtected, string? saveImagePath)
        : this(blockCount, writeProtected, saveImagePath, sourceTwoImgPath: null, twoImg: null)
    {
    }

    private RamVolumeMedia(
        int blockCount,
        bool writeProtected,
        string? saveImagePath,
        string? sourceTwoImgPath,
        TwoImgSnapshot? twoImg,
        string? sourceDiskCopyPath = null,
        byte[]? diskCopyHeader = null,
        byte[]? diskCopyTags = null,
        string? sourceHeaderlessPath = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(blockCount);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(blockCount, BlockVolumeLimits.MaxBlocks);
        backend = new RamStorageBackend((long)blockCount * BlockSizeBytes);
        blockMedia = new BlockImageMedia(backend, blockCount, BlockSizeBytes, writeProtected: writeProtected);
        this.saveImagePath = string.IsNullOrWhiteSpace(saveImagePath) ? null : saveImagePath;
        this.sourceTwoImgPath = sourceTwoImgPath;
        this.twoImg = twoImg;
        this.sourceDiskCopyPath = sourceDiskCopyPath;
        this.diskCopyHeader = diskCopyHeader;
        this.diskCopyTags = diskCopyTags;
        this.sourceHeaderlessPath = sourceHeaderlessPath;
    }

    /// <summary>
    /// Gets the 2IMG creator code, or <see langword="null"/> when the volume was not loaded from a 2IMG.
    /// </summary>
    /// <value>The four-character creator code.</value>
    public string? Creator => twoImg?.Creator;

    /// <summary>
    /// Gets the 2IMG comment text, or <see langword="null"/> when the volume was not loaded from a 2IMG.
    /// </summary>
    /// <value>The raw ASCII comment. Empty when the 2IMG has no comment chunk.</value>
    public string? Comment => twoImg?.Comment;

    /// <summary>
    /// Gets the 2IMG creator-data bytes.
    /// </summary>
    /// <value>The creator-data chunk, or empty when the volume was not loaded from a 2IMG or the chunk is absent.</value>
    public ReadOnlyMemory<byte> CreatorData => twoImg is null ? ReadOnlyMemory<byte>.Empty : twoImg.CreatorData;

    /// <inheritdoc />
    public int BlockSize => blockMedia.BlockSize;

    /// <inheritdoc />
    public int BlockCount => blockMedia.BlockCount;

    /// <inheritdoc />
    public bool IsReadOnly => blockMedia.IsReadOnly;

    /// <summary>
    /// Loads a headerless block image or a format-1 2IMG into a new volume and closes the file.
    /// </summary>
    /// <param name="imagePath">The resolved source path. 2IMG is detected by the <c>2IMG</c> magic, not the extension.</param>
    /// <param name="writeProtected">Whether the profile marks the unit write-protected. OR'd with 2IMG flags bit 31.</param>
    /// <param name="savePath">The optional resolved save-image path.</param>
    /// <returns>A volume whose buffer holds the file's blocks.</returns>
    /// <exception cref="ArgumentException">If <paramref name="imagePath"/> is empty.</exception>
    /// <exception cref="InvalidDataException">The file is not a headerless block image or a format-1 2IMG.</exception>
    /// <exception cref="IOException">The file cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The host denies the read.</exception>
    public static RamVolumeMedia Load(string imagePath, bool writeProtected, string? savePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imagePath);
        if (IsRejectedContainerExtension(imagePath))
        {
            throw InvalidImage(imagePath, ContainerMessage);
        }

        using var stream = new FileStream(imagePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        Span<byte> magic = stackalloc byte[4];
        int magicRead = stream.Read(magic);
        stream.Position = 0;
        bool isTwoImg = magicRead == 4 && magic.SequenceEqual(TwoImgHeader.Magic);
        if (isTwoImg)
        {
            return LoadTwoImg(stream, imagePath, writeProtected, savePath);
        }

        if (IsTwoImgExtension(imagePath))
        {
            throw InvalidImage(imagePath, "is not a 2IMG image (missing 2IMG magic).");
        }

        if (magicRead == 4 && (magic.SequenceEqual("WOZ1"u8) || magic.SequenceEqual("WOZ2"u8)))
        {
            throw InvalidImage(imagePath, ContainerMessage);
        }

        if (stream.Length >= DiskCopy42Image.HeaderLength)
        {
            var header = new byte[DiskCopy42Image.HeaderLength];
            FillExactly(stream, header);
            stream.Position = 0;
            if (DiskCopy42Image.TryMatch(header, stream.Length))
            {
                return LoadDiskCopy(stream, imagePath, writeProtected, savePath, header);
            }
        }

        return LoadHeaderless(stream, imagePath, writeProtected, savePath);
    }

    /// <inheritdoc />
    public void ReadBlock(int blockIndex, Span<byte> destination)
    {
        ThrowIfDisposed();
        blockMedia.ReadBlock(blockIndex, destination);
    }

    /// <inheritdoc />
    public void WriteBlock(int blockIndex, ReadOnlySpan<byte> source)
    {
        ThrowIfDisposed();
        blockMedia.WriteBlock(blockIndex, source);
    }

    /// <inheritdoc />
    public void Flush()
    {
        ThrowIfDisposed();
        blockMedia.Flush();
        if (saveImagePath is not string destinationPath)
        {
            return;
        }

        PersistSaveImage(destinationPath);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        backend.Dispose();
        GC.SuppressFinalize(this);
    }

    private static RamVolumeMedia LoadDiskCopy(Stream stream, string imagePath, bool writeProtected, string? savePath, byte[] header)
    {
        uint dataSize = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(0x40, 4));
        uint tagSize = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(0x44, 4));
        long payloadBudget = stream.Length - DiskCopy42Image.HeaderLength;
        if (payloadBudget < dataSize)
        {
            throw InvalidImage(imagePath, "has a DiskCopy 4.2 data size past the end of the file.");
        }

        long remaining = payloadBudget - dataSize;
        int tagLength;
        try
        {
            tagLength = DiskCopy42Image.CheckedTagLength(tagSize, remaining);
        }
        catch (InvalidDataException ex)
        {
            throw InvalidImage(imagePath, ex.Message);
        }

        if (dataSize % BlockSizeBytes != 0)
        {
            throw InvalidImage(imagePath, "has a DiskCopy 4.2 data size that is not a multiple of 512.");
        }

        long blocks = (long)dataSize / BlockSizeBytes;
        if (blocks is < 1 or > BlockVolumeLimits.MaxBlocks)
        {
            throw InvalidImage(imagePath, $"block count {blocks} is out of range (1..{BlockVolumeLimits.MaxBlocks}).");
        }

        int blockCount = checked((int)blocks);
        var tags = new byte[tagLength];
        stream.Position = DiskCopy42Image.HeaderLength;
        var media = new RamVolumeMedia(
            blockCount,
            writeProtected,
            savePath,
            sourceTwoImgPath: null,
            twoImg: null,
            sourceDiskCopyPath: Path.GetFullPath(imagePath),
            diskCopyHeader: header,
            diskCopyTags: tags);
        try
        {
            media.LoadBlocks(stream);
            if (tags.Length > 0)
            {
                FillExactly(stream, tags);
            }

            uint sum = 0;
            var buffer = new byte[BlockSizeBytes];
            for (int block = 0; block < media.BlockCount; block++)
            {
                media.ReadBlock(block, buffer);
                sum = DiskCopy42Image.ContinueChecksum(sum, buffer);
            }

            uint storedData = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(0x48, 4));
            uint storedTags = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(0x4C, 4));
            if (sum != storedData)
            {
                throw new InvalidDataException($"'{imagePath}' DiskCopy 4.2 data checksum does not match.");
            }

            if (DiskCopy42Image.TagChecksum(tags) != storedTags)
            {
                throw new InvalidDataException($"'{imagePath}' DiskCopy 4.2 tag checksum does not match.");
            }

            return media;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or EndOfStreamException)
        {
            media.Dispose();
            throw;
        }
    }

    private static RamVolumeMedia LoadHeaderless(Stream stream, string imagePath, bool writeProtected, string? savePath)
    {
        long length = stream.Length;
        if (length <= 0 || length % BlockSizeBytes != 0)
        {
            throw InvalidImage(imagePath, $"must be a positive multiple of {BlockSizeBytes} bytes.");
        }

        long blockCount = length / BlockSizeBytes;
        if (blockCount is < 1 or > BlockVolumeLimits.MaxBlocks)
        {
            throw InvalidImage(imagePath, $"block count {blockCount} is out of range (1..{BlockVolumeLimits.MaxBlocks}).");
        }

        var media = new RamVolumeMedia(
            (int)blockCount,
            writeProtected,
            savePath,
            sourceTwoImgPath: null,
            twoImg: null,
            sourceHeaderlessPath: Path.GetFullPath(imagePath));
        try
        {
            media.LoadBlocks(stream);
            return media;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            media.Dispose();
            throw;
        }
    }

    private static RamVolumeMedia LoadTwoImg(Stream stream, string imagePath, bool writeProtected, string? savePath)
    {
        if (stream.Length < MinTwoImgHeaderLength)
        {
            throw InvalidImage(imagePath, "has an invalid 2IMG header length; the file is shorter than 64 bytes.");
        }

        var headerBytes = new byte[MinTwoImgHeaderLength];
        FillExactly(stream, headerBytes);
        TwoImgHeader header = TwoImgHeader.Parse(headerBytes);
        ValidateTwoImg(imagePath, header, stream.Length);

        var prefix = new byte[header.DataOffset];
        headerBytes.CopyTo(prefix);
        if (prefix.Length > headerBytes.Length)
        {
            FillExactly(stream, prefix.AsSpan(headerBytes.Length));
        }

        long dataEnd = (long)header.DataOffset + header.DataLength;
        long suffixLength = stream.Length - dataEnd;
        if (suffixLength > int.MaxValue)
        {
            throw InvalidImage(imagePath, "has a 2IMG trailer larger than this host can load.");
        }

        var suffix = new byte[(int)suffixLength];
        stream.Position = dataEnd;
        if (suffix.Length > 0)
        {
            FillExactly(stream, suffix);
        }

        byte[] comment = ReadChunk(suffix, dataEnd, header.CommentOffset, header.CommentLength);
        byte[] creatorData = ReadChunk(suffix, dataEnd, header.CreatorDataOffset, header.CreatorDataLength);
        var snapshot = new TwoImgSnapshot(
            prefix,
            suffix,
            header.Creator,
            Encoding.ASCII.GetString(comment),
            creatorData);
        var media = new RamVolumeMedia(
            (int)header.BlockCount,
            writeProtected || header.IsWriteProtected,
            savePath,
            Path.GetFullPath(imagePath),
            snapshot);
        try
        {
            stream.Position = header.DataOffset;
            media.LoadBlocks(stream);
            return media;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            media.Dispose();
            throw;
        }
    }

    private static void ValidateTwoImg(string imagePath, TwoImgHeader header, long fileLength)
    {
        if (header.HeaderLength < MinTwoImgHeaderLength || header.HeaderLength > fileLength)
        {
            throw InvalidImage(
                imagePath,
                $"has an invalid 2IMG header length {header.HeaderLength}; expected at least {MinTwoImgHeaderLength}.");
        }

        if (header.Version != TwoImgVersion)
        {
            throw InvalidImage(imagePath, $"has unsupported 2IMG version {header.Version}; expected {TwoImgVersion}.");
        }

        if (header.Format != TwoImgProDosFormat)
        {
            throw InvalidImage(imagePath, $"uses unsupported 2IMG format {header.Format}.");
        }

        if (header.DataOffset < 0 || header.DataLength < 0)
        {
            throw InvalidImage(
                imagePath,
                $"has inconsistent 2IMG geometry: data offset {header.DataOffset} and data length {header.DataLength} must be non-negative.");
        }

        if (header.DataOffset < header.HeaderLength)
        {
            throw InvalidImage(
                imagePath,
                $"has inconsistent 2IMG geometry: data offset {header.DataOffset} is smaller than the header length {header.HeaderLength}.");
        }

        if (header.BlockCount is < 1 or > BlockVolumeLimits.MaxBlocks)
        {
            throw InvalidImage(imagePath, $"block count {header.BlockCount} is out of range (1..{BlockVolumeLimits.MaxBlocks}).");
        }

        long expectedLength = header.BlockCount * BlockSizeBytes;
        if (header.DataLength != expectedLength)
        {
            throw InvalidImage(
                imagePath,
                $"has inconsistent 2IMG geometry: data length {header.DataLength} does not equal block count {header.BlockCount} * {BlockSizeBytes}.");
        }

        long dataEnd = (long)header.DataOffset + header.DataLength;
        if (dataEnd > fileLength)
        {
            throw InvalidImage(
                imagePath,
                $"has inconsistent 2IMG geometry: data offset {header.DataOffset} plus data length {header.DataLength} passes the end of the file ({fileLength} bytes).");
        }

        ValidateChunk(imagePath, "comment", header.CommentOffset, header.CommentLength, fileLength, dataEnd);
        long afterComment = header.CommentLength == 0
            ? dataEnd
            : (long)header.CommentOffset + header.CommentLength;
        ValidateChunk(imagePath, "creator-data", header.CreatorDataOffset, header.CreatorDataLength, fileLength, afterComment);
    }

    private static void ValidateChunk(
        string imagePath,
        string name,
        int offset,
        int length,
        long fileLength,
        long earliest)
    {
        if (length == 0)
        {
            if (offset != 0)
            {
                throw InvalidImage(imagePath, $"has an invalid 2IMG {name} chunk: a zero length requires a zero offset.");
            }

            return;
        }

        if (offset < 0 || length < 0 || (long)offset + length > fileLength || offset < earliest)
        {
            throw InvalidImage(
                imagePath,
                $"has an invalid 2IMG {name} chunk: it must follow the data in order (header, data, comment, creator data), must not overlap the data, and must lie inside the file.");
        }
    }

    private static byte[] ReadChunk(byte[] suffix, long dataEnd, int offset, int length)
    {
        if (length == 0)
        {
            return [];
        }

        int relative = checked((int)(offset - dataEnd));
        var chunk = new byte[length];
        suffix.AsSpan(relative, length).CopyTo(chunk);
        return chunk;
    }

    private static void FillExactly(Stream source, Span<byte> destination)
    {
        int offset = 0;
        while (offset < destination.Length)
        {
            int read = source.Read(destination[offset..]);
            if (read == 0)
            {
                throw new EndOfStreamException("Source image ended before the expected byte count.");
            }

            offset += read;
        }
    }

    private static bool IsTwoImgExtension(string path)
    {
        string extension = Path.GetExtension(path);
        return extension.Equals(".2mg", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".2img", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsRejectedContainerExtension(string path)
    {
        string extension = Path.GetExtension(path);
        return extension.Equals(".nib", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".woz", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".d13", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".do", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".dsk", StringComparison.OrdinalIgnoreCase);
    }

    private static bool SamePath(string left, string right)
    {
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), comparison);
    }

    private static InvalidDataException InvalidImage(string imagePath, string detail)
        => new($"'{imagePath}' {detail}");

    private static void TryDeleteTempFile(string tempPath)
    {
        if (!File.Exists(tempPath))
        {
            return;
        }

        try
        {
            File.Delete(tempPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The original flush exception is the one callers see. This type has no logger,
            // and removing the sibling temp file is best-effort so a failed delete cannot hide that failure.
            _ = ex;
        }
    }

    private void LoadBlocks(Stream source)
    {
        var buffer = new byte[BlockSizeBytes];
        for (int block = 0; block < BlockCount; block++)
        {
            FillExactly(source, buffer);
            backend.Write((long)block * BlockSizeBytes, buffer);
        }
    }

    private void WriteDiskCopy(Stream stream, bool preserve)
    {
        Span<byte> header = stackalloc byte[DiskCopy42Image.HeaderLength];
        if (preserve && diskCopyHeader is not null)
        {
            diskCopyHeader.CopyTo(header);
        }
        else
        {
            DiskCopy42Image.WriteHeader(
                header,
                "RAM",
                (uint)(BlockCount * BlockSizeBytes),
                tagSize: 0,
                DiskCopy42Image.EncodingForBlocks(BlockCount),
                DiskCopy42Image.FormatByteForBlocks(BlockCount),
                dataChecksum: 0,
                tagChecksum: 0);
        }

        stream.Write(header);
        uint dataChecksum = 0;
        var buffer = new byte[BlockSizeBytes];
        for (int block = 0; block < BlockCount; block++)
        {
            ReadBlock(block, buffer);
            stream.Write(buffer);
            dataChecksum = DiskCopy42Image.ContinueChecksum(dataChecksum, buffer);
        }

        uint tagChecksum = 0;
        if (preserve && diskCopyTags is { Length: > 0 })
        {
            stream.Write(diskCopyTags);
            tagChecksum = DiskCopy42Image.TagChecksum(diskCopyTags);
        }

        stream.Position = 0x48;
        Span<byte> checksums = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(checksums, dataChecksum);
        BinaryPrimitives.WriteUInt32BigEndian(checksums[4..], tagChecksum);
        stream.Write(checksums);
    }

    private void PersistSaveImage(string destinationPath)
    {
        string? destinationDirectory = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(destinationDirectory))
        {
            Directory.CreateDirectory(destinationDirectory);
        }

        string stagingDirectory = string.IsNullOrEmpty(destinationDirectory) ? "." : destinationDirectory;
        string fileName = Path.GetFileName(destinationPath);
        string tempPath = Path.Join(stagingDirectory, $".{fileName}.{Guid.NewGuid():N}.tmp");
        bool writeTwoImg = ShouldWriteTwoImg(destinationPath);
        bool writeDiskCopy = !writeTwoImg && ShouldWriteDiskCopy(destinationPath);

        try
        {
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (writeTwoImg && twoImg is TwoImgSnapshot snapshot)
                {
                    WritePreservedTwoImg(stream, snapshot);
                }
                else if (writeTwoImg)
                {
                    WriteNewTwoImg(stream);
                }
                else if (writeDiskCopy)
                {
                    WriteDiskCopy(stream, PreserveDiskCopyHeader(destinationPath));
                }
                else
                {
                    WriteBlocks(stream);
                }
            }

            File.Move(tempPath, destinationPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDeleteTempFile(tempPath);
            throw;
        }
    }

    private bool ShouldWriteTwoImg(string destinationPath)
        => !IsSameOpenedHeaderless(destinationPath)
            && !IsSameOpenedDiskCopy(destinationPath)
            && (IsTwoImgExtension(destinationPath)
                || (twoImg is not null && sourceTwoImgPath is not null && SamePath(destinationPath, sourceTwoImgPath)));

    private bool ShouldWriteDiskCopy(string destinationPath)
    {
        if (IsSameOpenedHeaderless(destinationPath) || IsSameOpenedTwoImg(destinationPath))
        {
            return false;
        }

        if (IsSameOpenedDiskCopy(destinationPath))
        {
            return true;
        }

        return DiskCopy42Image.HasContainerExtension(destinationPath);
    }

    private bool PreserveDiskCopyHeader(string destinationPath)
        => diskCopyHeader is not null
            && sourceDiskCopyPath is not null
            && SamePath(destinationPath, sourceDiskCopyPath);

    private bool IsSameOpenedDiskCopy(string destinationPath)
        => sourceDiskCopyPath is not null && SamePath(destinationPath, sourceDiskCopyPath);

    private bool IsSameOpenedHeaderless(string destinationPath)
        => sourceHeaderlessPath is not null && SamePath(destinationPath, sourceHeaderlessPath);

    private bool IsSameOpenedTwoImg(string destinationPath)
        => sourceTwoImgPath is not null && twoImg is not null && SamePath(destinationPath, sourceTwoImgPath);

    private void WritePreservedTwoImg(Stream stream, TwoImgSnapshot snapshot)
    {
        stream.Write(snapshot.Prefix);
        WriteBlocks(stream);
        stream.Write(snapshot.Suffix);
    }

    private void WriteNewTwoImg(Stream stream)
    {
        Span<byte> header = stackalloc byte[MinTwoImgHeaderLength];
        TwoImgHeader.Magic.CopyTo(header);
        Encoding.ASCII.GetBytes(NewTwoImgCreator).CopyTo(header[4..]);
        BinaryPrimitives.WriteUInt16LittleEndian(header.Slice(8, 2), MinTwoImgHeaderLength);
        BinaryPrimitives.WriteUInt16LittleEndian(header.Slice(0x0A, 2), TwoImgVersion);
        BinaryPrimitives.WriteInt32LittleEndian(header.Slice(0x0C, 4), TwoImgProDosFormat);
        uint flags = IsReadOnly ? TwoImgLockedFlag : 0;
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(0x10, 4), flags);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(0x14, 4), (uint)BlockCount);
        BinaryPrimitives.WriteInt32LittleEndian(header.Slice(0x18, 4), MinTwoImgHeaderLength);
        BinaryPrimitives.WriteInt32LittleEndian(header.Slice(0x1C, 4), BlockCount * BlockSizeBytes);
        stream.Write(header);
        WriteBlocks(stream);
    }

    private void WriteBlocks(Stream stream)
    {
        var buffer = new byte[BlockSizeBytes];
        for (int block = 0; block < BlockCount; block++)
        {
            ReadBlock(block, buffer);
            stream.Write(buffer, 0, buffer.Length);
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
    }

    private sealed class TwoImgSnapshot
    {
        public TwoImgSnapshot(byte[] prefix, byte[] suffix, string creator, string comment, byte[] creatorData)
        {
            Prefix = prefix;
            Suffix = suffix;
            Creator = creator;
            Comment = comment;
            CreatorData = creatorData;
        }

        public byte[] Prefix { get; }

        public byte[] Suffix { get; }

        public string Creator { get; }

        public string Comment { get; }

        public byte[] CreatorData { get; }
    }
}