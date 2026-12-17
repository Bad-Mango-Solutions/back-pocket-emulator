// <copyright file="ScanFetch.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// One displayed memory fetch after switch and write replay.
/// </summary>
/// <param name="MainBits">
/// Video bits from main memory. Text stores the glyph row in bits 0–6 (bit 6 is the leftmost
/// dot). Hi-res and double hi-res store memory bits 0–6. Lo-res stores the full byte.
/// </param>
/// <param name="AuxBits">
/// Video bits from auxiliary memory when a double-width mode is active. Same packing as
/// <paramref name="MainBits"/>. Zero for 40-column modes.
/// </param>
/// <param name="Bit7">The hi-res delay bit from main memory. <see langword="false"/> for text and lo-res.</param>
/// <param name="Mode">The mode in effect for this fetch.</param>
public readonly record struct ScanFetch(byte MainBits, byte AuxBits, bool Bit7, ScanMode Mode);