// <copyright file="DiskIIRelocatedReadWindow.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Clean-room 6-and-2 sector reader placed at the slot offsets ProDOS copies into its boot block.
/// </summary>
/// <remarks>
/// <para>
/// ProDOS stage 1 treats <c>$CnFF = $00</c> as a 16-sector Disk II. After <c>$Cn5C</c> has
/// loaded physical sector 2, it copies <c>$Cn63</c> through <c>$CnEA</c> to <c>$09F7</c> and
/// overwrites seven branch displacements so retries return to the boot block. The bytes below
/// are that loop: wait for a nibble on <c>$C08C,X</c>, match the <c>D5 AA 96</c> address mark
/// and the <c>D5 AA AD</c> data mark, undo the running exclusive-or with the table at
/// <c>$02D6</c>, and merge the low-bit pairs from <c>$0300</c>. The seven patched
/// displacements are left zero; the boot block supplies them.
/// </para>
/// <para>
/// The five bytes immediately before the window, in the boot block rather than this page,
/// are <c>LDA $C08C,X</c> / <c>BPL</c>. Relative branches inside the window assume that prefix.
/// </para>
/// </remarks>
public static class DiskIIRelocatedReadWindow
{
    /// <summary>First slot offset ProDOS copies, <c>$Cn63</c>.</summary>
    public const int FirstOffset = 0x63;

    /// <summary>Last slot offset ProDOS copies, <c>$CnEA</c>.</summary>
    public const int LastOffset = 0xEA;

    /// <summary>The <c>$Cn07</c> value ProDOS requires of a 16-sector Disk II.</summary>
    public const byte ControlByte = 0x3C;

    /// <summary>Number of bytes from <see cref="FirstOffset"/> through <see cref="LastOffset"/>.</summary>
    public const int Length = LastOffset - FirstOffset + 1;

    // Displacements ProDOS overwrites are 0x00. Every other branch is local to this window
    // or to the five-byte LDA/BPL prefix that sits just before FirstOffset in the boot block.
    private static readonly byte[] Window =
    [
        0x49, 0xD5,             // EOR #$D5
        0xD0, 0x00,             // BNE  (patched)
        0xBD, 0x8C, 0xC0,       // LDA $C08C,X
        0x10, 0xFB,             // BPL *-3
        0xC9, 0xAA,             // CMP #$AA
        0xD0, 0xF3,             // BNE EOR #$D5
        0xEA,                   // NOP
        0xBD, 0x8C, 0xC0,       // LDA $C08C,X
        0x10, 0xFB,             // BPL *-3
        0xC9, 0x96,             // CMP #$96
        0xF0, 0x09,             // BEQ address field
        0x28,                   // PLP
        0x90, 0x00,             // BCC (patched)
        0x49, 0xAD,             // EOR #$AD
        0xF0, 0x25,             // BEQ data field
        0xD0, 0x00,             // BNE (patched)
        0xA0, 0x03,             // LDY #$03
        0x85, 0x40,             // STA $40
        0xBD, 0x8C, 0xC0,       // LDA $C08C,X
        0x10, 0xFB,             // BPL *-3
        0x2A,                   // ROL
        0x85, 0x3C,             // STA $3C
        0xBD, 0x8C, 0xC0,       // LDA $C08C,X
        0x10, 0xFB,             // BPL *-3
        0x25, 0x3C,             // AND $3C
        0x88,                   // DEY
        0xD0, 0xEC,             // BNE STA $40
        0x28,                   // PLP
        0xC5, 0x3D,             // CMP $3D
        0xD0, 0x00,             // BNE (patched)
        0xA5, 0x40,             // LDA $40
        0xC5, 0x41,             // CMP $41
        0xD0, 0x00,             // BNE (patched)
        0xB0, 0x00,             // BCS (patched)
        0xA0, 0x56,             // LDY #$56
        0x84, 0x3C,             // STY $3C
        0xBC, 0x8C, 0xC0,       // LDY $C08C,X
        0x10, 0xFB,             // BPL *-3
        0x59, 0xD6, 0x02,       // EOR $02D6,Y
        0xA4, 0x3C,             // LDY $3C
        0x88,                   // DEY
        0x99, 0x00, 0x03,       // STA $0300,Y
        0xD0, 0xEE,             // BNE STY $3C
        0x84, 0x3C,             // STY $3C
        0xBC, 0x8C, 0xC0,       // LDY $C08C,X
        0x10, 0xFB,             // BPL *-3
        0x59, 0xD6, 0x02,       // EOR $02D6,Y
        0xA4, 0x3C,             // LDY $3C
        0x91, 0x26,             // STA ($26),Y
        0xC8,                   // INY
        0xD0, 0xEF,             // BNE STY $3C
        0xBC, 0x8C, 0xC0,       // LDY $C08C,X
        0x10, 0xFB,             // BPL *-3
        0x59, 0xD6, 0x02,       // EOR $02D6,Y
        0xD0, 0x00,             // BNE (patched)
        0xA0, 0x00,             // LDY #$00
        0xA2, 0x56,             // LDX #$56
        0xCA,                   // DEX
        0x30, 0xFB,             // BMI LDX #$56
        0xB1, 0x26,             // LDA ($26),Y
        0x5E, 0x00, 0x03,       // LSR $0300,X
        0x2A,                   // ROL
        0x5E, 0x00, 0x03,       // LSR $0300,X
        0x2A,                   // ROL
        0x91, 0x26,             // STA ($26),Y
        0xC8,                   // INY
        0xD0, 0xEE,             // BNE DEX
    ];

    /// <summary>
    /// Writes the read loop into <paramref name="slotImage"/> at <see cref="FirstOffset"/>.
    /// </summary>
    /// <param name="slotImage">The 256-byte slot page.</param>
    public static void Write(byte[] slotImage)
    {
        ArgumentNullException.ThrowIfNull(slotImage);
        if (slotImage.Length < LastOffset + 1)
        {
            throw new ArgumentException($"The slot image must be at least {LastOffset + 1} bytes.", nameof(slotImage));
        }

        Window.CopyTo(slotImage, FirstOffset);
    }
}