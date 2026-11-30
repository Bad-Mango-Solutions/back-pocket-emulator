// <copyright file="BlockTimingMode.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Specifies how block-device trap operations charge machine cycles.
/// </summary>
public enum BlockTimingMode
{
    /// <summary>
    /// Charges fixed cycle costs for each command.
    /// </summary>
    Instant,

    /// <summary>
    /// Charges fixed costs plus a deterministic cost per block.
    /// </summary>
    Approximate,
}