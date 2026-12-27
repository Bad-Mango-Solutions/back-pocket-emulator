// <copyright file="PocketSerialExpansionRom.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;

/// <summary>
/// PocketSerial expansion ROM at <c>$C800</c>–<c>$CFFF</c>.
/// </summary>
public sealed class PocketSerialExpansionRom : IBusTarget
{
    /// <summary>
    /// Expansion ROM size in bytes.
    /// </summary>
    public const int RomSize = 2048;

    private const byte RtsInstruction = 0x60;
    private readonly byte[] romData;

    /// <summary>
    /// Initializes a new instance of the <see cref="PocketSerialExpansionRom"/> class with the generated stub.
    /// </summary>
    public PocketSerialExpansionRom()
        : this(CreateStubImage())
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="PocketSerialExpansionRom"/> class from a 2048-byte image.
    /// </summary>
    /// <param name="romBytes">The expansion ROM image.</param>
    public PocketSerialExpansionRom(byte[] romBytes)
    {
        ArgumentNullException.ThrowIfNull(romBytes);
        if (romBytes.Length != RomSize)
        {
            throw new ArgumentException($"PocketSerial expansion ROM must be exactly {RomSize} bytes.", nameof(romBytes));
        }

        romData = [.. romBytes];
    }

    /// <inheritdoc />
    public TargetCaps Capabilities => TargetCaps.SupportsPeek;

    /// <summary>
    /// Builds the generated 2 KiB expansion stub: <c>$00</c> fill with RTS at <c>$CFFF</c>.
    /// </summary>
    /// <returns>A 2048-byte generated expansion ROM.</returns>
    public static byte[] CreateStubImage()
    {
        byte[] rom = new byte[RomSize];
        rom[RomSize - 1] = RtsInstruction;
        return rom;
    }

    /// <inheritdoc />
    public byte Read8(uint offset, in BusAccess access)
        => romData[offset & 0x7FF];

    /// <inheritdoc />
    public void Write8(uint offset, byte value, in BusAccess access)
    {
    }
}