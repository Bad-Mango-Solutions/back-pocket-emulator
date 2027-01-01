// <copyright file="D64CommittedFirmwareImage.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Contracts.Tests;

using BadMango.Unit.Components;

/// <summary>
/// Reads the committed D64 hypervisor firmware image used by loader and boot tests.
/// </summary>
internal static class D64CommittedFirmwareImage
{
    /// <summary>
    /// Reads <c>src/BadMango.Emulator.Devices/Resources/d64-hypervisor.fw</c>.
    /// </summary>
    /// <returns>The committed image bytes.</returns>
    public static byte[] Read()
    {
        string path = Path.Join(
            RepositoryRoot.Locate(),
            "src",
            "BadMango.Emulator.Devices",
            "Resources",
            "d64-hypervisor.fw");
        return File.ReadAllBytes(path);
    }
}