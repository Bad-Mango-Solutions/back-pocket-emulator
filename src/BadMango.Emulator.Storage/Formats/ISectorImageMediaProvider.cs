// <copyright file="ISectorImageMediaProvider.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Storage.Formats;

/// <summary>
/// Exposes direct access to sector-image media behind another media view.
/// </summary>
public interface ISectorImageMediaProvider
{
    /// <summary>
    /// Gets the backing sector image.
    /// </summary>
    SectorImageMedia SectorImage { get; }
}