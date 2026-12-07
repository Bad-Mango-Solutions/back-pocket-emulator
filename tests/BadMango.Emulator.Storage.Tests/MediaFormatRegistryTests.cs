// <copyright file="MediaFormatRegistryTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Storage.Tests;

/// <summary>
/// The <see cref="MediaFormat"/> registry: block counts, byte lengths, lookups, and the compatibility-list snapshot.
/// </summary>
[TestFixture]
public class MediaFormatRegistryTests
{
    private const long AmbiguousBytes = 40 * 16 * 256;

    private static readonly Expected[] Rows =
    [
        new("Apple 140K", MediaFormFactor.Floppy525, MediaEncoding.Gcr62, 1, 35, 256, 280, 143360, true, [(0, 35, 16)]),
        new("Apple 147K", MediaFormFactor.Floppy525, MediaEncoding.Gcr62, 1, 36, 256, 288, 147456, true, [(0, 36, 16)]),
        new("Apple 160K", MediaFormFactor.Floppy525, MediaEncoding.Gcr62, 1, 40, 256, 320, AmbiguousBytes, true, [(0, 40, 16)]),
        new("Apple 13-sector", MediaFormFactor.Floppy525, MediaEncoding.Gcr53, 1, 35, 256, 227, 116480, false, [(0, 35, 13)]),
        new("Apple 400K", MediaFormFactor.Floppy35, MediaEncoding.Gcr35, 1, 80, 512, 800, 409600, true, [(0, 16, 12), (16, 16, 11), (32, 16, 10), (48, 16, 9), (64, 16, 8)]),
        new("Apple 800K", MediaFormFactor.Floppy35, MediaEncoding.Gcr35, 2, 80, 512, 1600, 819200, true, [(0, 16, 12), (16, 16, 11), (32, 16, 10), (48, 16, 9), (64, 16, 8)]),
        new("PC 720K", MediaFormFactor.Floppy35, MediaEncoding.Mfm, 2, 80, 512, 1440, 737280, true, [(0, 80, 9)]),
        new("PC 1.44MB", MediaFormFactor.Floppy35, MediaEncoding.Mfm, 2, 80, 512, 2880, 1474560, true, [(0, 80, 18)]),
        new("PC 160K", MediaFormFactor.Floppy525, MediaEncoding.Mfm, 1, 40, 512, 320, AmbiguousBytes, true, [(0, 40, 8)]),
        new("PC 180K", MediaFormFactor.Floppy525, MediaEncoding.Mfm, 1, 40, 512, 360, 184320, true, [(0, 40, 9)]),
        new("PC 320K", MediaFormFactor.Floppy525, MediaEncoding.Mfm, 2, 40, 512, 640, 327680, true, [(0, 40, 8)]),
        new("PC 360K", MediaFormFactor.Floppy525, MediaEncoding.Mfm, 2, 40, 512, 720, 368640, true, [(0, 40, 9)]),
        new("PC 1.2MB", MediaFormFactor.Floppy525, MediaEncoding.Mfm, 2, 80, 512, 2400, 1228800, true, [(0, 80, 15)]),
    ];

    /// <summary>Every registered format's blocks, bytes, sides, and zones match the layout formula.</summary>
    [Test]
    public void Registry_ReportsBlocksBytesSidesAndZones()
    {
        Assert.That(MediaFormats.All, Has.Count.EqualTo(Rows.Length));
        Assert.Multiple(() =>
        {
            for (var index = 0; index < Rows.Length; index++)
            {
                Expected expected = Rows[index];
                MediaFormat format = MediaFormats.All[index];
                long bytes = 0;
                var cursor = 0;
                for (var zoneIndex = 0; zoneIndex < format.Zones.Count; zoneIndex++)
                {
                    MediaZone zone = format.Zones[zoneIndex];
                    bytes += (long)zone.CylinderCount * format.Sides * zone.SectorsPerTrack * format.SectorSize;
                    Assert.That(zone.FirstCylinder, Is.EqualTo(cursor), format.Name);
                    cursor += zone.CylinderCount;
                }

                Assert.That(format.Name, Is.EqualTo(expected.Name));
                Assert.That(format.FormFactor, Is.EqualTo(expected.FormFactor), format.Name);
                Assert.That(format.Encoding, Is.EqualTo(expected.Encoding), format.Name);
                Assert.That(format.Sides, Is.EqualTo(expected.Sides), format.Name);
                Assert.That(format.Cylinders, Is.EqualTo(expected.Cylinders), format.Name);
                Assert.That(cursor, Is.EqualTo(format.Cylinders), format.Name);
                Assert.That(format.SectorSize, Is.EqualTo(expected.SectorSize), format.Name);
                Assert.That(format.BlockSize, Is.EqualTo(MediaFormat.LogicalBlockSize), format.Name);
                Assert.That(format.TotalBytes, Is.EqualTo(bytes), format.Name);
                Assert.That(format.TotalBytes, Is.EqualTo(expected.TotalBytes), format.Name);
                Assert.That(format.BlockCount, Is.EqualTo(expected.Blocks), format.Name);
                Assert.That(format.IsBlockAligned, Is.EqualTo(expected.Aligned), format.Name);
                Assert.That(format.Zones.Count, Is.EqualTo(expected.Zones.Length), format.Name);
                for (var zoneIndex = 0; zoneIndex < expected.Zones.Length; zoneIndex++)
                {
                    (int first, int count, int sectors) = expected.Zones[zoneIndex];
                    MediaZone zone = format.Zones[zoneIndex];
                    Assert.That(zone.FirstCylinder, Is.EqualTo(first), format.Name);
                    Assert.That(zone.CylinderCount, Is.EqualTo(count), format.Name);
                    Assert.That(zone.SectorsPerTrack, Is.EqualTo(sectors), format.Name);
                }
            }
        });
    }

    /// <summary>Names resolve case-insensitively, and <c>Linear(n)</c> is not one of the registered formats.</summary>
    [Test]
    public void ByName_FindsRegisteredFormatsAndLinearVolumes()
    {
        MediaFormat linear = MediaFormats.Linear(2048);
        Assert.Multiple(() =>
        {
            Assert.That(MediaFormats.ByName("apple 140k"), Is.SameAs(MediaFormats.Apple140K));
            Assert.That(MediaFormats.ByName("PC 1.2MB"), Is.SameAs(MediaFormats.Pc1200K));
            Assert.That(MediaFormats.ByName("no-such-format"), Is.Null);
            Assert.That(MediaFormats.ByName("Linear(0)"), Is.Null);
            Assert.That(MediaFormats.ByName("Linear(-4)"), Is.Null);
            Assert.That(MediaFormats.ByName(linear.Name)!.BlockCount, Is.EqualTo(2048));
            Assert.That(MediaFormats.ByName(linear.Name)!.FormFactor, Is.EqualTo(MediaFormFactor.Linear));
            Assert.That(MediaFormats.ByName(linear.Name)!.Encoding, Is.EqualTo(MediaEncoding.None));
            Assert.That(MediaFormats.ByName(linear.Name)!.TotalBytes, Is.EqualTo(2048L * MediaFormat.LogicalBlockSize));
            Assert.That(MediaFormats.All.Any(static format => format.FormFactor == MediaFormFactor.Linear), Is.False);
        });
    }

    /// <summary>163,840 bytes is both an Apple 40-track disk and a PC 160K disk. Size alone returns both.</summary>
    [Test]
    public void ByTotalBytes_ReturnsEveryCandidateForAnAmbiguousLength()
    {
        IReadOnlyList<MediaFormat> ambiguous = MediaFormats.ByTotalBytes(AmbiguousBytes);
        Assert.Multiple(() =>
        {
            Assert.That(ambiguous.Select(static match => match.Name), Is.EqualTo(new[] { "Apple 160K", "PC 160K" }));
            Assert.That(MediaFormats.ByBlockCount(MediaFormFactor.Floppy525, 320).Select(static match => match.Name), Is.EqualTo(new[] { "Apple 160K", "PC 160K" }));
            Assert.That(MediaFormats.ByBlockCount(MediaFormFactor.Floppy35, 320), Is.Empty);
            Assert.That(MediaFormats.ByBlockCount(MediaFormFactor.Linear, 320).Single().Name, Is.EqualTo("Linear(320)"));
            Assert.That(MediaFormats.ByTotalBytes(MediaFormats.Linear(320).TotalBytes).Any(static match => match.FormFactor == MediaFormFactor.Linear), Is.False);
            Assert.That(MediaFormats.ResolveBlockCount(320), Is.Null);
            Assert.That(MediaFormats.ResolveBlockCount(280), Is.SameAs(MediaFormats.Apple140K));
            Assert.That(MediaFormats.ResolveBlockCount(2048)!.Name, Is.EqualTo("Linear(2048)"));
            Assert.That(MediaFormats.ResolveGcr62(35), Is.SameAs(MediaFormats.Apple140K));
            Assert.That(MediaFormats.ResolveGcr62(40), Is.SameAs(MediaFormats.Apple160K));
            Assert.That(MediaFormats.ResolveGcr62(100), Is.Null);
            Assert.That(MediaFormats.ByTotalBytes(116480).Single(), Is.SameAs(MediaFormats.Apple13Sector));
            Assert.That(MediaFormats.ByBlockCount(MediaFormFactor.Floppy525, 227), Is.Empty);
        });
    }

    /// <summary>Other byte lengths match one registered format.</summary>
    [Test]
    public void ByTotalBytes_IsUniqueExceptFor163840()
    {
        Assert.Multiple(() =>
        {
            foreach (MediaFormat format in MediaFormats.All)
            {
                IReadOnlyList<MediaFormat> matches = MediaFormats.ByTotalBytes(format.TotalBytes);
                int expected = format.TotalBytes == AmbiguousBytes ? 2 : 1;
                Assert.That(matches, Has.Count.EqualTo(expected), format.Name);
            }
        });
    }

    /// <summary>Apple 16-sector formats become the existing 5.25" nibble geometries.</summary>
    [Test]
    public void ToDiskGeometry_MatchesStandardAndExtraTrackPresets()
    {
        Assert.Multiple(() =>
        {
            Assert.That(MediaFormats.Apple140K.ToDiskGeometry(SectorOrder.Dos33), Is.EqualTo(DiskGeometry.Standard525Dos));
            Assert.That(MediaFormats.Apple140K.ToDiskGeometry(SectorOrder.ProDos), Is.EqualTo(DiskGeometry.Standard525ProDos));
            Assert.That(MediaFormats.Apple147K.ToDiskGeometry(SectorOrder.Dos33), Is.EqualTo(DiskGeometry.ExtraTrack525Dos));
            Assert.That(MediaFormats.Apple147K.ToDiskGeometry(SectorOrder.ProDos), Is.EqualTo(DiskGeometry.ExtraTrack525ProDos));
            Assert.That(MediaFormats.Apple160K.ToDiskGeometry(SectorOrder.Dos33), Is.EqualTo(new DiskGeometry(40, 16, 256, SectorOrder.Dos33)));
            Assert.That(Assert.Throws<InvalidOperationException>(() => MediaFormats.Apple800K.ToDiskGeometry(SectorOrder.Dos33)), Is.Not.Null);
            Assert.That(Assert.Throws<InvalidOperationException>(() => MediaFormats.Apple13Sector.ToDiskGeometry(SectorOrder.Dos33)), Is.Not.Null);
            Assert.That(Assert.Throws<InvalidOperationException>(() => MediaFormats.Pc160K.ToDiskGeometry(SectorOrder.Dos33)), Is.Not.Null);
        });
    }

    /// <summary>
    /// <see cref="BlockDriveMediaSizes"/> still answers the same counts and the same display strings.
    /// </summary>
    [Test]
    public void BlockDriveMediaSizes_SnapshotMatchesThePreviousList()
    {
        const string Floppy35 = "800 (400K), 1440 (720K), 1600 (800K), 2880 (1.44MB)";
        const string Floppy525 = "280 (Apple 140K), 288 (Apple 147K), 320 (PC 160K), 360 (PC 180K), 640 (PC 320K), 720 (PC 360K), 1440 (PC 720K), 2400 (PC 1.2MB)";
        Assert.Multiple(() =>
        {
            Assert.That(BlockDriveMediaSizes.Floppy35.ToArray(), Is.EqualTo(new[] { 800, 1440, 1600, 2880 }));
            Assert.That(BlockDriveMediaSizes.Floppy525.ToArray(), Is.EqualTo(new[] { 280, 288, 320, 360, 640, 720, 1440, 2400 }));
            Assert.That(BlockDriveMediaSizes.FormatAllowedSizes("floppy35"), Is.EqualTo(Floppy35));
            Assert.That(BlockDriveMediaSizes.FormatAllowedSizes("Floppy525"), Is.EqualTo(Floppy525));
            Assert.That(BlockDriveMediaSizes.FormatAllowedSizes("hardDisk"), Is.EqualTo("(none)"));
            Assert.That(
                BlockDriveMediaSizes.FormatMiss("floppy35", 280),
                Is.EqualTo($"kind 'floppy35' block count 280 is not an allowed size; allowed sizes: {Floppy35}."));
            Assert.That(
                BlockDriveMediaSizes.FormatMountRejection(7, 1, "floppy35", 2048),
                Is.EqualTo($"Slot 7 unit 1 kind 'floppy35' block count 2048 is not an allowed size; allowed sizes: {Floppy35}."));
            Assert.That(BlockDriveMediaSizes.IsAllowed("floppy525", 320), Is.True);
            Assert.That(Floppy525, Does.Not.Contain("Apple 160K"));
            Assert.That(BlockVolumeLimits.MaxBlocks, Is.EqualTo(65535));
            Assert.That(ProdosLayout.MaxBlockCount, Is.EqualTo(BlockVolumeLimits.MaxBlocks));
            Assert.That(MediaFormat.LogicalBlockSize, Is.EqualTo(BlockDriveMediaSizes.BlockSize));
        });
    }

    /// <summary>The public zone list is not the backing array, so a cast cannot edit the format.</summary>
    [Test]
    public void Zones_RejectsMutation()
    {
        IReadOnlyList<MediaZone> zones = MediaFormats.Apple400K.Zones;
        MediaZone first = zones[0];
        var list = (IList<MediaZone>)zones;
        Assert.Multiple(() =>
        {
            Assert.That(zones, Is.Not.InstanceOf<MediaZone[]>());
            Assert.That(list.IsReadOnly, Is.True);
            Assert.That(() => list[0] = default, Throws.TypeOf<NotSupportedException>());
        });
        Assert.That(MediaFormats.Apple400K.Zones[0], Is.EqualTo(first));
    }

    /// <summary>A gap, an empty zone list, and a non-512 block size are rejected.</summary>
    [Test]
    public void Constructor_RejectsZonesThatDoNotCoverTheCylinders()
    {
        MediaZone[] gapped = [new(0, 10, 16), new(12, 25, 16)];
        Assert.Multiple(() =>
        {
            Assert.That(
                Assert.Throws<ArgumentException>(() => NewFormat(35, gapped, MediaFormat.LogicalBlockSize))!.Message,
                Does.Contain("Zone 1"));
            Assert.That(
                Assert.Throws<ArgumentException>(() => NewFormat(35, [], MediaFormat.LogicalBlockSize)),
                Is.Not.Null);
            Assert.That(
                Assert.Throws<ArgumentOutOfRangeException>(() => NewFormat(35, [new MediaZone(0, 35, 16)], 256)),
                Is.Not.Null);
        });
    }

    private static MediaFormat NewFormat(int cylinders, IReadOnlyList<MediaZone> zones, int blockSize)
        => new("probe", MediaFormFactor.Floppy525, MediaEncoding.Gcr62, 1, cylinders, zones, 256, blockSize);

    private readonly record struct Expected(
        string Name,
        MediaFormFactor FormFactor,
        MediaEncoding Encoding,
        int Sides,
        int Cylinders,
        int SectorSize,
        int Blocks,
        long TotalBytes,
        bool Aligned,
        (int First, int Count, int Sectors)[] Zones);
}