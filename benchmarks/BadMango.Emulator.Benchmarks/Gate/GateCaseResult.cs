// <copyright file="GateCaseResult.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Benchmarks.Gate;

/// <summary>
/// One measured gate case.
/// </summary>
public sealed class GateCaseResult
{
    /// <summary>Gets or sets the case identifier.</summary>
    public required string Id { get; set; }

    /// <summary>Gets or sets the median nanoseconds per operation.</summary>
    public required double MedianNs { get; set; }

    /// <summary>Gets or sets the mean nanoseconds per operation.</summary>
    public required double MeanNs { get; set; }

    /// <summary>Gets or sets the standard deviation in nanoseconds per operation.</summary>
    public required double StddevNs { get; set; }

    /// <summary>Gets or sets the allocated bytes per operation.</summary>
    public required double AllocatedBytesPerOperation { get; set; }

    /// <summary>Gets or sets the median of each launch's measured samples, in launch order.</summary>
    public required List<double> LaunchMediansNs { get; set; }

    /// <summary>Gets or sets every measured sample in nanoseconds per operation, in launch order.</summary>
    public required List<double> SamplesNs { get; set; }
}