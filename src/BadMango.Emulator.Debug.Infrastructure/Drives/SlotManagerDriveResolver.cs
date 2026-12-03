// <copyright file="SlotManagerDriveResolver.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Drives;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Drives;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Storage.Media;

/// <summary>
/// Resolves a logical-slot address through <see cref="ISlotManager"/> when the card was not registered.
/// </summary>
/// <remarks>
/// Production slot cards register themselves. This fallback keeps session and command tests that
/// install a mock card on a slot manager working, and it covers a card that exposes drives but
/// has not published an address yet. It only claims <see cref="LogicalSlotAddress"/>. Other forms
/// stay unrecognized so a later resolver can own them.
/// </remarks>
internal static class SlotManagerDriveResolver
{
    /// <summary>
    /// Resolves a logical slot to the card installed there when that card exposes drives.
    /// </summary>
    /// <param name="slotManager">The machine's slot manager, or <see langword="null"/> when the machine has none.</param>
    /// <param name="address">The address to resolve. Other forms return <see langword="false"/> without an error.</param>
    /// <param name="binding">The synthetic binding when the slot holds a disk or block controller.</param>
    /// <param name="error">The error when the slot is empty, has no manager, or is not storage.</param>
    /// <returns><see langword="true"/> when <paramref name="binding"/> names a storage card.</returns>
    public static bool TryResolve(
        ISlotManager? slotManager,
        ControllerAddress address,
        out DriveControllerBinding? binding,
        out string? error)
    {
        binding = null;
        error = null;
        if (address is not LogicalSlotAddress slot)
        {
            return false;
        }

        if (slotManager is null)
        {
            error = "No slot manager available on the attached machine.";
            return false;
        }

        ISlotCard? card = slotManager.GetCard(slot.Slot);
        if (card is null)
        {
            error = $"Slot {slot.Slot} is empty.";
            return false;
        }

        if (card is not (IDiskController or IBlockDeviceController))
        {
            error = $"Slot {slot.Slot} ({card.Name}) is not a disk controller.";
            return false;
        }

        binding = new DriveControllerBinding(
            card,
            card,
            card.Name,
            [slot.Slot],
            alias: null,
            [slot]);
        return true;
    }
}