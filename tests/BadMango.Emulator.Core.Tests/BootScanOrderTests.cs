// <copyright file="BootScanOrderTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Tests;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Core.Configuration;

/// <summary>
/// Tests <see cref="BootScanOrder"/> ranking behavior.
/// </summary>
[TestFixture]
public sealed class BootScanOrderTests
{
    /// <summary>
    /// Verifies PocketDrive ranks in the same scan-boot bucket as HardDisk.
    /// </summary>
    [Test]
    public void Rank_PocketDrive_MatchesHardDisk()
    {
        Assert.That(BootScanOrder.Rank(VolumeKind.PocketDrive), Is.EqualTo(BootScanOrder.Rank(VolumeKind.HardDisk)));
    }
}