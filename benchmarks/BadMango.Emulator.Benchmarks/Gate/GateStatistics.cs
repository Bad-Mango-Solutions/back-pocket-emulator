// <copyright file="GateStatistics.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Benchmarks.Gate;

/// <summary>
/// Launch-median and pooled-sample statistics for one gate case.
/// </summary>
public static class GateStatistics
{
    /// <summary>
    /// Returns the median of <paramref name="values"/>. The input order is ignored.
    /// </summary>
    /// <param name="values">The values to summarize. Must not be empty.</param>
    /// <returns>The median value.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="values"/> is empty.</exception>
    public static double Median(IReadOnlyList<double> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count == 0)
        {
            throw new ArgumentException("Median requires at least one value.", nameof(values));
        }

        double[] sorted = [.. values.OrderBy(value => value)];
        int middle = sorted.Length / 2;
        return sorted.Length % 2 == 1
            ? sorted[middle]
            : (sorted[middle - 1] + sorted[middle]) / 2.0;
    }

    /// <summary>
    /// Returns the arithmetic mean of <paramref name="values"/>.
    /// </summary>
    /// <param name="values">The pooled samples.</param>
    /// <returns>The mean.</returns>
    public static double Mean(IReadOnlyList<double> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count == 0)
        {
            throw new ArgumentException("Mean requires at least one value.", nameof(values));
        }

        return values.Average();
    }

    /// <summary>
    /// Returns the sample standard deviation of <paramref name="values"/>.
    /// </summary>
    /// <param name="values">The pooled samples.</param>
    /// <returns>The sample standard deviation, or zero when fewer than two samples exist.</returns>
    public static double SampleStandardDeviation(IReadOnlyList<double> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count < 2)
        {
            return 0;
        }

        double mean = Mean(values);
        double sum = values.Sum(value => (value - mean) * (value - mean));
        return Math.Sqrt(sum / (values.Count - 1));
    }
}