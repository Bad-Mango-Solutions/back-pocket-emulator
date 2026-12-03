// <copyright file="ProfileIdentity.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Drives;

/// <summary>
/// Copies a profile <c>id</c> onto a device that can publish it as a controller alias.
/// </summary>
public static class ProfileIdentity
{
    /// <summary>
    /// Sets <see cref="IProfileIdentified.ProfileId"/> when <paramref name="device"/> implements it.
    /// </summary>
    /// <param name="device">The slot card or motherboard device just created from a profile.</param>
    /// <param name="id">The profile id, or <see langword="null"/> when the entry has none.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="device"/> is <see langword="null"/>.</exception>
    public static void Apply(object device, string? id)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (device is not IProfileIdentified identified)
        {
            return;
        }

        identified.ProfileId = string.IsNullOrWhiteSpace(id) ? null : id;
    }
}