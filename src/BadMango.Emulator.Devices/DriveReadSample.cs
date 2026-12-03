// <copyright file="DriveReadSample.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// One sample from <see cref="IDriveLines.ReadData"/>.
/// </summary>
/// <param name="Kind">Why this sample has the value it does.</param>
/// <param name="Data">The nibble under the head when <see cref="Kind"/> is <see cref="DriveReadKind.Data"/>; otherwise zero.</param>
/// <param name="TrackLoaded">
/// <see langword="true"/> when this sample loaded the track cache.
/// Meaningful when <see cref="Kind"/> is <see cref="DriveReadKind.Data"/>.
/// </param>
public readonly record struct DriveReadSample(DriveReadKind Kind, byte Data, bool TrackLoaded);