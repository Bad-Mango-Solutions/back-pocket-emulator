// <copyright file="DiskImageFactory.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Storage.Formats;

using BadMango.Emulator.Storage.Backends;
using BadMango.Emulator.Storage.Gcr;
using BadMango.Emulator.Storage.Media;

/// <summary>
/// Opens a disk image file and returns a strongly-typed pattern-matchable
/// <see cref="DiskImageOpenResult"/>.
/// </summary>
/// <remarks>
/// <para>
/// Per PRD §6.1 FR-S4 and FR-S5, format detection is by extension first and then by
/// magic-byte sniffing for headered formats:
/// </para>
/// <list type="bullet">
/// <item><description><c>.dsk</c> — sector image; ordering sniffed per §10 decision 5. Accepts 35-, 36-, and 40-track 16-sector payloads.</description></item>
/// <item><description><c>.do</c> — DOS 3.3 sector image (35-, 36-, or 40-track).</description></item>
/// <item><description><c>.po</c> — ProDOS sector image (35-, 36-, or 40-track), or a headerless ProDOS-order block image when the payload is a non-5.25" whole-block size.</description></item>
/// <item><description><c>.2mg</c>/<c>.2img</c> — 2MG-wrapped DOS / ProDOS / nibble payload.</description></item>
/// <item><description><c>.nib</c> — raw nibble image.</description></item>
/// <item><description><c>.hdv</c> — raw 512-byte block image (hard disk).</description></item>
/// <item><description><c>.dc42</c> / <c>.image</c> / <c>.img</c> — one open path. DiskCopy 4.2 when the 84-byte header validates. A 35-, 36-, or 40-track <c>.img</c> stays a 5.25" sector image. Any other file that is not DiskCopy 4.2 is a headerless block image. <c>disk create</c> writes DiskCopy 4.2 for all three extensions.</description></item>
/// <item><description><c>.d13</c> — recognised and refused with a clear error.</description></item>
/// <item><description><c>.woz</c> — out of scope here (PRD row 14).</description></item>
/// </list>
/// </remarks>
public class DiskImageFactory
{
    private const int TrackBytes = SectorSkew.SectorsPerTrack * GcrEncoder.BytesPerSector; // 4096
    private const int StandardTrackCount = 35;
    private const int ExtraTrackCount = 36;
    private const int FivePointTwoFiveStandardBytes = StandardTrackCount * TrackBytes; // 143360
    private const int FivePointTwoFiveExtraTrackBytes = ExtraTrackCount * TrackBytes;   // 147456
    private const int D13StandardBytes = 35 * 13 * GcrEncoder.BytesPerSector; // 116480
    private const int NibStandardBytes = 35 * GcrEncoder.StandardTrackLength; // 232960

    /// <summary>
    /// Opens the supplied image file.
    /// </summary>
    /// <param name="path">Path to the disk image; must exist.</param>
    /// <param name="forceReadOnly">If <see langword="true"/>, the image is opened read-only regardless of file permissions.</param>
    /// <returns>A pattern-matchable result describing the chosen format and exposing the appropriate media views.</returns>
    /// <exception cref="ArgumentNullException">If <paramref name="path"/> is <see langword="null"/>.</exception>
    /// <exception cref="FileNotFoundException">If the file does not exist.</exception>
    /// <exception cref="NotSupportedException">If the format is recognised as unsupported (e.g. <c>.d13</c>) or is not implemented (e.g. <c>.woz</c>).</exception>
    /// <exception cref="InvalidDataException">If the file's contents do not match a supported format.</exception>
    public virtual DiskImageOpenResult Open(string path, bool forceReadOnly = false)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("Disk image not found.", path);
        }

        if (DiskCopy42Image.HasContainerExtension(path))
        {
            return this.OpenDiskCopyOrHeaderless(path, forceReadOnly);
        }

        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext switch
        {
            ".d13" => throw new NotSupportedException("13-sector .d13 images are recognised but not supported."),
            ".woz" => throw new NotSupportedException(".woz images are out of scope for this assembly (PRD row 14)."),
            ".nib" => this.OpenNib(path, forceReadOnly),
            ".hdv" => this.OpenHdv(path, forceReadOnly),
            ".do" => this.OpenSectorImage(path, SectorOrder.Dos33, sniffed: false, DiskImageFormat.Dos33SectorImage, forceReadOnly),
            ".po" => this.OpenPo(path, forceReadOnly),
            ".dsk" => this.OpenDsk(path, forceReadOnly),
            ".2mg" or ".2img" => this.OpenTwoImg(path, forceReadOnly),
            _ => this.OpenByMagic(path, forceReadOnly),
        };
    }

    /// <summary>
    /// Creates a writable file-backed storage backend for the given image path.
    /// </summary>
    /// <remarks>
    /// Exposed as a virtual seam so that tests can substitute a RAM-backed store.
    /// </remarks>
    /// <param name="path">Image file path.</param>
    /// <param name="readOnly">Whether to open read-only.</param>
    /// <returns>A new <see cref="IStorageBackend"/> over the file.</returns>
    protected virtual IStorageBackend OpenBackend(string path, bool readOnly)
        => new FileStorageBackend(path, readOnly);

    private static byte[] PeekFirstBytes(string path, int count)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var len = (int)Math.Min(count, fs.Length);
        var buf = new byte[len];
        var read = 0;
        while (read < len)
        {
            var n = fs.Read(buf.AsSpan(read));
            if (n <= 0)
            {
                break;
            }

            read += n;
        }

        return buf;
    }

    private DiskImageOpenResult OpenByMagic(string path, bool forceReadOnly)
    {
        var head = PeekFirstBytes(path, 4);
        if (head.Length >= 4 && head.AsSpan(0, 4).SequenceEqual(TwoImgHeader.Magic))
        {
            return this.OpenTwoImg(path, forceReadOnly);
        }

        var length = new FileInfo(path).Length;
        if (this.TryOpenDiskCopy(path, length, forceReadOnly, out DiskImageOpenResult? diskCopy))
        {
            return diskCopy!;
        }

        // Sniff by length as a last resort.
        if (length == FivePointTwoFiveStandardBytes || length == FivePointTwoFiveExtraTrackBytes)
        {
            return this.OpenDsk(path, forceReadOnly);
        }

        if (length == NibStandardBytes
            || length == (long)MediaFormats.Apple160K.Cylinders * GcrEncoder.StandardTrackLength)
        {
            return this.OpenNib(path, forceReadOnly);
        }

        if (length == D13StandardBytes)
        {
            throw new NotSupportedException("13-sector .d13 images are recognised but not supported.");
        }

        if (length > 0 && length % 512 == 0)
        {
            return this.OpenHdv(path, forceReadOnly);
        }

        throw new InvalidDataException($"Could not identify disk image format for '{path}'.");
    }

    private DiskImageOpenResult OpenSectorImage(string path, SectorOrder order, bool sniffed, DiskImageFormat format, bool forceReadOnly)
    {
        var backend = this.OpenBackend(path, forceReadOnly);
        var length = backend.Length;
        var trackCount = length switch
        {
            FivePointTwoFiveStandardBytes => StandardTrackCount,
            FivePointTwoFiveExtraTrackBytes => ExtraTrackCount,
            var apple160KBytes when apple160KBytes == MediaFormats.Apple160K.TotalBytes => MediaFormats.Apple160K.Cylinders,
            _ => -1,
        };
        if (trackCount < 0)
        {
            backend.Dispose();
            throw new InvalidDataException(
                $"5.25\" sector image must be {FivePointTwoFiveStandardBytes}, {FivePointTwoFiveExtraTrackBytes}, or {MediaFormats.Apple160K.TotalBytes} bytes; '{path}' is {length}.");
        }

        var mediaFormat = MediaFormats.ResolveGcr62(trackCount);
        var geometry = mediaFormat is not null
            ? mediaFormat.ToDiskGeometry(order)
            : new DiskGeometry(trackCount, SectorSkew.SectorsPerTrack, GcrEncoder.BytesPerSector, order);
        var media = new SectorImageMedia(backend, geometry, backingOffset: 0, writeProtected: forceReadOnly);
        var result = new Image525AndBlockResult(media.As525Media(), media.AsBlockMedia(), order, sniffed, format, path, media.IsReadOnly, media)
        {
            MediaFormat = mediaFormat,
        };
        result.AttachBackend(backend);
        return result;
    }

    private DiskImageOpenResult OpenDsk(string path, bool forceReadOnly)
    {
        // .dsk: ambiguous order; sniff first. Accept standard 35-track,
        // occasional 36-track, and 40-track 16-sector payloads.
        var fileLength = new FileInfo(path).Length;
        if (!IsFivePointTwoFiveLength(fileLength))
        {
            if (this.TryOpenDiskCopy(path, fileLength, forceReadOnly, out DiskImageOpenResult? diskCopy))
            {
                return diskCopy!;
            }

            if (TryGetHeaderlessBlockCount(fileLength, out _))
            {
                return this.OpenHeaderlessBlockImage(path, forceReadOnly, ".dsk");
            }

            throw new InvalidDataException(
                $"5.25\" .dsk must be {FivePointTwoFiveStandardBytes}, {FivePointTwoFiveExtraTrackBytes}, or {MediaFormats.Apple160K.TotalBytes} bytes, or a headerless block image in 1..{BlockVolumeLimits.MaxBlocks} blocks; '{path}' is {fileLength}.");
        }

        var previewLength = fileLength switch
        {
            FivePointTwoFiveStandardBytes => FivePointTwoFiveStandardBytes,
            FivePointTwoFiveExtraTrackBytes => FivePointTwoFiveExtraTrackBytes,
            var apple160KBytes when apple160KBytes == MediaFormats.Apple160K.TotalBytes => (int)MediaFormats.Apple160K.TotalBytes,
            _ => 0,
        };

        var preview = PeekFirstBytes(path, previewLength);
        if (preview.Length != previewLength)
        {
            throw new InvalidDataException($"5.25\" .dsk must be {previewLength} bytes; '{path}' is {preview.Length}.");
        }

        var order = DskOrderSniffer.Sniff(preview, out var sniffed);
        var format = order == SectorOrder.ProDos ? DiskImageFormat.ProDosSectorImage : DiskImageFormat.Dos33SectorImage;
        return this.OpenSectorImage(path, order, sniffed, format, forceReadOnly);
    }

    private DiskImageOpenResult OpenPo(string path, bool forceReadOnly)
    {
        var fileLength = new FileInfo(path).Length;
        if (IsFivePointTwoFiveLength(fileLength))
        {
            return this.OpenSectorImage(path, SectorOrder.ProDos, sniffed: false, DiskImageFormat.ProDosSectorImage, forceReadOnly);
        }

        if (this.TryOpenDiskCopy(path, fileLength, forceReadOnly, out DiskImageOpenResult? diskCopy))
        {
            return diskCopy!;
        }

        if (TryGetHeaderlessBlockCount(fileLength, out _))
        {
            return this.OpenHeaderlessBlockImage(path, forceReadOnly, ".po");
        }

        throw new InvalidDataException(
            $"5.25\" .po must be {FivePointTwoFiveStandardBytes}, {FivePointTwoFiveExtraTrackBytes}, or {MediaFormats.Apple160K.TotalBytes} bytes, or a headerless block image in 1..{BlockVolumeLimits.MaxBlocks} blocks; '{path}' is {fileLength}.");
    }

    private DiskImageOpenResult OpenNib(string path, bool forceReadOnly)
    {
        var backend = this.OpenBackend(path, forceReadOnly);
        long length = backend.Length;
        if (length % GcrEncoder.StandardTrackLength != 0 || length == 0)
        {
            backend.Dispose();
            throw new InvalidDataException($".nib image length must be a positive multiple of {GcrEncoder.StandardTrackLength}; '{path}' is {length}.");
        }

        var trackCount = (int)(length / GcrEncoder.StandardTrackLength);
        var media = new NibbleImageMedia(backend, trackCount, backingOffset: 0, writeProtected: forceReadOnly);
        var result = new Image525Result(media, DiskImageFormat.NibbleImage, path, media.IsReadOnly)
        {
            MediaFormat = MediaFormats.ResolveGcr62(trackCount),
        };
        result.AttachBackend(backend);
        return result;
    }

    private DiskImageOpenResult OpenHdv(string path, bool forceReadOnly)
    {
        var backend = this.OpenBackend(path, forceReadOnly);
        long length = backend.Length;
        if (length == 0 || length % MediaFormat.LogicalBlockSize != 0)
        {
            backend.Dispose();
            throw new InvalidDataException($".hdv image length must be a positive multiple of {MediaFormat.LogicalBlockSize}; '{path}' is {length}.");
        }

        var blockCount = (int)(length / MediaFormat.LogicalBlockSize);
        var media = new BlockImageMedia(backend, blockCount, blockSize: MediaFormat.LogicalBlockSize, backingOffset: 0, writeProtected: forceReadOnly);
        var result = new ImageBlockResult(media, DiskImageFormat.HdvBlockImage, path, media.IsReadOnly)
        {
            MediaFormat = MediaFormats.ResolveBlockCount(blockCount),
        };
        result.AttachBackend(backend);
        return result;
    }

    private DiskImageOpenResult OpenHeaderlessBlockImage(string path, bool forceReadOnly, string extension)
    {
        var backend = this.OpenBackend(path, forceReadOnly);
        long length = backend.Length;
        if (!TryGetHeaderlessBlockCount(length, out int blockCount))
        {
            backend.Dispose();
            throw new InvalidDataException(
                $"{extension} block image length must be a positive multiple of {MediaFormat.LogicalBlockSize} in 1..{BlockVolumeLimits.MaxBlocks} blocks; '{path}' is {length} bytes.");
        }

        var media = new BlockImageMedia(backend, blockCount, blockSize: MediaFormat.LogicalBlockSize, backingOffset: 0, writeProtected: forceReadOnly);
        var result = new ImageBlockResult(media, DiskImageFormat.HdvBlockImage, path, media.IsReadOnly)
        {
            MediaFormat = MediaFormats.ResolveBlockCount(blockCount),
        };
        result.AttachBackend(backend);
        return result;
    }

    private bool IsFivePointTwoFiveLength(long length)
        => length == FivePointTwoFiveStandardBytes
            || length == FivePointTwoFiveExtraTrackBytes
            || length == MediaFormats.Apple160K.TotalBytes;

    private DiskImageOpenResult OpenDiskCopyOrHeaderless(string path, bool forceReadOnly)
    {
        long length = new FileInfo(path).Length;
        if (IsFivePointTwoFiveLength(length))
        {
            return this.OpenDsk(path, forceReadOnly);
        }

        if (this.TryOpenDiskCopy(path, length, forceReadOnly, out DiskImageOpenResult? diskCopy))
        {
            return diskCopy!;
        }

        if (TryGetHeaderlessBlockCount(length, out _))
        {
            return this.OpenHeaderlessBlockImage(path, forceReadOnly, Path.GetExtension(path));
        }

        throw new InvalidDataException(
            $"'{path}' is not a DiskCopy 4.2 image and is not a headerless block image in 1..{BlockVolumeLimits.MaxBlocks} blocks ({length} bytes).");
    }

    private bool TryOpenDiskCopy(string path, long length, bool forceReadOnly, out DiskImageOpenResult? result)
    {
        result = null;
        if (IsFivePointTwoFiveLength(length) || length < DiskCopy42Image.HeaderLength)
        {
            return false;
        }

        var head = PeekFirstBytes(path, DiskCopy42Image.HeaderLength);
        if (!DiskCopy42Image.TryMatch(head, length))
        {
            return false;
        }

        result = this.OpenDiskCopy(path, forceReadOnly);
        return true;
    }

    private DiskImageOpenResult OpenDiskCopy(string path, bool forceReadOnly)
    {
        var backend = this.OpenBackend(path, forceReadOnly);
        try
        {
            var media = DiskCopy42Image.Open(backend, path, forceReadOnly);
            var result = new ImageBlockResult(media, DiskImageFormat.DiskCopy42, path, media.IsReadOnly)
            {
                MediaFormat = MediaFormats.ResolveDiskCopy(media.EncodingByte, media.BlockCount),
            };
            result.AttachBackend(backend);
            return result;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            backend.Dispose();
            throw;
        }
    }

    private bool TryGetHeaderlessBlockCount(long length, out int blockCount)
    {
        blockCount = 0;
        if (length <= 0 || length % MediaFormat.LogicalBlockSize != 0)
        {
            return false;
        }

        var blocks = length / MediaFormat.LogicalBlockSize;
        if (blocks is < 1 or > BlockVolumeLimits.MaxBlocks)
        {
            return false;
        }

        blockCount = (int)blocks;
        return true;
    }

    private DiskImageOpenResult OpenTwoImg(string path, bool forceReadOnly)
    {
        var headBytes = PeekFirstBytes(path, 64);
        if (headBytes.Length < 64 || !headBytes.AsSpan(0, 4).SequenceEqual(TwoImgHeader.Magic))
        {
            throw new InvalidDataException($"'{path}' is not a 2MG image (missing 2IMG magic).");
        }

        var header = TwoImgHeader.Parse(headBytes);
        if (header.HeaderLength < 64)
        {
            throw new InvalidDataException("2MG header length is invalid.");
        }

        if (header.DataOffset < 0)
        {
            throw new InvalidDataException("2MG data offset is invalid.");
        }

        if (header.DataLength < 0)
        {
            throw new InvalidDataException("2MG data length is invalid.");
        }

        if (header.DataOffset < header.HeaderLength)
        {
            throw new InvalidDataException("2MG data offset precedes the end of the header.");
        }

        var readOnly = forceReadOnly || header.IsWriteProtected;
        var backend = this.OpenBackend(path, readOnly);
        var opened = false;
        try
        {
            if (header.DataOffset + (long)header.DataLength > backend.Length)
            {
                throw new InvalidDataException("2MG header points past end of file.");
            }

            switch (header.Format)
            {
                case 0: // DOS 3.3 sector order
                case 1: // ProDOS sector order
                    {
                        var order = header.Format == 0 ? SectorOrder.Dos33 : SectorOrder.ProDos;
                        var fmt = header.Format == 0 ? DiskImageFormat.TwoImgDos : DiskImageFormat.TwoImgProDos;
                        if (header.DataLength % GcrEncoder.BytesPerSector != 0)
                        {
                            throw new InvalidDataException("2MG sector payload length is not a multiple of 256.");
                        }

                        int sectorsPerTrack = SectorSkew.SectorsPerTrack;
                        int trackBytes = sectorsPerTrack * GcrEncoder.BytesPerSector; // 4096

                        // 5.25" sector images: standard 35-track layout, or other 16-sector-track
                        // layouts strictly smaller than an 800K 3.5" payload (e.g. 40-track .po-ordered
                        // 2MG fixtures). Anything 800K or larger is treated as a 3.5"/HD-class block image
                        // because exposing a multi-hundred-track 5.25" view is nonsensical (per PR #227).
                        const int ThreePointFiveBytes = 1600 * 512; // 819200
                        if (header.DataLength > 0
                            && header.DataLength < ThreePointFiveBytes
                            && header.DataLength % trackBytes == 0)
                        {
                            var trackCount = header.DataLength / trackBytes;
                            var mediaFormat = MediaFormats.ResolveGcr62(trackCount);
                            var geometry = mediaFormat is not null
                                ? mediaFormat.ToDiskGeometry(order)
                                : new DiskGeometry(trackCount, sectorsPerTrack, GcrEncoder.BytesPerSector, order);
                            var media = new SectorImageMedia(backend, geometry, backingOffset: header.DataOffset, writeProtected: readOnly, volume: header.DosVolumeNumber);
                            var result = new Image525AndBlockResult(media.As525Media(), media.AsBlockMedia(), order, false, fmt, path, media.IsReadOnly, media)
                            {
                                MediaFormat = mediaFormat,
                                TwoImg = header,
                            };
                            result.AttachBackend(backend);
                            opened = true;
                            return result;
                        }

                        // Larger payloads (e.g. 800K 3.5" or hard-disk-sized ProDOS volumes) are not 5.25" disks
                        // and must not be exposed via a track view. DOS 3.3 only ever existed on 5.25" media,
                        // so format code 0 at a non-5.25" size is invalid.
                        if (header.Format == 0)
                        {
                            throw new InvalidDataException(
                                $"2MG DOS 3.3 payload must be a whole-track 5.25\" image (e.g. {FivePointTwoFiveStandardBytes} or {FivePointTwoFiveExtraTrackBytes} bytes); got {header.DataLength}.");
                        }

                        if (header.DataLength % 512 != 0)
                        {
                            throw new InvalidDataException("2MG ProDOS payload is not a multiple of 512 bytes.");
                        }

                        var blockCount = header.DataLength / 512;
                        var blockMedia = new BlockImageMedia(backend, blockCount, blockSize: 512, backingOffset: header.DataOffset, writeProtected: readOnly);
                        var blockResult = new ImageBlockResult(blockMedia, fmt, path, blockMedia.IsReadOnly)
                        {
                            MediaFormat = MediaFormats.ResolveBlockCount(blockCount),
                            TwoImg = header,
                        };
                        blockResult.AttachBackend(backend);
                        opened = true;
                        return blockResult;
                    }

                case 2: // nibble
                    {
                        if (header.DataLength % GcrEncoder.StandardTrackLength != 0)
                        {
                            throw new InvalidDataException("2MG nibble payload is not a multiple of the standard track length.");
                        }

                        var trackCount = header.DataLength / GcrEncoder.StandardTrackLength;
                        var media = new NibbleImageMedia(backend, trackCount, backingOffset: header.DataOffset, writeProtected: readOnly);
                        var result = new Image525Result(media, DiskImageFormat.TwoImgNibble, path, media.IsReadOnly)
                        {
                            MediaFormat = MediaFormats.ResolveGcr62(trackCount),
                            TwoImg = header,
                        };
                        result.AttachBackend(backend);
                        opened = true;
                        return result;
                    }

                default:
                    throw new InvalidDataException($"Unknown 2MG format code {header.Format}.");
            }
        }
        finally
        {
            if (!opened)
            {
                backend.Dispose();
            }
        }
    }
}