// <copyright file="LogicalSlotAddressForm.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Drives;

using System.Globalization;

using BadMango.Emulator.Bus;

/// <summary>
/// Parses a peripheral logical slot (<see cref="PeripheralSlots.Minimum"/>..<see cref="PeripheralSlots.Maximum"/>).
/// </summary>
/// <remarks>
/// An integer outside that range is rejected here, which preserves the existing
/// <c>slot must be an integer in 1..7</c> error. Text that is not an integer is left for
/// a later form, such as a profile alias.
/// </remarks>
public sealed class LogicalSlotAddressForm : IControllerAddressForm
{
    /// <inheritdoc />
    public string Name => "logical-slot";

    /// <inheritdoc />
    public ControllerAddressParseAttempt TryParse(string left)
    {
        ArgumentNullException.ThrowIfNull(left);
        if (!int.TryParse(left, NumberStyles.Integer, CultureInfo.InvariantCulture, out int slot))
        {
            return ControllerAddressParseAttempt.Unrecognized;
        }

        if (slot < PeripheralSlots.Minimum || slot > PeripheralSlots.Maximum)
        {
            return ControllerAddressParseAttempt.Invalid(
                $"Slot must be an integer in {PeripheralSlots.Minimum}..{PeripheralSlots.Maximum}; got '{left}'.");
        }

        return ControllerAddressParseAttempt.Parsed(new LogicalSlotAddress(slot));
    }
}