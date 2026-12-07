// <copyright file="StorageTrackAccess.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Drives;

using BadMango.Emulator.Storage.Media;

/// <summary>
/// Direct track-stream access for a mounted 5.25&quot; profile unit.
/// </summary>
/// <param name="Media">The mounted 5.25&quot; media.</param>
/// <param name="Snapshot">The current drive snapshot for the unit.</param>
public sealed record StorageTrackAccess(I525Media Media, DriveSnapshot Snapshot);