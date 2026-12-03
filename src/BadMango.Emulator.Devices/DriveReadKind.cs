// <copyright file="DriveReadKind.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Why <see cref="IDriveLines.ReadData"/> returned the sample it did.
/// </summary>
public enum DriveReadKind
{
    /// <summary>Enable is clear. The platter was not advanced.</summary>
    Disabled,

    /// <summary>Enable is asserted and no medium is mounted.</summary>
    NoMedia,

    /// <summary>The sample time is inside the host-armed settle window. The platter was not advanced.</summary>
    Settling,

    /// <summary>A nibble from the track under the head.</summary>
    Data,
}