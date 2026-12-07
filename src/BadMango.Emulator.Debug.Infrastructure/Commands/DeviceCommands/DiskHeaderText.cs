// <copyright file="DiskHeaderText.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Commands.DeviceCommands;

using System.Globalization;
using System.Text;

using BadMango.Emulator.Debug.Abstractions;

/// <summary>
/// Text and JSON-payload formatting for disk header check and repair.
/// </summary>
internal static class DiskHeaderText
{
    /// <summary>Formats a check report.</summary>
    /// <param name="payload">The findings.</param>
    /// <returns>The human-readable report.</returns>
    internal static string FormatCheck(DiskHeaderCheckPayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var text = new StringBuilder();
        text.Append("Disk check: ");
        text.Append(payload.Location);
        text.Append('\n');
        text.Append("Source: ");
        text.Append(payload.Source);
        text.Append('\n');
        text.Append("Media blocks: ");
        text.Append(payload.MediaBlocks is int blocks ? blocks.ToString(CultureInfo.InvariantCulture) : "unknown");
        text.Append('\n');
        if (payload.Findings.Count == 0)
        {
            text.Append("No header findings.");
            text.Append('\n');
        }
        else
        {
            foreach (var finding in payload.Findings)
            {
                AppendFinding(text, finding);
            }
        }

        text.Append(FormattableString.Invariant(
            $"Findings: {payload.Findings.Count} ({payload.ErrorCount} errors, {payload.WarningCount} warnings, {payload.InfoCount} info)"));
        text.Append('\n');
        return text.ToString();
    }

    /// <summary>Formats a repair report, including the dry-run patch list.</summary>
    /// <param name="payload">The repair result.</param>
    /// <returns>The human-readable report.</returns>
    internal static string FormatRepair(DiskHeaderRepairPayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var text = new StringBuilder();
        text.Append("Disk repair: ");
        text.Append(payload.Location);
        text.Append('\n');
        text.Append("Findings on the original:\n");
        if (payload.Check.Findings.Count == 0)
        {
            text.Append("No header findings.\n");
        }
        else
        {
            foreach (var finding in payload.Check.Findings)
            {
                AppendFinding(text, finding);
            }
        }

        if (payload.PatchCount == 0)
        {
            text.Append("No data-safe byte patches. The original was not changed.\n");
        }
        else
        {
            text.Append(payload.DryRun ? "Dry run: no bytes written.\n" : "Planned byte patches:\n");
            foreach (var patch in payload.Patches)
            {
                text.Append(FormatPatch(patch));
                text.Append('\n');
            }
        }

        foreach (var note in payload.Notes)
        {
            text.Append("Note: ");
            text.Append(note);
            text.Append('\n');
        }

        if (payload.WroteFile && payload.OutputPath is not null)
        {
            text.Append("Wrote: ");
            text.Append(payload.OutputPath);
            text.Append('\n');
        }
        else if (payload.DryRun && payload.OutputPath is not null)
        {
            text.Append("Would write: ");
            text.Append(payload.OutputPath);
            text.Append('\n');
        }

        return text.ToString();
    }

    /// <summary>Copies a patch into the JSON payload shape.</summary>
    /// <param name="edit">The patch.</param>
    /// <returns>The payload record.</returns>
    internal static DiskHeaderPatchPayload ToPayload(DiskHeaderEdit edit)
    {
        ArgumentNullException.ThrowIfNull(edit);
        return new DiskHeaderPatchPayload(
            edit.Block,
            edit.Offset,
            edit.FileOffset,
            Convert.ToHexString(edit.OldBytes),
            Convert.ToHexString(edit.NewBytes),
            edit.Description);
    }

    /// <summary>Formats one patch as <c>block</c>, offset, and old bytes to new bytes.</summary>
    /// <param name="patch">The patch.</param>
    /// <returns>One display line without a trailing newline.</returns>
    internal static string FormatPatch(DiskHeaderPatchPayload patch)
    {
        ArgumentNullException.ThrowIfNull(patch);
        var where = patch.Block is int block
            ? FormattableString.Invariant($"block {block} offset ${patch.Offset:X}")
            : FormattableString.Invariant($"2MG header offset ${patch.Offset:X}");
        var count = patch.NewHex.Length / 2;
        return count > 8
            ? FormattableString.Invariant($"{where}: {count} bytes changed")
            : FormattableString.Invariant($"{where}: {SpaceHex(patch.OldHex)} → {SpaceHex(patch.NewHex)}");
    }

    private static void AppendFinding(StringBuilder text, DiskHeaderFindingPayload finding)
    {
        text.Append(finding.Severity);
        text.Append(' ');
        text.Append(finding.Code);
        text.Append(": ");
        text.Append(finding.Message);
        text.Append("\n  Fix: ");
        text.Append(finding.Fix);
        text.Append('\n');
    }

    private static string SpaceHex(string hex)
    {
        if (hex.Length <= 2)
        {
            return hex;
        }

        var text = new StringBuilder(hex.Length + (hex.Length / 2));
        for (var index = 0; index < hex.Length; index += 2)
        {
            if (index > 0)
            {
                text.Append(' ');
            }

            text.Append(hex.AsSpan(index, Math.Min(2, hex.Length - index)));
        }

        return text.ToString();
    }
}