// <copyright file="Floppy525UnitPolicy.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Configuration;

using BadMango.Emulator.Storage.Media;

/// <summary>
/// Validation and mount-mode resolution for DrivePort <see cref="VolumeKind.Floppy525"/> units.
/// </summary>
public static class Floppy525UnitPolicy
{
    /// <summary>
    /// Validates declaration-level mode rules for one DrivePort unit.
    /// </summary>
    /// <param name="kind">The declared kind.</param>
    /// <param name="mode">The declared mode.</param>
    /// <param name="p5aOverride">Whether a user P5A ROM override is configured.</param>
    /// <param name="slot">The profile slot.</param>
    /// <param name="cardType">The profile card type string.</param>
    /// <param name="unit">The profile unit number.</param>
    /// <exception cref="InvalidOperationException">Thrown when the declaration is invalid.</exception>
    public static void ValidateDeclaration(VolumeKind kind, Floppy525Mode mode, bool p5aOverride, int slot, string cardType, int unit)
    {
        if (kind != VolumeKind.Floppy525 && mode != Floppy525Mode.Auto)
        {
            throw new InvalidOperationException(
                $"Slot {slot} ({cardType}) drive unit {unit}: mode is supported only for kind 'floppy525'.");
        }

        if (kind == VolumeKind.Floppy525 && p5aOverride && mode is Floppy525Mode.Block or Floppy525Mode.Sector)
        {
            throw new InvalidOperationException(
                $"Slot {slot} ({cardType}) drive unit {unit}: mode '{mode.ToString().ToLowerInvariant()}' is not allowed when config.rom enables P5A override.");
        }
    }

    /// <summary>
    /// Resolves the mounted access mode for a DrivePort <see cref="VolumeKind.Floppy525"/> unit.
    /// </summary>
    /// <param name="declaration">The drive declaration.</param>
    /// <param name="hasTrackView">Whether the mounted media exposes a 5.25&quot; track view.</param>
    /// <param name="hasBlockView">Whether the mounted media exposes a block view.</param>
    /// <param name="mediaFormat">The mounted media format descriptor, if available.</param>
    /// <param name="geometry">The mounted 5.25&quot; geometry, when available.</param>
    /// <param name="p5aOverride">Whether a user P5A ROM override is loaded.</param>
    /// <param name="slot">The slot for error text.</param>
    /// <param name="cardType">The card type for error text.</param>
    /// <param name="imagePath">Optional mounted image path for error text.</param>
    /// <returns>The offered and active mounted modes.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the mounted media is not valid for the declaration mode.</exception>
    public static Floppy525MountResolution ResolveMountedMode(
        DriveDeclaration declaration,
        bool hasTrackView,
        bool hasBlockView,
        MediaFormat? mediaFormat,
        DiskGeometry? geometry,
        bool p5aOverride,
        int slot,
        string cardType,
        string? imagePath)
    {
        ArgumentNullException.ThrowIfNull(declaration);
        ValidateDeclaration(declaration.Kind, declaration.Mode, p5aOverride, slot, cardType, declaration.Unit);
        if (declaration.Kind != VolumeKind.Floppy525)
        {
            throw new InvalidOperationException(
                $"Slot {slot} ({cardType}) drive unit {declaration.Unit}: mount policy applies only to kind 'floppy525'.");
        }

        if (!hasTrackView && !hasBlockView)
        {
            Floppy525Mode mode = declaration.Mode is Floppy525Mode.Nibble or Floppy525Mode.Sector
                ? declaration.Mode
                : Floppy525Mode.Block;
            return new(mode, mode);
        }

        if (declaration.Mode == Floppy525Mode.Nibble)
        {
            if (!hasTrackView)
            {
                throw MountError(slot, cardType, declaration.Unit, imagePath, "mode 'nibble' requires a 5.25\" track view.");
            }

            return new(Floppy525Mode.Nibble, Floppy525Mode.Nibble);
        }

        if (declaration.Mode == Floppy525Mode.Sector)
        {
            if (!SupportsSectorMode(mediaFormat, geometry, hasTrackView, hasBlockView))
            {
                throw MountError(
                    slot,
                    cardType,
                    declaration.Unit,
                    imagePath,
                    "mode 'sector' requires a 16-sector 256-byte 6-and-2 image (Apple 140K, 147K, or 160K).");
            }

            return new(Floppy525Mode.Sector, Floppy525Mode.Sector);
        }

        if (declaration.Mode == Floppy525Mode.Block)
        {
            if (!hasBlockView)
            {
                throw MountError(slot, cardType, declaration.Unit, imagePath, "mode 'block' requires a block view.");
            }

            return new(Floppy525Mode.Block, Floppy525Mode.Block);
        }

        bool nibbleCapable = IsNibbleCapable(mediaFormat, geometry, hasTrackView);
        if (p5aOverride)
        {
            if (nibbleCapable || (hasTrackView && !hasBlockView))
            {
                return new(Floppy525Mode.Nibble, Floppy525Mode.Nibble);
            }

            throw MountError(
                slot,
                cardType,
                declaration.Unit,
                imagePath,
                "config.rom P5A override requires nibble-capable media; block-only media cannot be mounted.");
        }

        if (hasTrackView && !hasBlockView)
        {
            return new(Floppy525Mode.Nibble, Floppy525Mode.Nibble);
        }

        if (mediaFormat is null)
        {
            throw MountError(
                slot,
                cardType,
                declaration.Unit,
                imagePath,
                "mode 'auto' could not resolve: media format is unknown.");
        }

        if (SupportsSectorMode(mediaFormat, geometry, hasTrackView, hasBlockView))
        {
            return geometry!.Value.SectorOrder == SectorOrder.Dos33
                ? new(Floppy525Mode.Sector, Floppy525Mode.Nibble)
                : new(Floppy525Mode.Block, Floppy525Mode.Block);
        }

        if (nibbleCapable)
        {
            return new(Floppy525Mode.Nibble, Floppy525Mode.Nibble);
        }

        if (mediaFormat.FormFactor != MediaFormFactor.Floppy525)
        {
            throw MountError(
                slot,
                cardType,
                declaration.Unit,
                imagePath,
                $"mode 'auto' expects 5.25\" media but resolved '{mediaFormat.Name}'.");
        }

        if (!hasBlockView)
        {
            throw MountError(slot, cardType, declaration.Unit, imagePath, "mode 'auto' resolved to block, but no block view is available.");
        }

        return new(Floppy525Mode.Block, Floppy525Mode.Block);
    }

    private static bool IsNibbleCapable(MediaFormat? mediaFormat, DiskGeometry? geometry, bool hasTrackView)
    {
        if (!hasTrackView || geometry is null)
        {
            return false;
        }

        if (geometry.Value.SectorsPerTrack != 16 || geometry.Value.BytesPerSector != 256)
        {
            return false;
        }

        return mediaFormat is null
            || (mediaFormat.FormFactor == MediaFormFactor.Floppy525 && mediaFormat.Encoding == MediaEncoding.Gcr62);
    }

    private static bool SupportsSectorMode(MediaFormat? mediaFormat, DiskGeometry? geometry, bool hasTrackView, bool hasBlockView)
    {
        if (!hasTrackView || !hasBlockView || mediaFormat is null || geometry is null)
        {
            return false;
        }

        if (geometry.Value.SectorsPerTrack != 16 || geometry.Value.BytesPerSector != 256)
        {
            return false;
        }

        if (geometry.Value.SectorOrder is not (SectorOrder.Dos33 or SectorOrder.ProDos))
        {
            return false;
        }

        return mediaFormat.FormFactor == MediaFormFactor.Floppy525
            && mediaFormat.Encoding == MediaEncoding.Gcr62
            && mediaFormat.Cylinders is 35 or 36 or 40;
    }

    private static InvalidOperationException MountError(
        int slot,
        string cardType,
        int unit,
        string? imagePath,
        string detail)
    {
        string prefix = string.IsNullOrWhiteSpace(imagePath)
            ? $"Slot {slot} ({cardType}) drive unit {unit}"
            : $"Slot {slot} ({cardType}) drive unit {unit} image '{imagePath}'";
        return new InvalidOperationException($"{prefix} mount failed: {detail}");
    }
}