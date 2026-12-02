// <copyright file="BootScanCommand.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Commands;

using System.Globalization;

using BadMango.Emulator.Bus;

/// <summary>
/// Shows and controls scan-initiated boot policy.
/// </summary>
public sealed class BootScanCommand : CommandHandlerBase, ICommandHelp
{
    /// <summary>
    /// Initializes a new instance of the <see cref="BootScanCommand"/> class.
    /// </summary>
    public BootScanCommand()
        : base("bootscan", "Show or set scan-initiated boot order")
    {
    }

    /// <inheritdoc />
    public override string Usage => "bootscan [override <target> [<target>...]] | [clear]";

    /// <inheritdoc />
    public string Synopsis => this.Usage;

    /// <inheritdoc />
    public string DetailedDescription =>
        "Shows the scan-initiated boot policy driven by the monitor-ROM SLOOP trap. " +
        "With no arguments, prints whether the trap is armed, skipEmptyDrives, the configured order, " +
        "any pending one-shot override, and the effective preview order. " +
        "'bootscan override ...' sets a one-shot order consumed by the next scan-initiated boot. " +
        "'bootscan clear' clears that pending override.";

    /// <inheritdoc />
    public IReadOnlyList<CommandOption> Options { get; } = [];

    /// <inheritdoc />
    public IReadOnlyList<string> Examples { get; } =
    [
        "bootscan",
        "bootscan override 5:1 6",
        "bootscan clear",
    ];

    /// <inheritdoc />
    public string? SideEffects =>
        "Can set or clear one-shot scan-initiated boot target overrides for the next boot scan.";

    /// <inheritdoc />
    public IReadOnlyList<string> SeeAlso { get; } = ["boot", "reset", "slot", "disk"];

    /// <inheritdoc />
    public override CommandResult Execute(ICommandContext context, string[] args)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context is not IDebugContext debug || debug.Machine is null)
        {
            return CommandResult.Error("No machine is attached.");
        }

        if (debug.Machine.GetComponent<BootScanTrapController>() is not BootScanTrapController policy)
        {
            return CommandResult.Error("Boot scan policy is unavailable on this machine.");
        }

        if (args.Length == 0)
        {
            return CommandResult.Ok(RenderStatus(policy));
        }

        if (args.Length == 1 && string.Equals(args[0], "clear", StringComparison.OrdinalIgnoreCase))
        {
            policy.ClearOneShotOverride();
            return CommandResult.Ok("Cleared pending one-shot boot scan override.");
        }

        if (args.Length >= 2 && string.Equals(args[0], "override", StringComparison.OrdinalIgnoreCase))
        {
            string[] targets = ParseTargets(args[1..]);
            if (!policy.TrySetOneShotOverride(targets, out string? error))
            {
                return CommandResult.Error(error ?? "Invalid boot scan override.");
            }

            return CommandResult.Ok(
                string.Format(
                    CultureInfo.InvariantCulture,
                    "Set one-shot boot scan override: {0}.",
                    string.Join(", ", targets)));
        }

        return CommandResult.UsageError("Usage: bootscan [override <target> [<target>...]] | [clear]");
    }

    private static string[] ParseTargets(string[] raw)
    {
        var targets = new List<string>();
        foreach (string token in raw)
        {
            foreach (string split in token.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!string.IsNullOrWhiteSpace(split))
                {
                    targets.Add(split);
                }
            }
        }

        return targets.ToArray();
    }

    private static string RenderStatus(BootScanTrapController policy)
    {
        string configured = policy.ConfiguredOrder.Count == 0
            ? "(none)"
            : string.Join(", ", policy.ConfiguredOrder);
        string pending = policy.PendingOverride.Count == 0
            ? "(none)"
            : string.Join(", ", policy.PendingOverride);
        string effective = policy.EffectiveOrderPreview.Count == 0
            ? "(none)"
            : string.Join(", ", policy.EffectiveOrderPreview);
        return string.Format(
            CultureInfo.InvariantCulture,
            "Boot scan trap: {0}{1}skipEmptyDrives: {2}{1}Configured order: {3}{1}Pending one-shot override: {4}{1}Effective order preview: {5}",
            policy.IsArmed ? "armed" : "unarmed",
            Environment.NewLine,
            policy.SkipEmptyDrives ? "on" : "off",
            configured,
            pending,
            effective);
    }
}