// <copyright file="BlockFirmwareImage.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Generates a clean-room slot firmware image for block devices.
/// </summary>
public static class BlockFirmwareImage
{
    private const byte StpOpcode = 0xDB;
    private const byte NopOpcode = 0xEA;

    /// <summary>
    /// Creates a 256-byte slot firmware image.
    /// </summary>
    /// <param name="slot">The expansion slot number.</param>
    /// <param name="unitCount">The number of units exposed by the card.</param>
    /// <param name="anyRemovable">Whether any unit is removable.</param>
    /// <returns>The generated firmware image.</returns>
    public static byte[] Create(int slot, int unitCount, bool anyRemovable)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(slot, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(slot, 7);
        ArgumentOutOfRangeException.ThrowIfLessThan(unitCount, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(unitCount, 15);

        byte[] image = new byte[256];
        Array.Fill(image, NopOpcode);

        byte page = (byte)(0xC0 | slot);
        byte unit = (byte)(slot << 4);

        image[0x00] = 0xA9;
        image[0x01] = 0x20;
        image[0x02] = 0xA0;
        image[0x03] = 0x00;
        image[0x04] = 0xA2;
        image[0x05] = 0x03;
        image[0x06] = 0xC9;
        image[0x07] = 0x00;
        image[0x08] = 0x4C;
        image[0x09] = 0x10;
        image[0x0A] = page;

        image[0x10] = 0xA9;
        image[0x11] = 0x01;
        image[0x12] = 0x85;
        image[0x13] = 0x42;
        image[0x14] = 0xA9;
        image[0x15] = unit;
        image[0x16] = 0x85;
        image[0x17] = 0x43;
        image[0x18] = 0xA9;
        image[0x19] = 0x00;
        image[0x1A] = 0x85;
        image[0x1B] = 0x44;
        image[0x1C] = 0x85;
        image[0x1D] = 0x46;
        image[0x1E] = 0x85;
        image[0x1F] = 0x47;
        image[0x20] = 0xA9;
        image[0x21] = 0x08;
        image[0x22] = 0x85;
        image[0x23] = 0x45;
        image[0x24] = 0xA9;
        image[0x25] = 0x01;
        image[0x26] = 0x20;
        image[0x27] = 0x80;
        image[0x28] = page;
        image[0x29] = 0xB0;
        image[0x2A] = 0x05;
        image[0x2B] = 0xA2;
        image[0x2C] = unit;
        image[0x2D] = 0x4C;
        image[0x2E] = 0x01;
        image[0x2F] = 0x08;
        image[0x30] = StpOpcode;
        image[0x80] = StpOpcode;
        image[0x83] = StpOpcode;
        int volumeCountMinusOne = Math.Min(unitCount, 4) - 1;
        image[0xFE] = (byte)(0x0F | (volumeCountMinusOne << 4) | (anyRemovable ? 0x80 : 0));
        image[0xFF] = 0x80;
        return image;
    }
}