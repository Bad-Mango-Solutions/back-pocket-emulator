// <copyright file="GateStatisticsTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Tests;

using BadMango.Emulator.Benchmarks.Gate;

/// <summary>
/// Launch-median math and recording preconditions for the Milestone 1 gate.
/// </summary>
[TestFixture]
public sealed class GateStatisticsTests
{
    /// <summary>
    /// An odd-length unsorted list uses the middle value after sorting.
    /// </summary>
    [Test]
    public void Median_OddUnsortedInput_ReturnsMiddleValue()
    {
        Assert.That(GateStatistics.Median([9, 1, 5, 3, 7]), Is.EqualTo(5));
    }

    /// <summary>
    /// Recording rejects a machine with fewer than three logical CPUs.
    /// </summary>
    [Test]
    public void RequireLogicalProcessors_FewerThanThree_Throws()
    {
        Assert.That(
            () => GatePreconditions.RequireLogicalProcessors(2),
            Throws.InvalidOperationException.With.Message.Contains("at least 3 logical CPUs"));
    }

    /// <summary>
    /// Three logical CPUs are enough to pin the gate job to CPU 2.
    /// </summary>
    [Test]
    public void RequireLogicalProcessors_Three_DoesNotThrow()
    {
        Assert.That(() => GatePreconditions.RequireLogicalProcessors(3), Throws.Nothing);
    }
}