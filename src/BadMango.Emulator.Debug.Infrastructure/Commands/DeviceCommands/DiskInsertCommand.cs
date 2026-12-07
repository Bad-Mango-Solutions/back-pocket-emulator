// <copyright file="DiskInsertCommand.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Commands.DeviceCommands;

using BadMango.Emulator.Core.Drives;
using BadMango.Emulator.Debug.Abstractions;
using BadMango.Emulator.Debug.Infrastructure.Commands;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Storage.Formats;
using BadMango.Emulator.Storage.Media;

/// <summary>
/// Mounts a removable disk image into a live controller drive at runtime (PRD §6.5 FR-DC4).
/// </summary>
/// <remarks>
/// <para>
/// Implements <c>disk insert &lt;slot&gt;:&lt;drive&gt; &lt;path&gt; [--write-protect]</c>.
/// Resolves the image path through <see cref="IDebugPathResolver"/> (FR-DC0), opens it
/// through the same <see cref="DiskImageFactory"/> that runtime controllers use, and
/// mounts the image through either <see cref="IDiskController"/> or
/// <see cref="IBlockDeviceController"/>.
/// </para>
/// <para>
/// Fails with a clear error when the targeted slot is empty or holds a non-disk card,
/// when the drive index is out of range, when the image format does not match the
/// controller (e.g. attempting to mount a 3.5" / block-only image on a 5.25"
/// <see cref="IDiskController"/> that consumes <see cref="I525Media"/>), or when the
/// image cannot be opened. The <c>--write-protect</c> flag opens the image read-only so
/// the resulting medium reports <see cref="I525Media.IsReadOnly"/>.
/// </para>
/// </remarks>
[DeviceDebugCommand]
public sealed class DiskInsertCommand : CommandHandlerBase, ICommandHelp
{
    /// <summary>
    /// Initializes a new instance of the <see cref="DiskInsertCommand"/> class.
    /// </summary>
    public DiskInsertCommand()
        : base("disk-insert", "Mount a disk image into a live controller drive")
    {
    }

    /// <inheritdoc/>
    public override IReadOnlyList<string> Aliases { get; } = ["diskinsert"];

    /// <inheritdoc/>
    public override string Usage => "disk-insert <slot|alias>:<unit> <path> [--write-protect] [--force]";

    /// <inheritdoc/>
    public string Synopsis => this.Usage;

    /// <inheritdoc/>
    public string DetailedDescription =>
        "Opens the supplied image through the same DiskImageFactory used by profile " +
        "loading and mounts it into the indicated controller drive at runtime. The drive " +
        "must be removable (Disk II drives and SmartPort 3.5\" units are; hard-disk units " +
        "are not). Image-format mismatches (e.g. a 3.5\"/block-only image targeting a " +
        "5.25\" Disk II drive) are rejected with a clear error.";

    /// <inheritdoc/>
    public IReadOnlyList<CommandOption> Options { get; } =
    [
        new CommandOption(
            "--write-protect",
            null,
            "flag",
            "Open the image read-only so the mounted medium reports write-protect.",
            null),
        new CommandOption(
            "--force",
            null,
            "flag",
            "Override DrivePort busy-lock checks. A forced insert flushes first.",
            null),
    ];

    /// <inheritdoc/>
    public IReadOnlyList<string> Examples { get; } =
    [
        "disk-insert 6:1 game.dsk",
        "disk-insert 6:2 library://disks/utilities.dsk --write-protect",
        "disk-insert driveport:1 game.dsk --force",
    ];

    /// <inheritdoc/>
    public string? SideEffects =>
        "Opens the image file and mounts it into the controller. When the controller " +
        "is actively transferring (motor on), the swap is deferred to the next " +
        "scheduler turn (PRD FR-R1) so the controller never observes a half-mounted " +
        "drive mid-byte; otherwise the mount is applied immediately so the image is " +
        "visible to a subsequent boot before the machine has started. If the targeted " +
        "drive already has a removable disk mounted, the prior disk is implicitly " +
        "ejected (flush-before-eject, PRD FR-R2) before the new image is mounted; if " +
        "that flush fails the insert is rejected and the prior disk remains mounted.";

    /// <inheritdoc/>
    public IReadOnlyList<string> SeeAlso { get; } = ["disk", "disk-drives", "disk-eject", "disk-flush"];

    /// <inheritdoc/>
    public override CommandResult Execute(ICommandContext context, string[] args)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(args);

        if (args.Length < 2)
        {
            return CommandResult.Error("Usage: " + this.Usage);
        }

        var target = args[0];
        var rawPath = args[1];
        var writeProtect = false;
        var force = false;

        for (var i = 2; i < args.Length; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "--write-protect":
                    writeProtect = true;
                    break;
                case "--force":
                    force = true;
                    break;
                default:
                    return CommandResult.Error($"Unknown option: '{args[i]}'.");
            }
        }

        if (!DiskRuntimeHelpers.TryParseDriveTarget(target, out ControllerAddress? address, out int drive, out string? parseError)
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

        try
        {
            session.MountDisk(address, drive, rawPath, writeProtect, force);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException or FileNotFoundException or IOException or UnauthorizedAccessException)
        {
            return CommandResult.Error(ex.Message);
        }

        string summary = writeProtect
            ? $"Inserted '{rawPath}' (write-protected) into {address.PhraseLabel} drive {drive}."
            : $"Inserted '{rawPath}' into {address.PhraseLabel} drive {drive}.";
        context.Output.WriteLine(summary);
        return CommandResult.Ok();
    }
}