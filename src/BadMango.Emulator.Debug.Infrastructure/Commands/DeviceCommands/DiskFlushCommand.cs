// <copyright file="DiskFlushCommand.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Commands.DeviceCommands;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Interfaces;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Storage.Media;

/// <summary>
/// Forces a synchronous flush of any pending writes for a controller drive (PRD §6.5 FR-DC6).
/// </summary>
/// <remarks>
/// <para>
/// Implements <c>disk flush &lt;slot&gt;:&lt;drive&gt;</c>. Forwards to
/// <see cref="IFlushableStorage.Flush"/> when available, otherwise to the slot card's
/// controller-specific flush implementation. Unlike <see cref="DiskEjectCommand"/>, the
/// medium stays mounted on completion.
/// </para>
/// </remarks>
[DeviceDebugCommand]
public sealed class DiskFlushCommand : CommandHandlerBase, ICommandHelp
{
    private const int MaxBlockUnits = 8;

    /// <summary>
    /// Initializes a new instance of the <see cref="DiskFlushCommand"/> class.
    /// </summary>
    public DiskFlushCommand()
        : base("disk-flush", "Flush a controller drive's pending writes without ejecting")
    {
    }

    /// <inheritdoc/>
    public override IReadOnlyList<string> Aliases { get; } = ["diskflush"];

    /// <inheritdoc/>
    public override string Usage => "disk-flush <slot>:<drive>";

    /// <inheritdoc/>
    public string Synopsis => this.Usage;

    /// <inheritdoc/>
    public string DetailedDescription =>
        "Forces a synchronous flush of any pending writes for the indicated drive without " +
        "dismounting the image. Useful before snapshotting the host filesystem or after a " +
        "burst of CPU writes when you want the underlying file to be up to date.";

    /// <inheritdoc/>
    public IReadOnlyList<CommandOption> Options { get; } = [];

    /// <inheritdoc/>
    public IReadOnlyList<string> Examples { get; } =
    [
        "disk-flush 6:1",
        "disk flush 6:2",
    ];

    /// <inheritdoc/>
    public string? SideEffects =>
        "Writes any dirty cached tracks back to the underlying file. The medium stays mounted.";

    /// <inheritdoc/>
    public IReadOnlyList<string> SeeAlso { get; } = ["disk", "disk-drives", "disk-insert", "disk-eject"];

    /// <inheritdoc/>
    public override CommandResult Execute(ICommandContext context, string[] args)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(args);

        if (args.Length != 1)
        {
            return CommandResult.Error("Usage: " + this.Usage);
        }

        if (!DiskRuntimeHelpers.TryParseSlotDrive(args[0], out var slot, out var drive, out var parseError))
        {
            return CommandResult.Error(parseError!);
        }

        if (!DiskRuntimeHelpers.TryGetSlotManager(context, out var slotManager, out var managerError))
        {
            return CommandResult.Error(managerError!);
        }

        var card = slotManager!.GetCard(slot);
        if (card is null)
        {
            return CommandResult.Error($"Slot {slot} is empty.");
        }

        int driveIndex = drive - 1;
        if (!TryResolveFlushTarget(card, slot, drive, driveIndex, out var flush, out var hasMedia, out var error))
        {
            return CommandResult.Error(error!);
        }

        if (!hasMedia)
        {
            return CommandResult.Error($"Slot {slot} drive {drive} is empty; nothing to flush.");
        }

        try
        {
            flush!(driveIndex);
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return CommandResult.Error($"Flush failed for slot {slot} drive {drive}: {ex.Message}");
        }

        context.Output.WriteLine($"Flushed slot {slot} drive {drive}.");
        return CommandResult.Ok();
    }

    private static bool TryResolveFlushTarget(
        ISlotCard card,
        int slot,
        int drive,
        int driveIndex,
        out Action<int>? flush,
        out bool hasMedia,
        out string? error)
    {
        flush = null;
        hasMedia = false;
        error = null;

        if (card is IDiskController diskController)
        {
            if (drive < 1 || drive > diskController.DriveCount)
            {
                error = $"Drive must be in 1..{diskController.DriveCount} for slot {slot}; got {drive}.";
                return false;
            }

            hasMedia = diskController.GetDriveSnapshot(driveIndex).HasMedia;
            flush = diskController.Flush;
            return true;
        }

        if (card is IBlockDeviceController blockController)
        {
            // Block cards expose units 1..8. UnitCount is how many are configured, not the
            // highest unit number, so a gap (unit 3 with no unit 2) is still a legal flush target.
            // An unconfigured unit in that range has nothing to flush.
            if (drive < 1 || drive > MaxBlockUnits)
            {
                error = $"Drive must be in 1..{MaxBlockUnits} for slot {slot}; got {drive}.";
                return false;
            }

            try
            {
                hasMedia = blockController.GetUnit(driveIndex).HasMedia;
            }
            catch (ArgumentOutOfRangeException)
            {
                // GetUnit throws when the unit was never configured. That is an empty bay,
                // not a failed flush.
                hasMedia = false;
            }

            flush = blockController.Flush;
            return true;
        }

        if (card is IFlushableStorage flushable)
        {
            if (drive < 1 || drive > flushable.DriveCount)
            {
                error = $"Drive must be in 1..{flushable.DriveCount} for slot {slot}; got {drive}.";
                return false;
            }

            hasMedia = true;
            flush = flushable.Flush;
            return true;
        }

        error = $"Slot {slot} ({card.Name}) is not a disk controller.";
        return false;
    }
}