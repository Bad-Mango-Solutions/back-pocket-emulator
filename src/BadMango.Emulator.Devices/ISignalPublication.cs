// <copyright file="ISignalPublication.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Lets the hub stamp a pooled signal with the captured sequence and cycle.
/// </summary>
/// <remarks>
/// Signal <c>Sequence</c> and <c>Cycle</c> properties stay get-only. The hub calls
/// this after generation and before the signal is leased.
/// </remarks>
internal interface ISignalPublication
{
    /// <summary>
    /// Records the captured frame this signal was generated from.
    /// </summary>
    /// <param name="sequence">The captured sequence. Published frames start at 1.</param>
    /// <param name="cycle">The captured cycle.</param>
    void SetPublication(ulong sequence, ulong cycle);
}