// <copyright file="BlockFirmwareImage.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Generates a clean-room slot firmware image for block devices.
/// </summary>
public static class BlockFirmwareImage
{
    /// <summary>
    /// Offset of the non-scan boot-failure sequence.
    /// </summary>
    /// <remarks>
    /// <c>LDA $03F3</c> / <c>EOR #$5A</c> / <c>STA $03F4</c> / <c>JMP ($FFFC)</c>.
    /// A call trap may also be registered at this address.
    /// </remarks>
    public const int NonScanFailureOffset = 0x3E;

    /// <summary>
    /// Offset of the reboot-loop fallback stub.
    /// </summary>
    /// <remarks>
    /// The stub turns 80-column off, calls SETVID, SETKBD, SETTXT, HOME, and BELL, prints
    /// <see cref="NoBootMessageOffset"/>, then <c>JMP $E003</c>. It starts at <c>$60</c> so
    /// <c>$Cn5C</c> stays the unused NOP DrivePort traps as its sector reader.
    /// </remarks>
    public const int RebootFallbackOffset = 0x60;

    /// <summary>
    /// Offset of the high-bit <c>NO BOOT VOLUME FOUND</c> string, including the CR and the zero terminator.
    /// </summary>
    public const int NoBootMessageOffset = 0x87;

    /// <summary>
    /// Stored length of <see cref="NoBootMessageOffset"/>, including the CR (<c>$8D</c>) and the zero terminator.
    /// </summary>
    public const int NoBootMessageLength = 22;

    /// <summary>
    /// The largest unit count the firmware generator accepts.
    /// </summary>
    /// <remarks>
    /// The count only feeds the two-bit <c>$CnFE</c> volume count, which is <c>min(unitCount, 4) - 1</c>,
    /// so callers with a higher configured unit pass <see cref="MaxUnitCount"/> instead.
    /// </remarks>
    public const int MaxUnitCount = 15;

    private const string NoBootMessage = "NO BOOT VOLUME FOUND";

    private const byte StpOpcode = 0xDB;
    private const byte NopOpcode = 0xEA;

    /// <summary>
    /// Creates a 256-byte slot firmware image.
    /// </summary>
    /// <param name="slot">The expansion slot number.</param>
    /// <param name="unitCount">The number of units exposed by the card.</param>
    /// <param name="anyRemovable">Whether any unit is removable.</param>
    /// <param name="presentAsDiskII">
    /// Whether the page should identify as a 16-sector Disk II and carry the read loop
    /// ProDOS relocates from <c>$Cn63</c>–<c>$CnEA</c>. Nibble and sector 5.25&quot; units use this.
    /// Block units keep the SmartPort identity.
    /// </param>
    /// <returns>The generated firmware image.</returns>
    public static byte[] Create(int slot, int unitCount, bool anyRemovable, bool presentAsDiskII = false)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(slot, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(slot, 7);
        ArgumentOutOfRangeException.ThrowIfLessThan(unitCount, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(unitCount, MaxUnitCount);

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

        // $10-$2F: fallback 6502 boot stub for hosts without the slot-firmware trap.
        // Normally a trap at $Cn10 applies the shared per-slot scan/PR# order and loads
        // block zero directly. This stub retains unit 1 as its fallback behavior.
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

        // $30-$48, $60-$7E, $84-$9C, $80, and $83: boot-failure path, the warm-start fallback,
        // and STP sentinels for the ProDOS and SmartPort entries. These bytes are
        // not Apple driver firmware. The host trap handles $Cn80 and $Cn83.
        // Boot failure checks whether $00/$01 still points at this slot's $Cn00.
        // If so, this is scan-initiated entry and the card gives up via JMP $FABA.
        // The rebooted scan enters the card already armed, so that give-up prevents
        // the scan itself from looping.
        // Otherwise (PR#n, IN#n, direct jump), spoil the power-up byte and reboot
        // the whole machine through the RESET vector. EOR #$5A is anything but
        // #$A5, so $03F4 cannot become the valid $03F3^$A5 pair even when it
        // started invalid. A call trap at $Cn3E may instead redirect to the
        // fallback stub when this card already rebooted within five emulated seconds.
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
        image[NonScanFailureOffset] = 0xAD; // LDA $03F3
        image[NonScanFailureOffset + 1] = 0xF3;
        image[NonScanFailureOffset + 2] = 0x03;
        image[NonScanFailureOffset + 3] = 0x49; // EOR #$5A
        image[NonScanFailureOffset + 4] = 0x5A;
        image[NonScanFailureOffset + 5] = 0x8D; // STA $03F4
        image[NonScanFailureOffset + 6] = 0xF4;
        image[NonScanFailureOffset + 7] = 0x03;
        image[NonScanFailureOffset + 8] = 0x6C; // JMP ($FFFC)
        image[NonScanFailureOffset + 9] = 0xFC;
        image[NonScanFailureOffset + 10] = 0xFF;

        // $60-$7E, then $84: fallback when the $Cn3E trap suppresses a reboot loop.
        // 80-column off, SETVID, SETKBD, SETTXT, HOME, BELL, then the message through
        // COUT, then BASIC warm start. The BEQ skips the STP sentinels at $80 and $83.
        // $Cn5C stays NOP. The LDA abs,X high byte is this slot's page.
        image[RebootFallbackOffset] = 0x8D; // STA $C00C (80COL off)
        image[RebootFallbackOffset + 1] = 0x0C;
        image[RebootFallbackOffset + 2] = 0xC0;
        image[RebootFallbackOffset + 3] = 0x20; // JSR $FE93 (SETVID)
        image[RebootFallbackOffset + 4] = 0x93;
        image[RebootFallbackOffset + 5] = 0xFE;
        image[RebootFallbackOffset + 6] = 0x20; // JSR $FE89 (SETKBD)
        image[RebootFallbackOffset + 7] = 0x89;
        image[RebootFallbackOffset + 8] = 0xFE;
        image[RebootFallbackOffset + 9] = 0x20; // JSR $FB39 (SETTXT)
        image[RebootFallbackOffset + 10] = 0x39;
        image[RebootFallbackOffset + 11] = 0xFB;
        image[RebootFallbackOffset + 12] = 0x20; // JSR $FC58 (HOME)
        image[RebootFallbackOffset + 13] = 0x58;
        image[RebootFallbackOffset + 14] = 0xFC;
        image[RebootFallbackOffset + 15] = 0x20; // JSR $FF3A (BELL)
        image[RebootFallbackOffset + 16] = 0x3A;
        image[RebootFallbackOffset + 17] = 0xFF;
        image[0x72] = 0xA2; // LDX #$00
        image[0x73] = 0x00;
        image[0x74] = 0xBD; // LDA msg,X
        image[0x75] = (byte)NoBootMessageOffset;
        image[0x76] = page;
        int branchToWarmStart = 0x77;
        int warmStart = 0x84;
        image[branchToWarmStart] = 0xF0; // BEQ $84, over the STP sentinels
        image[branchToWarmStart + 1] = (byte)(warmStart - (branchToWarmStart + 2));
        image[0x79] = 0x20; // JSR $FDED (COUT)
        image[0x7A] = 0xED;
        image[0x7B] = 0xFD;
        image[0x7C] = 0xE8; // INX
        int branchToMessage = 0x7D;
        int messageLoad = 0x74;
        image[branchToMessage] = 0xD0; // BNE $74
        image[branchToMessage + 1] = unchecked((byte)(messageLoad - (branchToMessage + 2)));
        image[warmStart] = 0x4C; // JMP $E003 (BASIC warm start)
        image[warmStart + 1] = 0x03;
        image[warmStart + 2] = 0xE0;
        int message = NoBootMessageOffset;
        foreach (char character in NoBootMessage)
        {
            image[message] = (byte)(character | 0x80);
            message++;
        }

        image[message] = 0x8D; // CR
        image[message + 1] = 0x00;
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
        if (presentAsDiskII)
        {
            ApplyDiskIIPresentation(image, page);
        }

        return image;
    }

    /// <summary>
    /// Rewrites the identity bytes and the relocated read window for a nibble or sector 5.25&quot; unit.
    /// </summary>
    /// <param name="image">The slot page already filled by <see cref="Create"/>.</param>
    /// <param name="page">The slot page number, <c>$C0</c> plus the slot.</param>
    private static void ApplyDiskIIPresentation(byte[] image, byte page)
    {
        // ProDOS reads $Cn07 ($3C on a 16-sector controller) and $CnFF ($00). Any other
        // value at $CnFF selects the block entry at $Cn00 + that byte, which has no media
        // once the unit is routed through the IWM.
        image[0x07] = DiskIIRelocatedReadWindow.ControlByte;
        image[0xFB] = 0x00;
        image[0xFC] = 0x00;
        image[0xFD] = 0x00;
        image[0xFE] = 0x00;
        image[0xFF] = 0x00;

        // $Cn60 is the reboot fallback on the block page. Point it at the failure
        // sequence so it does not fall into the read loop.
        image[RebootFallbackOffset] = 0x4C;
        image[RebootFallbackOffset + 1] = (byte)NonScanFailureOffset;
        image[RebootFallbackOffset + 2] = page;
        DiskIIRelocatedReadWindow.Write(image);
    }
}