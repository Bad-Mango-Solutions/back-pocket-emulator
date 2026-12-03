// <copyright file="LogicalSlotAddress.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Drives;

using System.Globalization;

using BadMango.Emulator.Bus;

/// <summary>
/// Addresses a disk controller by the logical slot guest software sees.
/// </summary>
/// <remarks>
/// On a IIe slot card the logical slot is the physical slot. A later motherboard binding
/// can register a different logical slot than any physical connector, for example slot 5
/// for a 3.5" chain and slot 6 for 5.25" drives on the same chip.
/// </remarks>
public sealed class LogicalSlotAddress : ControllerAddress
{
    /// <summary>
    /// Initializes a new instance of the <see cref="LogicalSlotAddress"/> class.
    /// </summary>
    /// <param name="slot">The logical slot, in <see cref="PeripheralSlots.Minimum"/>..<see cref="PeripheralSlots.Maximum"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="slot"/> is outside the peripheral range.</exception>
    public LogicalSlotAddress(int slot)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(slot, PeripheralSlots.Minimum);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(slot, PeripheralSlots.Maximum);
        Slot = slot;
    }

    /// <summary>
    /// Gets the logical slot number.
    /// </summary>
    public int Slot { get; }

    /// <inheritdoc />
    public override string Display => Slot.ToString(CultureInfo.InvariantCulture);

    /// <inheritdoc />
    public override string PhraseLabel => "slot " + Display;

    /// <inheritdoc />
    public override string SentenceLabel => "Slot " + Display;

    /// <inheritdoc />
    public override bool Equals(ControllerAddress? other)
        => other is LogicalSlotAddress slot && slot.Slot == Slot;

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(typeof(LogicalSlotAddress), Slot);
}