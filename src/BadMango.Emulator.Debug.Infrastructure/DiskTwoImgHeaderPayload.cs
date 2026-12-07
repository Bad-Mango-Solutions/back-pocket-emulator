// <copyright file="DiskTwoImgHeaderPayload.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Abstractions;

/// <summary>
/// The 2IMG header fields <c>disk fsinfo</c> reports. This is the parsed <c>TwoImgHeader</c>, not a second layout.
/// </summary>
/// <param name="Creator">The four-character creator code.</param>
/// <param name="Version">The format version from offset <c>$0A</c>.</param>
/// <param name="Format">The format code: 0 DOS order, 1 ProDOS order, 2 nibble.</param>
/// <param name="FormatName">The name of <paramref name="Format"/>.</param>
/// <param name="Flags">The image flag word.</param>
/// <param name="Locked">Whether flag bit 31, the write-protect bit, is set.</param>
/// <param name="DosVolume">The DOS volume number from flag bits 0–7 when bit 8 is set; otherwise <see langword="null"/>.</param>
/// <param name="BlockCount">The stored block count. It is meaningful for format 1.</param>
/// <param name="DataOffset">The byte offset of the payload.</param>
/// <param name="DataLength">The payload length, in bytes.</param>
/// <param name="CommentPresent">Whether <paramref name="CommentLength"/> is greater than zero.</param>
/// <param name="CommentOffset">The comment offset. Zero when the comment is absent.</param>
/// <param name="CommentLength">The comment length, in bytes.</param>
/// <param name="CreatorDataPresent">Whether <paramref name="CreatorDataLength"/> is greater than zero.</param>
/// <param name="CreatorDataOffset">The creator-data offset. Zero when that chunk is absent.</param>
/// <param name="CreatorDataLength">The creator-data length, in bytes.</param>
public sealed record DiskTwoImgHeaderPayload(
    string Creator,
    int Version,
    int Format,
    string FormatName,
    uint Flags,
    bool Locked,
    int? DosVolume,
    long BlockCount,
    int DataOffset,
    int DataLength,
    bool CommentPresent,
    int CommentOffset,
    int CommentLength,
    bool CreatorDataPresent,
    int CreatorDataOffset,
    int CreatorDataLength);