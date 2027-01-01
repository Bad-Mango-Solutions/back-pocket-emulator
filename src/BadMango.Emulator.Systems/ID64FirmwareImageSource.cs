// <copyright file="ID64FirmwareImageSource.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Systems;

/// <summary>
/// Supplies the D64 hypervisor firmware image bytes.
/// </summary>
public interface ID64FirmwareImageSource
{
    /// <summary>
    /// Gets the firmware source description used in the boot log.
    /// </summary>
    string SourceDescription { get; }

    /// <summary>
    /// Tries to read the firmware image.
    /// </summary>
    /// <param name="image">The image bytes when the read succeeds.</param>
    /// <returns><see langword="true"/> when the image exists and can be read.</returns>
    bool TryRead(out byte[] image);
}