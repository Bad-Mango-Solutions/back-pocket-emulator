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
            Assert.That(image[0xFC], Is.EqualTo(0x00));
            Assert.That(image[0xFD], Is.EqualTo(0x00));
            Assert.That(image[0xFF], Is.EqualTo(0x80));
            Assert.That(image[0xFE], Is.EqualTo(0x0F));
            Assert.That(image[0x30], Is.EqualTo(0xA5));
            Assert.That(image[0x32], Is.EqualTo(0xC9));
            Assert.That(image[0x33], Is.EqualTo(0xC7));
            Assert.That(image[0x3A], Is.EqualTo(0x4C));
            Assert.That(image[0x3B], Is.EqualTo(0xBA));
            Assert.That(image[0x3C], Is.EqualTo(0xFA));
            Assert.That(image[BlockFirmwareImage.NonScanFailureOffset], Is.EqualTo(0xAD));
            Assert.That(image[BlockFirmwareImage.NonScanFailureOffset + 1], Is.EqualTo(0xF3));
            Assert.That(image[BlockFirmwareImage.NonScanFailureOffset + 2], Is.EqualTo(0x03));
            Assert.That(image[BlockFirmwareImage.NonScanFailureOffset + 3], Is.EqualTo(0x49));
            Assert.That(image[BlockFirmwareImage.NonScanFailureOffset + 4], Is.EqualTo(0x5A));
            Assert.That(image[BlockFirmwareImage.NonScanFailureOffset + 5], Is.EqualTo(0x8D));
            Assert.That(image[BlockFirmwareImage.NonScanFailureOffset + 6], Is.EqualTo(0xF4));
            Assert.That(image[BlockFirmwareImage.NonScanFailureOffset + 7], Is.EqualTo(0x03));
            Assert.That(image[BlockFirmwareImage.NonScanFailureOffset + 8], Is.EqualTo(0x6C));
            Assert.That(image[BlockFirmwareImage.NonScanFailureOffset + 9], Is.EqualTo(0xFC));
            Assert.That(image[BlockFirmwareImage.NonScanFailureOffset + 10], Is.EqualTo(0xFF));
            Assert.That(image[0x49], Is.EqualTo(0xEA));
            Assert.That(image[0x5C], Is.EqualTo(0xEA));
            Assert.That(image[BlockFirmwareImage.RebootFallbackOffset], Is.EqualTo(0x20));
            Assert.That(image[BlockFirmwareImage.RebootFallbackOffset + 1], Is.EqualTo(0x93));
            Assert.That(image[BlockFirmwareImage.RebootFallbackOffset + 2], Is.EqualTo(0xFE));
            Assert.That(image[BlockFirmwareImage.RebootFallbackOffset + 3], Is.EqualTo(0x20));
            Assert.That(image[BlockFirmwareImage.RebootFallbackOffset + 4], Is.EqualTo(0x89));
            Assert.That(image[BlockFirmwareImage.RebootFallbackOffset + 5], Is.EqualTo(0xFE));
            Assert.That(image[BlockFirmwareImage.RebootFallbackOffset + 6], Is.EqualTo(0x20));
            Assert.That(image[BlockFirmwareImage.RebootFallbackOffset + 7], Is.EqualTo(0x39));
            Assert.That(image[BlockFirmwareImage.RebootFallbackOffset + 8], Is.EqualTo(0xFB));
            Assert.That(image[BlockFirmwareImage.RebootFallbackOffset + 9], Is.EqualTo(0x20));
            Assert.That(image[BlockFirmwareImage.RebootFallbackOffset + 10], Is.EqualTo(0x58));
            Assert.That(image[BlockFirmwareImage.RebootFallbackOffset + 11], Is.EqualTo(0xFC));
            Assert.That(image[BlockFirmwareImage.RebootFallbackOffset + 12], Is.EqualTo(0x4C));
            Assert.That(image[BlockFirmwareImage.RebootFallbackOffset + 13], Is.EqualTo(0x03));
            Assert.That(image[BlockFirmwareImage.RebootFallbackOffset + 14], Is.EqualTo(0xE0));
            Assert.That(image[0x80], Is.EqualTo(0xDB));
            Assert.That(image[0x83], Is.EqualTo(0xDB));
            Assert.That(image[0x0A], Is.EqualTo(0xC7));
            Assert.That(image[0x28], Is.EqualTo(0xC7));
            Assert.That(image[0x2B], Is.EqualTo(0xA6));
            Assert.That(image[0x2C], Is.EqualTo(0x43));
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
            Assert.That(image[0x2B], Is.EqualTo(0xA6));
            Assert.That(image[0x2C], Is.EqualTo(0x43));
            Assert.That(image[0x33], Is.EqualTo(0xC5));
            Assert.That(image[0xFB], Is.EqualTo(0x80));
            Assert.That(image[0xFC], Is.EqualTo(0x00));
            Assert.That(image[0xFD], Is.EqualTo(0x00));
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
            Assert.That(image[0xFC], Is.EqualTo(0x00));
            Assert.That(image[0xFD], Is.EqualTo(0x00));
            Assert.That(image[0xFF], Is.EqualTo(0x80));
        });
    }

    /// <summary>
    /// Verifies $FB stays $80 for several units, whether or not any unit is removable.
    /// </summary>
    [Test]
    public void Create_MultipleUnits_KeepsExtendedIdType()
    {
        byte[] slot7Fixed = BlockFirmwareImage.Create(7, 2, false);
        byte[] slot7Removable = BlockFirmwareImage.Create(7, 3, true);
        byte[] slot5Fixed = BlockFirmwareImage.Create(5, 4, false);
        byte[] slot5Removable = BlockFirmwareImage.Create(5, 2, true);

        Assert.Multiple(() =>
        {
            Assert.That(slot7Fixed[0xFB], Is.EqualTo(0x80));
            Assert.That(slot7Fixed[0xFE], Is.EqualTo(0x1F));
            Assert.That(slot7Fixed[0xFF], Is.EqualTo(0x80));
            Assert.That(slot7Fixed[0xFC], Is.EqualTo(0x00));
            Assert.That(slot7Fixed[0xFD], Is.EqualTo(0x00));
            Assert.That(slot7Removable[0xFB], Is.EqualTo(0x80));
            Assert.That(slot7Removable[0xFE], Is.EqualTo(0xAF));
            Assert.That(slot5Fixed[0xFB], Is.EqualTo(0x80));
            Assert.That(slot5Fixed[0xFE], Is.EqualTo(0x3F));
            Assert.That(slot5Fixed[0x0A], Is.EqualTo(0xC5));
            Assert.That(slot5Removable[0xFB], Is.EqualTo(0x80));
            Assert.That(slot5Removable[0xFE], Is.EqualTo(0x9F));
        });
    }
}