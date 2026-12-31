// <copyright file="GateCompareRow.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Benchmarks.Gate;

/// <summary>
/// One row of a gate comparison table.
/// </summary>
/// <param name="Id">The candidate case identifier.</param>
/// <param name="ReferenceMedianNs">The reference median.</param>
/// <param name="CandidateMedianNs">The candidate median.</param>
/// <param name="ChangePercent">The percentage change.</param>
/// <param name="ReferenceAllocated">The reference allocation.</param>
/// <param name="CandidateAllocated">The candidate allocation.</param>
/// <param name="Result">Pass or fail.</param>
/// <param name="RerunChangePercent">The rerun percentage change, when a rerun was compared.</param>
/// <param name="RerunCandidateAllocated">The rerun candidate allocation, when a rerun was compared.</param>
public sealed record GateCompareRow(
    string Id,
    double ReferenceMedianNs,
    double CandidateMedianNs,
    double ChangePercent,
    double ReferenceAllocated,
    double CandidateAllocated,
    string Result,
    double? RerunChangePercent = null,
    double? RerunCandidateAllocated = null);