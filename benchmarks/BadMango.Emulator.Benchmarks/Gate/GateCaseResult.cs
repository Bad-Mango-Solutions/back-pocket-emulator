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
    public string Id { get; set; } = string.Empty;

    /// <summary>Gets or sets the median nanoseconds per operation.</summary>
    public double MedianNs { get; set; }

    /// <summary>Gets or sets the mean nanoseconds per operation.</summary>
    public double MeanNs { get; set; }

    /// <summary>Gets or sets the standard deviation in nanoseconds per operation.</summary>
    public double StddevNs { get; set; }

    /// <summary>Gets or sets the allocated bytes per operation.</summary>
    public double AllocatedBytesPerOperation { get; set; }

    /// <summary>Gets or sets the measured samples in nanoseconds per operation.</summary>
    public List<double> SamplesNs { get; set; } = [];
}