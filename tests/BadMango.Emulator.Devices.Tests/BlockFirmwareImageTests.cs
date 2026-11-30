// <copyright file="BlockFirmwareImageTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

/// <summary>
/// Tests the clean-room block-device firmware generator.
/// </summary>
[TestFixture]
public class BlockFirmwareImageTests
{
    /// <summary>
    /// Verifies the slot 7 non-removable firmware image.
    /// </summary>
    [Test]
    public void Create_Slot7OneUnitNotRemovable_MatchesCleanRoomListing()
    {
        byte[] image = BlockFirmwareImage.Create(7, 1, false);

        Assert.Multiple(() =>
        {
            Assert.That(image, Has.Length.EqualTo(256));
            Assert.That(image[0x01], Is.EqualTo(0x20));
            Assert.That(image[0x03], Is.EqualTo(0x00));
            Assert.That(image[0x05], Is.EqualTo(0x03));
            Assert.That(image[0x07], Is.EqualTo(0x00));
            Assert.That(image[0xFB], Is.EqualTo(0x80));
            Assert.That(image[0xFF], Is.EqualTo(0x80));
            Assert.That(image[0xFE], Is.EqualTo(0x0F));
            Assert.That(image[0x30], Is.EqualTo(0xDB));
            Assert.That(image[0x80], Is.EqualTo(0xDB));
            Assert.That(image[0x83], Is.EqualTo(0xDB));
            Assert.That(image[0x0A], Is.EqualTo(0xC7));
            Assert.That(image[0x28], Is.EqualTo(0xC7));
            Assert.That(image[0x2B], Is.EqualTo(0xA2));
            Assert.That(image[0x2C], Is.EqualTo(0x70));
            Assert.That(image[0x2D], Is.EqualTo(0x4C));
            Assert.That(image[0x2E], Is.EqualTo(0x01));
            Assert.That(image[0x2F], Is.EqualTo(0x08));
        });
    }

    /// <summary>
    /// Verifies the slot 5 firmware image.
    /// </summary>
    [Test]
    public void Create_Slot5OneUnitNotRemovable_PatchesSlotAndUnit()
    {
        byte[] image = BlockFirmwareImage.Create(5, 1, false);

        Assert.Multiple(() =>
        {
            Assert.That(image[0x0A], Is.EqualTo(0xC5));
            Assert.That(image[0x28], Is.EqualTo(0xC5));
            Assert.That(image[0x2C], Is.EqualTo(0x50));
            Assert.That(image[0xFB], Is.EqualTo(0x80));
            Assert.That(image[0xFF], Is.EqualTo(0x80));
            Assert.That(image[0xFE], Is.EqualTo(0x0F));
        });
    }

    /// <summary>
    /// Verifies the removable one-unit form.
    /// </summary>
    [Test]
    public void Create_OneRemovableUnit_UsesEightF()
    {
        byte[] image = BlockFirmwareImage.Create(7, 1, true);

        Assert.Multiple(() =>
        {
            Assert.That(image[0xFB], Is.EqualTo(0x80));
            Assert.That(image[0xFE], Is.EqualTo(0x8F));
        });
    }
}