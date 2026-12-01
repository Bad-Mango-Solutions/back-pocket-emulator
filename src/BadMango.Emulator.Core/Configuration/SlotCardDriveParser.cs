// <copyright file="SlotCardDriveParser.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Configuration;

using System.Collections.Frozen;
using System.Text.Json;

using BadMango.Emulator.Storage;

/// <summary>
/// Parses storage-card drive declarations from a slot card configuration object.
/// </summary>
public static class SlotCardDriveParser
{
    private static readonly FrozenSet<string> BlockStorageCardTypes = new[]
    {
        "smartport",
        "scsi",
        "workstation",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> BlockDriveKeys = new[]
    {
        "unit",
        "kind",
        "backing",
        "image",
        "saveImage",
        "blocks",
        "removable",
        "writeProtect",
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> DiskIiDriveKeys = new[]
    {
        "unit",
        "kind",
        "backing",
        "image",
        "removable",
        "writeProtect",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>
    /// Parses <c>config.drives[]</c> for known storage card types.
    /// </summary>
    /// <param name="card">The slot-card profile entry.</param>
    /// <returns>The parsed declarations in profile order.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="card"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">Thrown when storage-card drive configuration is invalid.</exception>
    public static IReadOnlyList<DriveDeclaration> Parse(SlotCardProfile card)
    {
        ArgumentNullException.ThrowIfNull(card);

        if (string.Equals(card.Type, "disk-ii-compatible", StringComparison.OrdinalIgnoreCase))
        {
            return ParseDiskIi(card);
        }

        if (BlockStorageCardTypes.Contains(card.Type))
        {
            return ParseBlock(card);
        }

        return [];
    }

    private static IReadOnlyList<DriveDeclaration> ParseDiskIi(SlotCardProfile card)
    {
        JsonElement config = ReadConfigObject(card);
        RejectLegacyDriveKeys(config, card);
        if (!TryGetDrivesArray(config, card, out JsonElement drives))
        {
            return [];
        }

        var declarations = new List<DriveDeclaration>(drives.GetArrayLength());
        var units = new HashSet<int>();
        foreach (JsonElement entry in drives.EnumerateArray())
        {
            JsonElement drive = RequireDriveObject(entry, card);
            ValidateDriveKeys(drive, card, DiskIiDriveKeys);
            int unit = ReadRequiredUnit(drive, card, minUnit: 1, maxUnit: 2);
            EnsureUniqueUnit(units, unit, card);

            bool removable = ReadOptionalBoolean(drive, "removable", defaultValue: true, card, unit);
            if (!removable)
            {
                throw new InvalidOperationException(
                    $"Slot {card.Slot} ({card.Type}) drive unit {unit}: removable must be true for disk-ii-compatible drives.");
            }

            VolumeKind kind = ReadOptionalKind(drive, defaultValue: VolumeKind.Floppy525, card, unit);
            if (kind != VolumeKind.Floppy525)
            {
                throw new InvalidOperationException(
                    $"Slot {card.Slot} ({card.Type}) drive unit {unit}: kind must be 'floppy525' for disk-ii-compatible drives.");
            }

            VolumeBacking backing = ReadOptionalBackingOrInfer(
                drive,
                defaultValue: VolumeBacking.Image,
                explicitKind: null,
                card,
                unit);
            if (backing != VolumeBacking.Image)
            {
                throw new InvalidOperationException(
                    $"Slot {card.Slot} ({card.Type}) drive unit {unit}: backing must be 'image' for disk-ii-compatible drives.");
            }

            declarations.Add(new DriveDeclaration(
                Unit: unit,
                Kind: kind,
                Backing: backing,
                Image: ReadOptionalString(drive, "image", card, unit),
                SaveImage: null,
                Blocks: null,
                Removable: removable,
                WriteProtect: ReadOptionalBoolean(drive, "writeProtect", defaultValue: false, card, unit)));
        }

        return declarations;
    }

    private static IReadOnlyList<DriveDeclaration> ParseBlock(SlotCardProfile card)
    {
        JsonElement config = ReadConfigObject(card);
        RejectLegacyDriveKeys(config, card);
        if (!TryGetDrivesArray(config, card, out JsonElement drives))
        {
            return [];
        }

        var declarations = new List<DriveDeclaration>(drives.GetArrayLength());
        var units = new HashSet<int>();
        foreach (JsonElement entry in drives.EnumerateArray())
        {
            JsonElement drive = RequireDriveObject(entry, card);
            ValidateDriveKeys(drive, card, BlockDriveKeys);
            int unit = ReadRequiredUnit(drive, card, minUnit: 1, maxUnit: 8);
            EnsureUniqueUnit(units, unit, card);

            VolumeKind? explicitKind = TryReadOptionalKind(drive, card, unit);
            bool removable = ReadOptionalBoolean(
                drive,
                "removable",
                defaultValue: explicitKind is VolumeKind.Floppy35 or VolumeKind.Floppy525,
                card,
                unit);
            VolumeBacking backing = ReadOptionalBackingOrInfer(drive, defaultValue: VolumeBacking.Image, explicitKind, card, unit);
            VolumeKind kind = explicitKind ?? InferKind(backing, removable);
            int? blocks = ReadOptionalInt(drive, "blocks", card, unit);

            if (kind is VolumeKind.Floppy35 or VolumeKind.Floppy525 && !removable)
            {
                string kindName = kind == VolumeKind.Floppy525 ? "floppy525" : "floppy35";
                throw new InvalidOperationException(
                    $"Slot {card.Slot} ({card.Type}) drive unit {unit}: kind '{kindName}' cannot set removable false. {kindName} units are removable.");
            }

            if (blocks.HasValue
                && BlockDriveMediaSizes.HasCompatibilityList(kind.ToString())
                && !BlockDriveMediaSizes.IsAllowed(kind.ToString(), blocks.Value))
            {
                throw new InvalidOperationException(
                    $"Slot {card.Slot} ({card.Type}) drive unit {unit}: {BlockDriveMediaSizes.FormatMiss(kind.ToString(), blocks.Value)}");
            }

            if (backing == VolumeBacking.Ram && kind != VolumeKind.Ram)
            {
                throw new InvalidOperationException(
                    $"Slot {card.Slot} ({card.Type}) drive unit {unit}: backing 'ram' requires kind 'ram'.");
            }

            if (kind == VolumeKind.Ram && backing != VolumeBacking.Ram)
            {
                throw new InvalidOperationException(
                    $"Slot {card.Slot} ({card.Type}) drive unit {unit}: kind 'ram' requires backing 'ram'.");
            }

            declarations.Add(new DriveDeclaration(
                Unit: unit,
                Kind: kind,
                Backing: backing,
                Image: ReadOptionalString(drive, "image", card, unit),
                SaveImage: ReadOptionalString(drive, "saveImage", card, unit),
                Blocks: blocks,
                Removable: removable,
                WriteProtect: ReadOptionalBoolean(drive, "writeProtect", defaultValue: false, card, unit)));
        }

        return declarations;
    }

    private static JsonElement ReadConfigObject(SlotCardProfile card)
    {
        if (card.Config is not { ValueKind: JsonValueKind.Object } config)
        {
            return default;
        }

        return config;
    }

    private static bool TryGetDrivesArray(JsonElement config, SlotCardProfile card, out JsonElement drives)
    {
        drives = default;
        if (config.ValueKind != JsonValueKind.Object || !config.TryGetProperty("drives", out drives))
        {
            return false;
        }

        if (drives.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidOperationException(
                $"Slot {card.Slot} ({card.Type}) config.drives must be an array.");
        }

        return true;
    }

    private static void RejectLegacyDriveKeys(JsonElement config, SlotCardProfile card)
    {
        if (config.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (config.TryGetProperty("drive1", out _) || config.TryGetProperty("drive2", out _))
        {
            throw new InvalidOperationException(
                $"Slot {card.Slot} ({card.Type}) uses retired drive1/drive2 keys. Use config.drives instead.");
        }
    }

    private static JsonElement RequireDriveObject(JsonElement entry, SlotCardProfile card)
    {
        if (entry.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException(
                $"Slot {card.Slot} ({card.Type}) config.drives entries must be objects.");
        }

        return entry;
    }

    private static void ValidateDriveKeys(JsonElement drive, SlotCardProfile card, FrozenSet<string> allowedKeys)
    {
        foreach (JsonProperty property in drive.EnumerateObject())
        {
            if (allowedKeys.Contains(property.Name))
            {
                continue;
            }

            int? unit = null;
            if (drive.TryGetProperty("unit", out JsonElement unitValue)
                && unitValue.ValueKind == JsonValueKind.Number
                && unitValue.TryGetInt32(out int parsedUnit))
            {
                unit = parsedUnit;
            }

            string unitDescription = unit.HasValue ? $"unit {unit.Value}" : "unit";
            string hint = string.Equals(property.Name, "type", StringComparison.Ordinal)
                ? " Did you mean 'kind'?"
                : string.Empty;
            throw new InvalidOperationException(
                $"Slot {card.Slot} ({card.Type}) drive {unitDescription}: unknown key '{property.Name}'.{hint}");
        }
    }

    private static int ReadRequiredUnit(JsonElement drive, SlotCardProfile card, int minUnit, int maxUnit)
    {
        if (!drive.TryGetProperty("unit", out JsonElement unitValue) || unitValue.ValueKind != JsonValueKind.Number || !unitValue.TryGetInt32(out int unit))
        {
            throw new InvalidOperationException(
                $"Slot {card.Slot} ({card.Type}) config.drives entries require an integer unit.");
        }

        if (unit < minUnit || unit > maxUnit)
        {
            throw new InvalidOperationException(
                $"Slot {card.Slot} ({card.Type}) drive unit {unit} is out of range ({minUnit}..{maxUnit}).");
        }

        return unit;
    }

    private static void EnsureUniqueUnit(HashSet<int> seenUnits, int unit, SlotCardProfile card)
    {
        if (!seenUnits.Add(unit))
        {
            throw new InvalidOperationException(
                $"Slot {card.Slot} ({card.Type}) config.drives has duplicate unit {unit}.");
        }
    }

    private static VolumeKind ReadOptionalKind(JsonElement drive, VolumeKind defaultValue, SlotCardProfile card, int unit)
    {
        if (!drive.TryGetProperty("kind", out JsonElement value))
        {
            return defaultValue;
        }

        return ParseKind(value, card, unit);
    }

    private static VolumeKind? TryReadOptionalKind(JsonElement drive, SlotCardProfile card, int unit)
    {
        return drive.TryGetProperty("kind", out JsonElement value)
            ? ParseKind(value, card, unit)
            : null;
    }

    private static VolumeKind InferKind(VolumeBacking backing, bool removable)
    {
        if (backing == VolumeBacking.Ram)
        {
            return VolumeKind.Ram;
        }

        if (removable)
        {
            return VolumeKind.Floppy35;
        }

        return VolumeKind.HardDisk;
    }

    private static VolumeKind ParseKind(JsonElement value, SlotCardProfile card, int unit)
    {
        if (value.ValueKind != JsonValueKind.String)
        {
            throw new InvalidOperationException(
                $"Slot {card.Slot} ({card.Type}) drive unit {unit}: kind must be a string.");
        }

        string? raw = value.GetString();
        return raw?.ToLowerInvariant() switch
        {
            "floppy525" => VolumeKind.Floppy525,
            "floppy35" => VolumeKind.Floppy35,
            "harddisk" => VolumeKind.HardDisk,
            "ram" => VolumeKind.Ram,
            "network" => VolumeKind.Network,
            _ => throw new InvalidOperationException(
                $"Slot {card.Slot} ({card.Type}) drive unit {unit}: unsupported kind '{raw}'."),
        };
    }

    private static VolumeBacking ReadOptionalBackingOrInfer(
        JsonElement drive,
        VolumeBacking defaultValue,
        VolumeKind? explicitKind,
        SlotCardProfile card,
        int unit)
    {
        if (!drive.TryGetProperty("backing", out JsonElement value))
        {
            if (explicitKind == VolumeKind.Ram)
            {
                return VolumeBacking.Ram;
            }

            return defaultValue;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            throw new InvalidOperationException(
                $"Slot {card.Slot} ({card.Type}) drive unit {unit}: backing must be a string.");
        }

        string? raw = value.GetString();
        return raw?.ToLowerInvariant() switch
        {
            "image" => VolumeBacking.Image,
            "ram" => VolumeBacking.Ram,
            _ => throw new InvalidOperationException(
                $"Slot {card.Slot} ({card.Type}) drive unit {unit}: unsupported backing '{raw}'."),
        };
    }

    private static bool ReadOptionalBoolean(JsonElement drive, string propertyName, bool defaultValue, SlotCardProfile card, int unit)
    {
        if (!drive.TryGetProperty(propertyName, out JsonElement value))
        {
            return defaultValue;
        }

        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new InvalidOperationException(
                $"Slot {card.Slot} ({card.Type}) drive unit {unit}: {propertyName} must be a boolean when present."),
        };
    }

    private static string? ReadOptionalString(JsonElement drive, string propertyName, SlotCardProfile card, int unit)
    {
        if (!drive.TryGetProperty(propertyName, out JsonElement value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            throw new InvalidOperationException(
                $"Slot {card.Slot} ({card.Type}) drive unit {unit}: {propertyName} must be a string when present.");
        }

        return value.GetString();
    }

    private static int? ReadOptionalInt(JsonElement drive, string propertyName, SlotCardProfile card, int unit)
    {
        if (!drive.TryGetProperty(propertyName, out JsonElement value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int parsed))
        {
            throw new InvalidOperationException(
                $"Slot {card.Slot} ({card.Type}) drive unit {unit}: {propertyName} must be an integer when present.");
        }

        return parsed;
    }
}