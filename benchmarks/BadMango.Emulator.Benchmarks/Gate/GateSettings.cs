// <copyright file="GateSettings.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Benchmarks.Gate;

/// <summary>
/// Fixed BenchmarkDotNet job settings recorded with a gate file.
/// </summary>
public sealed class GateSettings
{
    /// <summary>Gets or sets the launch count.</summary>
    public required int LaunchCount { get; set; }

    /// <summary>Gets or sets the warmup iteration count.</summary>
    public required int WarmupCount { get; set; }

    /// <summary>Gets or sets the measured iteration count.</summary>
    public required int MeasuredIterationCount { get; set; }

    /// <summary>Gets or sets the iteration time in milliseconds.</summary>
    public required int IterationTimeMs { get; set; }
}