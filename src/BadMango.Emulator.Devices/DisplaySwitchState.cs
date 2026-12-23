// <copyright file="DisplaySwitchState.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Bit-packed display-switch state with one bit per <see cref="DisplaySwitch"/>.
/// </summary>
public readonly record struct DisplaySwitchState
{
    // TEXT and NOFLASH2 are on at power-up. DoubleHiRes is on because AN3 starts off ($C05E).
    // The RGB card powers on with F1 and F2 set, so the mode register is 3.
    private const ushort DefaultBits =
        (ushort)((1 << (int)DisplaySwitch.Text)
            | (1 << (int)DisplaySwitch.NoFlash2)
            | (1 << (int)DisplaySwitch.DoubleHiRes)
            | (1 << (int)DisplaySwitch.RgbMode0)
            | (1 << (int)DisplaySwitch.RgbMode1));

    private readonly ushort bits;

    /// <summary>
    /// Initializes a new instance of the <see cref="DisplaySwitchState"/> struct.
    /// </summary>
    /// <param name="bits">The packed switch bits.</param>
    public DisplaySwitchState(ushort bits)
    {
        this.bits = bits;
    }

    /// <summary>
    /// Gets the power-on switch state: TEXT, NOFLASH2, <see cref="DisplaySwitch.DoubleHiRes"/>
    /// (AN3 off, <c>$C05E</c>), and the RGB mode-register bits F1 and F2.
    /// </summary>
    public static DisplaySwitchState Default => new(DefaultBits);

    /// <summary>
    /// Gets the raw packed switch bits.
    /// </summary>
    public ushort Bits => bits;

    /// <summary>
    /// Gets a value indicating whether the specified switch bit is set.
    /// </summary>
    /// <param name="which">The switch to query.</param>
    /// <returns><see langword="true"/> when the switch bit is set; otherwise, <see langword="false"/>.</returns>
    public bool this[DisplaySwitch which] => (bits & (1 << (int)which)) != 0;

    /// <summary>
    /// Returns a copy of this state with one switch updated.
    /// </summary>
    /// <param name="which">The switch to update.</param>
    /// <param name="value">The value to store.</param>
    /// <returns>A new state with the updated switch bit.</returns>
    public DisplaySwitchState With(DisplaySwitch which, bool value)
    {
        ushort mask = (ushort)(1 << (int)which);
        ushort next = value
            ? (ushort)(bits | mask)
            : (ushort)(bits & ~mask);
        return new DisplaySwitchState(next);
    }
}