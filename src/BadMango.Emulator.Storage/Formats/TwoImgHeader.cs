// <copyright file="TwoImgHeader.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Storage.Formats;

using System.Buffers.Binary;
using System.Text;

/// <summary>
/// Parsed 2MG / 2IMG container header (PRD §6.1, format support FR-S5).
/// </summary>
/// <param name="Creator">Four-character creator code (e.g. <c>"!nfc"</c>, <c>"BMSL"</c>).</param>
/// <param name="HeaderLength">Header length in bytes. Format-1 RAM loads require at least 64.</param>
/// <param name="Format">Payload encoding: 0 = DOS 3.3 sector order, 1 = ProDOS sector order, 2 = nibble.</param>
/// <param name="Flags">Image flag bits; bit 31 (mask <c>0x80000000</c>) signals write-protect; bits 0–7 hold the DOS volume number when bit 8 is set.</param>
/// <param name="DataOffset">Byte offset within the file at which the payload begins.</param>
/// <param name="DataLength">Length of the payload in bytes.</param>
/// <param name="Version">Format version from offset <c>$0A</c>. Version 1 is the only version RAM volumes accept.</param>
/// <param name="BlockCount">Number of 512-byte blocks from offset <c>$14</c>. Meaningful for format 1.</param>
/// <param name="CommentOffset">Byte offset of the comment chunk, or 0 when <paramref name="CommentLength"/> is 0.</param>
/// <param name="CommentLength">Length of the comment chunk in bytes, or 0 when there is no comment.</param>
/// <param name="CreatorDataOffset">Byte offset of the creator-data chunk, or 0 when <paramref name="CreatorDataLength"/> is 0.</param>
/// <param name="CreatorDataLength">Length of the creator-data chunk in bytes, or 0 when there is none.</param>
public readonly record struct TwoImgHeader(
    string Creator,
    int HeaderLength,
    int Format,
    uint Flags,
    int DataOffset,
    int DataLength,
    int Version,
    long BlockCount,
    int CommentOffset,
    int CommentLength,
    int CreatorDataOffset,
    int CreatorDataLength)
{
    /// <summary>Length, in bytes, of a 2IMG header this emulator authors.</summary>
    public const int AuthoredHeaderLength = 64;

    /// <summary>File format version written at offset <c>$0A</c>. Always 1.</summary>
    public const int FileFormatVersion = 1;

    /// <summary>Payload format code for DOS 3.3 sector order. Block count is not meaningful.</summary>
    public const int DosOrderFormat = 0;

    /// <summary>Payload format code for ProDOS sector order. Block count is meaningful for this format.</summary>
    public const int ProDosOrderFormat = 1;

    /// <summary>Four-character creator code written into 2IMG files this emulator authors.</summary>
    public const string AuthoredCreator = "BMSL";

    /// <summary>
    /// Magic four-byte signature at file offset 0 (<c>"2IMG"</c>).
    /// </summary>
    public static readonly byte[] Magic = "2IMG"u8.ToArray();

    /// <summary>
    /// Gets a value indicating whether the write-protect flag bit (bit 31) is set.
    /// </summary>
    /// <value><see langword="true"/> if bit 31 of <see cref="Flags"/> is set.</value>
    public bool IsWriteProtected => (this.Flags & 0x80000000u) != 0;

    /// <summary>
    /// Gets a value indicating whether a DOS volume number is embedded in the flags.
    /// </summary>
    /// <value><see langword="true"/> if bit 8 of <see cref="Flags"/> is set.</value>
    public bool HasDosVolumeNumber => (this.Flags & 0x00000100u) != 0;

    /// <summary>
    /// Gets the DOS volume number embedded in the flags, or 254 if none is present.
    /// </summary>
    /// <value>The DOS volume number from flag bits 0–7, or 254 by default.</value>
    public int DosVolumeNumber => this.HasDosVolumeNumber ? (int)(this.Flags & 0xFFu) : 254;

    /// <summary>
    /// Parses a 2MG header from the start of the supplied buffer.
    /// </summary>
    /// <param name="buffer">Buffer containing at least the first 64 bytes of the file.</param>
    /// <returns>The parsed header.</returns>
    /// <exception cref="ArgumentException">If the buffer is too short or the magic bytes are wrong.</exception>
    public static TwoImgHeader Parse(ReadOnlySpan<byte> buffer)
    {
        if (buffer.Length < 64)
        {
            throw new ArgumentException("2MG header must be at least 64 bytes.", nameof(buffer));
        }

        if (!buffer[..4].SequenceEqual(Magic))
        {
            throw new ArgumentException("Buffer does not start with the 2MG magic bytes.", nameof(buffer));
        }

        var creator = Encoding.ASCII.GetString(buffer.Slice(4, 4));
        var headerLength = BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(8, 2));
        var version = BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(0x0A, 2));
        var format = BinaryPrimitives.ReadInt32LittleEndian(buffer.Slice(0x0C, 4));
        var flags = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(0x10, 4));
        var blockCount = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(0x14, 4));
        var dataOffset = BinaryPrimitives.ReadInt32LittleEndian(buffer.Slice(0x18, 4));
        var dataLength = BinaryPrimitives.ReadInt32LittleEndian(buffer.Slice(0x1C, 4));
        var commentOffset = BinaryPrimitives.ReadInt32LittleEndian(buffer.Slice(0x20, 4));
        var commentLength = BinaryPrimitives.ReadInt32LittleEndian(buffer.Slice(0x24, 4));
        var creatorDataOffset = BinaryPrimitives.ReadInt32LittleEndian(buffer.Slice(0x28, 4));
        var creatorDataLength = BinaryPrimitives.ReadInt32LittleEndian(buffer.Slice(0x2C, 4));

        return new TwoImgHeader(
            creator,
            headerLength,
            format,
            flags,
            dataOffset,
            dataLength,
            version,
            blockCount,
            commentOffset,
            commentLength,
            creatorDataOffset,
            creatorDataLength);
    }

    /// <summary>
    /// Writes a new 64-byte 2IMG header into <paramref name="destination"/>.
    /// Version is always <see cref="FileFormatVersion"/>. Block count is
    /// <paramref name="dataLength"/> / 512 when <paramref name="format"/> is
    /// <see cref="ProDosOrderFormat"/>, and 0 for every other format.
    /// </summary>
    /// <param name="destination">Buffer whose first <see cref="AuthoredHeaderLength"/> bytes are replaced.</param>
    /// <param name="creator">Four-character creator code.</param>
    /// <param name="format">Payload encoding: 0 = DOS order, 1 = ProDOS order, 2 = nibble.</param>
    /// <param name="flags">Image flag bits.</param>
    /// <param name="dataLength">Payload length in bytes. Data begins at byte <see cref="AuthoredHeaderLength"/>.</param>
    /// <exception cref="ArgumentNullException">If <paramref name="creator"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// If <paramref name="destination"/> is shorter than <see cref="AuthoredHeaderLength"/> bytes,
    /// or <paramref name="creator"/> is not four characters.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// If <paramref name="dataLength"/> is negative, or a ProDOS-order length is not a multiple of 512.
    /// </exception>
    public static void Write(Span<byte> destination, string creator, int format, uint flags, int dataLength)
    {
        const int blockBytes = 512;
        if (destination.Length < AuthoredHeaderLength)
        {
            throw new ArgumentException($"2IMG header destination must be at least {AuthoredHeaderLength} bytes.", nameof(destination));
        }

        ArgumentNullException.ThrowIfNull(creator);
        if (creator.Length != 4)
        {
            throw new ArgumentException("2IMG creator must be four characters.", nameof(creator));
        }

        if (dataLength < 0 || (format == ProDosOrderFormat && (dataLength % blockBytes) != 0))
        {
            throw new ArgumentOutOfRangeException(
                nameof(dataLength),
                dataLength,
                "2IMG data length must be non-negative, and a multiple of 512 when the format is ProDOS order.");
        }

        uint blockCount = format == ProDosOrderFormat ? (uint)(dataLength / blockBytes) : 0u;
        Span<byte> header = destination[..AuthoredHeaderLength];
        header.Clear();
        Magic.CopyTo(header);
        Encoding.ASCII.GetBytes(creator, header.Slice(4, 4));
        BinaryPrimitives.WriteUInt16LittleEndian(header.Slice(8, 2), (ushort)AuthoredHeaderLength);
        BinaryPrimitives.WriteUInt16LittleEndian(header.Slice(0x0A, 2), (ushort)FileFormatVersion);
        BinaryPrimitives.WriteInt32LittleEndian(header.Slice(0x0C, 4), format);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(0x10, 4), flags);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(0x14, 4), blockCount);
        BinaryPrimitives.WriteInt32LittleEndian(header.Slice(0x18, 4), AuthoredHeaderLength);
        BinaryPrimitives.WriteInt32LittleEndian(header.Slice(0x1C, 4), dataLength);
    }
}