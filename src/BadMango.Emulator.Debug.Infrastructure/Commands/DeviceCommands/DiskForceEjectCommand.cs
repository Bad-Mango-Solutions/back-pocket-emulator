// <copyright file="DiskForceEjectCommand.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Commands.DeviceCommands;

using BadMango.Emulator.Core.Drives;
using BadMango.Emulator.Debug.Abstractions;
using BadMango.Emulator.Debug.Infrastructure.Commands;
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
    public override string Usage => "disk-force-eject <slot|alias>:<unit>";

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

        try
        {
            session.EjectDisk(address, drive, EjectKind.Force);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException or IOException or UnauthorizedAccessException)
        {
            return CommandResult.Error(ex.Message);
        }

        context.Output.WriteLine($"Force-ejected {address.PhraseLabel} drive {drive}.");
        return CommandResult.Ok();
    }
}