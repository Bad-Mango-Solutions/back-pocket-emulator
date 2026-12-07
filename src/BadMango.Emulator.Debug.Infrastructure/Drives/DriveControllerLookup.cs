// <copyright file="DriveControllerLookup.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Drives;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Drives;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Storage.Media;

/// <summary>
/// Resolves a controller address to a drive set and checks the profile unit id.
/// </summary>
/// <remarks>
/// The registry is asked first. <see cref="SlotManagerDriveResolver"/> runs only when the
/// address is not registered, and only it knows that a logical slot can still be a slot card.
/// Callers branch on <see cref="IDiskController"/> versus <see cref="IBlockDeviceController"/>,
/// which is the drive API, not the address form.
/// </remarks>
internal static class DriveControllerLookup
{
    /// <summary>
    /// Resolves <paramref name="address"/> from the registry, then from an unregistered slot card.
    /// </summary>
    /// <param name="machine">The attached machine.</param>
    /// <param name="address">The opaque controller address.</param>
    /// <param name="binding">The drive set when resolution succeeds.</param>
    /// <param name="error">The error when resolution fails.</param>
    /// <returns><see langword="true"/> when a controller was found.</returns>
    public static bool TryResolve(IMachine machine, ControllerAddress address, out DriveControllerBinding? binding, out string? error)
    {
        ArgumentNullException.ThrowIfNull(machine);
        ArgumentNullException.ThrowIfNull(address);
        if (machine.GetComponent<IDriveControllerRegistry>() is IDriveControllerRegistry registry
            && registry.TryResolve(address, out binding))
        {
            error = null;
            return true;
        }

        if (SlotManagerDriveResolver.TryResolve(machine.GetComponent<ISlotManager>(), address, out binding, out error))
        {
            return true;
        }

        binding = null;
        error ??= $"Unknown disk controller '{address.Display}'.";
        return false;
    }

    /// <summary>
    /// Resolves <paramref name="address"/> and checks that <paramref name="unit"/> is a configured profile unit.
    /// </summary>
    /// <param name="machine">The attached machine.</param>
    /// <param name="address">The opaque controller address.</param>
    /// <param name="unit">The 1-based profile unit id.</param>
    /// <param name="disk">The 5.25" controller when the drive set is one.</param>
    /// <param name="block">The block controller when the drive set is one.</param>
    /// <param name="binding">The binding when the address resolves.</param>
    /// <param name="error">The error when resolution or the unit check fails.</param>
    /// <param name="rangeError">
    /// <see langword="true"/> when <paramref name="unit"/> is outside the controller's drive count.
    /// Callers throw <see cref="ArgumentOutOfRangeException"/> for that case.
    /// </param>
    /// <returns><see langword="true"/> when the unit is configured on the resolved controller.</returns>
    public static bool TryMatch(
        IMachine machine,
        ControllerAddress address,
        int unit,
        out IDiskController? disk,
        out IBlockDeviceController? block,
        out DriveControllerBinding? binding,
        out string? error,
        out bool rangeError)
    {
        disk = null;
        block = null;
        rangeError = false;
        if (!TryResolve(machine, address, out binding, out error) || binding is null)
        {
            return false;
        }

        if (unit < 1)
        {
            rangeError = true;
            error = $"Drive must be a positive integer; got {unit}.";
            return false;
        }

        if (binding.Controller is IDiskController diskController)
        {
            if (unit > diskController.DriveCount)
            {
                rangeError = true;
                error = $"Drive must be in 1..{diskController.DriveCount} for {address.PhraseLabel}; got {unit}.";
                return false;
            }

            disk = diskController;
            return true;
        }

        if (binding.Controller is IBlockDeviceController blockController)
        {
            try
            {
                _ = blockController.GetUnit(unit - 1);
            }
            catch (ArgumentOutOfRangeException)
            {
                error = $"Drive {unit} is not configured for {address.PhraseLabel}.";
                return false;
            }

            block = blockController;
            return true;
        }

        error = $"{address.SentenceLabel} is not a disk controller.";
        return false;
    }

    /// <summary>
    /// Resolves <paramref name="address"/> and adapts the controller to <see cref="IStorageController"/>.
    /// </summary>
    /// <param name="machine">The attached machine.</param>
    /// <param name="address">The opaque controller address.</param>
    /// <param name="binding">The resolved binding when successful.</param>
    /// <param name="storageController">The adapted storage controller when successful.</param>
    /// <param name="error">The error when resolution or adaptation fails.</param>
    /// <returns><see langword="true"/> when the address resolves to an adaptable storage controller.</returns>
    public static bool TryResolveStorage(
        IMachine machine,
        ControllerAddress address,
        out DriveControllerBinding? binding,
        out IStorageController? storageController,
        out string? error)
    {
        storageController = null;
        if (!TryResolve(machine, address, out binding, out error) || binding is null)
        {
            return false;
        }

        if (!StorageControllerAdapter.TryCreate(binding.Controller, out storageController))
        {
            error = $"{address.SentenceLabel} is not a disk controller.";
            return false;
        }

        return true;
    }
}