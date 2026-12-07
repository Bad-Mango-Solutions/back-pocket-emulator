// <copyright file="IProfileStorageCardWithTrackMedia.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Configuration;

using BadMango.Emulator.Storage.Media;

/// <summary>
/// Applies profile storage unit declarations that may include 5.25" track media.
/// </summary>
public interface IProfileStorageCardWithTrackMedia : IProfileStorageCard
{
    /// <summary>
    /// Adds or replaces one configured storage unit.
    /// </summary>
    /// <param name="declaration">The drive declaration.</param>
    /// <param name="blockMedia">The mounted block media, if any.</param>
    /// <param name="trackMedia">The mounted 5.25" track media, if any.</param>
    /// <param name="mediaFormat">The mounted media format descriptor, if available.</param>
    /// <param name="imagePath">The resolved image path, if any.</param>
    void AddUnit(DriveDeclaration declaration, IBlockMedia? blockMedia, I525Media? trackMedia, MediaFormat? mediaFormat, string? imagePath);
}