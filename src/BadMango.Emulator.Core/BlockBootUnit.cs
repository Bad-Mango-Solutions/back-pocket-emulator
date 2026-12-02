// <copyright file="BlockBootUnit.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Bus;

using BadMango.Emulator.Core.Configuration;

/// <summary>
/// Media presence and kind for one block-card unit during scan-initiated boot.
/// </summary>
/// <param name="HasMedia">Whether the unit has media mounted.</param>
/// <param name="Kind">The volume kind.</param>
public readonly record struct BlockBootUnit(bool HasMedia, VolumeKind Kind);