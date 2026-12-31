// <copyright file="GateEnvironment.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Benchmarks.Gate;

/// <summary>
/// Machine and runtime values recorded with a gate file.
/// </summary>
public sealed class GateEnvironment
{
    /// <summary>Gets or sets the processor name.</summary>
    public string ProcessorName { get; set; } = string.Empty;

    /// <summary>Gets or sets the physical core count.</summary>
    public int PhysicalCoreCount { get; set; }

    /// <summary>Gets or sets the logical core count.</summary>
    public int LogicalCoreCount { get; set; }

    /// <summary>Gets or sets the operating-system description.</summary>
    public string Os { get; set; } = string.Empty;

    /// <summary>Gets or sets the process architecture.</summary>
    public string Architecture { get; set; } = string.Empty;

    /// <summary>Gets or sets the .NET runtime version.</summary>
    public string RuntimeVersion { get; set; } = string.Empty;

    /// <summary>Gets or sets the .NET SDK version.</summary>
    public string SdkVersion { get; set; } = string.Empty;

    /// <summary>Gets or sets the BenchmarkDotNet version.</summary>
    public string BenchmarkDotNetVersion { get; set; } = string.Empty;

    /// <summary>Gets or sets the build configuration.</summary>
    public string BuildConfiguration { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether server GC is enabled.</summary>
    public bool ServerGc { get; set; }

    /// <summary>Gets or sets a value indicating whether concurrent GC is enabled.</summary>
    public bool ConcurrentGc { get; set; }
}