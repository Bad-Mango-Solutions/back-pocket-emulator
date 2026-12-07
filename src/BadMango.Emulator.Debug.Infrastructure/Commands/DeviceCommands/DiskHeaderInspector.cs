// <copyright file="DiskHeaderInspector.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Commands.DeviceCommands;

using System.Buffers.Binary;
using System.Globalization;
using System.Text;

using BadMango.Emulator.Debug.Abstractions;
using BadMango.Emulator.Storage.FileSystems;
using BadMango.Emulator.Storage.Formats;
using BadMango.Emulator.Storage.Gcr;
using BadMango.Emulator.Storage.Media;

/// <summary>
/// Read-only header findings and the data-safe byte patches <c>disk repair</c> may apply.
/// </summary>
internal static class DiskHeaderInspector
{
    /// <summary>The #861 <c>total_blocks</c> value, <c>$EAEA</c>.</summary>
    internal const int EaeaTotalBlocks = 0xEAEA;

    private const string Error = "error";

    private const string Warning = "warning";

    private const string ProdosEaea = "prodos-eaea-signature";

    private const string ProdosTotalZero = "prodos-total-blocks-zero";

    private const string ProdosTotalLarger = "prodos-total-blocks-larger";

    private const string ProdosTotalSmaller = "prodos-total-blocks-smaller";

    private const string ProdosBitmapOutside = "prodos-bitmap-pointer-outside";

    private const string ProdosBitmapDirectory = "prodos-bitmap-pointer-directory";

    private const string ProdosBitmapLength = "prodos-bitmap-length";

    private const string ProdosBitmapPastEnd = "prodos-bitmap-past-end";

    private const string ProdosEntryLength = "prodos-entry-length";

    private const string ProdosEntriesPerBlock = "prodos-entries-per-block";

    private const string ProdosStorageNibble = "prodos-storage-nibble";

    private const string ProdosVolumeName = "prodos-volume-name";

    private const string ProdosDirectoryLinks = "prodos-directory-links";

    private const string ProdosFileCount = "prodos-file-count";

    private const string DosTracks = "dos-track-count";

    private const string DosSectors = "dos-sectors-per-track";

    private const string DosBytes = "dos-bytes-per-sector";

    private const string DosCatalog = "dos-catalog-pointer";

    private const string PascalBlocks = "pascal-block-count";

    private const string PascalName = "pascal-name-length";

    private const string TwoMgBlockCount = "twomg-block-count";

    private const string TwoMgDataRange = "twomg-data-range";

    private const string TwoMgFormatOrder = "twomg-format-order";

    private const string ImageSize = "image-size";

    private const int HeaderBase = ProdosLayout.Directory.FirstEntryOffset;

    private const int TotalOffset = HeaderBase + ProdosLayout.VolumeHeader.TotalBlocksOffset;

    private const int BitmapOffset = HeaderBase + ProdosLayout.VolumeHeader.BitmapPointerOffset;

    private const int FileCountOffset = HeaderBase + ProdosLayout.VolumeHeader.FileCountOffset;

    private const int EntryLengthOffset = HeaderBase + ProdosLayout.VolumeHeader.EntryLengthOffset;

    private const int EntriesPerBlockOffset = HeaderBase + ProdosLayout.VolumeHeader.EntriesPerBlockOffset;

    private const int TwoMgBlockCountOffset = 0x14;

    /// <summary>
    /// Inspects <paramref name="view"/> and plans the data-safe patches.
    /// </summary>
    /// <param name="view">The image bytes and geometry.</param>
    /// <returns>The findings, patches, and notes. Patches are not written.</returns>
    internal static DiskHeaderInspection Inspect(DiskHeaderView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        var findings = new List<DiskHeaderFindingPayload>();
        var edits = new List<DiskHeaderEdit>();
        var notes = new List<string>();
        CheckContainer(view, findings, edits);
        var prodos = CheckProdos(view, findings, edits, notes);
        if (!prodos)
        {
            CheckPascal(view, findings);
        }

        CheckDos(view, findings);
        findings.Sort(static (left, right) =>
        {
            var rank = Rank(left.Severity).CompareTo(Rank(right.Severity));
            return rank != 0 ? rank : string.CompareOrdinal(left.Code, right.Code);
        });
        edits.Sort(static (left, right) => left.FileOffset.CompareTo(right.FileOffset));
        var errors = findings.Count(static finding => finding.Severity == Error);
        var warnings = findings.Count(static finding => finding.Severity == Warning);
        var payload = new DiskHeaderCheckPayload(
            view.Source,
            view.Location,
            view.BlockCount > 0 ? view.BlockCount : null,
            errors,
            warnings,
            findings.Count - errors - warnings,
            findings);
        return new DiskHeaderInspection(payload, edits, notes);
    }

    /// <summary>
    /// Returns the absolute file offset of one byte in a ProDOS block.
    /// </summary>
    /// <param name="view">The image the byte belongs to.</param>
    /// <param name="block">Zero-based block index.</param>
    /// <param name="offsetInBlock">Offset within the block.</param>
    /// <returns>The file offset, or -1 when a DOS-ordered image has no sector geometry.</returns>
    internal static int FileOffsetOf(DiskHeaderView view, int block, int offsetInBlock)
    {
        ArgumentNullException.ThrowIfNull(view);
        if (view.Order != SectorOrder.Dos33)
        {
            return view.PayloadOffset + (block * view.BlockSize) + offsetInBlock;
        }

        if (view.SectorsPerTrack <= 0)
        {
            return -1;
        }

        const int sectorSize = 256;
        var sectorIndex = offsetInBlock / sectorSize;
        var within = offsetInBlock % sectorSize;
        var track = block / 8;
        var proDosLogical = ((block % 8) * 2) + sectorIndex;
        var physical = SectorSkew.LogicalToPhysical(SectorOrder.ProDos, proDosLogical);
        var logical = SectorSkew.PhysicalToLogical(SectorOrder.Dos33, physical);
        return view.PayloadOffset + (((track * view.SectorsPerTrack) + logical) * sectorSize) + within;
    }

    private static void CheckContainer(DiskHeaderView view, List<DiskHeaderFindingPayload> findings, List<DiskHeaderEdit> edits)
    {
        if (view.Container is not TwoImgHeader header)
        {
            if (!view.Opened)
            {
                CheckRawSize(view, view.FileBytes.Length, findings);
            }

            return;
        }

        var fileLength = view.FileBytes.Length;
        var past = header.DataOffset < 0
            || header.DataLength < 0
            || header.HeaderLength < 64
            || header.DataOffset < header.HeaderLength
            || header.DataOffset > fileLength
            || (long)header.DataOffset + header.DataLength > fileLength;
        if (past)
        {
            findings.Add(Finding(
                TwoMgDataRange,
                Error,
                "2MG data offset or length points past the end of the file.",
                "Report only. The data range is not rewritten.",
                offset: 0x18));
        }

        CheckContainerSize(header, findings);
        if (header.Format == 1)
        {
            CheckProdosBlockCount(view, header, past, findings, edits);
        }

        if (header.Format is 0 or 1)
        {
            CheckFormatOrder(view, header, past, findings);
        }
    }

    private static void CheckProdosBlockCount(
        DiskHeaderView view,
        TwoImgHeader header,
        bool past,
        List<DiskHeaderFindingPayload> findings,
        List<DiskHeaderEdit> edits)
    {
        var wholeBlocks = header.DataLength > 0 && header.DataLength % ProdosLayout.BlockSize == 0;
        var expected = wholeBlocks ? header.DataLength / ProdosLayout.BlockSize : 0;
        if (header.BlockCount == 0 && header.DataLength > 0)
        {
            var message = FormattableString.Invariant($"2MG block count is 0; the data length is {header.DataLength} bytes ({expected} blocks of 512).");
            var fix = wholeBlocks
                ? FormattableString.Invariant($"Set the 2MG block count at file offset $14 to {expected}.")
                : "Report only. The data length is not a whole number of 512-byte blocks.";
            findings.Add(Finding(TwoMgBlockCount, Error, message, fix, offset: TwoMgBlockCountOffset));
        }
        else if (wholeBlocks && header.BlockCount != expected)
        {
            findings.Add(Finding(
                TwoMgBlockCount,
                Error,
                FormattableString.Invariant($"2MG block count is {header.BlockCount}; the data length is {expected} blocks of 512."),
                FormattableString.Invariant($"Set the 2MG block count at file offset $14 to {expected}."),
                offset: TwoMgBlockCountOffset));
        }

        if (!past && wholeBlocks && header.BlockCount != expected && view.FileBytes.Length >= TwoMgBlockCountOffset + 4)
        {
            var updated = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(updated, (uint)expected);
            TryAddAbsolute(view, TwoMgBlockCountOffset, updated, FormattableString.Invariant($"Set the 2MG block count to {expected}."), edits);
        }
    }

    private static void CheckContainerSize(TwoImgHeader header, List<DiskHeaderFindingPayload> findings)
    {
        if (header.Format == 2)
        {
            if (header.DataLength < 0 || header.DataLength % GcrEncoder.StandardTrackLength != 0)
            {
                findings.Add(SizeFinding("2MG nibble data length is not a whole number of tracks."));
            }

            return;
        }

        if (header.Format == 0)
        {
            if (header.DataLength < 0 || header.DataLength % Dos33Layout.SectorSize != 0)
            {
                findings.Add(SizeFinding("2MG DOS data length is not a whole number of 256-byte sectors."));
            }

            return;
        }

        if (header.Format == 1 && (header.DataLength < 0 || header.DataLength % ProdosLayout.BlockSize != 0))
        {
            findings.Add(SizeFinding("2MG ProDOS data length is not a whole number of 512-byte blocks."));
        }
    }

    private static void CheckRawSize(DiskHeaderView view, int length, List<DiskHeaderFindingPayload> findings)
    {
        var bad = view.Unit switch
        {
            DiskHeaderUnit.Sectors => length % Dos33Layout.SectorSize != 0,
            DiskHeaderUnit.Blocks => length % ProdosLayout.BlockSize != 0,
            DiskHeaderUnit.Nibbles => length % GcrEncoder.StandardTrackLength != 0,
            _ => length % Dos33Layout.SectorSize != 0,
        };
        if (!bad)
        {
            return;
        }

        var unit = view.Unit switch
        {
            DiskHeaderUnit.Blocks => "512-byte blocks",
            DiskHeaderUnit.Nibbles => "nibble tracks",
            _ => "256-byte sectors",
        };
        findings.Add(SizeFinding(FormattableString.Invariant($"Image size {length} is not a whole number of {unit}.")));
    }

    private static void CheckFormatOrder(DiskHeaderView view, TwoImgHeader header, bool past, List<DiskHeaderFindingPayload> findings)
    {
        if (past || header.DataOffset < 0 || header.DataLength < 0)
        {
            return;
        }

        if (header.DataOffset + header.DataLength > view.FileBytes.Length)
        {
            return;
        }

        const int trackBytes = Dos33Layout.DefaultSectorsPerTrack * Dos33Layout.SectorSize;
        if (header.DataLength % trackBytes != 0)
        {
            return;
        }

        var tracks = header.DataLength / trackBytes;
        if (tracks is not (35 or 36 or 40))
        {
            return;
        }

        var payload = view.FileBytes.Span.Slice(header.DataOffset, header.DataLength);
        var sniffed = DskOrderSniffer.Sniff(payload, out var detected);
        if (!detected)
        {
            return;
        }

        var declared = header.Format == 0 ? SectorOrder.Dos33 : SectorOrder.ProDos;
        if (sniffed == declared)
        {
            return;
        }

        findings.Add(Finding(
            TwoMgFormatOrder,
            Error,
            FormattableString.Invariant($"2MG format code {header.Format} does not match the detected {sniffed} sector order."),
            "Report only. The format code is not rewritten.",
            offset: 0x0C));
    }

    private static bool CheckProdos(
        DiskHeaderView view,
        List<DiskHeaderFindingPayload> findings,
        List<DiskHeaderEdit> edits,
        List<string> notes)
    {
        if (view.BlockCount <= ProdosLayout.VolumeKeyBlock || view.BlockSize != ProdosLayout.BlockSize)
        {
            return false;
        }

        if (!view.TryCopyBlock(ProdosLayout.VolumeKeyBlock, out var key) || !LooksLikeProdos(key))
        {
            return false;
        }

        var total = ReadU16(key, TotalOffset);
        var bitmap = ReadU16(key, BitmapOffset);
        var storedCount = ReadU16(key, FileCountOffset);
        var entryLength = key[EntryLengthOffset];
        var entriesPerBlock = key[EntriesPerBlockOffset];
        var storageAndLength = key[HeaderBase];
        var storage = (byte)(storageAndLength >> 4);
        var nameLength = storageAndLength & 0x0F;
        var media = view.BlockCount;
        if (total == EaeaTotalBlocks)
        {
            findings.Add(Finding(
                ProdosEaea,
                Error,
                FormattableString.Invariant($"ProDOS total_blocks is $EAEA ({EaeaTotalBlocks}) on {media}-block media."),
                FormattableString.Invariant($"Set total_blocks to {media} and clear every bitmap bit at or past {media}. Bitmap blocks reserved for {EaeaTotalBlocks} stay allocated."),
                ProdosLayout.VolumeKeyBlock,
                TotalOffset));
        }

        if (total == 0)
        {
            findings.Add(Finding(
                ProdosTotalZero,
                Error,
                "ProDOS total_blocks is 0.",
                "Report only. A zero total is not rewritten.",
                ProdosLayout.VolumeKeyBlock,
                TotalOffset));
        }
        else if (total > media)
        {
            findings.Add(Finding(
                ProdosTotalLarger,
                Error,
                FormattableString.Invariant($"ProDOS total_blocks {total} is larger than the media size {media}."),
                FormattableString.Invariant($"Set total_blocks to {media} and clear every bitmap bit at or past {media}."),
                ProdosLayout.VolumeKeyBlock,
                TotalOffset));
        }
        else if (total < media)
        {
            findings.Add(Finding(
                ProdosTotalSmaller,
                Warning,
                FormattableString.Invariant($"ProDOS total_blocks {total} is smaller than the media size {media}."),
                "Report only. A smaller total is not grown.",
                ProdosLayout.VolumeKeyBlock,
                TotalOffset));
        }

        var claimedBitmap = BitmapBlocks(total);
        var mediaBitmap = BitmapBlocks(media);
        if (claimedBitmap != mediaBitmap)
        {
            findings.Add(Finding(
                ProdosBitmapLength,
                Error,
                FormattableString.Invariant($"ProDOS bitmap length is {claimedBitmap} blocks for total_blocks {total}; the media needs {mediaBitmap}."),
                "Set total_blocks to the media size when it is larger. Extra bitmap blocks stay allocated.",
                ProdosLayout.VolumeKeyBlock,
                BitmapOffset));
        }

        if (entryLength != ProdosLayout.Entry.Length)
        {
            findings.Add(Finding(
                ProdosEntryLength,
                Error,
                FormattableString.Invariant($"ProDOS entry_length is ${entryLength:X2}; the standard value is $27."),
                "Report only. entry_length is not rewritten.",
                ProdosLayout.VolumeKeyBlock,
                EntryLengthOffset));
        }

        if (entriesPerBlock != ProdosLayout.Directory.EntriesPerBlock)
        {
            findings.Add(Finding(
                ProdosEntriesPerBlock,
                Error,
                FormattableString.Invariant($"ProDOS entries_per_block is ${entriesPerBlock:X2}; the standard value is $0D."),
                "Report only. entries_per_block is not rewritten.",
                ProdosLayout.VolumeKeyBlock,
                EntriesPerBlockOffset));
        }

        if (storage != (byte)ProdosStorageType.VolumeHeader || nameLength is < 1 or > ProdosLayout.NameCapacity)
        {
            findings.Add(Finding(
                ProdosStorageNibble,
                Error,
                FormattableString.Invariant($"ProDOS storage/name-length byte is ${storageAndLength:X2}."),
                "Report only. The storage type and name length are not rewritten.",
                ProdosLayout.VolumeKeyBlock,
                HeaderBase));
        }
        else if (!ProdosLayout.IsValidName(key.AsSpan(HeaderBase + ProdosLayout.Entry.NameOffset, nameLength)))
        {
            findings.Add(Finding(
                ProdosVolumeName,
                Error,
                "ProDOS volume name has an illegal character.",
                "Report only. The volume name is not rewritten.",
                ProdosLayout.VolumeKeyBlock,
                HeaderBase + ProdosLayout.Entry.NameOffset));
        }

        var shapeOk = entryLength == ProdosLayout.Entry.Length && entriesPerBlock == ProdosLayout.Directory.EntriesPerBlock;
        var walkOk = TryWalkDirectory(view, key, shapeOk, out var directoryBlocks, out var liveCount, out var linkMessage);
        if (!walkOk)
        {
            findings.Add(Finding(
                ProdosDirectoryLinks,
                Error,
                linkMessage ?? "ProDOS directory links are broken.",
                "Report only. Directory links are not rewritten.",
                ProdosLayout.VolumeKeyBlock,
                2));
        }
        else if (shapeOk && liveCount != storedCount)
        {
            var countMessage = FormattableString.Invariant($"ProDOS file_count is {storedCount}; the directory has {liveCount} live entries.");
            var countFix = liveCount <= ushort.MaxValue
                ? FormattableString.Invariant($"Set file_count to {liveCount}.")
                : "Report only. The live entry count does not fit in the 16-bit field.";
            findings.Add(Finding(
                ProdosFileCount,
                Warning,
                countMessage,
                countFix,
                ProdosLayout.VolumeKeyBlock,
                FileCountOffset));
            if (liveCount <= ushort.MaxValue)
            {
                var countBytes = new byte[2];
                BinaryPrimitives.WriteUInt16LittleEndian(countBytes, (ushort)liveCount);
                TryAddBlock(view, ProdosLayout.VolumeKeyBlock, FileCountOffset, countBytes, FormattableString.Invariant($"Set ProDOS file_count to {liveCount}."), edits, notes);
            }
        }

        var pointerOutside = bitmap >= media;
        var pointerInDirectory = directoryBlocks.Contains(bitmap);
        if (pointerOutside)
        {
            findings.Add(Finding(
                ProdosBitmapOutside,
                Error,
                FormattableString.Invariant($"ProDOS bitmap_pointer {bitmap} is outside the media ({media} blocks)."),
                "Report only. The bitmap pointer is not rewritten.",
                ProdosLayout.VolumeKeyBlock,
                BitmapOffset));
        }
        else if (pointerInDirectory)
        {
            findings.Add(Finding(
                ProdosBitmapDirectory,
                Error,
                FormattableString.Invariant($"ProDOS bitmap_pointer {bitmap} points into the volume directory chain."),
                "Report only. The bitmap pointer is not rewritten.",
                ProdosLayout.VolumeKeyBlock,
                BitmapOffset));
        }

        var canReadBitmap = walkOk && !pointerOutside && !pointerInDirectory && bitmap > ProdosLayout.VolumeKeyBlock;
        var pastEnd = canReadBitmap ? CountPastEnd(view, bitmap, mediaBitmap) : 0;
        if (pastEnd > 0)
        {
            var pastMessage = FormattableString.Invariant($"ProDOS bitmap marks {pastEnd} blocks at or past the media end as free.");
            var pastFix = total > media
                ? FormattableString.Invariant($"Clear bitmap bits at or past {media} in the {mediaBitmap} bitmap block(s) ProDOS reads after the shrink.")
                : "Report only. Bitmap bits are cleared only while shrinking an oversized total_blocks.";
            findings.Add(Finding(ProdosBitmapPastEnd, Error, pastMessage, pastFix, bitmap, null));
        }

        if (total > media && media is > 0 and <= ushort.MaxValue)
        {
            if (!canReadBitmap)
            {
                var reason = walkOk
                    ? "the bitmap pointer is not a bitmap block inside the media"
                    : "the directory chain is broken";
                notes.Add(FormattableString.Invariant($"total_blocks was not changed because {reason}."));
            }
            else
            {
                var shrunk = new byte[2];
                BinaryPrimitives.WriteUInt16LittleEndian(shrunk, (ushort)media);
                TryAddBlock(view, ProdosLayout.VolumeKeyBlock, TotalOffset, shrunk, FormattableString.Invariant($"Set ProDOS total_blocks to {media}."), edits, notes);
                ClearBitsPast(view, bitmap, mediaBitmap, media, edits, notes);
                NoteSpareBitmap(bitmap, claimedBitmap, mediaBitmap, media, notes);
            }
        }

        return true;
    }

    private static bool LooksLikeProdos(ReadOnlySpan<byte> key)
    {
        if (key.Length < ProdosLayout.BlockSize)
        {
            return false;
        }

        var storage = key[HeaderBase] >> 4;
        if (storage == (byte)ProdosStorageType.VolumeHeader)
        {
            return true;
        }

        var previous = ReadU16(key, 0);
        if (previous != 0)
        {
            return false;
        }

        if (ReadU16(key, TotalOffset) == EaeaTotalBlocks)
        {
            return true;
        }

        return key[EntryLengthOffset] == ProdosLayout.Entry.Length
            && key[EntriesPerBlockOffset] == ProdosLayout.Directory.EntriesPerBlock;
    }

    private static bool TryWalkDirectory(
        DiskHeaderView view,
        byte[] key,
        bool countEntries,
        out HashSet<int> directoryBlocks,
        out int liveCount,
        out string? message)
    {
        directoryBlocks = [];
        liveCount = 0;
        message = null;
        if (ReadU16(key, 0) != 0)
        {
            message = "ProDOS volume key block previous pointer is not zero.";
            return false;
        }

        var blockIndex = ProdosLayout.VolumeKeyBlock;
        var previous = -1;
        var first = true;
        var seen = new HashSet<int>();
        while (blockIndex != 0)
        {
            if (!seen.Add(blockIndex) || blockIndex < 0 || blockIndex >= view.BlockCount)
            {
                message = FormattableString.Invariant($"ProDOS directory link {blockIndex} is outside the media or loops.");
                return false;
            }

            if (!first && blockIndex <= ProdosLayout.VolumeKeyBlock)
            {
                message = FormattableString.Invariant($"ProDOS directory next pointer {blockIndex} points into the boot blocks or the key block.");
                return false;
            }

            if (!view.TryCopyBlock(blockIndex, out var block))
            {
                message = FormattableString.Invariant($"ProDOS directory block {blockIndex} could not be read.");
                return false;
            }

            if (!first && ReadU16(block, 0) != previous)
            {
                message = FormattableString.Invariant($"ProDOS directory block {blockIndex} previous pointer does not point back to {previous}.");
                return false;
            }

            directoryBlocks.Add(blockIndex);
            if (countEntries)
            {
                liveCount += CountLiveEntries(block, first);
            }

            var next = ReadU16(block, 2);
            if (next != 0 && (next >= view.BlockCount || next <= ProdosLayout.VolumeKeyBlock))
            {
                message = FormattableString.Invariant($"ProDOS directory next pointer {next} is outside the media.");
                return false;
            }

            previous = blockIndex;
            blockIndex = next;
            first = false;
        }

        return true;
    }

    private static int CountLiveEntries(ReadOnlySpan<byte> block, bool keyBlock)
    {
        var live = 0;
        var start = keyBlock ? 1 : 0;
        for (var slot = start; slot < ProdosLayout.Directory.EntriesPerBlock; slot++)
        {
            var offset = ProdosLayout.Directory.FirstEntryOffset + (slot * ProdosLayout.Entry.Length);
            if (offset + ProdosLayout.Entry.Length > block.Length)
            {
                break;
            }

            var entry = block.Slice(offset, ProdosLayout.Entry.Length);
            var storage = (ProdosStorageType)(entry[0] >> 4);
            if (!Enum.IsDefined(storage) || ProdosLayout.ToStorageKind(storage) == FileStorageKind.None)
            {
                continue;
            }

            if ((entry[0] & 0x0F) == 0)
            {
                continue;
            }

            live++;
        }

        return live;
    }

    private static int CountPastEnd(DiskHeaderView view, int bitmap, int bitmapBlocks)
    {
        var past = 0;
        var scan = bitmapBlocks;
        for (var index = 0; index < scan; index++)
        {
            var blockIndex = bitmap + index;
            if (blockIndex < 0 || blockIndex >= view.BlockCount || !view.TryCopyBlock(blockIndex, out var block))
            {
                break;
            }

            var origin = index * ProdosLayout.BitsPerBitmapBlock;
            var limit = Math.Min(ProdosLayout.BitsPerBitmapBlock, block.Length * 8);
            for (var bit = 0; bit < limit; bit++)
            {
                var blockNumber = origin + bit;
                if (blockNumber >= view.BlockCount && ProdosLayout.IsBlockFree(block, bit))
                {
                    past++;
                }
            }
        }

        return past;
    }

    private static void ClearBitsPast(
        DiskHeaderView view,
        int bitmap,
        int bitmapBlocks,
        int media,
        List<DiskHeaderEdit> edits,
        List<string> notes)
    {
        var scan = bitmapBlocks;
        for (var index = 0; index < scan; index++)
        {
            var blockIndex = bitmap + index;
            if (blockIndex < 0 || blockIndex >= view.BlockCount || !view.TryCopyBlock(blockIndex, out var before))
            {
                break;
            }

            var after = (byte[])before.Clone();
            var origin = index * ProdosLayout.BitsPerBitmapBlock;
            var limit = Math.Min(ProdosLayout.BitsPerBitmapBlock, after.Length * 8);
            for (var bit = 0; bit < limit; bit++)
            {
                if (origin + bit >= media)
                {
                    ClearBit(after, bit);
                }
            }

            EmitDifference(view, blockIndex, before, after, FormattableString.Invariant($"Clear bitmap bits at or past block {media}."), edits, notes);
        }
    }

    private static void NoteSpareBitmap(int bitmap, int claimed, int needed, int media, List<string> notes)
    {
        if (claimed <= needed)
        {
            return;
        }

        var start = bitmap + needed;
        var end = Math.Min(bitmap + claimed - 1, media - 1);
        if (start > end || start >= media)
        {
            return;
        }

        notes.Add(start == end
            ? FormattableString.Invariant($"Bitmap block {start} was reserved for the previous total_blocks and stays allocated.")
            : FormattableString.Invariant($"Bitmap blocks {start}-{end} were reserved for the previous total_blocks and stay allocated."));
    }

    private static void CheckPascal(DiskHeaderView view, List<DiskHeaderFindingPayload> findings)
    {
        if (view.BlockCount < PascalLayout.FirstDataBlock || view.BlockSize != PascalLayout.BlockSize)
        {
            return;
        }

        if (!view.TryCopyBlock(PascalLayout.DirectoryStartBlock, out var block) || block.Length < PascalLayout.EntryLength)
        {
            return;
        }

        var first = ReadU16(block, PascalLayout.VolumeHeader.FirstBlockOffset);
        var next = ReadU16(block, PascalLayout.VolumeHeader.NextBlockOffset);
        var kind = ReadU16(block, PascalLayout.VolumeHeader.KindOffset);
        if (first != 0 || next != PascalLayout.FirstDataBlock || kind != (int)PascalFileKind.Untyped)
        {
            return;
        }

        var recorded = ReadU16(block, PascalLayout.VolumeHeader.BlocksOffset);
        if (recorded != view.BlockCount)
        {
            findings.Add(Finding(
                PascalBlocks,
                Error,
                FormattableString.Invariant($"Pascal numBlocks is {recorded}; the media has {view.BlockCount} blocks."),
                "Report only. The Pascal block count is not rewritten.",
                PascalLayout.DirectoryStartBlock,
                PascalLayout.VolumeHeader.BlocksOffset));
        }

        var nameLength = block[PascalLayout.VolumeHeader.NameOffset];
        if (nameLength is < 1 or > PascalLayout.VolumeHeader.NameCapacity)
        {
            findings.Add(Finding(
                PascalName,
                Error,
                FormattableString.Invariant($"Pascal volume name length is {nameLength}; the range is 1 through {PascalLayout.VolumeHeader.NameCapacity}."),
                "Report only. The Pascal name is not rewritten.",
                PascalLayout.DirectoryStartBlock,
                PascalLayout.VolumeHeader.NameOffset));
        }
    }

    private static void CheckDos(DiskHeaderView view, List<DiskHeaderFindingPayload> findings)
    {
        if (view.TrackCount <= Dos33Layout.VtocTrack || view.SectorsPerTrack <= 0 || view.BytesPerSector <= 0)
        {
            return;
        }

        var offset = view.PayloadOffset + (Dos33Layout.VtocTrack * view.SectorsPerTrack * view.BytesPerSector);
        if (offset < 0 || offset + Dos33Layout.SectorSize > view.FileBytes.Length)
        {
            return;
        }

        var sector = view.FileBytes.Span.Slice(offset, Dos33Layout.SectorSize);
        if (sector[Dos33Layout.Vtoc.DosVersionOffset] != Dos33Layout.Vtoc.Version33)
        {
            return;
        }

        var tracks = sector[Dos33Layout.Vtoc.TrackCountOffset];
        if (tracks != view.TrackCount)
        {
            findings.Add(Finding(
                DosTracks,
                Error,
                FormattableString.Invariant($"DOS 3.3 tracks per disk is {tracks}; the media has {view.TrackCount}."),
                "Report only. The VTOC geometry is not rewritten.",
                offset: Dos33Layout.Vtoc.TrackCountOffset));
        }

        var sectors = sector[Dos33Layout.Vtoc.SectorsPerTrackOffset];
        if (sectors != view.SectorsPerTrack)
        {
            findings.Add(Finding(
                DosSectors,
                Error,
                FormattableString.Invariant($"DOS 3.3 sectors per track is {sectors}; the media has {view.SectorsPerTrack}."),
                "Report only. The VTOC geometry is not rewritten.",
                offset: Dos33Layout.Vtoc.SectorsPerTrackOffset));
        }

        var bytes = ReadU16(sector, Dos33Layout.Vtoc.BytesPerSectorOffset);
        if (bytes != view.BytesPerSector)
        {
            findings.Add(Finding(
                DosBytes,
                Error,
                FormattableString.Invariant($"DOS 3.3 bytes per sector is {bytes}; the media has {view.BytesPerSector}."),
                "Report only. The VTOC geometry is not rewritten.",
                offset: Dos33Layout.Vtoc.BytesPerSectorOffset));
        }

        var catalogTrack = sector[Dos33Layout.Vtoc.CatalogTrackOffset];
        var catalogSector = sector[Dos33Layout.Vtoc.CatalogSectorOffset];
        if (catalogTrack >= view.TrackCount || catalogSector >= view.SectorsPerTrack)
        {
            findings.Add(Finding(
                DosCatalog,
                Error,
                FormattableString.Invariant($"DOS 3.3 catalog pointer T{catalogTrack} S{catalogSector} is outside the media."),
                "Report only. The catalog pointer is not rewritten.",
                offset: Dos33Layout.Vtoc.CatalogTrackOffset));
        }
    }

    private static void EmitDifference(
        DiskHeaderView view,
        int block,
        byte[] before,
        byte[] after,
        string description,
        List<DiskHeaderEdit> edits,
        List<string> notes)
    {
        var changed = new List<(int File, int Offset, byte Old, byte New)>();
        for (var index = 0; index < before.Length && index < after.Length; index++)
        {
            if (before[index] == after[index])
            {
                continue;
            }

            changed.Add((FileOffsetOf(view, block, index), index, before[index], after[index]));
        }

        changed.Sort(static (left, right) => left.File.CompareTo(right.File));
        var start = 0;
        for (var index = 1; index <= changed.Count; index++)
        {
            var split = index == changed.Count
                || changed[index].File != changed[index - 1].File + 1
                || changed[index].Offset != changed[index - 1].Offset + 1;
            if (!split)
            {
                continue;
            }

            var count = index - start;
            var oldBytes = new byte[count];
            var newBytes = new byte[count];
            for (var cursor = 0; cursor < count; cursor++)
            {
                oldBytes[cursor] = changed[start + cursor].Old;
                newBytes[cursor] = changed[start + cursor].New;
            }

            TryAddPrepared(view, block, changed[start].Offset, changed[start].File, oldBytes, newBytes, description, edits, notes);
            start = index;
        }
    }

    private static void TryAddBlock(
        DiskHeaderView view,
        int block,
        int offset,
        byte[] updated,
        string description,
        List<DiskHeaderEdit> edits,
        List<string> notes)
    {
        if (!view.TryCopyBlock(block, out var blockBytes) || offset < 0 || offset + updated.Length > blockBytes.Length)
        {
            notes.Add(FormattableString.Invariant($"Skipped {description}: the block bytes could not be read."));
            return;
        }

        var current = blockBytes.AsSpan(offset, updated.Length);
        if (current.SequenceEqual(updated))
        {
            return;
        }

        TryAddPrepared(view, block, offset, FileOffsetOf(view, block, offset), current.ToArray(), updated, description, edits, notes);
    }

    private static void TryAddAbsolute(DiskHeaderView view, int fileOffset, byte[] updated, string description, List<DiskHeaderEdit> edits)
    {
        if ((uint)fileOffset > (uint)view.FileBytes.Length || fileOffset + updated.Length > view.FileBytes.Length)
        {
            return;
        }

        var current = view.FileBytes.Span.Slice(fileOffset, updated.Length);
        if (current.SequenceEqual(updated))
        {
            return;
        }

        edits.Add(new DiskHeaderEdit(null, fileOffset, fileOffset, current.ToArray(), updated, description));
    }

    private static void TryAddPrepared(
        DiskHeaderView view,
        int block,
        int offset,
        int fileOffset,
        byte[] current,
        byte[] updated,
        string description,
        List<DiskHeaderEdit> edits,
        List<string> notes)
    {
        if (fileOffset < 0 || fileOffset + updated.Length > view.FileBytes.Length)
        {
            notes.Add(FormattableString.Invariant($"Skipped {description}: the bytes are outside the file."));
            return;
        }

        if (!view.FileBytes.Span.Slice(fileOffset, current.Length).SequenceEqual(current))
        {
            notes.Add(FormattableString.Invariant($"Skipped {description}: the file bytes do not match block {block}."));
            return;
        }

        edits.Add(new DiskHeaderEdit(block, offset, fileOffset, current, updated, description));
    }

    private static DiskHeaderFindingPayload SizeFinding(string message)
        => Finding(ImageSize, Error, message, "Report only. The image is not truncated or padded.");

    private static DiskHeaderFindingPayload Finding(string code, string severity, string message, string fix, int? block = null, int? offset = null)
        => new(code, severity, message, fix, block, offset);

    private static int BitmapBlocks(int blocks) => blocks <= 0 ? 0 : ProdosLayout.BitmapBlockCount(blocks);

    private static int ReadU16(ReadOnlySpan<byte> data, int offset) => data[offset] | (data[offset + 1] << 8);

    private static void ClearBit(byte[] bitmap, int bit)
    {
        var offset = bit >> 3;
        var mask = (byte)(0x80 >> (bit & 7));
        bitmap[offset] = (byte)(bitmap[offset] & ~mask);
    }

    private static int Rank(string severity) => severity switch
    {
        Error => 0,
        Warning => 1,
        _ => 2,
    };
}