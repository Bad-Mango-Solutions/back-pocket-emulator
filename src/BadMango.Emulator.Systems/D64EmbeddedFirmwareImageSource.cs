// <copyright file="D64EmbeddedFirmwareImageSource.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Systems;

using BadMango.Emulator.Devices;

/// <summary>
/// Reads the committed D64 hypervisor firmware image embedded in Devices.
/// </summary>
public sealed class D64EmbeddedFirmwareImageSource : ID64FirmwareImageSource
{
    /// <summary>The embedded resource name of <c>d64-hypervisor.fw</c>.</summary>
    public const string ResourceName = "BadMango.Emulator.Devices.Resources.d64-hypervisor.fw";

    /// <inheritdoc />
    public string SourceDescription => "embedded";

    /// <inheritdoc />
    public bool TryRead(out byte[] image)
    {
        image = [];
        using Stream? stream = typeof(DefaultCharacterRom).Assembly.GetManifestResourceStream(ResourceName);
        if (stream is null)
        {
            return false;
        }

        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        image = buffer.ToArray();
        return image.Length > 0;
    }
}