// <copyright file="ID64GuestMemory.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Guest-memory seam for one D64 partition. Every guest fetch, payload, data and stack access uses this interface.
/// </summary>
internal interface ID64GuestMemory
{
    /// <summary>
    /// Validates that a guest access is canonical and entirely inside guest memory.
    /// </summary>
    /// <param name="address">The starting address.</param>
    /// <param name="width">The access width in bytes.</param>
    /// <param name="write">Whether the access is a store.</param>
    /// <param name="faultAddress">The offending address when validation fails.</param>
    /// <returns><see langword="true"/> when the whole access is legal.</returns>
    bool TryCheckRange(ulong address, int width, bool write, out ulong faultAddress);

    /// <summary>
    /// Reads a little-endian guest value after validating the whole access.
    /// </summary>
    /// <param name="address">The starting address.</param>
    /// <param name="width">The access width in bytes.</param>
    /// <param name="value">The zero-extended value when the read succeeds.</param>
    /// <param name="faultAddress">The offending address when the read fails.</param>
    /// <returns><see langword="true"/> when the read succeeds.</returns>
    bool TryRead(ulong address, int width, out ulong value, out ulong faultAddress);

    /// <summary>
    /// Writes a little-endian guest value after validating the whole access.
    /// </summary>
    /// <param name="address">The starting address.</param>
    /// <param name="width">The access width in bytes.</param>
    /// <param name="value">The value whose low bits are stored.</param>
    /// <param name="faultAddress">The offending address when the write fails.</param>
    /// <returns><see langword="true"/> when the write succeeds.</returns>
    bool TryWrite(ulong address, int width, ulong value, out ulong faultAddress);
}