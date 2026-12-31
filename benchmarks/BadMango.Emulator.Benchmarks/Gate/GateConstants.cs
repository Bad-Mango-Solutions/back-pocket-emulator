// <copyright file="GateConstants.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Benchmarks.Gate;

/// <summary>
/// Fixed Milestone 1 gate profile, paths, and comparison thresholds.
/// </summary>
internal static class GateConstants
{
    /// <summary>The baseline schema version written by <c>gate record</c>.</summary>
    public const int SchemaVersion = 1;

    /// <summary>The baseline profile name written by <c>gate record</c>.</summary>
    public const string Profile = "gate-v1";

    /// <summary>Launch count of the fixed gate job.</summary>
    public const int LaunchCount = 1;

    /// <summary>Warmup iteration count of the fixed gate job.</summary>
    public const int WarmupCount = 6;

    /// <summary>Measured iteration count of the fixed gate job.</summary>
    public const int MeasuredIterationCount = 6;

    /// <summary>Target iteration time of the fixed gate job, in milliseconds.</summary>
    public const int IterationTimeMs = 100;

    /// <summary>The number of original pre-D64 cases.</summary>
    public const int OriginalCaseCount = 63;

    /// <summary>A candidate fails on time when it is slower than this factor.</summary>
    public const double TimingLimit = 1.05;

    /// <summary>Checked-in baseline path relative to the repository root.</summary>
    public const string BaselineRelativePath = "benchmarks/baselines/d64-milestone1.json";

    /// <summary>Solution file that identifies the repository root.</summary>
    public const string SolutionFileName = "BackPocketEmulator.slnx";

    /// <summary>Allowed <see cref="GateVariantAttribute"/> prefix for CpuD64 variants.</summary>
    public const string CpuD64Prefix = "CpuD64/";

    /// <summary>Allowed <see cref="GateVariantAttribute"/> prefix for partition variants.</summary>
    public const string PartitionPrefix = "Partition/";

    /// <summary>CPU benchmark namespace included in the gate.</summary>
    public const string CpuNamespace = "BadMango.Emulator.Benchmarks.Cpu";

    /// <summary>Bus benchmark namespace included in the gate.</summary>
    public const string BusNamespace = "BadMango.Emulator.Benchmarks.Bus";
}