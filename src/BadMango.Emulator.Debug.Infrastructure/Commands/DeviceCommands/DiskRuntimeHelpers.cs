// <copyright file="DiskRuntimeHelpers.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Commands.DeviceCommands;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Drives;
using BadMango.Emulator.Debug.Infrastructure.Drives;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Storage.Formats;
using BadMango.Emulator.Storage.Media;

/// <summary>
/// Helpers shared by the runtime <c>disk</c> subcommands
/// (<see cref="DiskDrivesCommand"/>, <see cref="DiskInsertCommand"/>,
/// <see cref="DiskEjectCommand"/>, <see cref="DiskForceEjectCommand"/>, <see cref="DiskFlushCommand"/>)
/// and by <see cref="BadMango.Emulator.Debug.Infrastructure.Commands.SlotCommand"/> for slot-manager lookup.
/// </summary>
/// <remarks>
/// <para>
/// Centralises <c>&lt;slot&gt;:&lt;unit&gt;</c> and <c>&lt;alias&gt;:&lt;unit&gt;</c> parsing.
/// The left side is a <see cref="ControllerAddress"/> (logical slot or profile alias).
/// The right side is the profile unit id. Resolution goes through
/// <see cref="IDriveControllerRegistry"/> and then the slot manager for a logical slot
/// whose card has not registered.
/// </para>
/// </remarks>
internal static class DiskRuntimeHelpers
{
    /// <summary>
    /// Resolves the live <see cref="ISlotManager"/> from a debug context, or returns a
    /// human-readable error suitable for surfacing back to the console.
    /// </summary>
    /// <param name="context">The debug command context.</param>
    /// <param name="slotManager">When successful, the resolved slot manager.</param>
    /// <param name="error">When unsuccessful, a clear error message; otherwise <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when a slot manager was resolved.</returns>
    public static bool TryGetSlotManager(ICommandContext context, out ISlotManager? slotManager, out string? error)
    {
        slotManager = null;
        error = null;

        if (context is not IDebugContext debugContext)
        {
            error = "Debug context required for this command.";
            return false;
        }

        var machine = debugContext.Machine;
        if (machine is null)
        {
            error = "No machine attached.";
            return false;
        }

        slotManager = machine.GetComponent<ISlotManager>();
        if (slotManager is null)
        {
            error = "No slot manager available on the attached machine.";
            return false;
        }

        return true;
    }

    /// <summary>
    /// Ensures the context has a machine that can resolve a disk controller, either through the
    /// registry or through a slot manager.
    /// </summary>
    /// <param name="context">The debug command context.</param>
    /// <param name="error">When unsuccessful, a clear error message.</param>
    /// <returns><see langword="true"/> when a drive host is available.</returns>
    public static bool TryRequireDriveHost(ICommandContext context, out string? error)
    {
        error = null;
        if (context is not IDebugContext debugContext)
        {
            error = "Debug context required for this command.";
            return false;
        }

        IMachine? machine = debugContext.Machine;
        if (machine is null)
        {
            error = "No machine attached.";
            return false;
        }

        if (machine.GetComponent<IDriveControllerRegistry>() is null && machine.GetComponent<ISlotManager>() is null)
        {
            error = "No disk controller registry or slot manager available on the attached machine.";
            return false;
        }

        return true;
    }

    /// <summary>
    /// Parses a <c>&lt;slot&gt;:&lt;unit&gt;</c> or <c>&lt;alias&gt;:&lt;unit&gt;</c> token.
    /// </summary>
    /// <param name="token">The argument string supplied on the command line.</param>
    /// <param name="address">When successful, the opaque controller address.</param>
    /// <param name="unit">When successful, the 1-based profile unit id.</param>
    /// <param name="error">When unsuccessful, a clear error message.</param>
    /// <returns><see langword="true"/> when the token was parsed.</returns>
    public static bool TryParseDriveTarget(string token, out ControllerAddress? address, out int unit, out string? error)
        => DriveAddressParser.TryParse(token, out address, out unit, out error);

    /// <summary>
    /// Parses a <c>&lt;slot&gt;:&lt;unit&gt;</c> token into a logical slot and a profile unit id.
    /// </summary>
    /// <param name="token">The argument string supplied on the command line.</param>
    /// <param name="slot">When successful, the logical slot in <c>1..7</c>.</param>
    /// <param name="driveOneBased">When successful, the parsed 1-based profile unit id.</param>
    /// <param name="error">When unsuccessful, a clear error message.</param>
    /// <returns><see langword="true"/> when the token is a logical slot and a profile unit.</returns>
    /// <remarks>
    /// An alias such as <c>driveport:1</c> is a valid drive target but not a logical slot.
    /// Call <see cref="TryParseDriveTarget"/> for that form.
    /// </remarks>
    public static bool TryParseSlotDrive(string token, out int slot, out int driveOneBased, out string? error)
    {
        slot = 0;
        driveOneBased = 0;
        if (!TryParseDriveTarget(token, out ControllerAddress? address, out driveOneBased, out error))
        {
            return false;
        }

        if (address is LogicalSlotAddress logical)
        {
            slot = logical.Slot;
            return true;
        }

        driveOneBased = 0;
        error = $"Expected '<slot>:<unit>' (e.g. '6:1'); got '{token}'.";
        return false;
    }

    /// <summary>
    /// Resolves the <see cref="IDiskController"/> installed in <paramref name="slot"/>
    /// and validates that <paramref name="driveOneBased"/> is in range for that controller.
    /// </summary>
    /// <param name="slotManager">The active slot manager.</param>
    /// <param name="slot">1-based slot number.</param>
    /// <param name="driveOneBased">1-based drive number.</param>
    /// <param name="controller">When successful, the resolved disk controller.</param>
    /// <param name="driveIndex">When successful, the corresponding 0-based drive index.</param>
    /// <param name="error">When unsuccessful, a clear error message.</param>
    /// <returns><see langword="true"/> when both the controller and drive index are valid.</returns>
    public static bool TryGetController(
        ISlotManager slotManager,
        int slot,
        int driveOneBased,
        out IDiskController? controller,
        out int driveIndex,
        out string? error)
    {
        controller = null;
        driveIndex = driveOneBased - 1;
        error = null;

        var card = slotManager.GetCard(slot);
        if (card is null)
        {
            error = $"Slot {slot} is empty.";
            return false;
        }

        if (card is not IDiskController disk)
        {
            error = $"Slot {slot} ({card.Name}) is not a disk controller.";
            return false;
        }

        if (driveOneBased < 1 || driveOneBased > disk.DriveCount)
        {
            error = $"Drive must be in 1..{disk.DriveCount} for slot {slot}; got {driveOneBased}.";
            return false;
        }

        controller = disk;
        return true;
    }

    /// <summary>
    /// Resolves either a 5.25" <see cref="IDiskController"/> or a block
    /// <see cref="IBlockDeviceController"/> in <paramref name="slot"/> and validates
    /// that <paramref name="driveOneBased"/> targets an available drive or unit.
    /// </summary>
    /// <param name="slotManager">The active slot manager.</param>
    /// <param name="slot">1-based slot number.</param>
    /// <param name="driveOneBased">1-based drive number.</param>
    /// <param name="diskController">When successful and the slot is a 5.25" controller, the resolved disk controller.</param>
    /// <param name="blockController">When successful and the slot is a block controller, the resolved block controller.</param>
    /// <param name="driveIndex">When successful, the corresponding 0-based drive or unit index.</param>
    /// <param name="error">When unsuccessful, a clear error message.</param>
    /// <returns><see langword="true"/> when both the controller and drive index are valid.</returns>
    public static bool TryGetDiskOrBlockController(
        ISlotManager slotManager,
        int slot,
        int driveOneBased,
        out IDiskController? diskController,
        out IBlockDeviceController? blockController,
        out int driveIndex,
        out string? error)
    {
        diskController = null;
        blockController = null;
        driveIndex = driveOneBased - 1;
        error = null;

        var card = slotManager.GetCard(slot);
        if (card is null)
        {
            error = $"Slot {slot} is empty.";
            return false;
        }

        if (card is IDiskController disk)
        {
            if (driveOneBased < 1 || driveOneBased > disk.DriveCount)
            {
                error = $"Drive must be in 1..{disk.DriveCount} for slot {slot}; got {driveOneBased}.";
                return false;
            }

            diskController = disk;
            return true;
        }

        if (card is IBlockDeviceController block)
        {
            if (driveOneBased < 1)
            {
                error = $"Drive must be a positive integer; got {driveOneBased}.";
                return false;
            }

            try
            {
                _ = block.GetUnit(driveIndex);
            }
            catch (ArgumentOutOfRangeException)
            {
                error = $"Drive {driveOneBased} is not configured for slot {slot}.";
                return false;
            }

            blockController = block;
            return true;
        }

        error = $"Slot {slot} ({card.Name}) is not a disk controller.";
        return false;
    }

    /// <summary>
    /// Resolves a <c>disk dump-track</c> or <c>disk read-sector</c> target to a live 5.25" nibble medium.
    /// </summary>
    /// <param name="context">The command context.</param>
    /// <param name="address">The parsed controller address.</param>
    /// <param name="unit">The 1-based profile unit id.</param>
    /// <param name="location">Human-readable location label.</param>
    /// <param name="media">The mounted 5.25" medium when successful.</param>
    /// <param name="snapshot">The drive snapshot for the resolved 5.25" unit.</param>
    /// <param name="profileIndex">The zero-based profile unit index for mounted-image registry lookups.</param>
    /// <param name="error">When unsuccessful, a clear error message.</param>
    /// <returns><see langword="true"/> when the target resolves to a mounted 5.25" nibble medium.</returns>
    public static bool TryResolveTrackMediaTarget(
        ICommandContext context,
        ControllerAddress address,
        int unit,
        out string location,
        out I525Media? media,
        out DriveSnapshot snapshot,
        out int profileIndex,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(address);
        location = $"{address.PhraseLabel} drive {unit}";
        media = null;
        snapshot = default;
        profileIndex = unit - 1;
        error = null;

        if (context is not IDebugContext debugContext)
        {
            error = "Debug context required for this command.";
            return false;
        }

        IMachine? machine = debugContext.Machine;
        if (machine is null)
        {
            error = "No machine attached.";
            return false;
        }

        if (!DriveControllerLookup.TryResolve(machine, address, out DriveControllerBinding? binding, out error) || binding is null)
        {
            return false;
        }

        if (binding.Controller is IDiskController disk)
        {
            if (unit < 1 || unit > disk.DriveCount)
            {
                error = $"Drive must be in 1..{disk.DriveCount} for {address.PhraseLabel}; got {unit}.";
                return false;
            }

            int driveIndex = unit - 1;
            snapshot = disk.GetDriveSnapshot(driveIndex);
            media = disk.GetMedia(driveIndex);
            if (media is null)
            {
                error = $"{address.SentenceLabel} drive {unit} is empty; nothing to read.";
                return false;
            }

            return true;
        }

        if (binding.Controller is DrivePortCard drivePort)
        {
            if (drivePort.TryGetFloppyDriveSnapshotForProfileUnit(unit, out int driveIndex, out snapshot))
            {
                media = drivePort.GetFloppyMedia(driveIndex);
                if (media is null)
                {
                    error = $"{address.SentenceLabel} drive {unit} is empty; nothing to read.";
                    return false;
                }

                return true;
            }

            if (drivePort.TryGetBlockUnitForProfileUnit(unit, out _, out BlockUnitSnapshot unitSnapshot))
            {
                error = $"{address.SentenceLabel} drive {unit} is '{KindName(unitSnapshot.Kind)}' and does not expose a 5.25\" nibble stream.";
                return false;
            }

            error = $"Drive {unit} is not configured for {address.PhraseLabel}.";
            return false;
        }

        if (binding.Controller is IBlockDeviceController block)
        {
            try
            {
                BlockUnitSnapshot unitSnapshot = block.GetUnit(unit - 1);
                error = $"{address.SentenceLabel} drive {unit} is '{KindName(unitSnapshot.Kind)}' and does not expose a 5.25\" nibble stream.";
                return false;
            }
            catch (ArgumentOutOfRangeException)
            {
                error = $"Drive {unit} is not configured for {address.PhraseLabel}.";
                return false;
            }
        }

        error = $"{address.SentenceLabel} is not a disk controller.";
        return false;
    }

    /// <summary>
    /// Resolves the <see cref="SectorImageMedia"/> backing the image currently mounted
    /// at <paramref name="slot"/> / <paramref name="driveIndex"/> by looking up the
    /// retained <see cref="DiskImageOpenResult"/> in <see cref="IDebugContext.MountedDisks"/>.
    /// </summary>
    /// <param name="context">The command context (must be an <see cref="IDebugContext"/>).</param>
    /// <param name="slot">1-based slot number (1..7).</param>
    /// <param name="driveIndex">0-based drive index within the controller.</param>
    /// <param name="sectorImage">When successful, the backing sector image with direct-image read access.</param>
    /// <param name="error">When unsuccessful, a human-readable error suitable for the console.</param>
    /// <returns><see langword="true"/> when a sector image is available for the requested drive.</returns>
    public static bool TryGetSectorImage(
        ICommandContext context,
        int slot,
        int driveIndex,
        out SectorImageMedia? sectorImage,
        out string? error)
        => TryGetSectorImage(context, new LogicalSlotAddress(slot), driveIndex, out sectorImage, out error);

    /// <summary>
    /// Resolves the <see cref="SectorImageMedia"/> backing one mounted image by controller address.
    /// </summary>
    /// <param name="context">The command context (must be an <see cref="IDebugContext"/>).</param>
    /// <param name="address">The controller address used to track the mount.</param>
    /// <param name="driveIndex">Zero-based profile unit index.</param>
    /// <param name="sectorImage">When successful, the backing sector image with direct-image read access.</param>
    /// <param name="error">When unsuccessful, a human-readable error suitable for the console.</param>
    /// <returns><see langword="true"/> when a sector image is available for the requested drive.</returns>
    public static bool TryGetSectorImage(
        ICommandContext context,
        ControllerAddress address,
        int driveIndex,
        out SectorImageMedia? sectorImage,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(address);
        sectorImage = null;
        error = null;

        if (context is not IDebugContext debugContext)
        {
            error = "Debug context required for this command.";
            return false;
        }

        if (!debugContext.MountedDisks.TryGet(address, driveIndex, out var open) || open is null)
        {
            error = $"No tracked image for {address.PhraseLabel} drive {driveIndex + 1}; direct-image access requires a debug-console mount.";
            return false;
        }

        if (open is not Image525AndBlockResult sectorResult || sectorResult.SectorImage is null)
        {
            error = $"Mounted image for {address.PhraseLabel} drive {driveIndex + 1} is not a sector image; direct-image access is unavailable.";
            return false;
        }

        sectorImage = sectorResult.SectorImage;
        return true;
    }

    private static string KindName(VolumeKind kind)
        => kind switch
        {
            VolumeKind.Floppy525 => "floppy525",
            VolumeKind.Floppy35 => "floppy35",
            VolumeKind.HardDisk => "hardDisk",
            VolumeKind.Ram => "ram",
            VolumeKind.Network => "network",
            _ => kind.ToString(),
        };
}