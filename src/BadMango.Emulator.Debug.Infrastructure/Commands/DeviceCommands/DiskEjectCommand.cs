// <copyright file="DiskEjectCommand.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Commands.DeviceCommands;

using BadMango.Emulator.Devices;
using BadMango.Emulator.Storage.Media;

/// <summary>
/// Flushes and dismounts a disk image from a live controller drive (PRD §6.5 FR-DC5).
/// </summary>
/// <remarks>
/// <para>
/// Implements <c>disk eject &lt;slot&gt;:&lt;drive&gt;</c>. Disk II drives use
/// <see cref="IDiskController.Eject"/>. SmartPort block units use
/// <see cref="IBlockDeviceController.Eject"/> with <see cref="EjectKind.Soft"/>.
/// </para>
/// </remarks>
[DeviceDebugCommand]
public sealed class DiskEjectCommand : CommandHandlerBase, ICommandHelp
{
    /// <summary>
    /// Initializes a new instance of the <see cref="DiskEjectCommand"/> class.
    /// </summary>
    public DiskEjectCommand()
        : base("disk-eject", "Flush and dismount a disk image from a controller drive")
    {
    }

    /// <inheritdoc/>
    public override IReadOnlyList<string> Aliases { get; } = ["diskeject"];

    /// <inheritdoc/>
    public override string Usage => "disk-eject <slot>:<drive>";

    /// <inheritdoc/>
    public string Synopsis => this.Usage;

    /// <inheritdoc/>
    public string DetailedDescription =>
        "Forces an immediate flush of any pending writes for the indicated drive and then " +
        "dismounts the image. Fails with a clear error when the drive is empty, when the " +
        "underlying flush fails (in which case the image stays mounted, per PRD FR-R2), " +
        "or when the unit is non-removable (e.g. a hard-disk volume).";

    /// <inheritdoc/>
    public IReadOnlyList<CommandOption> Options { get; } = [];

    /// <inheritdoc/>
    public IReadOnlyList<string> Examples { get; } =
    [
        "disk-eject 6:1",
        "disk eject 6:2",
    ];

    /// <inheritdoc/>
    public string? SideEffects =>
        "Flushes pending writes to disk and dismounts the medium. The actual swap is " +
        "deferred to the next scheduler turn (PRD FR-R1).";

    /// <inheritdoc/>
    public IReadOnlyList<string> SeeAlso { get; } = ["disk", "disk-drives", "disk-insert", "disk-force-eject", "disk-flush"];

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

        if (!DiskRuntimeHelpers.TryGetDiskOrBlockController(
                slotManager!,
                slot,
                drive,
                out var diskController,
                out var blockController,
                out var driveIndex,
                out var ctlError))
        {
            return CommandResult.Error(ctlError!);
        }

        if (diskController is not null)
        {
            return EjectDiskController(context, slot, drive, driveIndex, diskController);
        }

        return EjectBlockController(context, slot, drive, driveIndex, blockController!, kind: EjectKind.Soft);
    }

    private static CommandResult EjectDiskController(
        ICommandContext context,
        int slot,
        int drive,
        int driveIndex,
        IDiskController controller)
    {
        bool ejected;
        try
        {
            ejected = controller.Eject(driveIndex);
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or InvalidOperationException)
        {
            return CommandResult.Error($"Eject failed for slot {slot} drive {drive}: {ex.Message}");
        }

        if (!ejected)
        {
            // Eject returns false when the drive was empty OR when the flush failed and
            // the eject was rejected per FR-R2. Distinguish via the snapshot.
            DriveSnapshot snapshot = controller.GetDriveSnapshot(driveIndex);
            return snapshot.HasMedia
                ? CommandResult.Error($"Eject of slot {slot} drive {drive} rejected: flush failed (image remains mounted).")
                : CommandResult.Error($"Slot {slot} drive {drive} is already empty.");
        }

        ReleaseTrackedMount(context, slot, driveIndex);
        context.Output.WriteLine($"Ejected slot {slot} drive {drive}.");
        return CommandResult.Ok();
    }

    private static CommandResult EjectBlockController(
        ICommandContext context,
        int slot,
        int drive,
        int driveIndex,
        IBlockDeviceController blockController,
        EjectKind kind)
    {
        BlockUnitSnapshot before;
        try
        {
            before = blockController.GetUnit(driveIndex);
        }
        catch (ArgumentOutOfRangeException)
        {
            return CommandResult.Error($"Drive {drive} is not configured for slot {slot}.");
        }

        if (!before.Removable)
        {
            return CommandResult.Error($"Slot {slot} drive {drive} is not removable (kind: {before.Kind}).");
        }

        if (!before.HasMedia)
        {
            return CommandResult.Error($"Slot {slot} drive {drive} is already empty.");
        }

        bool ejected;
        try
        {
            ejected = blockController.Eject(driveIndex, kind);
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or InvalidOperationException)
        {
            return CommandResult.Error($"Eject failed for slot {slot} drive {drive}: {ex.Message}");
        }

        if (!ejected)
        {
            if (kind == EjectKind.Force)
            {
                return CommandResult.Error($"Force-eject of slot {slot} drive {drive} was rejected.");
            }

            try
            {
                blockController.Flush(driveIndex);
                return CommandResult.Error($"Eject of slot {slot} drive {drive} rejected: unit is busy (image remains mounted).");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return CommandResult.Error($"Eject of slot {slot} drive {drive} rejected: flush failed (image remains mounted): {ex.Message}");
            }
        }

        ReleaseTrackedMount(context, slot, driveIndex);
        string verb = kind == EjectKind.Force ? "Force-ejected" : "Ejected";
        context.Output.WriteLine($"{verb} slot {slot} drive {drive}.");
        return CommandResult.Ok();
    }

    private static void ReleaseTrackedMount(ICommandContext context, int slot, int driveIndex)
    {
        // Release any DiskImageOpenResult the runtime insert path tracked for this drive
        // so the underlying file handle is closed instead of leaking until process exit.
        // Safe no-op if the medium was mounted by some other path (e.g. a profile load).
        // The Disk II hardware has no latch interlock — opening the drive door during a
        // read is always physically permitted — so a torn-down registry must NOT crash
        // the emulator. Consult IsDisposed first, and swallow any ObjectDisposedException
        // raised by a teardown race (logging-only) so the eject still completes cleanly.
        if (context is IDebugContext debugContext && !debugContext.MountedDisks.IsDisposed)
        {
            try
            {
                debugContext.MountedDisks.Release(slot, driveIndex);
            }
            catch (ObjectDisposedException)
            {
                // Registry was disposed between the IsDisposed check and the Release
                // call. The controller eject already happened; the file handle will be
                // reclaimed by the registry's own Dispose path. Don't fail the command.
            }
        }
    }
}