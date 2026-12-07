// <copyright file="DiskHeaderView.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Commands.DeviceCommands;

using BadMango.Emulator.Storage.Formats;
using BadMango.Emulator.Storage.Media;

/// <summary>
/// Bytes and geometry the header checker reads. The file bytes are the whole image.
/// </summary>
internal sealed class DiskHeaderView
{
    /// <summary>
    /// Initializes a new instance of the <see cref="DiskHeaderView"/> class.
    /// </summary>
    /// <param name="location">Image path or <c>slot:drive</c>.</param>
    /// <param name="source"><c>image</c> or <c>drive</c>.</param>
    /// <param name="fileBytes">The whole file, or empty when only a block view is available.</param>
    /// <param name="payloadOffset">Byte offset of the volume payload inside <paramref name="fileBytes"/>.</param>
    /// <param name="blockCount">Blocks the media exposes.</param>
    /// <param name="blockSize">Bytes per block. ProDOS and Pascal use 512.</param>
    /// <param name="order">Sector order of a 5.25" image, or <see langword="null"/> for a linear block image.</param>
    /// <param name="trackCount">Tracks, or 0 when the image is not a sector image.</param>
    /// <param name="sectorsPerTrack">Sectors per track, or 0.</param>
    /// <param name="bytesPerSector">Bytes per sector, or 0.</param>
    /// <param name="container">The 2MG header, or <see langword="null"/>.</param>
    /// <param name="unit">Which size unit a raw image is measured in.</param>
    /// <param name="opened"><see langword="true"/> when <see cref="DiskImageFactory"/> accepted the file.</param>
    /// <param name="readBlock">Reads one block, or returns <see langword="false"/> when the block is unavailable.</param>
    internal DiskHeaderView(
        string location,
        string source,
        ReadOnlyMemory<byte> fileBytes,
        int payloadOffset,
        int blockCount,
        int blockSize,
        SectorOrder? order,
        int trackCount,
        int sectorsPerTrack,
        int bytesPerSector,
        TwoImgHeader? container,
        DiskHeaderUnit unit,
        bool opened,
        Func<int, byte[]?> readBlock)
    {
        this.Location = location;
        this.Source = source;
        this.FileBytes = fileBytes;
        this.PayloadOffset = payloadOffset;
        this.BlockCount = blockCount;
        this.BlockSize = blockSize;
        this.Order = order;
        this.TrackCount = trackCount;
        this.SectorsPerTrack = sectorsPerTrack;
        this.BytesPerSector = bytesPerSector;
        this.Container = container;
        this.Unit = unit;
        this.Opened = opened;
        this.ReadBlock = readBlock;
    }

    /// <summary>Gets the image path or <c>slot:drive</c>.</summary>
    internal string Location { get; }

    /// <summary>Gets <c>image</c> or <c>drive</c>.</summary>
    internal string Source { get; }

    /// <summary>Gets the whole file, or empty when only a block view is available.</summary>
    internal ReadOnlyMemory<byte> FileBytes { get; }

    /// <summary>Gets the byte offset of the volume payload.</summary>
    internal int PayloadOffset { get; }

    /// <summary>Gets the blocks the media exposes.</summary>
    internal int BlockCount { get; }

    /// <summary>Gets the bytes per block.</summary>
    internal int BlockSize { get; }

    /// <summary>Gets the 5.25" sector order, or <see langword="null"/> for a linear block image.</summary>
    internal SectorOrder? Order { get; }

    /// <summary>Gets the track count, or 0 when the image is not a sector image.</summary>
    internal int TrackCount { get; }

    /// <summary>Gets the sectors per track, or 0.</summary>
    internal int SectorsPerTrack { get; }

    /// <summary>Gets the bytes per sector, or 0.</summary>
    internal int BytesPerSector { get; }

    /// <summary>Gets the 2MG header, or <see langword="null"/>.</summary>
    internal TwoImgHeader? Container { get; }

    /// <summary>Gets the size unit used when the file did not open.</summary>
    internal DiskHeaderUnit Unit { get; }

    /// <summary>Gets a value indicating whether <see cref="DiskImageFactory"/> accepted the file.</summary>
    internal bool Opened { get; }

    private Func<int, byte[]?> ReadBlock { get; }

    /// <summary>
    /// Copies one block into a new buffer.
    /// </summary>
    /// <param name="blockIndex">Zero-based block index.</param>
    /// <param name="block">The block bytes when the method returns <see langword="true"/>.</param>
    /// <returns><see langword="false"/> when the block cannot be read.</returns>
    internal bool TryCopyBlock(int blockIndex, out byte[] block)
    {
        block = [];
        if (blockIndex < 0 || this.BlockSize <= 0)
        {
            return false;
        }

        var read = this.ReadBlock(blockIndex);
        if (read is null || read.Length < this.BlockSize)
        {
            return false;
        }

        block = read;
        return true;
    }
}