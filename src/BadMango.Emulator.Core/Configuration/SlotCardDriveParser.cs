// <copyright file="SlotCardDriveParser.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Configuration;

using System.Collections.Frozen;
using System.Linq;
using System.Text.Json;

using BadMango.Emulator.Core.Drives;
using BadMango.Emulator.Storage;

/// <summary>
/// Parses storage-card drive declarations from a slot card configuration object.
/// </summary>
public static class SlotCardDriveParser
{
    private static readonly FrozenSet<string> DrivePortKindNames = new[]
    {
        "floppy525",
        "floppy35",
        "harddisk",
        "pocketdrive",
        "ram",
    }.ToFrozenSet(StringComparer.Ordinal);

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

    private static readonly FrozenSet<string> DrivePortDriveKeys = new[]
    {
        "unit",
        "kind",
        "backing",
        "image",
        "saveImage",
        "blocks",
        "removable",
        "writeProtect",
        "mode",
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> SupportedKindNames = new[]
    {
        "floppy525",
        "floppy35",
        "harddisk",
        "pocketdrive",
        "ram",
        "network",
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

        if (string.Equals(card.Type, "driveport", StringComparison.OrdinalIgnoreCase))
        {
            return ParseDrivePort(card);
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
        RejectDrivePortOnlyMaxUnits(config, card);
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
            int unit = ReadRequiredUnit(drive, card, minUnit: 1, maxUnit: 2);
            ValidateDriveKeys(drive, card, unit, DiskIiDriveKeys);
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

    private static IReadOnlyList<DriveDeclaration> ParseDrivePort(SlotCardProfile card)
    {
        JsonElement config = ReadConfigObject(card);
        int maximumProfileUnit = ReadDrivePortMaximumUnits(config, card);
        bool p5aOverride = HasP5aOverride(config);
        RejectLegacyDriveKeys(config, card);
        if (!TryGetDrivesArray(config, card, out JsonElement drives))
        {
            return [];
        }

        var declarations = new List<DriveDeclaration>(drives.GetArrayLength());
        var units = new HashSet<int>();
        var floppy525Count = 0;
        foreach (JsonElement drive in drives.EnumerateArray().Select(entry => RequireDriveObject(entry, card)))
        {
            int unit = ReadRequiredUnit(drive, card, minUnit: 1, maxUnit: maximumProfileUnit);
            ValidateDriveKeys(drive, card, unit, DrivePortDriveKeys);
            EnsureUniqueUnit(units, unit, card);

            VolumeKind? explicitKind = TryReadOptionalKind(drive, card, unit, DrivePortKindNames);
            if (explicitKind == VolumeKind.Floppy525)
            {
                floppy525Count++;
                if (floppy525Count > 2)
                {
                    throw new InvalidOperationException(
                        $"Slot {card.Slot} ({card.Type}) has more than two floppy525 units.");
                }

                if (ReadOptionalInt(drive, "blocks", card, unit).HasValue)
                {
                    throw new InvalidOperationException(
                        $"Slot {card.Slot} ({card.Type}) drive unit {unit}: kind 'floppy525' does not support blocks.");
                }

                if (ReadOptionalString(drive, "saveImage", card, unit) is not null)
                {
                    throw new InvalidOperationException(
                        $"Slot {card.Slot} ({card.Type}) drive unit {unit}: kind 'floppy525' does not support saveImage.");
                }

                Floppy525Mode mode = ReadOptionalMode(drive, card, unit);
                Floppy525UnitPolicy.ValidateDeclaration(VolumeKind.Floppy525, mode, p5aOverride, card.Slot, card.Type, unit);

                bool removable = ReadOptionalBoolean(drive, "removable", defaultValue: true, card, unit);
                if (!removable)
                {
                    throw new InvalidOperationException(
                        $"Slot {card.Slot} ({card.Type}) drive unit {unit}: kind 'floppy525' requires removable true.");
                }

                VolumeBacking backing = ReadOptionalBackingOrInfer(
                    drive,
                    defaultValue: VolumeBacking.Image,
                    explicitKind,
                    card,
                    unit);
                if (backing != VolumeBacking.Image)
                {
                    throw new InvalidOperationException(
                        $"Slot {card.Slot} ({card.Type}) drive unit {unit}: kind 'floppy525' requires backing 'image'.");
                }

                declarations.Add(new DriveDeclaration(
                    Unit: unit,
                    Kind: VolumeKind.Floppy525,
                    Backing: VolumeBacking.Image,
                    Image: ReadOptionalString(drive, "image", card, unit),
                    SaveImage: null,
                    Blocks: null,
                    Removable: true,
                    WriteProtect: ReadOptionalBoolean(drive, "writeProtect", defaultValue: false, card, unit),
                    Mode: mode));
                continue;
            }

            if (drive.TryGetProperty("mode", out _))
            {
                throw new InvalidOperationException(
                    $"Slot {card.Slot} ({card.Type}) drive unit {unit}: mode is supported only for kind 'floppy525'.");
            }

            bool removableBlock = ReadOptionalBoolean(
                drive,
                "removable",
                defaultValue: explicitKind is VolumeKind.Floppy35 or VolumeKind.PocketDrive,
                card,
                unit);
            VolumeBacking backingBlock = ReadOptionalBackingOrInfer(
                drive,
                defaultValue: VolumeBacking.Image,
                explicitKind,
                card,
                unit);
            VolumeKind kind = explicitKind ?? InferKind(backingBlock, removableBlock);
            if (kind == VolumeKind.Network)
            {
                throw new InvalidOperationException(
                    $"Slot {card.Slot} ({card.Type}) drive unit {unit}: kind 'network' is not supported.");
            }

            int? blocks = ReadOptionalInt(drive, "blocks", card, unit);
            if (kind is VolumeKind.Floppy35 or VolumeKind.PocketDrive && !removableBlock)
            {
                string kindName = kind == VolumeKind.Floppy35 ? "floppy35" : "pocketdrive";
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

            if (backingBlock == VolumeBacking.Ram && kind != VolumeKind.Ram)
            {
                throw new InvalidOperationException(
                    $"Slot {card.Slot} ({card.Type}) drive unit {unit}: backing 'ram' requires kind 'ram'.");
            }

            if (kind == VolumeKind.Ram && backingBlock != VolumeBacking.Ram)
            {
                throw new InvalidOperationException(
                    $"Slot {card.Slot} ({card.Type}) drive unit {unit}: kind 'ram' requires backing 'ram'.");
            }

            declarations.Add(new DriveDeclaration(
                Unit: unit,
                Kind: kind,
                Backing: backingBlock,
                Image: ReadOptionalString(drive, "image", card, unit),
                SaveImage: ReadOptionalString(drive, "saveImage", card, unit),
                Blocks: blocks,
                Removable: removableBlock,
                WriteProtect: ReadOptionalBoolean(drive, "writeProtect", defaultValue: false, card, unit)));
        }

        return declarations;
    }

    private static IReadOnlyList<DriveDeclaration> ParseBlock(SlotCardProfile card)
    {
        JsonElement config = ReadConfigObject(card);
        RejectDrivePortOnlyMaxUnits(config, card);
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
            int unit = ReadRequiredUnit(drive, card, minUnit: 1, maxUnit: 8);
            ValidateDriveKeys(drive, card, unit, BlockDriveKeys);
            EnsureUniqueUnit(units, unit, card);

            VolumeKind? explicitKind = TryReadOptionalKind(drive, card, unit);
            bool removable = ReadOptionalBoolean(
                drive,
                "removable",
                defaultValue: explicitKind is VolumeKind.Floppy35 or VolumeKind.Floppy525 or VolumeKind.PocketDrive,
                card,
                unit);
            VolumeBacking backing = ReadOptionalBackingOrInfer(drive, defaultValue: VolumeBacking.Image, explicitKind, card, unit);
            VolumeKind kind = explicitKind ?? InferKind(backing, removable);
            int? blocks = ReadOptionalInt(drive, "blocks", card, unit);

            if (kind is VolumeKind.Floppy35 or VolumeKind.Floppy525 or VolumeKind.PocketDrive && !removable)
            {
                string kindName = kind switch
                {
                    VolumeKind.Floppy525 => "floppy525",
                    VolumeKind.Floppy35 => "floppy35",
                    VolumeKind.PocketDrive => "pocketdrive",
                    _ => kind.ToString().ToLowerInvariant(),
                };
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

    private static int ReadDrivePortMaximumUnits(JsonElement config, SlotCardProfile card)
    {
        if (config.ValueKind != JsonValueKind.Object
            || !config.TryGetProperty("maxUnits", out JsonElement value))
        {
            return UnitTable.MaximumProfileUnit;
        }

        if (value.ValueKind != JsonValueKind.Number
            || !value.TryGetInt32(out int maximumProfileUnit)
            || maximumProfileUnit is < UnitTable.MinimumProfileUnit or > UnitTable.MaximumSupportedProfileUnit)
        {
            throw new InvalidOperationException(
                $"Slot {card.Slot} ({card.Type}) config.maxUnits must be an integer in the range {UnitTable.MinimumProfileUnit}..{UnitTable.MaximumSupportedProfileUnit}.");
        }

        return maximumProfileUnit;
    }

    private static void RejectDrivePortOnlyMaxUnits(JsonElement config, SlotCardProfile card)
    {
        if (config.ValueKind == JsonValueKind.Object && config.TryGetProperty("maxUnits", out _))
        {
            throw new InvalidOperationException(
                $"Slot {card.Slot} ({card.Type}) config has unknown key 'maxUnits'.");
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

    private static void ValidateDriveKeys(JsonElement drive, SlotCardProfile card, int unit, FrozenSet<string> allowedKeys)
    {
        foreach (JsonProperty property in drive.EnumerateObject())
        {
            if (allowedKeys.Contains(property.Name))
            {
                continue;
            }

            string hint = string.Equals(property.Name, "type", StringComparison.Ordinal)
                ? " Did you mean 'kind'?"
                : string.Empty;
            throw new InvalidOperationException(
                $"Slot {card.Slot} ({card.Type}) drive unit {unit}: unknown key '{property.Name}'.{hint}");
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

        return ParseKind(value, card, unit, null);
    }

    private static VolumeKind? TryReadOptionalKind(JsonElement drive, SlotCardProfile card, int unit)
    {
        return drive.TryGetProperty("kind", out JsonElement value)
            ? ParseKind(value, card, unit, null)
            : null;
    }

    private static VolumeKind? TryReadOptionalKind(
        JsonElement drive,
        SlotCardProfile card,
        int unit,
        FrozenSet<string> allowedKinds)
    {
        return drive.TryGetProperty("kind", out JsonElement value)
            ? ParseKind(value, card, unit, allowedKinds)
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

    private static Floppy525Mode ReadOptionalMode(JsonElement drive, SlotCardProfile card, int unit)
    {
        if (!drive.TryGetProperty("mode", out JsonElement modeValue))
        {
            return Floppy525Mode.Auto;
        }

        if (modeValue.ValueKind != JsonValueKind.String)
        {
            throw new InvalidOperationException(
                $"Slot {card.Slot} ({card.Type}) drive unit {unit}: mode must be a string.");
        }

        return modeValue.GetString()?.ToLowerInvariant() switch
        {
            "auto" => Floppy525Mode.Auto,
            "nibble" => Floppy525Mode.Nibble,
            "sector" => Floppy525Mode.Sector,
            "block" => Floppy525Mode.Block,
            _ => throw new InvalidOperationException(
                $"Slot {card.Slot} ({card.Type}) drive unit {unit}: unsupported mode '{modeValue.GetString()}'."),
        };
    }

    private static bool HasP5aOverride(JsonElement config)
    {
        if (config.ValueKind != JsonValueKind.Object
            || !config.TryGetProperty("rom", out JsonElement rom))
        {
            return false;
        }

        return rom.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(rom.GetString());
    }

    private static VolumeKind ParseKind(JsonElement value, SlotCardProfile card, int unit, FrozenSet<string>? allowedKinds)
    {
        if (value.ValueKind != JsonValueKind.String)
        {
            throw new InvalidOperationException(
                $"Slot {card.Slot} ({card.Type}) drive unit {unit}: kind must be a string.");
        }

        string? raw = value.GetString();
        VolumeKind? kind = raw?.ToLowerInvariant() switch
        {
            "floppy525" => VolumeKind.Floppy525,
            "floppy35" => VolumeKind.Floppy35,
            "harddisk" => VolumeKind.HardDisk,
            "pocketdrive" => VolumeKind.PocketDrive,
            "ram" => VolumeKind.Ram,
            "network" => VolumeKind.Network,
            _ => null,
        };

        if (kind.HasValue
            && (allowedKinds is null || allowedKinds.Contains(ToKindToken(kind.Value))))
        {
            return kind.Value;
        }

        string hint = BuildKindHint(raw, allowedKinds ?? SupportedKindNames);
        throw new InvalidOperationException(
            $"Slot {card.Slot} ({card.Type}) drive unit {unit}: unsupported kind '{raw}'.{hint}");
    }

    private static string ToKindToken(VolumeKind kind)
        => kind switch
        {
            VolumeKind.Floppy525 => "floppy525",
            VolumeKind.Floppy35 => "floppy35",
            VolumeKind.HardDisk => "harddisk",
            VolumeKind.PocketDrive => "pocketdrive",
            VolumeKind.Ram => "ram",
            VolumeKind.Network => "network",
            _ => kind.ToString().ToLowerInvariant(),
        };

    private static string BuildKindHint(string? raw, FrozenSet<string> kinds)
    {
        if (string.IsNullOrWhiteSpace(raw) || kinds.Count == 0)
        {
            return string.Empty;
        }

        string normalized = raw.Trim().ToLowerInvariant();
        string? best = null;
        var bestDistance = int.MaxValue;
        foreach (string candidate in kinds)
        {
            int distance = ComputeLevenshteinDistance(normalized, candidate);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = candidate;
            }
        }

        if (best is null || bestDistance > 3)
        {
            return string.Empty;
        }

        return $" Did you mean '{best}'?";
    }

    private static int ComputeLevenshteinDistance(string left, string right)
    {
        if (left.Length == 0)
        {
            return right.Length;
        }

        if (right.Length == 0)
        {
            return left.Length;
        }

        var previous = new int[right.Length + 1];
        var current = new int[right.Length + 1];

        for (var index = 0; index <= right.Length; index++)
        {
            previous[index] = index;
        }

        for (var leftIndex = 0; leftIndex < left.Length; leftIndex++)
        {
            current[0] = leftIndex + 1;
            for (var rightIndex = 0; rightIndex < right.Length; rightIndex++)
            {
                int substitutionCost = left[leftIndex] == right[rightIndex] ? 0 : 1;
                int deletion = previous[rightIndex + 1] + 1;
                int insertion = current[rightIndex] + 1;
                int substitution = previous[rightIndex] + substitutionCost;
                current[rightIndex + 1] = Math.Min(Math.Min(deletion, insertion), substitution);
            }

            (previous, current) = (current, previous);
        }

        return previous[right.Length];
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