// <copyright file="IProfileStorageCard.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Configuration;

using BadMango.Emulator.Storage.Media;

/// <summary>
/// Applies profile storage unit declarations to a slot card.
/// </summary>
public interface IProfileStorageCard
{
    /// <summary>
    /// Adds or replaces one configured storage unit.
    /// </summary>
    /// <param name="declaration">The drive declaration.</param>
    /// <param name="media">The mounted block media, if any.</param>
    /// <param name="imagePath">The resolved image path, if any.</param>
    void AddUnit(DriveDeclaration declaration, IBlockMedia? media, string? imagePath);
}