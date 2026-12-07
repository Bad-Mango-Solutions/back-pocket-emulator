// <copyright file="BlockVolumeLimits.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Storage;

/// <summary>
/// Shared limits for a block volume (hard disk, RAM, headerless image, DiskCopy 4.2).
/// </summary>
/// <remarks>
/// <para>
/// <see cref="MaxBlocks"/> is the single definition of the 65,535-block (32 MiB minus one
/// block) cap. <see cref="FileSystems.ProdosLayout.MaxBlockCount"/> aliases it because that
/// value is also the ProDOS filesystem limit. The cap is not raised here.
/// </para>
/// </remarks>
public static class BlockVolumeLimits
{
    /// <summary>Largest block count a block volume may describe (65,535 blocks).</summary>
    public const int MaxBlocks = 65535;
}