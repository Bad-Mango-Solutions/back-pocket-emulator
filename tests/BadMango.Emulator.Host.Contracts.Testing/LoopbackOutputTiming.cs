// <copyright file="LoopbackOutputTiming.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Contracts.Testing;

/// <summary>
/// Publish timing for one loopback output.
/// </summary>
/// <param name="LastTimestamp">The timestamp of the latest publish.</param>
/// <param name="FramesPerSecond">The instantaneous rate, or <see langword="null"/> until two publishes exist.</param>
/// <param name="LastSequence">The latest sequence.</param>
/// <param name="LastCycle">The latest cycle.</param>
internal readonly record struct LoopbackOutputTiming(
    long LastTimestamp,
    double? FramesPerSecond,
    ulong LastSequence,
    ulong LastCycle);