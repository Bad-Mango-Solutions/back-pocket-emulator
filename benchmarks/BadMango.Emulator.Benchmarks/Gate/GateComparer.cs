// <copyright file="GateComparer.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Benchmarks.Gate;

using System.Globalization;
using System.Reflection;
using System.Text;

/// <summary>
/// Compares two gate files against the Milestone 1 threshold.
/// </summary>
public static class GateComparer
{
    /// <summary>
    /// Compares <paramref name="reference"/> with <paramref name="candidate"/> for <paramref name="stage"/>.
    /// </summary>
    /// <param name="reference">The reference document.</param>
    /// <param name="candidate">The candidate document.</param>
    /// <param name="stage">The comparison stage: <c>baseline</c>, <c>cpu</c>, or <c>partition</c>.</param>
    /// <param name="expectedBaselineCommit">
    /// The commit stored in the checked-in baseline. Required for <c>cpu</c> and <c>partition</c>.
    /// </param>
    /// <param name="assembly">The benchmark assembly used to enumerate required cases.</param>
    /// <returns>The comparison report and exit code.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the inputs are invalid.</exception>
    public static GateCompareResult Compare(
        GateDocument reference,
        GateDocument candidate,
        string stage,
        string? expectedBaselineCommit,
        Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentException.ThrowIfNullOrEmpty(stage);
        ArgumentNullException.ThrowIfNull(assembly);

        if (stage is not ("baseline" or "cpu" or "partition"))
        {
            throw new InvalidOperationException("Stage must be baseline, cpu, or partition.");
        }

        RequireMatchingSettings(reference, candidate);
        RequireMatchingEnvironment(reference.Environment, candidate.Environment);

        IReadOnlyList<string> original = GateCatalog.OriginalIds(assembly);
        RequireExactIds(reference, original, "reference");

        if (stage is "cpu" or "partition")
        {
            if (string.IsNullOrEmpty(expectedBaselineCommit)
                || !string.Equals(reference.Commit, expectedBaselineCommit, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "The reference commit must equal the checked-in baseline commit.");
            }
        }

        IReadOnlyList<string> requiredCandidate = GateCatalog.RequiredCandidateIds(assembly, stage);
        RequireExactIds(candidate, requiredCandidate, "candidate");

        Dictionary<string, GateCaseResult> referenceById = Index(reference);
        Dictionary<string, GateCaseResult> candidateById = Index(candidate);

        var rows = new List<GateCompareRow>();
        bool timingFailure = false;
        bool allocationFailure = false;
        foreach (string candidateId in requiredCandidate)
        {
            string referenceId = GateCaseId.WithoutPrefix(candidateId);
            if (!referenceById.TryGetValue(referenceId, out GateCaseResult? referenceCase)
                || !candidateById.TryGetValue(candidateId, out GateCaseResult? candidateCase))
            {
                throw new InvalidOperationException($"Case {candidateId} could not be paired.");
            }

            double change = ((candidateCase.MedianNs - referenceCase.MedianNs) / referenceCase.MedianNs) * 100.0;
            bool allocationFail = candidateCase.AllocatedBytesPerOperation > 0;
            bool timingFail = candidateCase.MedianNs > referenceCase.MedianNs * GateConstants.TimingLimit;
            allocationFailure |= allocationFail;
            timingFailure |= timingFail;
            rows.Add(new GateCompareRow(
                candidateId,
                referenceCase.MedianNs,
                candidateCase.MedianNs,
                change,
                referenceCase.AllocatedBytesPerOperation,
                candidateCase.AllocatedBytesPerOperation,
                allocationFail || timingFail ? "fail" : "pass"));
        }

        int exitCode = allocationFailure ? 3 : timingFailure ? 1 : 0;
        return new GateCompareResult(exitCode, FormatReport(reference, candidate, stage, rows, exitCode));
    }

    private static void RequireMatchingSettings(GateDocument reference, GateDocument candidate)
    {
        if (reference.SchemaVersion != candidate.SchemaVersion
            || !string.Equals(reference.Profile, candidate.Profile, StringComparison.Ordinal)
            || reference.Settings.LaunchCount != candidate.Settings.LaunchCount
            || reference.Settings.WarmupCount != candidate.Settings.WarmupCount
            || reference.Settings.MeasuredIterationCount != candidate.Settings.MeasuredIterationCount
            || reference.Settings.IterationTimeMs != candidate.Settings.IterationTimeMs)
        {
            throw new InvalidOperationException("Schema, profile, or settings differ.");
        }
    }

    private static void RequireMatchingEnvironment(GateEnvironment reference, GateEnvironment candidate)
    {
        if (!string.Equals(reference.ProcessorName, candidate.ProcessorName, StringComparison.Ordinal)
            || reference.PhysicalCoreCount != candidate.PhysicalCoreCount
            || reference.LogicalCoreCount != candidate.LogicalCoreCount
            || !string.Equals(reference.Os, candidate.Os, StringComparison.Ordinal)
            || !string.Equals(reference.Architecture, candidate.Architecture, StringComparison.Ordinal)
            || !string.Equals(reference.RuntimeVersion, candidate.RuntimeVersion, StringComparison.Ordinal)
            || !string.Equals(reference.BenchmarkDotNetVersion, candidate.BenchmarkDotNetVersion, StringComparison.Ordinal)
            || !string.Equals(reference.BuildConfiguration, candidate.BuildConfiguration, StringComparison.Ordinal)
            || reference.ServerGc != candidate.ServerGc
            || reference.ConcurrentGc != candidate.ConcurrentGc)
        {
            throw new InvalidOperationException("Environment values differ.");
        }
    }

    private static void RequireExactIds(GateDocument document, IReadOnlyList<string> required, string role)
    {
        var actual = new HashSet<string>(document.Results.Select(result => result.Id), StringComparer.Ordinal);
        foreach (string id in required)
        {
            if (!actual.Contains(id))
            {
                throw new InvalidOperationException($"The {role} file is missing case {id}.");
            }
        }

        foreach (string id in actual)
        {
            if (!required.Contains(id))
            {
                throw new InvalidOperationException($"The {role} file has unknown case {id}.");
            }
        }
    }

    private static Dictionary<string, GateCaseResult> Index(GateDocument document)
    {
        var map = new Dictionary<string, GateCaseResult>(StringComparer.Ordinal);
        foreach (GateCaseResult result in document.Results)
        {
            map.Add(result.Id, result);
        }

        return map;
    }

    private static string FormatReport(
        GateDocument reference,
        GateDocument candidate,
        string stage,
        List<GateCompareRow> rows,
        int exitCode)
    {
        var builder = new StringBuilder();
        builder.AppendLine(CultureInfo.InvariantCulture, $"# Gate compare ({stage})");
        builder.AppendLine();
        builder.AppendLine(CultureInfo.InvariantCulture, $"- Reference commit: `{reference.Commit}`");
        builder.AppendLine(CultureInfo.InvariantCulture, $"- Candidate commit: `{candidate.Commit}`");
        builder.AppendLine(CultureInfo.InvariantCulture, $"- Processor: {reference.Environment.ProcessorName}");
        builder.AppendLine(
            CultureInfo.InvariantCulture,
            $"- Cores: {reference.Environment.PhysicalCoreCount} physical, {reference.Environment.LogicalCoreCount} logical");
        builder.AppendLine(CultureInfo.InvariantCulture, $"- OS: {reference.Environment.Os}");
        builder.AppendLine(CultureInfo.InvariantCulture, $"- Architecture: {reference.Environment.Architecture}");
        builder.AppendLine(CultureInfo.InvariantCulture, $"- Runtime: {reference.Environment.RuntimeVersion}");
        builder.AppendLine(CultureInfo.InvariantCulture, $"- BenchmarkDotNet: {reference.Environment.BenchmarkDotNetVersion}");
        builder.AppendLine(CultureInfo.InvariantCulture, $"- Configuration: {reference.Environment.BuildConfiguration}");
        builder.AppendLine(
            CultureInfo.InvariantCulture,
            $"- GC: server={reference.Environment.ServerGc}, concurrent={reference.Environment.ConcurrentGc}");
        builder.AppendLine();
        builder.AppendLine("| Case | Reference median (ns) | Candidate median (ns) | Change (%) | Reference alloc (B) | Candidate alloc (B) | Result |");
        builder.AppendLine("| --- | ---: | ---: | ---: | ---: | ---: | --- |");
        foreach (GateCompareRow row in rows)
        {
            builder.AppendLine(
                CultureInfo.InvariantCulture,
                $"| `{row.Id}` | {row.ReferenceMedianNs:F4} | {row.CandidateMedianNs:F4} | {row.ChangePercent:F2} | {row.ReferenceAllocated:F0} | {row.CandidateAllocated:F0} | {row.Result} |");
        }

        builder.AppendLine();
        builder.AppendLine(CultureInfo.InvariantCulture, $"Exit code: {exitCode}");
        return builder.ToString();
    }
}