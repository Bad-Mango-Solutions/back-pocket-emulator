// <copyright file="IDebugPoisonable.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Fills a pooled signal's buffers with the debug poison pattern when the slot is freed.
/// </summary>
internal interface IDebugPoisonable
{
    /// <summary>
    /// Overwrites the signal buffers with <see cref="VideoPoison"/> values.
    /// </summary>
    void Poison();
}