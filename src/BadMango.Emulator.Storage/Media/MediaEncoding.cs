// <copyright file="MediaEncoding.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Storage.Media;

/// <summary>
/// How a <see cref="MediaFormat"/> lays bytes on the medium. This is a descriptor, not a codec.
/// </summary>
public enum MediaEncoding
{
    /// <summary>No track encoding. Used by <see cref="MediaFormFactor.Linear"/> volumes.</summary>
    None = 0,

    /// <summary>Apple 5.25" 6-and-2 GCR, 16 sectors of 256 bytes.</summary>
    Gcr62 = 1,

    /// <summary>Apple 5.25" 5-and-3 GCR, 13 sectors of 256 bytes. No codec is implemented.</summary>
    Gcr53 = 2,

    /// <summary>Apple 3.5" variable-rate GCR, 512-byte sectors in five zones.</summary>
    Gcr35 = 3,

    /// <summary>PC MFM, 512-byte sectors.</summary>
    Mfm = 4,
}