// <copyright file="StorageEjectOptions.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Drives;

/// <summary>
/// Options for one storage-controller eject operation.
/// </summary>
/// <param name="Kind">The requested eject behavior.</param>
public readonly record struct StorageEjectOptions(StorageEjectKind Kind);