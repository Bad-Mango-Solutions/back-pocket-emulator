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

        // $EA is our unused-space fill (NOP), not a ROM dump.
        Array.Fill(image, NopOpcode);

        byte page = (byte)(0xC0 | slot);
        byte unit = (byte)(slot << 4);

        // $00-$07: published ProDOS/SmartPort ID bytes at odd offsets: $Cn01=$20,
        // $Cn03=$00, $Cn05=$03, $Cn07=$00. These public identification bytes are
        // not copied firmware; the four instructions are LDA #$20, LDY #$00,
        // LDX #$03, and CMP #$00.
        image[0x00] = 0xA9;
        image[0x01] = 0x20;
        image[0x02] = 0xA0;
        image[0x03] = 0x00;
        image[0x04] = 0xA2;
        image[0x05] = 0x03;
        image[0x06] = 0xC9;
        image[0x07] = 0x00;

        // $08-$0A: JMP $Cn10 into this slot's boot stub (page is $C0 | slot).
        image[0x08] = 0x4C;
        image[0x09] = 0x10;
        image[0x0A] = page;

        // $0B-$0F: padding, filled with NOP ($EA) by the unused-space initialization.

        // $10-$2F: our boot stub. Set ProDOS zero page $42-$47 for a read of unit
        // slot << 4 at buffer $0800 and block 0, call $Cn80, and branch to STP on failure.
        // Success loads X from $43 and JMPs to $0801.
        // $10-$17: LDA #$01 and STA $42 select read; LDA #unit and STA $43 select the unit.
        image[0x10] = 0xA9;
        image[0x11] = 0x01;
        image[0x12] = 0x85;
        image[0x13] = 0x42;
        image[0x14] = 0xA9;
        image[0x15] = unit;
        image[0x16] = 0x85;
        image[0x17] = 0x43;

        // $18-$1F: clear block bytes $46-$47 and the buffer/low block byte $44,
        // establishing block zero and the low byte of $0800.
        image[0x18] = 0xA9;
        image[0x19] = 0x00;
        image[0x1A] = 0x85;
        image[0x1B] = 0x44;
        image[0x1C] = 0x85;
        image[0x1D] = 0x46;
        image[0x1E] = 0x85;
        image[0x1F] = 0x47;

        // $20-$28: set buffer high byte $45 to $08, then JSR $Cn80.
        image[0x20] = 0xA9;
        image[0x21] = 0x08;
        image[0x22] = 0x85;
        image[0x23] = 0x45;
        image[0x24] = 0xA9;
        image[0x25] = 0x01;
        image[0x26] = 0x20;
        image[0x27] = 0x80;
        image[0x28] = page;

        // $29-$2F: BCS $30 branches to the boot-failure path; success loads
        // LDX $43 and JMP $0801.
        image[0x29] = 0xB0;
        image[0x2A] = 0x05;
        image[0x2B] = 0xA6;
        image[0x2C] = 0x43;
        image[0x2D] = 0x4C;
        image[0x2E] = 0x01;
        image[0x2F] = 0x08;

        // $30-$3E, $80, and $83: boot-failure path and STP sentinels for the ProDOS entry,
        // and the SmartPort entry. The host trap handles these entries; these
        // bytes are not Apple driver firmware.
        // Boot failure checks whether $00/$01 still points at this slot's $Cn00.
        // If so, this is scan-initiated entry and the card gives up via JMP $FABA.
        // Otherwise (PR#n, IN#n, direct jump), restore the I/O hooks and return to BASIC.
        image[0x30] = 0xA5; // LDA $01
        image[0x31] = 0x01;
        image[0x32] = 0xC9; // CMP #page
        image[0x33] = page;
        image[0x34] = 0xD0; // BNE $3E
        image[0x35] = 0x08;
        image[0x36] = 0xA5; // LDA $00
        image[0x37] = 0x00;
        image[0x38] = 0xD0; // BNE $3E
        image[0x39] = 0x04;
        image[0x3A] = 0x4C; // JMP $FABA
        image[0x3B] = 0xBA;
        image[0x3C] = 0xFA;
        image[0x3E] = 0x20; // JSR $FE93 (SETVID)
        image[0x3F] = 0x93;
        image[0x40] = 0xFE;
        image[0x41] = 0x20; // JSR $FE89 (SETKBD)
        image[0x42] = 0x89;
        image[0x43] = 0xFE;
        image[0x44] = 0x20; // JSR $FB39 (SETTXT)
        image[0x45] = 0x39;
        image[0x46] = 0xFB;
        image[0x47] = 0x20; // JSR $FC58 (HOME)
        image[0x48] = 0x58;
        image[0x49] = 0xFC;
        image[0x4A] = 0x4C; // JMP $E000 (BASIC cold start)
        image[0x4B] = 0x00;
        image[0x4C] = 0xE0;
        image[0x80] = StpOpcode;
        image[0x83] = StpOpcode;

        // $FB and $FE-$FF: published SmartPort ID type, status, and entry offset.
        // $FB uses Figure 7-1: bit 7 set for extended calls, SCSI and RAM-card bits clear.
        // ProDOS 8 Technical Reference §6.3.1: $CnFC/$CnFD are the total block count.
        // These bytes are always $0000, so callers must query STATUS for the block count.
        // That matches Apple's SmartPort controllers.
        // $FE encodes the unit count and removable bits; $FF is the ProDOS entry offset ($80).
        int volumeCountMinusOne = Math.Min(unitCount, 4) - 1;
        image[0xFB] = 0x80;
        image[0xFC] = 0x00;
        image[0xFD] = 0x00;
        image[0xFE] = (byte)(0x0F | (volumeCountMinusOne << 4) | (anyRemovable ? 0x80 : 0));
        image[0xFF] = 0x80;
        return image;
    }
}