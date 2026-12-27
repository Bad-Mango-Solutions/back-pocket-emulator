// <copyright file="StopwatchCyclePacerClock.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core;

using System.Diagnostics;

/// <summary>
/// <see cref="ICyclePacerClock"/> backed by a <see cref="Stopwatch"/>.
/// </summary>
internal sealed class StopwatchCyclePacerClock : ICyclePacerClock
{
    private readonly Stopwatch stopwatch = Stopwatch.StartNew();

    /// <inheritdoc />
    public long Timestamp => stopwatch.ElapsedTicks;

    /// <inheritdoc />
    public long Frequency => Stopwatch.Frequency;
}