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
    public const int SchemaVersion = 2;

    /// <summary>The baseline profile name written by <c>gate record</c>.</summary>
    public const string Profile = "gate-v2";

    /// <summary>Launch count of the fixed gate job.</summary>
    public const int LaunchCount = 5;

    /// <summary>Warmup iteration count of the fixed gate job.</summary>
    public const int WarmupCount = 6;

    /// <summary>Measured iteration count of the fixed gate job.</summary>
    public const int MeasuredIterationCount = 6;

    /// <summary>Target iteration time of the fixed gate job, in milliseconds.</summary>
    public const int IterationTimeMs = 100;

    /// <summary>The number of original pre-D64 cases.</summary>
    public const int OriginalCaseCount = 63;

    /// <summary>A case fails on time only when it is slower than this factor on both runs.</summary>
    public const double PerCaseTimeFactor = 1.10;

    /// <summary>A stage fails on time only when its geometric mean ratio exceeds this factor on both runs.</summary>
    public const double StageGeometricMeanFactor = 1.03;

    /// <summary>Logical CPU index that gate benchmark processes are pinned to.</summary>
    public const int AffinityCpuIndex = 2;

    /// <summary>Affinity mask that pins a process to <see cref="AffinityCpuIndex"/>.</summary>
    public const nint AffinityMask = 1 << AffinityCpuIndex;

    /// <summary>Minimum logical CPU count required to record the gate.</summary>
    public const int MinimumLogicalProcessors = 3;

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