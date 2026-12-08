// <copyright file="DiskModeCommand.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Commands.DeviceCommands;

using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Drives;
using BadMango.Emulator.Debug.Abstractions;
using BadMango.Emulator.Debug.Infrastructure.Commands;
using BadMango.Emulator.Devices;

/// <summary>
/// Sets the runtime mode for a DrivePort <c>floppy525</c> profile unit.
/// </summary>
[DeviceDebugCommand]
public sealed class DiskModeCommand : CommandHandlerBase, ICommandHelp
{
    /// <summary>
    /// Initializes a new instance of the <see cref="DiskModeCommand"/> class.
    /// </summary>
    public DiskModeCommand()
        : base("disk-mode", "Set runtime mode for a DrivePort floppy525 unit")
    {
    }

    /// <inheritdoc />
    public override IReadOnlyList<string> Aliases { get; } = ["diskmode"];

    /// <inheritdoc />
    public override string Usage => "disk-mode <slot|alias>:<unit> <nibble|sector|block|auto> [--force]";

    /// <inheritdoc />
    public string Synopsis => this.Usage;

    /// <inheritdoc />
    public string DetailedDescription =>
        "Switches one DrivePort floppy525 profile unit between nibble-side and block routing at runtime. " +
        "The switch is rejected when the unit is busy unless --force is supplied.";

    /// <inheritdoc />
    public IReadOnlyList<CommandOption> Options { get; } =
    [
        new CommandOption(
            "--force",
            null,
            "flag",
            "Override DrivePort busy-lock checks. A forced switch flushes first.",
            null),
    ];

    /// <inheritdoc />
    public IReadOnlyList<string> Examples { get; } =
    [
        "disk-mode driveport:1 block",
        "disk-mode driveport:1 sector",
        "disk mode 5:1 auto --force",
    ];

    /// <inheritdoc />
    public string? SideEffects =>
        "May flush pending writes and may raise the block disk-switched condition when the active routing changes.";

    /// <inheritdoc />
    public IReadOnlyList<string> SeeAlso { get; } = ["disk", "disk-insert", "disk-eject", "disk-drives"];

    /// <inheritdoc />
    public override CommandResult Execute(ICommandContext context, string[] args)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(args);
        if (args.Length is < 2 or > 3)
        {
            return CommandResult.Error("Usage: " + this.Usage);
        }

        if (!DiskRuntimeHelpers.TryParseDriveTarget(args[0], out ControllerAddress? address, out int drive, out string? parseError)
            || address is null)
        {
            return CommandResult.Error(parseError!);
        }

        if (!TryParseMode(args[1], out Floppy525Mode mode))
        {
            return CommandResult.Error($"Unknown mode '{args[1]}'. Expected nibble, sector, block, or auto.");
        }

        bool force = false;
        if (args.Length == 3)
        {
            if (!string.Equals(args[2], "--force", StringComparison.OrdinalIgnoreCase))
            {
                return CommandResult.Error($"Unknown option: '{args[2]}'.");
            }

            force = true;
        }

        if (!DiskRuntimeHelpers.TryRequireDriveHost(context, out string? managerError))
        {
            return CommandResult.Error(managerError!);
        }

        if (context is not DebugContext debug || debug.GetSharedSession() is not IMachineIoSession session)
        {
            return CommandResult.Error("No machine I/O session is available.");
        }

        Floppy525Mode resolved;
        try
        {
            resolved = session.SetDiskMode(address, drive, mode, force);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException or IOException or UnauthorizedAccessException)
        {
            return CommandResult.Error(ex.Message);
        }

        if (session.TryGetDiskModes(address, drive, out Floppy525Mode offered, out Floppy525Mode active))
        {
            context.Output.WriteLine(
                $"Set {address.PhraseLabel} drive {drive} mode: offered={offered.ToString().ToLowerInvariant()} active={active.ToString().ToLowerInvariant()}.");
        }
        else
        {
            context.Output.WriteLine($"Set {address.PhraseLabel} drive {drive} mode to {resolved.ToString().ToLowerInvariant()}.");
        }

        return CommandResult.Ok();
    }

    private static bool TryParseMode(string raw, out Floppy525Mode mode)
    {
        mode = Floppy525Mode.Auto;
        if (string.Equals(raw, "nibble", StringComparison.OrdinalIgnoreCase))
        {
            mode = Floppy525Mode.Nibble;
            return true;
        }

        if (string.Equals(raw, "block", StringComparison.OrdinalIgnoreCase))
        {
            mode = Floppy525Mode.Block;
            return true;
        }

        if (string.Equals(raw, "sector", StringComparison.OrdinalIgnoreCase))
        {
            mode = Floppy525Mode.Sector;
            return true;
        }

        if (string.Equals(raw, "auto", StringComparison.OrdinalIgnoreCase))
        {
            mode = Floppy525Mode.Auto;
            return true;
        }

        return false;
    }
}