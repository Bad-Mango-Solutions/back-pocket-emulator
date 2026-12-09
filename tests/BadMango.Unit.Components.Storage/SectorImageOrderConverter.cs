// <copyright file="SectorImageOrderConverter.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Storage.Tests.FileSystems;

using BadMango.Emulator.Storage.FileSystems;
using BadMango.Emulator.Storage.Gcr;
using BadMango.Emulator.Storage.Media;

/// <summary>
/// Converts a linear block image (ProDOS block order) into a 5.25" 16-sector image stored in a
/// chosen sector order, and reads a block back out of such a sector image. Shared by the
/// <c>.dsk</c> order-sniffing tests.
/// </summary>
public static class SectorImageOrderConverter
{
    private const int BlocksPerTrack = SectorSkew.SectorsPerTrack / 2;

    /// <summary>
    /// Writes every 256-byte half of <paramref name="blocks"/> to the position it occupies in a
    /// sector image stored in <paramref name="order"/>.
    /// </summary>
    /// <param name="blocks">The linear block image.</param>
    /// <param name="order">The sector order of the returned image.</param>
    /// <returns>The sector image.</returns>
    public static byte[] ToSectorImage(ReadOnlySpan<byte> blocks, SectorOrder order)
    {
        var payload = new byte[blocks.Length];
        for (var block = 0; block < blocks.Length / PascalLayout.BlockSize; block++)
        {
            for (var half = 0; half < 2; half++)
            {
                var offset = SectorOffset(block, half, order);
                blocks.Slice((block * PascalLayout.BlockSize) + (half * GcrEncoder.BytesPerSector), GcrEncoder.BytesPerSector)
                    .CopyTo(payload.AsSpan(offset, GcrEncoder.BytesPerSector));
            }
        }

        return payload;
    }

    /// <summary>
    /// Reads one block from a sector image, interpreting the image as stored in <paramref name="order"/>.
    /// </summary>
    /// <param name="payload">The sector image.</param>
    /// <param name="order">The sector order to assume.</param>
    /// <param name="block">The block number.</param>
    /// <returns>The 512-byte block.</returns>
    public static byte[] ReadBlock(ReadOnlySpan<byte> payload, SectorOrder order, int block)
    {
        var result = new byte[PascalLayout.BlockSize];
        for (var half = 0; half < 2; half++)
        {
            var offset = SectorOffset(block, half, order);
            payload.Slice(offset, GcrEncoder.BytesPerSector)
                .CopyTo(result.AsSpan(half * GcrEncoder.BytesPerSector, GcrEncoder.BytesPerSector));
        }

        return result;
    }

    private static int SectorOffset(int block, int half, SectorOrder order)
    {
        var proDosLogical = ((block % BlocksPerTrack) * 2) + half;
        var physical = SectorSkew.LogicalToPhysical(SectorOrder.ProDos, proDosLogical);
        var backingLogical = SectorSkew.PhysicalToLogical(order, physical);
        return (((block / BlocksPerTrack) * SectorSkew.SectorsPerTrack) + backingLogical) * GcrEncoder.BytesPerSector;
    }
}