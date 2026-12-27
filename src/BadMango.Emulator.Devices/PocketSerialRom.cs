// <copyright file="PocketSerialRom.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;

/// <summary>
/// Clean-room PocketSerial slot ROM at <c>$Cn00</c>–<c>$CnFF</c>.
/// </summary>
/// <remarks>
/// The generated image carries Pascal 1.1 identification bytes and a NOP slide into RTS.
/// It contains no Apple or third-party firmware bytes. User-supplied images replace this stub
/// when firmware is <c>user-rom</c>.
/// </remarks>
public sealed class PocketSerialRom : IBusTarget
{
    /// <summary>
    /// Slot ROM size in bytes.
    /// </summary>
    public const int RomSize = 256;

    /// <summary>
    /// Offset of the Pascal 1.1 INIT entry stored at <c>$Cn0D</c>.
    /// </summary>
    public const byte InitEntryOffset = 0x80;

    /// <summary>
    /// Offset of the Pascal 1.1 READ entry stored at <c>$Cn0E</c>.
    /// </summary>
    public const byte ReadEntryOffset = 0x82;

    /// <summary>
    /// Offset of the Pascal 1.1 WRITE entry stored at <c>$Cn0F</c>.
    /// </summary>
    public const byte WriteEntryOffset = 0x84;

    /// <summary>
    /// Offset of the Pascal 1.1 STATUS entry stored at <c>$Cn10</c>.
    /// </summary>
    public const byte StatusEntryOffset = 0x86;

    private const byte NopInstruction = 0xEA;
    private const byte RtsInstruction = 0x60;
    private const byte BraInstruction = 0x80;
    private readonly byte[] romData;

    /// <summary>
    /// Initializes a new instance of the <see cref="PocketSerialRom"/> class with the generated stub.
    /// </summary>
    public PocketSerialRom()
        : this(CreateStubImage())
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="PocketSerialRom"/> class from a 256-byte image.
    /// </summary>
    /// <param name="romBytes">The slot ROM image.</param>
    public PocketSerialRom(byte[] romBytes)
    {
        ArgumentNullException.ThrowIfNull(romBytes);
        if (romBytes.Length != RomSize)
        {
            throw new ArgumentException($"PocketSerial slot ROM must be exactly {RomSize} bytes.", nameof(romBytes));
        }

        romData = [.. romBytes];
    }

    /// <inheritdoc />
    public TargetCaps Capabilities => TargetCaps.SupportsPeek;

    /// <summary>
    /// Builds the generated Pascal 1.1 stub image.
    /// </summary>
    /// <returns>A 256-byte generated ROM.</returns>
    public static byte[] CreateStubImage()
    {
        byte[] rom = new byte[RomSize];
        Array.Fill(rom, NopInstruction);

        // BRA past the Pascal identification table so $Cn00 entry reaches the NOP slide.
        rom[0x00] = BraInstruction;
        rom[0x01] = 0x10;
        rom[0x05] = 0x38;
        rom[0x07] = 0x18;
        rom[0x0B] = 0x01;
        rom[0x0C] = 0x31;
        rom[0x0D] = InitEntryOffset;
        rom[0x0E] = ReadEntryOffset;
        rom[0x0F] = WriteEntryOffset;
        rom[0x10] = StatusEntryOffset;
        rom[0x11] = 0x85;
        rom[InitEntryOffset] = RtsInstruction;
        rom[ReadEntryOffset] = RtsInstruction;
        rom[WriteEntryOffset] = RtsInstruction;
        rom[StatusEntryOffset] = RtsInstruction;
        rom[0xFF] = RtsInstruction;
        return rom;
    }

    /// <inheritdoc />
    public byte Read8(uint offset, in BusAccess access)
        => romData[offset & 0xFF];

    /// <inheritdoc />
    public void Write8(uint offset, byte value, in BusAccess access)
    {
    }
}