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
/// Double hi-res main bit 7 is carried in <paramref name="Bit7"/>.
/// </param>
/// <param name="AuxBits">
/// Video bits from auxiliary memory. Double-width text uses the same packing as
/// <paramref name="MainBits"/>. Double hi-res stores the full auxiliary byte, including bit 7,
/// so mixed and 160-mode RGB can read it. Composite output masks double hi-res aux bits 0–6.
/// Foreground/background 40-column text and foreground/background hi-res carry the raw
/// auxiliary color byte, both nibbles. Other 40-column modes store zero.
/// </param>
/// <param name="Bit7">The hi-res delay bit from main memory. <see langword="false"/> for text and lo-res.</param>
/// <param name="Mode">The mode in effect for this fetch.</param>
/// <param name="An3On">
/// AN3 at this fetch. <see langword="true"/> when AN3 is on. Present on 40-column fetches as
/// well as wide fetches, so a later RGB output can tell F/B modes from AN3-on modes.
/// Composite output ignores this field.
/// </param>
/// <param name="RgbMode0">
/// RGB card mode-register bit F1 at this fetch, replayed from the switch log.
/// Composite output ignores this field.
/// </param>
/// <param name="RgbMode1">
/// RGB card mode-register bit F2 at this fetch, replayed from the switch log.
/// Composite output ignores this field.
/// </param>
public readonly record struct ScanFetch(
    byte MainBits,
    byte AuxBits,
    bool Bit7,
    ScanMode Mode,
    bool An3On = false,
    bool RgbMode0 = false,
    bool RgbMode1 = false)
{
    /// <summary>
    /// Gets the RGB mode register at this fetch: <c>(F2 &lt;&lt; 1) | F1</c>.
    /// </summary>
    /// <value>0 for 140×192 color, 1 for 160×192 color, 2 for mixed, 3 for 560×192 monochrome.</value>
    public int RgbMode => (RgbMode1 ? 2 : 0) | (RgbMode0 ? 1 : 0);
}