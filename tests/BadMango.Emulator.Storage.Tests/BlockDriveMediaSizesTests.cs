// <copyright file="BlockDriveMediaSizesTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Storage.Tests;

/// <summary>
/// The shared floppy compatibility list is the single source of truth for block counts.
/// </summary>
[TestFixture]
public class BlockDriveMediaSizesTests
{
    private static readonly (string Kind, int Blocks)[] Allowed =
    [
        ("floppy35", 800),
        ("floppy35", 1440),
        ("floppy35", 1600),
        ("floppy35", 2880),
        ("Floppy35", 800),
        ("floppy525", 280),
        ("floppy525", 288),
        ("floppy525", 320),
        ("floppy525", 360),
        ("floppy525", 640),
        ("floppy525", 720),
        ("floppy525", 1440),
        ("floppy525", 2400),
        ("Floppy525", 280),
    ];

    /// <summary>Every listed (kind, blocks) pair is allowed.</summary>
    [Test]
    public void IsAllowed_AcceptsEveryListedPair()
    {
        Assert.Multiple(() =>
        {
            foreach ((string kind, int blocks) in Allowed)
            {
                Assert.That(BlockDriveMediaSizes.IsAllowed(kind, blocks), Is.True, $"{kind} {blocks}");
            }
        });
    }

    /// <summary>A miss names the kind and every allowed size for that kind.</summary>
    [Test]
    public void FormatMiss_NamesKindAndAllowedSizes()
    {
        string floppy35 = BlockDriveMediaSizes.FormatMiss("floppy35", 280);
        string floppy525 = BlockDriveMediaSizes.FormatMiss("Floppy525", 1600);
        string mount = BlockDriveMediaSizes.FormatMountRejection(7, 1, "floppy35", 2048);

        Assert.Multiple(() =>
        {
            Assert.That(BlockDriveMediaSizes.IsAllowed("floppy35", 280), Is.False);
            Assert.That(BlockDriveMediaSizes.IsAllowed("floppy525", 1600), Is.False);
            Assert.That(BlockDriveMediaSizes.IsAllowed("hardDisk", 1600), Is.False);
            Assert.That(BlockDriveMediaSizes.HasCompatibilityList("hardDisk"), Is.False);
            Assert.That(floppy35, Does.Contain("floppy35").And.Contain("280"));
            Assert.That(floppy35, Does.Contain("800").And.Contain("1440").And.Contain("1600").And.Contain("2880"));
            Assert.That(floppy525, Does.Contain("floppy525").And.Contain("1600"));
            Assert.That(floppy525, Does.Contain("280").And.Contain("2400").And.Contain("1440"));
            Assert.That(mount, Does.Contain("Slot 7").And.Contain("unit 1").And.Contain("2048").And.Contain("floppy35"));
        });
    }
}