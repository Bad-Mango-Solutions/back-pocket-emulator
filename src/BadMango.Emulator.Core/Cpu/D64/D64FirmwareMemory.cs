// <copyright file="D64FirmwareMemory.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

using System.Runtime.CompilerServices;

/// <summary>
/// Owns the Milestone 1 firmware region <c>0x00000</c>–<c>0xFFFFF</c>, separate from every partition bus.
/// </summary>
public sealed class D64FirmwareMemory
{
    private readonly byte[] bytes = new byte[D64Constants.FirmwareRegionSize];

    /// <summary>
    /// Gets the allocated firmware-region size in bytes.
    /// </summary>
    public int Size => bytes.Length;

    /// <summary>
    /// Gets the generation counter incremented after each successful <see cref="Load"/>.
    /// </summary>
    public ulong Generation { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the firmware code range is write-protected.
    /// </summary>
    internal bool IsCodeWriteProtected { get; private set; }

    /// <summary>
    /// Copies a firmware payload into the region, copies the vector table to <c>0x0000</c>,
    /// and write-protects <c>0x1000</c>–<c>0x7FFFF</c>.
    /// </summary>
    /// <param name="payload">The payload bytes. Length must be 64–520,192.</param>
    /// <exception cref="ArgumentException">Thrown when the payload length is outside the legal range. Memory is left unchanged.</exception>
    public void Load(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < D64Constants.MinimumPayloadLength || payload.Length > D64Constants.MaximumPayloadLength)
        {
            throw new ArgumentException(
                "Firmware payload length must be between 64 and 520192 bytes.",
                nameof(payload));
        }

        payload.CopyTo(bytes.AsSpan((int)D64Constants.FirmwareLoadAddress));
        payload[..D64Constants.MinimumPayloadLength].CopyTo(bytes);
        IsCodeWriteProtected = true;
        Generation++;
    }

    /// <summary>
    /// Copies the 64-byte image header to the header-copy range at <c>0x00000040</c>.
    /// </summary>
    /// <param name="header">The image header. Length must be 64.</param>
    /// <exception cref="ArgumentException">Thrown when the header length is not 64.</exception>
    public void WriteHeaderCopy(ReadOnlySpan<byte> header)
    {
        if (header.Length != D64Constants.FirmwareImageHeaderSize)
        {
            throw new ArgumentException("Firmware image header must be 64 bytes.", nameof(header));
        }

        header.CopyTo(bytes.AsSpan((int)D64Constants.FirmwareHeaderCopyAddress));
    }

    /// <summary>
    /// Reads firmware bytes for the host without raising a CPU fault.
    /// </summary>
    /// <param name="address">The starting address.</param>
    /// <param name="destination">The destination buffer.</param>
    /// <returns><see langword="true"/> when the whole range lies inside the firmware region.</returns>
    public bool TryReadBytes(ulong address, Span<byte> destination) => TryCopyOut(address, destination);

    /// <summary>
    /// Determines whether a D64 address is canonical.
    /// </summary>
    /// <param name="address">The address to test.</param>
    /// <returns><see langword="true"/> when bits 63:48 are the sign extension of bit 47.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsCanonical(ulong address)
    {
        ulong top = address >> 48;
        return ((address >> 47) & 1) == 0 ? top == 0 : top == 0xFFFF;
    }

    /// <summary>
    /// Validates that a firmware access is canonical, inside the region, and, for a store, not write-protected.
    /// </summary>
    /// <param name="address">The starting address.</param>
    /// <param name="width">The access width in bytes.</param>
    /// <param name="write">Whether the access is a store.</param>
    /// <param name="faultAddress">The offending address when validation fails.</param>
    /// <returns><see langword="true"/> when the whole access is legal.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryCheckRange(ulong address, int width, bool write, out ulong faultAddress)
    {
        faultAddress = address;
        if (width <= 0 || !IsCanonical(address))
        {
            return false;
        }

        ulong last = address + (ulong)(width - 1);
        if (last < address || last > D64Constants.FirmwareRegionEnd)
        {
            return false;
        }

        if (write && IsCodeWriteProtected && RangesOverlap(address, last, D64Constants.FirmwareCodeStart, D64Constants.FirmwareCodeEnd))
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// Reads a little-endian firmware value after validating the whole access.
    /// </summary>
    /// <param name="address">The starting address.</param>
    /// <param name="width">The access width in bytes.</param>
    /// <param name="value">The zero-extended value when the read succeeds.</param>
    /// <param name="faultAddress">The offending address when the read fails.</param>
    /// <returns><see langword="true"/> when the read succeeds.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryRead(ulong address, int width, out ulong value, out ulong faultAddress)
    {
        value = 0;
        if (!TryCheckRange(address, width, write: false, out faultAddress))
        {
            return false;
        }

        value = D64LittleEndian.Read(bytes.AsSpan((int)address, width));
        return true;
    }

    /// <summary>
    /// Writes a little-endian firmware value after validating the whole access.
    /// </summary>
    /// <param name="address">The starting address.</param>
    /// <param name="width">The access width in bytes.</param>
    /// <param name="value">The value whose low bits are stored.</param>
    /// <param name="faultAddress">The offending address when the write fails.</param>
    /// <returns><see langword="true"/> when the write succeeds.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryWrite(ulong address, int width, ulong value, out ulong faultAddress)
    {
        if (!TryCheckRange(address, width, write: true, out faultAddress))
        {
            return false;
        }

        D64LittleEndian.Write(bytes.AsSpan((int)address, width), value);
        return true;
    }

    /// <summary>
    /// Reads firmware bytes for the debugger without raising a fault.
    /// </summary>
    /// <param name="address">The starting address.</param>
    /// <param name="destination">The destination buffer.</param>
    /// <returns><see langword="true"/> when the whole range lies inside the firmware region.</returns>
    internal bool DebugPeek(ulong address, Span<byte> destination)
    {
        if (!TryCheckRange(address, destination.Length, write: false, out _))
        {
            return false;
        }

        bytes.AsSpan((int)address, destination.Length).CopyTo(destination);
        return true;
    }

    /// <summary>
    /// Writes firmware bytes for the debugger without raising a fault or honoring write-protect.
    /// </summary>
    /// <param name="address">The starting address.</param>
    /// <param name="source">The source buffer.</param>
    /// <returns><see langword="true"/> when the whole range lies inside the firmware region.</returns>
    internal bool DebugPoke(ulong address, ReadOnlySpan<byte> source)
    {
        if (source.Length <= 0 || !IsCanonical(address))
        {
            return false;
        }

        ulong last = address + (ulong)(source.Length - 1);
        if (last < address || last > D64Constants.FirmwareRegionEnd)
        {
            return false;
        }

        source.CopyTo(bytes.AsSpan((int)address));
        return true;
    }

    /// <summary>
    /// Copies firmware bytes after validating that the whole source range lies inside the region.
    /// </summary>
    /// <param name="address">The starting address.</param>
    /// <param name="destination">The destination buffer.</param>
    /// <returns><see langword="true"/> when the whole range is readable.</returns>
    internal bool TryCopyOut(ulong address, Span<byte> destination)
    {
        if (destination.Length == 0)
        {
            return true;
        }

        if (!TryCheckRange(address, destination.Length, write: false, out _))
        {
            return false;
        }

        bytes.AsSpan((int)address, destination.Length).CopyTo(destination);
        return true;
    }

    /// <summary>
    /// Copies bytes into firmware memory after validating that the whole destination range is writable.
    /// </summary>
    /// <param name="address">The starting address.</param>
    /// <param name="source">The source bytes.</param>
    /// <returns><see langword="true"/> when the whole range is writable.</returns>
    internal bool TryCopyIn(ulong address, ReadOnlySpan<byte> source)
    {
        if (source.Length == 0)
        {
            return true;
        }

        if (!TryCheckRange(address, source.Length, write: true, out _))
        {
            return false;
        }

        source.CopyTo(bytes.AsSpan((int)address));
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool RangesOverlap(ulong start, ulong end, ulong otherStart, ulong otherEnd) =>
        start <= otherEnd && otherStart <= end;
}