// <copyright file="D64IdentityGuestMemory.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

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

        value = D64LittleEndian.Read(bytes.AsSpan((int)address, width));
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

        D64LittleEndian.Write(bytes.AsSpan((int)address, width), value);
        return true;
    }
}