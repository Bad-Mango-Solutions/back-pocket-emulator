// <copyright file="DiskFlushCommand.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Commands.DeviceCommands;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Drives;
using BadMango.Emulator.Debug.Abstractions;
using BadMango.Emulator.Debug.Infrastructure.Commands;
using BadMango.Emulator.Devices;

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
    public override string Usage => "disk-flush <slot|alias>:<unit>";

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
            session.FlushDisk(address, drive);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException or IOException or UnauthorizedAccessException)
        {
            return CommandResult.Error(ex.Message);
        }

        context.Output.WriteLine($"Flushed {address.PhraseLabel} drive {drive}.");
        return CommandResult.Ok();
    }
}