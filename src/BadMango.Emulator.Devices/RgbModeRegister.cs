// <copyright file="RgbModeRegister.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Shared 2-bit RGB mode shift register clocked by AN3.
/// </summary>
/// <remarks>
/// <para>
/// The register value is <c>mode = (F2 &lt;&lt; 1) | F1</c>. F1 is the low bit
/// (<see cref="DisplaySwitch.RgbMode0"/>) and F2 is the high bit
/// (<see cref="DisplaySwitch.RgbMode1"/>). Later RGB cards reuse this shape and add
/// their own mode tables.
/// </para>
/// <para>
/// AN3 changing from clear to set clocks the inverse of 80COL into F1. The previous F1
/// moves to F2. Power-on sets both bits. A warm machine reset leaves the bits unchanged.
/// Clocking allocates nothing.
/// </para>
/// </remarks>
public sealed class RgbModeRegister
{
    /// <summary>
    /// Initializes a new instance of the <see cref="RgbModeRegister"/> class in the power-on state.
    /// </summary>
    public RgbModeRegister()
    {
        PowerOn();
    }

    /// <summary>
    /// Gets a value indicating whether F1, the low bit, is set.
    /// </summary>
    public bool Flag1 { get; private set; }

    /// <summary>
    /// Gets a value indicating whether F2, the high bit, is set.
    /// </summary>
    public bool Flag2 { get; private set; }

    /// <summary>
    /// Gets the mode register value, 0 through 3.
    /// </summary>
    public int Value => (Flag2 ? 2 : 0) | (Flag1 ? 1 : 0);

    /// <summary>
    /// Sets F1 and F2, the power-on state (mode 3, 560×192 monochrome).
    /// </summary>
    public void PowerOn()
    {
        Flag1 = true;
        Flag2 = true;
    }

    /// <summary>
    /// Clocks the inverse of <paramref name="col80"/> into the register.
    /// </summary>
    /// <param name="col80"><see langword="true"/> when 80COL is on at the clock.</param>
    /// <param name="flag1Changed"><see langword="true"/> when F1 changed.</param>
    /// <param name="flag2Changed"><see langword="true"/> when F2 changed.</param>
    /// <returns><see langword="true"/> when either bit changed; otherwise, <see langword="false"/>.</returns>
    public bool Clock(bool col80, out bool flag1Changed, out bool flag2Changed)
    {
        bool nextFlag1 = !col80;
        bool nextFlag2 = Flag1;
        flag1Changed = nextFlag1 != Flag1;
        flag2Changed = nextFlag2 != Flag2;
        Flag1 = nextFlag1;
        Flag2 = nextFlag2;
        return flag1Changed || flag2Changed;
    }
}