// <copyright file="DriveWriteResult.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Result of <see cref="IDriveLines.WriteData"/>.
/// </summary>
/// <param name="Stored"><see langword="true"/> when the strobe stored a nibble on the cached track.</param>
/// <param name="TrackLoaded"><see langword="true"/> when the strobe loaded the track cache before storing.</param>
public readonly record struct DriveWriteResult(bool Stored, bool TrackLoaded);