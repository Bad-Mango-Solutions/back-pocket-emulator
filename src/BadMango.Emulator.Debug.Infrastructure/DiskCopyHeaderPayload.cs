// <copyright file="DiskCopyHeaderPayload.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Abstractions;

/// <summary>
/// DiskCopy 4.2 header fields <c>disk fsinfo</c> reports from the open <c>DiskCopy42Image</c>.
/// </summary>
/// <param name="Name">The Pascal name stored in the header.</param>
/// <param name="DataSize">The data payload length, in bytes.</param>
/// <param name="TagSize">The tag payload length, in bytes.</param>
/// <param name="DataChecksum">The stored data checksum.</param>
/// <param name="TagChecksum">The stored tag checksum.</param>
/// <param name="Encoding">The encoding byte.</param>
/// <param name="EncodingDescription">The name of <paramref name="Encoding"/>.</param>
/// <param name="FormatByte">The format byte.</param>
/// <param name="Magic">The magic word. DiskCopy 4.2 stores <c>$0100</c>.</param>
public sealed record DiskCopyHeaderPayload(
    string Name,
    long DataSize,
    int TagSize,
    uint DataChecksum,
    uint TagChecksum,
    int Encoding,
    string EncodingDescription,
    int FormatByte,
    int Magic);