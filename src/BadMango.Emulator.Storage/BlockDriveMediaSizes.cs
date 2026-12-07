// <copyright file="BlockDriveMediaSizes.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Storage;

using BadMango.Emulator.Storage.Media;

/// <summary>
/// The one compatibility list for removable SmartPort floppy units.
/// </summary>
/// <remarks>
/// Profile mount, <c>ValidateMount</c>, <c>disk insert</c>, and <c>IMachineIoSession.MountDisk</c>
/// all consult this type. Block size is 512 bytes. Counts and display names come from
/// <see cref="MediaFormats"/>; this type still answers the same sizes it answered before that
/// registry existed. Hard-disk, RAM, and network units are not on the list; they keep the
/// <see cref="BlockVolumeLimits.MaxBlocks"/> cap. Disk II does not use this table.
/// </remarks>
public static class BlockDriveMediaSizes
{
    /// <summary>The block size, in bytes, for every SmartPort unit.</summary>
    public const int BlockSize = 512;

    private static readonly int[] Floppy35Blocks = BlockCounts(MediaFormats.Floppy35Compatibility);

    private static readonly int[] Floppy525Blocks = BlockCounts(MediaFormats.Floppy525Compatibility);

    private static readonly string[] Floppy35Names = DisplayNames(MediaFormats.Floppy35Compatibility);

    private static readonly string[] Floppy525Names = DisplayNames(MediaFormats.Floppy525Compatibility);

    /// <summary>Gets the 3.5" block counts: 400K, 720K, 800K, and 1.44MB.</summary>
    /// <value>800, 1440, 1600, and 2880 blocks.</value>
    public static ReadOnlySpan<int> Floppy35 => Floppy35Blocks;

    /// <summary>Gets the block-mode 5.25" counts for Apple 16-sector and PC 512-byte formats.</summary>
    /// <value>280, 288, 320, 360, 640, 720, 1440, and 2400 blocks.</value>
    public static ReadOnlySpan<int> Floppy525 => Floppy525Blocks;

    /// <summary>
    /// Returns whether <paramref name="kind"/> is a floppy kind whose block count must be on the list.
    /// </summary>
    /// <param name="kind">A profile or <c>VolumeKind</c> name, compared case-insensitively.</param>
    /// <returns><see langword="true"/> for <c>floppy35</c> and <c>floppy525</c>.</returns>
    public static bool HasCompatibilityList(string kind)
        => CanonicalKind(kind) is "floppy35" or "floppy525";

    /// <summary>
    /// Returns whether <paramref name="blockCount"/> is legal for <paramref name="kind"/>.
    /// </summary>
    /// <param name="kind">A profile or <c>VolumeKind</c> name, compared case-insensitively.</param>
    /// <param name="blockCount">The 512-byte block count.</param>
    /// <returns>
    /// <see langword="true"/> when <paramref name="kind"/> has a list and <paramref name="blockCount"/> is on it.
    /// Kinds without a list return <see langword="false"/>; callers skip the list for those kinds.
    /// </returns>
    public static bool IsAllowed(string kind, int blockCount)
    {
        ReadOnlySpan<int> blocks = BlocksFor(kind);
        for (int index = 0; index < blocks.Length; index++)
        {
            if (blocks[index] == blockCount)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Formats the allowed sizes for <paramref name="kind"/>, including block counts and names.
    /// </summary>
    /// <param name="kind">A profile or <c>VolumeKind</c> name.</param>
    /// <returns>A comma-separated list such as <c>800 (400K), 1440 (720K)</c>.</returns>
    public static string FormatAllowedSizes(string kind)
    {
        ReadOnlySpan<int> blocks = BlocksFor(kind);
        string[] names = NamesFor(kind);
        if (blocks.Length == 0 || names.Length != blocks.Length)
        {
            return "(none)";
        }

        var parts = new string[blocks.Length];
        for (int index = 0; index < blocks.Length; index++)
        {
            parts[index] = $"{blocks[index]} ({names[index]})";
        }

        return string.Join(", ", parts);
    }

    /// <summary>
    /// Formats a compatibility miss that names the kind, the actual count, and the allowed sizes.
    /// </summary>
    /// <param name="kind">A profile or <c>VolumeKind</c> name.</param>
    /// <param name="actualBlockCount">The block count that was rejected.</param>
    /// <returns>The error text.</returns>
    public static string FormatMiss(string kind, int actualBlockCount)
    {
        string canonical = CanonicalKind(kind) ?? kind;
        return $"kind '{canonical}' block count {actualBlockCount} is not an allowed size; allowed sizes: {FormatAllowedSizes(kind)}.";
    }

    /// <summary>
    /// Formats a mount or insert rejection that names the slot, unit, kind, actual count, and allowed sizes.
    /// </summary>
    /// <param name="slot">The slot number.</param>
    /// <param name="unit">The 1-based unit or drive number.</param>
    /// <param name="kind">A profile or <c>VolumeKind</c> name.</param>
    /// <param name="actualBlockCount">The block count that was rejected.</param>
    /// <returns>The error text.</returns>
    public static string FormatMountRejection(int slot, int unit, string kind, int actualBlockCount)
        => FormatMountRejection($"Slot {slot}", unit, kind, actualBlockCount);

    /// <summary>
    /// Formats a mount rejection for a controller addressed by something other than a bare slot number.
    /// </summary>
    /// <param name="location">The controller label, such as <c>Slot 6</c> or a profile alias.</param>
    /// <param name="unit">The 1-based profile unit id.</param>
    /// <param name="kind">The drive kind token.</param>
    /// <param name="actualBlockCount">The image's block count.</param>
    /// <returns>The rejection message.</returns>
    public static string FormatMountRejection(string location, int unit, string kind, int actualBlockCount)
        => $"{location} unit {unit} {FormatMiss(kind, actualBlockCount)}";

    private static ReadOnlySpan<int> BlocksFor(string kind)
        => CanonicalKind(kind) switch
        {
            "floppy35" => Floppy35Blocks,
            "floppy525" => Floppy525Blocks,
            _ => [],
        };

    private static string[] NamesFor(string kind)
        => CanonicalKind(kind) switch
        {
            "floppy35" => Floppy35Names,
            "floppy525" => Floppy525Names,
            _ => [],
        };

    private static string? CanonicalKind(string kind)
    {
        if (string.IsNullOrWhiteSpace(kind))
        {
            return null;
        }

        if (kind.Equals("floppy35", StringComparison.OrdinalIgnoreCase))
        {
            return "floppy35";
        }

        if (kind.Equals("floppy525", StringComparison.OrdinalIgnoreCase))
        {
            return "floppy525";
        }

        return null;
    }

    private static int[] BlockCounts((MediaFormat Format, string DisplayName)[] entries)
    {
        var counts = new int[entries.Length];
        for (var index = 0; index < entries.Length; index++)
        {
            counts[index] = entries[index].Format.BlockCount;
        }

        return counts;
    }

    private static string[] DisplayNames((MediaFormat Format, string DisplayName)[] entries)
    {
        var names = new string[entries.Length];
        for (var index = 0; index < entries.Length; index++)
        {
            names[index] = entries[index].DisplayName;
        }

        return names;
    }
}