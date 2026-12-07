// <copyright file="DiskEjectCommand.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Commands.DeviceCommands;

using BadMango.Emulator.Core.Drives;
using BadMango.Emulator.Debug.Abstractions;
using BadMango.Emulator.Debug.Infrastructure.Commands;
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
    public override string Usage => "disk-eject <slot|alias>:<unit> [--force]";

    /// <inheritdoc/>
    public string Synopsis => this.Usage;

    /// <inheritdoc/>
    public string DetailedDescription =>
        "Forces an immediate flush of any pending writes for the indicated drive and then " +
        "dismounts the image. Fails with a clear error when the drive is empty, when the " +
        "underlying flush fails (in which case the image stays mounted, per PRD FR-R2), " +
        "or when the unit is non-removable (e.g. a hard-disk volume).";

    /// <inheritdoc/>
    public IReadOnlyList<CommandOption> Options { get; } =
    [
        new CommandOption(
            "--force",
            null,
            "flag",
            "Override DrivePort busy-lock checks. A forced eject flushes first.",
            null),
    ];

    /// <inheritdoc/>
    public IReadOnlyList<string> Examples { get; } =
    [
        "disk-eject 6:1",
        "disk eject 6:2",
        "disk eject driveport:1 --force",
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

        if (args.Length is < 1 or > 2)
        {
            return CommandResult.Error("Usage: " + this.Usage);
        }

        bool force = false;
        if (args.Length == 2)
        {
            if (!string.Equals(args[1], "--force", StringComparison.OrdinalIgnoreCase))
            {
                return CommandResult.Error($"Unknown option: '{args[1]}'.");
            }

            force = true;
        }

        if (!DiskRuntimeHelpers.TryParseDriveTarget(args[0], out ControllerAddress? address, out int drive, out string? parseError)
            || address is null)
        {
            return CommandResult.Error(parseError!);
        }

        if (!DiskRuntimeHelpers.TryRequireDriveHost(context, out string? managerError))
        {
            return CommandResult.Error(managerError!);
        }

        if (context is not DebugContext debug || debug.GetSharedSession() is not IMachineIoSession session)
        {
            return CommandResult.Error("No machine I/O session is available.");
        }

        DiskEjectReceipt receipt;
        try
        {
            receipt = session.EjectDisk(address, drive, force ? EjectKind.Force : EjectKind.Unmount);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException or IOException or UnauthorizedAccessException)
        {
            return CommandResult.Error(ex.Message);
        }

        context.Output.WriteLine(receipt.RecoveryMessage ?? $"Ejected {address.PhraseLabel} drive {drive}.");
        return CommandResult.Ok();
    }
}