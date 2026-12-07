// <copyright file="MediaFormats.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Storage.Media;

using System.Globalization;

/// <summary>
/// The well-known <see cref="MediaFormat"/> values and the lookups that find them.
/// </summary>
/// <remarks>
/// <para>
/// A byte length can match more than one format. 163,840 bytes is an Apple 40-track
/// 16-sector disk and a PC 160K disk. <see cref="ByTotalBytes"/> and
/// <see cref="ByBlockCount"/> return every match. <see cref="ResolveBlockCount"/> returns
/// a format only when one registered format has that block count, and otherwise returns
/// <see langword="null"/> instead of guessing. A length that matches nothing registered is
/// <see cref="Linear(int)"/>. Linear volumes are not included in the byte-length scan.
/// </para>
/// <para>
/// <see cref="Apple160K"/> is registered for later 40-track acceptance. It is not on the
/// <see cref="Floppy525Compatibility"/> list, because that list already names 320 blocks
/// <c>PC 160K</c>. <see cref="Apple13Sector"/> is a descriptor only.
/// </para>
/// </remarks>
public static class MediaFormats
{
    /// <summary>Apple II 5.25" 35-track, 16-sector, 6-and-2 GCR (140K, 280 blocks).</summary>
    public static readonly MediaFormat Apple140K = Uniform("Apple 140K", MediaFormFactor.Floppy525, MediaEncoding.Gcr62, 1, 35, 16, 256);

    /// <summary>Apple II 5.25" 36-track, 16-sector, 6-and-2 GCR (147,456 bytes, 288 blocks).</summary>
    public static readonly MediaFormat Apple147K = Uniform("Apple 147K", MediaFormFactor.Floppy525, MediaEncoding.Gcr62, 1, 36, 16, 256);

    /// <summary>Apple II 5.25" 40-track, 16-sector, 6-and-2 GCR (160K, 320 blocks).</summary>
    public static readonly MediaFormat Apple160K = Uniform("Apple 160K", MediaFormFactor.Floppy525, MediaEncoding.Gcr62, 1, 40, 16, 256);

    /// <summary>Apple II 5.25" 35-track, 13-sector, 5-and-3 GCR. Descriptor only; no codec.</summary>
    public static readonly MediaFormat Apple13Sector = Uniform("Apple 13-sector", MediaFormFactor.Floppy525, MediaEncoding.Gcr53, 1, 35, 13, 256);

    /// <summary>Apple 3.5" single-sided GCR (400K, 800 blocks) with the five-zone layout.</summary>
    public static readonly MediaFormat Apple400K = Zoned("Apple 400K", MediaFormFactor.Floppy35, MediaEncoding.Gcr35, 1, 80, Gcr35Zones(), 512);

    /// <summary>Apple 3.5" double-sided GCR (800K, 1,600 blocks) with the five-zone layout.</summary>
    public static readonly MediaFormat Apple800K = Zoned("Apple 800K", MediaFormFactor.Floppy35, MediaEncoding.Gcr35, 2, 80, Gcr35Zones(), 512);

    /// <summary>PC 3.5" 720K MFM (80 cylinders, 2 sides, 9 sectors, 1,440 blocks).</summary>
    public static readonly MediaFormat Pc720K = Uniform("PC 720K", MediaFormFactor.Floppy35, MediaEncoding.Mfm, 2, 80, 9, 512);

    /// <summary>PC 3.5" 1.44MB MFM (80 cylinders, 2 sides, 18 sectors, 2,880 blocks).</summary>
    public static readonly MediaFormat Pc1440K = Uniform("PC 1.44MB", MediaFormFactor.Floppy35, MediaEncoding.Mfm, 2, 80, 18, 512);

    /// <summary>PC 5.25" 160K MFM (40 cylinders, 1 side, 8 sectors, 320 blocks).</summary>
    public static readonly MediaFormat Pc160K = Uniform("PC 160K", MediaFormFactor.Floppy525, MediaEncoding.Mfm, 1, 40, 8, 512);

    /// <summary>PC 5.25" 180K MFM (40 cylinders, 1 side, 9 sectors, 360 blocks).</summary>
    public static readonly MediaFormat Pc180K = Uniform("PC 180K", MediaFormFactor.Floppy525, MediaEncoding.Mfm, 1, 40, 9, 512);

    /// <summary>PC 5.25" 320K MFM (40 cylinders, 2 sides, 8 sectors, 640 blocks).</summary>
    public static readonly MediaFormat Pc320K = Uniform("PC 320K", MediaFormFactor.Floppy525, MediaEncoding.Mfm, 2, 40, 8, 512);

    /// <summary>PC 5.25" 360K MFM (40 cylinders, 2 sides, 9 sectors, 720 blocks).</summary>
    public static readonly MediaFormat Pc360K = Uniform("PC 360K", MediaFormFactor.Floppy525, MediaEncoding.Mfm, 2, 40, 9, 512);

    /// <summary>PC 5.25" 1.2MB MFM (80 cylinders, 2 sides, 15 sectors, 2,400 blocks).</summary>
    public static readonly MediaFormat Pc1200K = Uniform("PC 1.2MB", MediaFormFactor.Floppy525, MediaEncoding.Mfm, 2, 80, 15, 512);

    /// <summary>
    /// 3.5" sizes <see cref="BlockDriveMediaSizes"/> lists, in list order, with that list's display names.
    /// </summary>
    internal static readonly (MediaFormat Format, string DisplayName)[] Floppy35Compatibility =
    [
        (Apple400K, "400K"),
        (Pc720K, "720K"),
        (Apple800K, "800K"),
        (Pc1440K, "1.44MB"),
    ];

    /// <summary>
    /// 5.25" sizes <see cref="BlockDriveMediaSizes"/> lists, in list order, with that list's display names.
    /// </summary>
    /// <remarks>
    /// <see cref="Apple160K"/> shares 320 blocks with <see cref="Pc160K"/> and is omitted so the
    /// displayed name stays <c>PC 160K</c>. <see cref="Pc720K"/> is a 3.5" disk that the 5.25" list also allows.
    /// </remarks>
    internal static readonly (MediaFormat Format, string DisplayName)[] Floppy525Compatibility =
    [
        (Apple140K, "Apple 140K"),
        (Apple147K, "Apple 147K"),
        (Pc160K, "PC 160K"),
        (Pc180K, "PC 180K"),
        (Pc320K, "PC 320K"),
        (Pc360K, "PC 360K"),
        (Pc720K, "PC 720K"),
        (Pc1200K, "PC 1.2MB"),
    ];

    private static readonly MediaFormat[] Registered =
    [
        Apple140K,
        Apple147K,
        Apple160K,
        Apple13Sector,
        Apple400K,
        Apple800K,
        Pc720K,
        Pc1440K,
        Pc160K,
        Pc180K,
        Pc320K,
        Pc360K,
        Pc1200K,
    ];

    /// <summary>Gets every registered physical format, in registry order. Linear volumes are not included.</summary>
    /// <value>The thirteen well-known formats.</value>
    public static IReadOnlyList<MediaFormat> All { get; } = Array.AsReadOnly(Registered);

    /// <summary>
    /// Returns the registered format or linear volume with <paramref name="name"/>.
    /// </summary>
    /// <param name="name">A registry name such as <c>Apple 140K</c>, or <c>Linear(n)</c> for a positive block count. Compared case-insensitively.</param>
    /// <returns>The format, or <see langword="null"/> when the name is unknown or the linear count is not positive.</returns>
    /// <exception cref="ArgumentException">If <paramref name="name"/> is empty.</exception>
    public static MediaFormat? ByName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (TryParseLinear(name, out MediaFormat? linear))
        {
            return linear;
        }

        for (var index = 0; index < Registered.Length; index++)
        {
            if (Registered[index].Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return Registered[index];
            }
        }

        return null;
    }

    /// <summary>
    /// Returns every registered format of <paramref name="formFactor"/> with <paramref name="blockCount"/> whole blocks.
    /// </summary>
    /// <param name="formFactor">The shape to match. <see cref="MediaFormFactor.Linear"/> yields <see cref="Linear(int)"/>.</param>
    /// <param name="blockCount">The 512-byte block count.</param>
    /// <returns>
    /// Every match. 320 blocks of <see cref="MediaFormFactor.Floppy525"/> returns both
    /// <see cref="Apple160K"/> and <see cref="Pc160K"/>. An unknown or non-positive count returns an empty list.
    /// Formats that are not block-aligned are omitted.
    /// </returns>
    public static IReadOnlyList<MediaFormat> ByBlockCount(MediaFormFactor formFactor, int blockCount)
    {
        if (blockCount <= 0)
        {
            return [];
        }

        if (formFactor == MediaFormFactor.Linear)
        {
            return [Linear(blockCount)];
        }

        var matches = new List<MediaFormat>();
        for (var index = 0; index < Registered.Length; index++)
        {
            MediaFormat candidate = Registered[index];
            if (candidate.FormFactor == formFactor && candidate.IsBlockAligned && candidate.BlockCount == blockCount)
            {
                matches.Add(candidate);
            }
        }

        return matches;
    }

    /// <summary>
    /// Returns every registered format whose <see cref="MediaFormat.TotalBytes"/> equals <paramref name="totalBytes"/>.
    /// </summary>
    /// <param name="totalBytes">The decoded length, in bytes.</param>
    /// <returns>
    /// Every match, including a format that is not a whole number of blocks.
    /// 163,840 returns <see cref="Apple160K"/> and <see cref="Pc160K"/>. Linear volumes are not candidates.
    /// </returns>
    public static IReadOnlyList<MediaFormat> ByTotalBytes(long totalBytes)
    {
        var matches = new List<MediaFormat>();
        for (var index = 0; index < Registered.Length; index++)
        {
            if (Registered[index].TotalBytes == totalBytes)
            {
                matches.Add(Registered[index]);
            }
        }

        return matches;
    }

    /// <summary>
    /// Returns the single 5.25" 16-sector format with <paramref name="cylinders"/>, when there is exactly one.
    /// </summary>
    /// <param name="cylinders">Track count of a GCR 6-and-2 image.</param>
    /// <returns>The format, or <see langword="null"/> when none or more than one is registered.</returns>
    public static MediaFormat? ResolveGcr62(int cylinders)
    {
        MediaFormat? match = null;
        for (var index = 0; index < Registered.Length; index++)
        {
            MediaFormat candidate = Registered[index];
            if (candidate.FormFactor != MediaFormFactor.Floppy525
                || candidate.Encoding != MediaEncoding.Gcr62
                || candidate.Cylinders != cylinders)
            {
                continue;
            }

            if (match is not null)
            {
                return null;
            }

            match = candidate;
        }

        return match;
    }

    /// <summary>
    /// Returns the block layout for <paramref name="blockCount"/> when the length is unambiguous.
    /// </summary>
    /// <param name="blockCount">The 512-byte block count.</param>
    /// <returns>
    /// The one registered format with that count, <see cref="Linear(int)"/> when none match,
    /// or <see langword="null"/> when several match or <paramref name="blockCount"/> is not positive.
    /// </returns>
    public static MediaFormat? ResolveBlockCount(int blockCount)
    {
        if (blockCount <= 0)
        {
            return null;
        }

        MediaFormat? match = null;
        for (var index = 0; index < Registered.Length; index++)
        {
            MediaFormat candidate = Registered[index];
            if (!candidate.IsBlockAligned || candidate.BlockCount != blockCount)
            {
                continue;
            }

            if (match is not null)
            {
                return null;
            }

            match = candidate;
        }

        return match ?? Linear(blockCount);
    }

    /// <summary>
    /// Returns the DiskCopy 4.2 layout, using the encoding byte when it agrees with the block count.
    /// </summary>
    /// <param name="encodingByte">Header byte <c>$50</c>: 0 = 400K GCR, 1 = 800K GCR, 2 = 720K MFM, 3 = 1440K MFM.</param>
    /// <param name="blockCount">The data length divided by 512.</param>
    /// <returns>
    /// The hinted format when its block count matches; otherwise <see cref="ResolveBlockCount"/>.
    /// </returns>
    public static MediaFormat? ResolveDiskCopy(byte encodingByte, int blockCount)
    {
        MediaFormat? hinted = encodingByte switch
        {
            0 => Apple400K,
            1 => Apple800K,
            2 => Pc720K,
            3 => Pc1440K,
            _ => null,
        };

        return hinted is not null && hinted.BlockCount == blockCount
            ? hinted
            : ResolveBlockCount(blockCount);
    }

    /// <summary>
    /// Returns a linear hard-disk or RAM layout of <paramref name="blocks"/> 512-byte blocks.
    /// </summary>
    /// <param name="blocks">The block count. Positive. This does not apply <see cref="BlockVolumeLimits.MaxBlocks"/>.</param>
    /// <returns>A <see cref="MediaFormFactor.Linear"/> format named <c>Linear(n)</c>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">If <paramref name="blocks"/> is not positive.</exception>
    public static MediaFormat Linear(int blocks)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(blocks);
        return Uniform(
            $"Linear({blocks.ToString(CultureInfo.InvariantCulture)})",
            MediaFormFactor.Linear,
            MediaEncoding.None,
            sides: 1,
            cylinders: blocks,
            sectorsPerTrack: 1,
            sectorSize: MediaFormat.LogicalBlockSize);
    }

    private static MediaZone[] Gcr35Zones()
        =>
        [
            new(0, 16, 12),
            new(16, 16, 11),
            new(32, 16, 10),
            new(48, 16, 9),
            new(64, 16, 8),
        ];

    private static MediaFormat Uniform(
        string name,
        MediaFormFactor formFactor,
        MediaEncoding encoding,
        int sides,
        int cylinders,
        int sectorsPerTrack,
        int sectorSize)
        => Zoned(
            name,
            formFactor,
            encoding,
            sides,
            cylinders,
            [new MediaZone(0, cylinders, sectorsPerTrack)],
            sectorSize);

    private static MediaFormat Zoned(
        string name,
        MediaFormFactor formFactor,
        MediaEncoding encoding,
        int sides,
        int cylinders,
        IReadOnlyList<MediaZone> zones,
        int sectorSize)
        => new(name, formFactor, encoding, sides, cylinders, zones, sectorSize, MediaFormat.LogicalBlockSize);

    private static bool TryParseLinear(string name, out MediaFormat? format)
    {
        format = null;
        const string Prefix = "Linear(";
        if (name.Length < Prefix.Length + 2
            || !name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)
            || name[^1] != ')')
        {
            return false;
        }

        var digits = name.AsSpan(Prefix.Length, name.Length - Prefix.Length - 1);
        if (!int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var blocks) || blocks <= 0)
        {
            return false;
        }

        format = Linear(blocks);
        return true;
    }
}