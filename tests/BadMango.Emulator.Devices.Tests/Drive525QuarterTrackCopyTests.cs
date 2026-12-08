// <copyright file="Drive525QuarterTrackCopyTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using BadMango.Emulator.Storage.Gcr;
using BadMango.Emulator.Storage.Media;

using Serilog;

/// <summary>
/// Tests that a quarter-track copy uses the drive cache.
/// </summary>
[TestFixture]
public sealed class Drive525QuarterTrackCopyTests
{
    /// <summary>
    /// Verifies an unflushed write is copied instead of the bytes still on the medium.
    /// </summary>
    [Test]
    public void TryCopyQuarterTrack_ReturnsDirtyCacheInsteadOfMedia()
    {
        var media = new MutableTrackMedia();
        media.Fill(0xAA);
        using var logger = new LoggerConfiguration().CreateLogger();
        var drive = new Drive525(0, logger, static _ => { }, static (_, _, _) => { });
        drive.Media = media;
        drive.SetWriteRequest(true);
        drive.WriteData(0x96, now: null);
        int readsAfterLoad = media.ReadCount;
        media.Fill(0x55);

        byte[] copy = new byte[media.OptimalTrackLength];
        bool copied = drive.TryCopyQuarterTrack(0, copy);

        Assert.Multiple(() =>
        {
            Assert.That(copied, Is.True);
            Assert.That(drive.IsTrackDirty, Is.True);
            Assert.That(media.ReadCount, Is.EqualTo(readsAfterLoad));
            Assert.That(copy[0], Is.EqualTo(0x96));
            Assert.That(copy[1], Is.EqualTo(0xAA));
        });
    }

    /// <summary>
    /// Verifies a different quarter-track is loaded through the cache after the dirty track is committed.
    /// </summary>
    [Test]
    public void TryCopyQuarterTrack_DifferentQuarterTrackReloadsThroughTheCache()
    {
        var media = new MutableTrackMedia();
        media.Fill(0xAA);
        using var logger = new LoggerConfiguration().CreateLogger();
        var drive = new Drive525(0, logger, static _ => { }, static (_, _, _) => { });
        drive.Media = media;
        drive.SetWriteRequest(true);
        drive.WriteData(0x96, now: null);
        media.Fill(0x55);

        byte[] copy = new byte[media.OptimalTrackLength];
        bool copied = drive.TryCopyQuarterTrack(4, copy);

        Assert.Multiple(() =>
        {
            Assert.That(copied, Is.True);
            Assert.That(media.ReadCount, Is.EqualTo(2));
            Assert.That(copy[0], Is.EqualTo(0x96));
            Assert.That(media.LastWrittenQuarterTrack, Is.EqualTo(0));
            Assert.That(media.LastWritten[0], Is.EqualTo(0x96));
        });
    }

    /// <summary>
    /// The sector path treats only quarter-track <c>track * 4</c> as that whole track.
    /// </summary>
    [Test]
    public void IsTrackCached_MatchesOnlyTheOnAxisQuarterTrack()
    {
        var media = new MutableTrackMedia();
        using var logger = new LoggerConfiguration().CreateLogger();
        var drive = new Drive525(0, logger, static _ => { }, static (_, _, _) => { });
        drive.Media = media;
        byte[] copy = new byte[media.OptimalTrackLength];

        Assert.That(drive.TryCopyQuarterTrack(0, copy), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(drive.IsTrackCached(0), Is.True);
            Assert.That(drive.IsTrackCached(1), Is.False);
        });

        Assert.That(drive.TryCopyQuarterTrack(1, copy), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(drive.IsTrackCached(0), Is.False);
            Assert.That(drive.QuarterTrack, Is.EqualTo(1));
        });

        Assert.That(drive.TryCopyQuarterTrack(4, copy), Is.True);
        Assert.That(drive.IsTrackCached(1), Is.True);
        Assert.That(drive.TryCopyQuarterTrack(5, copy), Is.True);
        Assert.That(drive.IsTrackCached(1), Is.False);
    }

    private sealed class MutableTrackMedia : I525Media
    {
        private readonly byte[] track = new byte[GcrEncoder.StandardTrackLength];

        public DiskGeometry Geometry => DiskGeometry.Standard525Dos;

        public int OptimalTrackLength => this.track.Length;

        public bool IsReadOnly => false;

        public int ReadCount { get; private set; }

        public int LastWrittenQuarterTrack { get; private set; } = -1;

        public byte[] LastWritten { get; } = new byte[GcrEncoder.StandardTrackLength];

        public void Fill(byte value) => this.track.AsSpan().Fill(value);

        public void ReadTrack(int quarterTrack, Span<byte> destination)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(quarterTrack);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(quarterTrack, this.Geometry.QuarterTrackCount);
            if (destination.Length != this.track.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(destination), $"Destination must be exactly {this.track.Length} bytes.");
            }

            this.ReadCount++;
            this.track.CopyTo(destination);
        }

        public void WriteTrack(int quarterTrack, ReadOnlySpan<byte> source)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(quarterTrack);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(quarterTrack, this.Geometry.QuarterTrackCount);
            if (source.Length != this.track.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(source), $"Source must be exactly {this.track.Length} bytes.");
            }

            source.CopyTo(this.track);
            source.CopyTo(this.LastWritten);
            this.LastWrittenQuarterTrack = quarterTrack;
        }

        public void Flush()
        {
        }
    }
}