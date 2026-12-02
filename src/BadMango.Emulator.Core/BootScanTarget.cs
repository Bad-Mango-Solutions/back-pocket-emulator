// <copyright file="BootScanTarget.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Bus;

using System.Globalization;

/// <summary>
/// A scan-initiated boot target.
/// </summary>
/// <param name="Slot">The target slot (1-7).</param>
/// <param name="Unit">The optional target unit (1-based).</param>
public readonly record struct BootScanTarget(int Slot, int? Unit)
{
    /// <summary>
    /// Parses one <c>boot.bootOrder</c> token.
    /// </summary>
    /// <param name="token">The token to parse.</param>
    /// <param name="target">The parsed target when parsing succeeds.</param>
    /// <param name="error">The parse error when parsing fails.</param>
    /// <returns><see langword="true"/> when parsing succeeds.</returns>
    public static bool TryParse(string token, out BootScanTarget target, out string? error)
    {
        target = default;
        error = null;
        if (string.IsNullOrWhiteSpace(token))
        {
            error = "Boot order targets may not be empty.";
            return false;
        }

        string value = token.Trim();
        int separator = value.IndexOf(':');
        if (separator < 0)
        {
            if (!TryParseSlot(value, out int slot, out error))
            {
                return false;
            }

            target = new BootScanTarget(slot, null);
            return true;
        }

        if (value.IndexOf(':', separator + 1) >= 0)
        {
            error = $"Boot order target '{token}' must be '<slot>' or '<slot>:<unit>'.";
            return false;
        }

        string slotToken = value[..separator];
        string unitToken = value[(separator + 1)..];
        if (!TryParseSlot(slotToken, out int parsedSlot, out error))
        {
            return false;
        }

        if (!int.TryParse(unitToken, NumberStyles.Integer, CultureInfo.InvariantCulture, out int unit) || unit <= 0)
        {
            error = $"Boot order target '{token}' has invalid unit '{unitToken}'.";
            return false;
        }

        target = new BootScanTarget(parsedSlot, unit);
        return true;
    }

    /// <inheritdoc />
    public override string ToString() => this.Unit.HasValue
        ? $"{this.Slot}:{this.Unit.Value}"
        : this.Slot.ToString(CultureInfo.InvariantCulture);

    private static bool TryParseSlot(string token, out int slot, out string? error)
    {
        error = null;
        if (!int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out slot))
        {
            error = $"Boot order target '{token}' has an invalid slot.";
            return false;
        }

        if (slot is < PeripheralSlots.Minimum or > PeripheralSlots.Maximum)
        {
            error = $"Boot order target '{token}' has slot {slot}, but slots must be {PeripheralSlots.Minimum}-{PeripheralSlots.Maximum}.";
            return false;
        }

        return true;
    }
}