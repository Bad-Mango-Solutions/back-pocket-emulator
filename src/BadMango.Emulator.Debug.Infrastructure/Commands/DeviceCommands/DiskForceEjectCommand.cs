// <copyright file="DiskForceEjectCommand.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Commands.DeviceCommands;

using BadMango.Emulator.Devices;
using BadMango.Emulator.Storage.Media;

/// <summary>
/// Force-ejects media from a controller drive.
/// </summary>
[DeviceDebugCommand]
public sealed class DiskForceEjectCommand : CommandHandlerBase, ICommandHelp
{
    /// <summary>
    /// Initializes a new instance of the <see cref="DiskForceEjectCommand"/> class.
    /// </summary>
    public DiskForceEjectCommand()
        : base("disk-force-eject", "Force dismount a disk image from a controller drive")
    {
    }

    /// <inheritdoc/>
    public override IReadOnlyList<string> Aliases { get; } = ["diskforceeject"];

    /// <inheritdoc/>
    public override string Usage => "disk-force-eject <slot>:<drive>";

    /// <inheritdoc/>
    public string Synopsis => this.Usage;

    /// <inheritdoc/>
    public string DetailedDescription =>
        "Force-ejects the target drive. On SmartPort removable block units this always " +
        "drops mounted media, even when flush fails. On Disk II this matches disk-eject " +
        "behavior (flush failure leaves the disk mounted).";

    /// <inheritdoc/>
    public IReadOnlyList<CommandOption> Options { get; } = [];

    /// <inheritdoc/>
    public IReadOnlyList<string> Examples { get; } =
    [
        "disk-force-eject 5:1",
        "disk force-eject 6:1",
    ];

    /// <inheritdoc/>
    public string? SideEffects =>
        "Dismounts media and releases tracked mounted-image handles for the target drive.";

    /// <inheritdoc/>
    public IReadOnlyList<string> SeeAlso { get; } = ["disk", "disk-eject", "disk-insert", "disk-flush"];

    /// <inheritdoc/>
    public override CommandResult Execute(ICommandContext context, string[] args)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(args);

        if (args.Length != 1)
        {
            return CommandResult.Error("Usage: " + this.Usage);
        }

        if (!DiskRuntimeHelpers.TryParseSlotDrive(args[0], out int slot, out int drive, out string? parseError))
        {
            return CommandResult.Error(parseError!);
        }

        if (!DiskRuntimeHelpers.TryGetSlotManager(context, out var slotManager, out string? managerError))
        {
            return CommandResult.Error(managerError!);
        }

        if (!DiskRuntimeHelpers.TryGetDiskOrBlockController(
                slotManager!,
                slot,
                drive,
                out var diskController,
                out var blockController,
                out int driveIndex,
                out string? controllerError))
        {
            return CommandResult.Error(controllerError!);
        }

        return diskController is not null
            ? EjectDiskController(context, slot, drive, driveIndex, diskController)
            : EjectBlockController(context, slot, drive, driveIndex, blockController!);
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
            return CommandResult.Error($"Force-eject failed for slot {slot} drive {drive}: {ex.Message}");
        }

        if (!ejected)
        {
            DriveSnapshot snapshot = controller.GetDriveSnapshot(driveIndex);
            return snapshot.HasMedia
                ? CommandResult.Error($"Force-eject of slot {slot} drive {drive} rejected: flush failed (image remains mounted).")
                : CommandResult.Error($"Slot {slot} drive {drive} is already empty.");
        }

        ReleaseTrackedMount(context, slot, driveIndex);
        context.Output.WriteLine($"Force-ejected slot {slot} drive {drive}.");
        return CommandResult.Ok();
    }

    private static CommandResult EjectBlockController(
        ICommandContext context,
        int slot,
        int drive,
        int driveIndex,
        IBlockDeviceController blockController)
    {
        BlockUnitSnapshot unit;
        try
        {
            unit = blockController.GetUnit(driveIndex);
        }
        catch (ArgumentOutOfRangeException)
        {
            return CommandResult.Error($"Drive {drive} is not configured for slot {slot}.");
        }

        if (!unit.Removable)
        {
            return CommandResult.Error($"Slot {slot} drive {drive} is not removable (kind: {unit.Kind}).");
        }

        if (!unit.HasMedia)
        {
            return CommandResult.Error($"Slot {slot} drive {drive} is already empty.");
        }

        bool ejected;
        try
        {
            ejected = blockController.Eject(driveIndex, EjectKind.Force);
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or InvalidOperationException)
        {
            return CommandResult.Error($"Force-eject failed for slot {slot} drive {drive}: {ex.Message}");
        }

        if (!ejected)
        {
            return CommandResult.Error($"Force-eject of slot {slot} drive {drive} was rejected.");
        }

        ReleaseTrackedMount(context, slot, driveIndex);
        context.Output.WriteLine($"Force-ejected slot {slot} drive {drive}.");
        return CommandResult.Ok();
    }

    private static void ReleaseTrackedMount(ICommandContext context, int slot, int driveIndex)
    {
        if (context is IDebugContext debugContext && !debugContext.MountedDisks.IsDisposed)
        {
            try
            {
                debugContext.MountedDisks.Release(slot, driveIndex);
            }
            catch (ObjectDisposedException)
            {
                // Registry disposal raced with release; eject already completed.
            }
        }
    }
}