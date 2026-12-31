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
    public required string ProcessorName { get; set; }

    /// <summary>Gets or sets the physical core count.</summary>
    public required int PhysicalCoreCount { get; set; }

    /// <summary>Gets or sets the logical core count.</summary>
    public required int LogicalCoreCount { get; set; }

    /// <summary>Gets or sets the operating-system description.</summary>
    public required string Os { get; set; }

    /// <summary>Gets or sets the process architecture.</summary>
    public required string Architecture { get; set; }

    /// <summary>Gets or sets the .NET runtime version.</summary>
    public required string RuntimeVersion { get; set; }

    /// <summary>Gets or sets the .NET SDK version.</summary>
    public required string SdkVersion { get; set; }

    /// <summary>Gets or sets the BenchmarkDotNet version.</summary>
    public required string BenchmarkDotNetVersion { get; set; }

    /// <summary>Gets or sets the build configuration.</summary>
    public required string BuildConfiguration { get; set; }

    /// <summary>Gets or sets a value indicating whether server GC is enabled.</summary>
    public required bool ServerGc { get; set; }

    /// <summary>Gets or sets a value indicating whether concurrent GC is enabled.</summary>
    public required bool ConcurrentGc { get; set; }
}