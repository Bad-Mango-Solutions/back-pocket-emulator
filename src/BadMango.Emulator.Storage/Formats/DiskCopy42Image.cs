// <copyright file="DiskCopy42Image.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Storage.Formats;

using System.Buffers.Binary;
using System.Text;

using BadMango.Emulator.Storage.Media;

/// <summary>
/// A DiskCopy 4.2 image: an 84-byte big-endian header, 512-byte blocks, and optional 12-byte tags.
/// </summary>
/// <remarks>
/// Detection is structural (magic <c>$0100</c> at offset <c>$52</c>, name length, sizes, and file length).
/// The data checksum covers the sector payload. The tag checksum skips the first 12 tag bytes.
/// See the DiscFerret DiskCopy 4.2 notes and PRONOM fmt/625.
/// </remarks>
public sealed class DiskCopy42Image : IBlockMedia
{
    /// <summary>The DiskCopy 4.2 header length, in bytes.</summary>
    public const int HeaderLength = 84;

    private const int NameLengthOffset = 0;
    private const int NameOffset = 1;
    private const int NameCapacity = 63;
    private const int DataSizeOffset = 0x40;
    private const int TagSizeOffset = 0x44;
    private const int DataChecksumOffset = 0x48;
    private const int TagChecksumOffset = 0x4C;
    private const int EncodingOffset = 0x50;
    private const int FormatOffset = 0x51;
    private const int MagicOffset = 0x52;
    private const ushort HeaderMagic = 0x0100;
    private const int TagBytesPerBlock = 12;

    private static readonly string[] ContainerExtensionValues = [".dc42", ".image", ".img"];

    private readonly IStorageBackend backing;
    private readonly BlockImageMedia blocks;
    private readonly byte[] header;
    private readonly long dataSize;
    private readonly long tagSize;
    private readonly bool writeProtected;

    private DiskCopy42Image(IStorageBackend backing, byte[] header, bool writeProtected)
    {
        this.backing = backing;
        this.header = header;
        this.writeProtected = writeProtected;
        dataSize = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(DataSizeOffset, 4));
        tagSize = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(TagSizeOffset, 4));
        int blockCount = (int)(dataSize / BlockDriveMediaSizes.BlockSize);
        blocks = new BlockImageMedia(backing, blockCount, BlockDriveMediaSizes.BlockSize, HeaderLength, writeProtected);
        int nameLength = header[NameLengthOffset];
        Name = Encoding.ASCII.GetString(header, NameOffset, nameLength);
        EncodingByte = header[EncodingOffset];
        FormatByte = header[FormatOffset];
    }

    /// <summary>Gets the Pascal volume name stored in the header.</summary>
    /// <value>The name, without the length byte.</value>
    public string Name { get; }

    /// <summary>Gets the encoding byte (0 = 400K GCR, 1 = 800K GCR, 2 = 720K MFM, 3 = 1440K MFM).</summary>
    /// <value>The encoding byte at offset <c>$50</c>.</value>
    public byte EncodingByte { get; }

    /// <summary>Gets the format byte at offset <c>$51</c>.</summary>
    /// <value>The format byte. Known sizes are accepted regardless of documented variants.</value>
    public byte FormatByte { get; }

    /// <summary>Gets a short description of <see cref="EncodingByte"/>.</summary>
    /// <value>The encoding name, or <c>unknown</c>.</value>
    public string EncodingDescription => EncodingByte switch
    {
        0 => "400K GCR",
        1 => "800K GCR",
        2 => "720K MFM",
        3 => "1440K MFM",
        _ => "unknown",
    };

    /// <summary>Gets the tag payload length, in bytes.</summary>
    /// <value>Zero when the image has no tags, otherwise 12 bytes per block.</value>
    public int TagSize => (int)tagSize;

    /// <summary>Gets the data payload length stored in the header.</summary>
    /// <value>The big-endian byte count at offset <c>$40</c>.</value>
    public long DataSize => dataSize;

    /// <summary>Gets the data checksum stored in the header.</summary>
    /// <value>The 32-bit big-endian value at offset <c>$48</c>.</value>
    public uint DataChecksum => BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(DataChecksumOffset, 4));

    /// <summary>Gets the tag checksum stored in the header.</summary>
    /// <value>The 32-bit big-endian value at offset <c>$4C</c>. Named apart from <see cref="TagChecksum(ReadOnlySpan{byte})"/>, which computes a checksum.</value>
    public uint StoredTagChecksum => BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(TagChecksumOffset, 4));

    /// <summary>Gets the magic word stored in the header.</summary>
    /// <value>The big-endian word at offset <c>$52</c>. DiskCopy 4.2 stores <c>$0100</c>.</value>
    public ushort Magic => BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(MagicOffset, 2));

    /// <inheritdoc />
    public int BlockSize => blocks.BlockSize;

    /// <inheritdoc />
    public int BlockCount => blocks.BlockCount;

    /// <inheritdoc />
    public bool IsReadOnly => blocks.IsReadOnly;

    /// <summary>
    /// Returns the DiskCopy container extensions joined for error text: <c>.dc42 / .image / .img</c>.
    /// </summary>
    /// <returns>The extension list. <c>.img</c> is included because new files use the Mac DiskCopy convention.</returns>
    public static string ContainerExtensionList()
        => string.Join(" / ", ContainerExtensionValues);

    /// <summary>
    /// Returns whether <paramref name="extension"/> is a DiskCopy container extension.
    /// </summary>
    /// <param name="extension">An extension such as <c>.img</c>, with or without the leading dot.</param>
    /// <returns><see langword="true"/> for <c>.dc42</c>, <c>.image</c>, and <c>.img</c>.</returns>
    public static bool IsContainerExtension(string? extension)
    {
        if (string.IsNullOrEmpty(extension))
        {
            return false;
        }

        string normalized = extension[0] == '.' ? extension : "." + extension;
        for (int index = 0; index < ContainerExtensionValues.Length; index++)
        {
            if (normalized.Equals(ContainerExtensionValues[index], StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Returns whether <paramref name="path"/> uses a DiskCopy container extension.
    /// </summary>
    /// <param name="path">A file path. <see langword="null"/> and extensionless paths return <see langword="false"/>.</param>
    /// <returns><see langword="true"/> when <see cref="IsContainerExtension"/> matches <see cref="Path.GetExtension(string)"/>.</returns>
    public static bool HasContainerExtension(string? path)
        => IsContainerExtension(Path.GetExtension(path ?? string.Empty));

    /// <summary>
    /// Converts a DiskCopy tag size into an array length after checking it against the bytes still in the file.
    /// </summary>
    /// <param name="tagSize">The header's tag size, in bytes.</param>
    /// <param name="remainingBytes">The bytes left after the 84-byte header and the sector payload.</param>
    /// <returns>The tag size as an <see cref="int"/>.</returns>
    /// <exception cref="InvalidDataException">
    /// <paramref name="tagSize"/> does not equal <paramref name="remainingBytes"/>, or it does not fit in an array.
    /// </exception>
    public static int CheckedTagLength(uint tagSize, long remainingBytes)
    {
        if (remainingBytes < 0 || remainingBytes > int.MaxValue || tagSize != (ulong)remainingBytes)
        {
            throw new InvalidDataException(
                $"DiskCopy 4.2 tag size {tagSize} does not match the {remainingBytes} bytes remaining after the header and sector data.");
        }

        return checked((int)tagSize);
    }

    /// <summary>
    /// Returns whether <paramref name="header"/> and <paramref name="fileLength"/> describe a DiskCopy 4.2 image.
    /// </summary>
    /// <param name="header">The first 84 bytes of the file.</param>
    /// <param name="fileLength">The file length, in bytes.</param>
    /// <returns><see langword="true"/> when the structure matches, before checksum verification.</returns>
    public static bool TryMatch(ReadOnlySpan<byte> header, long fileLength)
    {
        if (header.Length < HeaderLength || fileLength < HeaderLength)
        {
            return false;
        }

        int nameLength = header[NameLengthOffset];
        if (nameLength > NameCapacity)
        {
            return false;
        }

        uint dataBytes = BinaryPrimitives.ReadUInt32BigEndian(header.Slice(DataSizeOffset, 4));
        uint tagBytes = BinaryPrimitives.ReadUInt32BigEndian(header.Slice(TagSizeOffset, 4));
        ushort magic = BinaryPrimitives.ReadUInt16BigEndian(header.Slice(MagicOffset, 2));
        if (magic != HeaderMagic || dataBytes == 0 || dataBytes % BlockDriveMediaSizes.BlockSize != 0)
        {
            return false;
        }

        uint blocks = dataBytes / BlockDriveMediaSizes.BlockSize;
        if (blocks > BlockVolumeLimits.MaxBlocks)
        {
            return false;
        }

        if (tagBytes != 0 && tagBytes != blocks * TagBytesPerBlock)
        {
            return false;
        }

        return HeaderLength + (long)dataBytes + tagBytes == fileLength;
    }

    /// <summary>
    /// Opens a DiskCopy 4.2 image and verifies both checksums.
    /// </summary>
    /// <param name="backing">The file backing, positioned at the start of the image.</param>
    /// <param name="path">The path named in checksum errors.</param>
    /// <param name="writeProtected">Whether guest writes are rejected.</param>
    /// <returns>The block view.</returns>
    /// <exception cref="InvalidDataException">The structure or a checksum does not match.</exception>
    public static DiskCopy42Image Open(IStorageBackend backing, string path, bool writeProtected)
    {
        ArgumentNullException.ThrowIfNull(backing);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var header = new byte[HeaderLength];
        if (backing.Length < HeaderLength)
        {
            throw new InvalidDataException($"'{path}' is too short to be a DiskCopy 4.2 image.");
        }

        backing.Read(0, header);
        if (!TryMatch(header, backing.Length))
        {
            throw new InvalidDataException($"'{path}' is not a DiskCopy 4.2 image.");
        }

        var image = new DiskCopy42Image(backing, header, writeProtected);
        image.VerifyChecksums(path);
        return image;
    }

    /// <summary>
    /// Authors a new tagless DiskCopy 4.2 image around a headerless block payload.
    /// </summary>
    /// <param name="data">The 512-byte blocks, in order.</param>
    /// <param name="name">The Pascal name. Longer names are truncated to 63 bytes.</param>
    /// <returns>The complete file, including a valid header and checksums.</returns>
    public static byte[] Compose(ReadOnlySpan<byte> data, string name)
    {
        if (data.Length == 0 || data.Length % BlockDriveMediaSizes.BlockSize != 0)
        {
            throw new ArgumentException("DiskCopy 4.2 data must be a positive multiple of 512 bytes.", nameof(data));
        }

        int blocks = data.Length / BlockDriveMediaSizes.BlockSize;
        var file = new byte[HeaderLength + data.Length];
        WriteHeader(file, name, (uint)data.Length, tagSize: 0, EncodingForBlocks(blocks), FormatByteForBlocks(blocks), Checksum(data), tagChecksum: 0);
        data.CopyTo(file.AsSpan(HeaderLength));
        return file;
    }

    /// <summary>Computes the DiskCopy 4.2 rotate-right checksum of <paramref name="data"/>.</summary>
    /// <param name="data">An even number of bytes.</param>
    /// <returns>The 32-bit checksum.</returns>
    public static uint Checksum(ReadOnlySpan<byte> data) => ContinueChecksum(0, data);

    /// <summary>
    /// Folds <paramref name="data"/> into a running DiskCopy 4.2 checksum.
    /// </summary>
    /// <param name="sum">The checksum so far.</param>
    /// <param name="data">An even number of bytes.</param>
    /// <returns>The updated checksum.</returns>
    public static uint ContinueChecksum(uint sum, ReadOnlySpan<byte> data)
    {
        if ((data.Length & 1) != 0)
        {
            throw new ArgumentException("DiskCopy 4.2 checksum input must contain an even number of bytes.", nameof(data));
        }

        for (int index = 0; index < data.Length; index += 2)
        {
            uint word = (uint)((data[index] << 8) | data[index + 1]);
            sum += word;
            sum = (sum >> 1) | (sum << 31);
        }

        return sum;
    }

    /// <summary>
    /// Computes the tag checksum, skipping the first 12 bytes.
    /// </summary>
    /// <param name="tags">The tag payload. Empty or 12 bytes checksums as zero.</param>
    /// <returns>The tag checksum.</returns>
    public static uint TagChecksum(ReadOnlySpan<byte> tags)
        => tags.Length <= TagBytesPerBlock ? 0 : Checksum(tags[TagBytesPerBlock..]);

    /// <summary>Chooses the encoding byte for a standard 3.5" block count.</summary>
    /// <param name="blockCount">The 512-byte block count.</param>
    /// <returns>0, 1, 2, or 3 for the four DiskCopy sizes, otherwise 1.</returns>
    public static byte EncodingForBlocks(int blockCount) => blockCount switch
    {
        800 => 0,
        1600 => 1,
        1440 => 2,
        2880 => 3,
        _ => 1,
    };

    /// <summary>Chooses a format byte for a newly authored image.</summary>
    /// <param name="blockCount">The 512-byte block count.</param>
    /// <returns><c>$24</c> for 800K ProDOS, <c>$02</c> for 400K and 720K, and encoding 3 for 1.44MB.</returns>
    public static byte FormatByteForBlocks(int blockCount) => blockCount switch
    {
        800 => 0x02,
        1440 => 0x02,
        1600 => 0x24,
        2880 => 0x03,
        _ => 0x24,
    };

    /// <summary>
    /// Verifies the header checksums against <paramref name="data"/> and <paramref name="tags"/>.
    /// </summary>
    /// <param name="path">The path named when a checksum does not match.</param>
    /// <param name="header">The 84-byte header.</param>
    /// <param name="data">The sector payload.</param>
    /// <param name="tags">The tag payload.</param>
    /// <exception cref="InvalidDataException">A checksum does not match.</exception>
    public static void VerifyChecksums(string path, ReadOnlySpan<byte> header, ReadOnlySpan<byte> data, ReadOnlySpan<byte> tags)
    {
        uint storedData = BinaryPrimitives.ReadUInt32BigEndian(header.Slice(DataChecksumOffset, 4));
        uint storedTags = BinaryPrimitives.ReadUInt32BigEndian(header.Slice(TagChecksumOffset, 4));
        if (Checksum(data) != storedData)
        {
            throw new InvalidDataException($"'{path}' DiskCopy 4.2 data checksum does not match.");
        }

        if (TagChecksum(tags) != storedTags)
        {
            throw new InvalidDataException($"'{path}' DiskCopy 4.2 tag checksum does not match.");
        }
    }

    /// <summary>Writes a DiskCopy 4.2 header into <paramref name="destination"/>.</summary>
    /// <param name="destination">At least 84 bytes.</param>
    /// <param name="name">The Pascal name.</param>
    /// <param name="dataSize">The data length, in bytes.</param>
    /// <param name="tagSize">The tag length, in bytes.</param>
    /// <param name="encoding">The encoding byte.</param>
    /// <param name="formatByte">The format byte.</param>
    /// <param name="dataChecksum">The data checksum.</param>
    /// <param name="tagChecksum">The tag checksum.</param>
    public static void WriteHeader(
        Span<byte> destination,
        string name,
        uint dataSize,
        uint tagSize,
        byte encoding,
        byte formatByte,
        uint dataChecksum,
        uint tagChecksum)
    {
        destination[..HeaderLength].Clear();
        WritePascalName(destination, name);
        BinaryPrimitives.WriteUInt32BigEndian(destination.Slice(DataSizeOffset, 4), dataSize);
        BinaryPrimitives.WriteUInt32BigEndian(destination.Slice(TagSizeOffset, 4), tagSize);
        BinaryPrimitives.WriteUInt32BigEndian(destination.Slice(DataChecksumOffset, 4), dataChecksum);
        BinaryPrimitives.WriteUInt32BigEndian(destination.Slice(TagChecksumOffset, 4), tagChecksum);
        destination[EncodingOffset] = encoding;
        destination[FormatOffset] = formatByte;
        BinaryPrimitives.WriteUInt16BigEndian(destination.Slice(MagicOffset, 2), HeaderMagic);

        static void WritePascalName(Span<byte> header, string volumeName)
        {
            string text = string.IsNullOrEmpty(volumeName) ? string.Empty : volumeName;
            int length = Math.Min(Encoding.ASCII.GetByteCount(text), NameCapacity);
            header[NameLengthOffset] = (byte)length;
            Encoding.ASCII.GetBytes(text.AsSpan(0, Math.Min(text.Length, length)), header.Slice(NameOffset, length));
        }
    }

    /// <inheritdoc />
    public void ReadBlock(int blockIndex, Span<byte> destination) => blocks.ReadBlock(blockIndex, destination);

    /// <inheritdoc />
    public void WriteBlock(int blockIndex, ReadOnlySpan<byte> source) => blocks.WriteBlock(blockIndex, source);

    /// <inheritdoc />
    public void Flush()
    {
        blocks.Flush();
        if (IsReadOnly)
        {
            return;
        }

        uint dataChecksum = ChecksumRange(HeaderLength, dataSize);
        uint tagChecksum = tagSize <= TagBytesPerBlock
            ? 0
            : ChecksumRange(HeaderLength + dataSize + TagBytesPerBlock, tagSize - TagBytesPerBlock);
        Span<byte> checksum = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(checksum, dataChecksum);
        backing.Write(DataChecksumOffset, checksum);
        BinaryPrimitives.WriteUInt32BigEndian(checksum, tagChecksum);
        backing.Write(TagChecksumOffset, checksum);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(DataChecksumOffset, 4), dataChecksum);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(TagChecksumOffset, 4), tagChecksum);
        backing.Flush();
    }

    private void VerifyChecksums(string path)
    {
        uint storedData = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(DataChecksumOffset, 4));
        uint storedTags = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(TagChecksumOffset, 4));
        if (ChecksumRange(HeaderLength, dataSize) != storedData)
        {
            throw new InvalidDataException($"'{path}' DiskCopy 4.2 data checksum does not match.");
        }

        uint actualTags = tagSize <= TagBytesPerBlock
            ? 0
            : ChecksumRange(HeaderLength + dataSize + TagBytesPerBlock, tagSize - TagBytesPerBlock);
        if (actualTags != storedTags)
        {
            throw new InvalidDataException($"'{path}' DiskCopy 4.2 tag checksum does not match.");
        }
    }

    private uint ChecksumRange(long offset, long length)
    {
        uint sum = 0;
        var buffer = new byte[4096];
        long remaining = length;
        while (remaining > 0)
        {
            int count = (int)Math.Min(buffer.Length, remaining);
            backing.Read(offset, buffer.AsSpan(0, count));
            sum = ContinueChecksum(sum, buffer.AsSpan(0, count));
            offset += count;
            remaining -= count;
        }

        return sum;
    }
}