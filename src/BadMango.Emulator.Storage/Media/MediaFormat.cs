// <copyright file="MediaFormat.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Storage.Media;

using System.Collections.ObjectModel;

/// <summary>
/// Physical layout of a disk: encoding, sides, cylinders, zones, and sector size.
/// </summary>
/// <remarks>
/// <para>
/// A format is data. It does not name a container (<c>.do</c>, <c>.po</c>, <c>.2mg</c>,
/// DiskCopy 4.2, <c>.nib</c>), a drive, or a card. <see cref="TotalBytes"/> is
/// cylinders × sides × sectors × sector size, summed across <see cref="Zones"/>.
/// <see cref="BlockCount"/> is that length divided by <see cref="LogicalBlockSize"/>.
/// Apple 13-sector GCR is not a whole number of 512-byte blocks;
/// <see cref="IsBlockAligned"/> is then <see langword="false"/> and <see cref="BlockCount"/>
/// counts only the whole blocks.
/// </para>
/// </remarks>
public sealed class MediaFormat
{
    /// <summary>Logical block size, in bytes, for every format.</summary>
    public const int LogicalBlockSize = 512;

    private readonly ReadOnlyCollection<MediaZone> zones;

    /// <summary>
    /// Initializes a new instance of the <see cref="MediaFormat"/> class.
    /// </summary>
    /// <param name="name">Unique registry name.</param>
    /// <param name="formFactor">Physical shape.</param>
    /// <param name="encoding">On-disk encoding. No codec is selected by this value.</param>
    /// <param name="sides">Number of sides. Positive.</param>
    /// <param name="cylinders">Number of cylinders. Positive, and equal to the zones' coverage.</param>
    /// <param name="zones">Contiguous bands starting at cylinder 0.</param>
    /// <param name="sectorSize">Physical sector size, in bytes. Positive.</param>
    /// <param name="blockSize">Logical block size. Must be <see cref="LogicalBlockSize"/>.</param>
    /// <exception cref="ArgumentException">The name is empty, or the zones are empty, gapped, or the wrong length.</exception>
    /// <exception cref="ArgumentNullException">If <paramref name="name"/> or <paramref name="zones"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A count is not positive, an enum value is undefined, or <paramref name="blockSize"/> is not 512.</exception>
    internal MediaFormat(
        string name,
        MediaFormFactor formFactor,
        MediaEncoding encoding,
        int sides,
        int cylinders,
        IReadOnlyList<MediaZone> zones,
        int sectorSize,
        int blockSize)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(zones);
        if (!Enum.IsDefined(formFactor))
        {
            throw new ArgumentOutOfRangeException(nameof(formFactor), formFactor, "Form factor is not a defined value.");
        }

        if (!Enum.IsDefined(encoding))
        {
            throw new ArgumentOutOfRangeException(nameof(encoding), encoding, "Encoding is not a defined value.");
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sides);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cylinders);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sectorSize);
        if (blockSize != LogicalBlockSize)
        {
            throw new ArgumentOutOfRangeException(nameof(blockSize), blockSize, $"Logical block size must be {LogicalBlockSize}.");
        }

        if (zones.Count == 0)
        {
            throw new ArgumentException("A media format needs at least one zone.", nameof(zones));
        }

        var copy = new MediaZone[zones.Count];
        var cursor = 0;
        long totalBytes = 0;
        for (var index = 0; index < zones.Count; index++)
        {
            MediaZone zone = zones[index];
            if (zone.FirstCylinder != cursor)
            {
                throw new ArgumentException($"Zone {index} must start at cylinder {cursor}.", nameof(zones));
            }

            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(zone.CylinderCount);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(zone.SectorsPerTrack);
            long zoneBytes = checked((long)zone.CylinderCount * sides * zone.SectorsPerTrack * sectorSize);
            totalBytes = checked(totalBytes + zoneBytes);
            cursor = checked(cursor + zone.CylinderCount);
            copy[index] = zone;
        }

        if (cursor != cylinders)
        {
            throw new ArgumentException($"Zones cover {cursor} cylinders; the format declares {cylinders}.", nameof(zones));
        }

        this.Name = name;
        this.FormFactor = formFactor;
        this.Encoding = encoding;
        this.Sides = sides;
        this.Cylinders = cylinders;
        this.zones = Array.AsReadOnly(copy);
        this.SectorSize = sectorSize;
        this.BlockSize = blockSize;
        this.TotalBytes = totalBytes;
    }

    /// <summary>Gets the unique registry name.</summary>
    /// <value>The name passed to the constructor, such as <c>Apple 140K</c> or <c>Linear(2048)</c>.</value>
    public string Name { get; }

    /// <summary>Gets the physical shape.</summary>
    /// <value>The form factor.</value>
    public MediaFormFactor FormFactor { get; }

    /// <summary>Gets the on-disk encoding.</summary>
    /// <value>The encoding. <see cref="MediaEncoding.Gcr53"/> has no codec.</value>
    public MediaEncoding Encoding { get; }

    /// <summary>Gets the number of sides.</summary>
    /// <value>A positive side count.</value>
    public int Sides { get; }

    /// <summary>Gets the number of cylinders.</summary>
    /// <value>A positive cylinder count equal to the coverage of <see cref="Zones"/>.</value>
    public int Cylinders { get; }

    /// <summary>Gets the density bands, in cylinder order, starting at cylinder 0.</summary>
    /// <value>At least one zone. A read-only view, not the backing array.</value>
    public IReadOnlyList<MediaZone> Zones => this.zones;

    /// <summary>Gets the physical sector size, in bytes.</summary>
    /// <value>256 for 5.25" GCR, 512 for 3.5" GCR, MFM, and linear volumes.</value>
    public int SectorSize { get; }

    /// <summary>Gets the logical block size, in bytes.</summary>
    /// <value><see cref="LogicalBlockSize"/> (512).</value>
    public int BlockSize { get; }

    /// <summary>Gets the decoded user-data length, in bytes.</summary>
    /// <value>The sum across zones of cylinders × sides × sectors × <see cref="SectorSize"/>.</value>
    public long TotalBytes { get; }

    /// <summary>Gets the number of whole logical blocks in <see cref="TotalBytes"/>.</summary>
    /// <value>
    /// <see cref="TotalBytes"/> divided by <see cref="BlockSize"/>. A trailing partial block is excluded
    /// when <see cref="IsBlockAligned"/> is <see langword="false"/>.
    /// </value>
    public int BlockCount => checked((int)(this.TotalBytes / this.BlockSize));

    /// <summary>Gets a value indicating whether <see cref="TotalBytes"/> is a multiple of <see cref="BlockSize"/>.</summary>
    /// <value><see langword="false"/> for 13-sector GCR, which is 256 bytes past a whole number of blocks.</value>
    public bool IsBlockAligned => this.TotalBytes % this.BlockSize == 0;

    /// <summary>
    /// Returns the 5.25" nibble view of an Apple 16-sector format.
    /// </summary>
    /// <param name="sectorOrder">DOS 3.3 or ProDOS order of the sector image. The physical zone is the same either way.</param>
    /// <returns>A <see cref="DiskGeometry"/> with this format's cylinder count, 16 sectors, and 256-byte sectors.</returns>
    /// <exception cref="InvalidOperationException">This format is not a single-zone 5.25" <see cref="MediaEncoding.Gcr62"/> disk.</exception>
    public DiskGeometry ToDiskGeometry(SectorOrder sectorOrder)
    {
        if (this.FormFactor != MediaFormFactor.Floppy525 || this.Encoding != MediaEncoding.Gcr62 || this.zones.Count != 1)
        {
            throw new InvalidOperationException($"{this.Name} has no 5.25\" 16-sector geometry.");
        }

        return new DiskGeometry(this.Cylinders, this.zones[0].SectorsPerTrack, this.SectorSize, sectorOrder);
    }
}