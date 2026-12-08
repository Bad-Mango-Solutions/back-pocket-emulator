// <copyright file="Floppy525UnitPolicyTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Tests;

using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Storage.Media;

/// <summary>
/// Offered and active results for the DrivePort <c>auto</c> rows that are not Apple 16-sector DOS or ProDOS order.
/// </summary>
[TestFixture]
public sealed class Floppy525UnitPolicyTests
{
    /// <summary>
    /// Apple 13-sector stays on the pre-sector block resolution and does not offer sector.
    /// </summary>
    [Test]
    public void ResolveMountedMode_Auto13Sector_StaysOfferedAndActiveBlock()
    {
        var geometry = new DiskGeometry(35, 13, 256, SectorOrder.Dos33);
        Floppy525MountResolution withTrack = Resolve(true, true, MediaFormats.Apple13Sector, geometry, p5aOverride: false);
        Floppy525MountResolution blockOnly = Resolve(false, true, MediaFormats.Apple13Sector, geometry, p5aOverride: false);

        Assert.Multiple(() =>
        {
            Assert.That(withTrack.OfferedMode, Is.EqualTo(Floppy525Mode.Block));
            Assert.That(withTrack.ActiveMode, Is.EqualTo(Floppy525Mode.Block));
            Assert.That(blockOnly.OfferedMode, Is.EqualTo(Floppy525Mode.Block));
            Assert.That(blockOnly.ActiveMode, Is.EqualTo(Floppy525Mode.Block));
        });
    }

    /// <summary>
    /// 5.25&quot; PC MFM formats offer and activate block.
    /// </summary>
    [Test]
    public void ResolveMountedMode_AutoPcMfm_OffersAndActivatesBlock()
    {
        MediaFormat[] formats =
        [
            MediaFormats.Pc160K,
            MediaFormats.Pc180K,
            MediaFormats.Pc320K,
            MediaFormats.Pc360K,
            MediaFormats.Pc1200K,
        ];

        Assert.Multiple(() =>
        {
            foreach (MediaFormat format in formats)
            {
                Floppy525MountResolution resolved = Resolve(false, true, format, geometry: null, p5aOverride: false);
                Assert.That(resolved.OfferedMode, Is.EqualTo(Floppy525Mode.Block), format.Name);
                Assert.That(resolved.ActiveMode, Is.EqualTo(Floppy525Mode.Block), format.Name);
            }
        });
    }

    /// <summary>
    /// A track view with no block view offers and activates nibble.
    /// </summary>
    [Test]
    public void ResolveMountedMode_AutoTrackViewOnly_OffersAndActivatesNibble()
    {
        Floppy525MountResolution nib = Resolve(true, false, mediaFormat: null, DiskGeometry.Standard525Dos, p5aOverride: false);
        Floppy525MountResolution woz = Resolve(true, false, mediaFormat: null, geometry: null, p5aOverride: false);
        Floppy525MountResolution dosGeometryWithoutSectorImage = Resolve(
            true,
            false,
            MediaFormats.Apple140K,
            DiskGeometry.Standard525Dos,
            p5aOverride: false);

        Assert.Multiple(() =>
        {
            Assert.That(nib.OfferedMode, Is.EqualTo(Floppy525Mode.Nibble));
            Assert.That(nib.ActiveMode, Is.EqualTo(Floppy525Mode.Nibble));
            Assert.That(woz.OfferedMode, Is.EqualTo(Floppy525Mode.Nibble));
            Assert.That(woz.ActiveMode, Is.EqualTo(Floppy525Mode.Nibble));
            Assert.That(dosGeometryWithoutSectorImage.OfferedMode, Is.EqualTo(Floppy525Mode.Nibble));
            Assert.That(dosGeometryWithoutSectorImage.ActiveMode, Is.EqualTo(Floppy525Mode.Nibble));
        });
    }

    /// <summary>
    /// A P5A boot ROM forces nibble for either sector order and rejects a sector declaration.
    /// </summary>
    [Test]
    public void ResolveMountedMode_AutoP5aOverride_OffersAndActivatesNibble()
    {
        Floppy525MountResolution dos = Resolve(true, true, MediaFormats.Apple140K, DiskGeometry.Standard525Dos, p5aOverride: true);
        Floppy525MountResolution prodos = Resolve(true, true, MediaFormats.Apple140K, DiskGeometry.Standard525ProDos, p5aOverride: true);
        DriveDeclaration sector = Declaration(Floppy525Mode.Sector);

        Assert.Multiple(() =>
        {
            Assert.That(dos.OfferedMode, Is.EqualTo(Floppy525Mode.Nibble));
            Assert.That(dos.ActiveMode, Is.EqualTo(Floppy525Mode.Nibble));
            Assert.That(prodos.OfferedMode, Is.EqualTo(Floppy525Mode.Nibble));
            Assert.That(prodos.ActiveMode, Is.EqualTo(Floppy525Mode.Nibble));
            Assert.That(
                () => Floppy525UnitPolicy.ResolveMountedMode(
                    sector,
                    hasTrackView: true,
                    hasBlockView: true,
                    MediaFormats.Apple140K,
                    DiskGeometry.Standard525Dos,
                    p5aOverride: true,
                    slot: 6,
                    cardType: "driveport",
                    imagePath: "library://disks/sample"),
                Throws.TypeOf<InvalidOperationException>().With.Message.Contains("mode 'sector' is not allowed"));
        });
    }

    private static Floppy525MountResolution Resolve(
        bool hasTrackView,
        bool hasBlockView,
        MediaFormat? mediaFormat,
        DiskGeometry? geometry,
        bool p5aOverride)
        => Floppy525UnitPolicy.ResolveMountedMode(
            Declaration(Floppy525Mode.Auto),
            hasTrackView,
            hasBlockView,
            mediaFormat,
            geometry,
            p5aOverride,
            slot: 6,
            cardType: "driveport",
            imagePath: "library://disks/sample");

    private static DriveDeclaration Declaration(Floppy525Mode mode)
        => new(1, VolumeKind.Floppy525, VolumeBacking.Image, null, null, null, true, false, mode);
}