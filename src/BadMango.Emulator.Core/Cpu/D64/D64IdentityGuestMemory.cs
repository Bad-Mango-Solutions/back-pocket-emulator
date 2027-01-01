// <copyright file="D64IdentityGuestMemory.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

using System.Buffers.Binary;
using System.Runtime.CompilerServices;

/// <summary>
/// Identity-mapped D64 guest memory backed by one byte array. Guest address <c>a</c> is <c>bytes[a]</c>.
/// </summary>
internal sealed class D64IdentityGuestMemory : ID64GuestMemory
{
    private readonly byte[] bytes;

    /// <summary>
    /// Initializes a new instance of the <see cref="D64IdentityGuestMemory"/> class.
    /// </summary>
    /// <param name="guestMemory">The identity-mapped guest memory. Length is the partition memory size.</param>
    public D64IdentityGuestMemory(byte[] guestMemory)
    {
        ArgumentNullException.ThrowIfNull(guestMemory);
        bytes = guestMemory;
    }

    /// <summary>
    /// Gets the identity-mapped guest memory array.
    /// </summary>
    internal byte[] Bytes => bytes;

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryCheckRange(ulong address, int width, bool write, out ulong faultAddress)
    {
        _ = write;
        faultAddress = address;
        if (width <= 0 || !D64FirmwareMemory.IsCanonical(address))
        {
            return false;
        }

        ulong last = address + (ulong)(width - 1);
        return last >= address && last < (ulong)bytes.Length;
    }

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryRead(ulong address, int width, out ulong value, out ulong faultAddress)
    {
        value = 0;
        if (!TryCheckRange(address, width, write: false, out faultAddress))
        {
            return false;
        }

        ReadOnlySpan<byte> span = bytes.AsSpan((int)address, width);
        value = width switch
        {
            1 => span[0],
            2 => BinaryPrimitives.ReadUInt16LittleEndian(span),
            4 => BinaryPrimitives.ReadUInt32LittleEndian(span),
            8 => BinaryPrimitives.ReadUInt64LittleEndian(span),
            _ => ReadSlow(span),
        };
        return true;
    }

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryWrite(ulong address, int width, ulong value, out ulong faultAddress)
    {
        if (!TryCheckRange(address, width, write: true, out faultAddress))
        {
            return false;
        }

        Span<byte> span = bytes.AsSpan((int)address, width);
        switch (width)
        {
            case 1:
                span[0] = (byte)value;
                break;
            case 2:
                BinaryPrimitives.WriteUInt16LittleEndian(span, (ushort)value);
                break;
            case 4:
                BinaryPrimitives.WriteUInt32LittleEndian(span, (uint)value);
                break;
            case 8:
                BinaryPrimitives.WriteUInt64LittleEndian(span, value);
                break;
            default:
                WriteSlow(span, value);
                break;
        }

        return true;
    }

    private static ulong ReadSlow(ReadOnlySpan<byte> span)
    {
        ulong value = 0;
        for (int i = 0; i < span.Length; i++)
        {
            value |= (ulong)span[i] << (8 * i);
        }

        return value;
    }

    private static void WriteSlow(Span<byte> span, ulong value)
    {
        for (int i = 0; i < span.Length; i++)
        {
            span[i] = (byte)(value >> (8 * i));
        }
    }
}