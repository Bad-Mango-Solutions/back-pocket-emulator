// <copyright file="GateComparer.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Benchmarks.Gate;

using System.Globalization;
using System.Reflection;
using System.Text;

/// <summary>
/// Compares gate files against the Milestone 1 threshold.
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
        PairComparison pair = ComparePair(reference, candidate, stage, expectedBaselineCommit, assembly);
        bool timingFailure = pair.CaseTimingFailure || pair.GeometricMean > GateConstants.StageGeometricMeanFactor;
        int exitCode = pair.AllocationFailure ? 3 : timingFailure ? 1 : 0;
        return new GateCompareResult(exitCode, FormatReport(reference, candidate, stage, pair, exitCode, rerun: null));
    }

    /// <summary>
    /// Applies the both-runs time rule to a first comparison and its rerun.
    /// </summary>
    /// <param name="reference">The first reference document.</param>
    /// <param name="candidate">The first candidate document.</param>
    /// <param name="rerunReference">The rerun reference document.</param>
    /// <param name="rerunCandidate">The rerun candidate document.</param>
    /// <param name="stage">The comparison stage: <c>baseline</c>, <c>cpu</c>, or <c>partition</c>.</param>
    /// <param name="expectedBaselineCommit">
    /// The commit stored in the checked-in baseline. Required for <c>cpu</c> and <c>partition</c>.
    /// </param>
    /// <param name="assembly">The benchmark assembly used to enumerate required cases.</param>
    /// <returns>The comparison report and final exit code.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the inputs are invalid.</exception>
    public static GateCompareResult CompareRerun(
        GateDocument reference,
        GateDocument candidate,
        GateDocument rerunReference,
        GateDocument rerunCandidate,
        string stage,
        string? expectedBaselineCommit,
        Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(rerunReference);
        ArgumentNullException.ThrowIfNull(rerunCandidate);

        PairComparison first = ComparePair(reference, candidate, stage, expectedBaselineCommit, assembly);
        PairComparison rerun = ComparePair(rerunReference, rerunCandidate, stage, expectedBaselineCommit, assembly);
        RequireMatchingRerun(reference, rerunReference, rerunCandidate);

        var rows = new List<GateCompareRow>();
        bool caseTimingFailure = false;
        for (int index = 0; index < first.Rows.Count; index++)
        {
            GateCompareRow firstRow = first.Rows[index];
            GateCompareRow rerunRow = rerun.Rows[index];
            bool allocationFail = firstRow.CandidateAllocated > 0 || rerunRow.CandidateAllocated > 0;
            bool timingFail = ExceedsPerCase(firstRow) && ExceedsPerCase(rerunRow);
            caseTimingFailure |= timingFail;
            rows.Add(firstRow with
            {
                RerunChangePercent = rerunRow.ChangePercent,
                RerunCandidateAllocated = rerunRow.CandidateAllocated,
                Result = allocationFail || timingFail ? "fail" : "pass",
            });
        }

        bool stageTimingFailure = first.GeometricMean > GateConstants.StageGeometricMeanFactor
            && rerun.GeometricMean > GateConstants.StageGeometricMeanFactor;
        bool allocationFailure = first.AllocationFailure || rerun.AllocationFailure;
        int exitCode = allocationFailure ? 3 : caseTimingFailure || stageTimingFailure ? 1 : 0;
        var combined = new PairComparison(rows, first.GeometricMean, allocationFailure, caseTimingFailure);
        return new GateCompareResult(
            exitCode,
            FormatReport(reference, candidate, stage, combined, exitCode, new RerunReport(rerunReference, rerunCandidate, rerun.GeometricMean)));
    }

    private static PairComparison ComparePair(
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

        if (stage is "cpu" or "partition"
            && (string.IsNullOrEmpty(expectedBaselineCommit)
                || !string.Equals(reference.Commit, expectedBaselineCommit, StringComparison.Ordinal)))
        {
            throw new InvalidOperationException(
                "The reference commit must equal the checked-in baseline commit.");
        }

        IReadOnlyList<string> requiredCandidate = GateCatalog.RequiredCandidateIds(assembly, stage);
        RequireExactIds(candidate, requiredCandidate, "candidate");

        Dictionary<string, GateCaseResult> referenceById = Index(reference);
        Dictionary<string, GateCaseResult> candidateById = Index(candidate);

        var rows = new List<GateCompareRow>();
        var ratios = new List<double>();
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
            bool timingFail = candidateCase.MedianNs > referenceCase.MedianNs * GateConstants.PerCaseTimeFactor;
            allocationFailure |= allocationFail;
            timingFailure |= timingFail;
            ratios.Add(candidateCase.MedianNs / referenceCase.MedianNs);
            rows.Add(new GateCompareRow(
                candidateId,
                referenceCase.MedianNs,
                candidateCase.MedianNs,
                change,
                referenceCase.AllocatedBytesPerOperation,
                candidateCase.AllocatedBytesPerOperation,
                allocationFail || timingFail ? "fail" : "pass"));
        }

        return new PairComparison(rows, GeometricMean(ratios), allocationFailure, timingFailure);
    }

    private static void RequireMatchingRerun(
        GateDocument reference,
        GateDocument rerunReference,
        GateDocument rerunCandidate)
    {
        if (!string.Equals(rerunReference.Commit, reference.Commit, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The rerun reference commit must equal the first reference commit.");
        }

        RequireMatchingSettings(reference, rerunReference);
        RequireMatchingEnvironment(reference.Environment, rerunReference.Environment);
        RequireMatchingSettings(reference, rerunCandidate);
        RequireMatchingEnvironment(reference.Environment, rerunCandidate.Environment);
    }

    private static bool ExceedsPerCase(GateCompareRow row) =>
        row.CandidateMedianNs > row.ReferenceMedianNs * GateConstants.PerCaseTimeFactor;

    private static double GeometricMean(List<double> ratios)
    {
        if (ratios.Count == 0)
        {
            throw new InvalidOperationException("The geometric mean requires at least one paired case.");
        }

        double sum = 0;
        foreach (double ratio in ratios)
        {
            sum += Math.Log(ratio);
        }

        return Math.Exp(sum / ratios.Count);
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
        PairComparison pair,
        int exitCode,
        RerunReport? rerun)
    {
        var builder = new StringBuilder();
        builder.AppendLine(CultureInfo.InvariantCulture, $"# Gate compare ({stage})");
        builder.AppendLine();
        builder.AppendLine(CultureInfo.InvariantCulture, $"- Reference commit: `{reference.Commit}`");
        builder.AppendLine(CultureInfo.InvariantCulture, $"- Candidate commit: `{candidate.Commit}`");
        if (rerun is not null)
        {
            builder.AppendLine(CultureInfo.InvariantCulture, $"- Rerun reference commit: `{rerun.Reference.Commit}`");
            builder.AppendLine(CultureInfo.InvariantCulture, $"- Rerun candidate commit: `{rerun.Candidate.Commit}`");
        }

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
        builder.AppendLine(CultureInfo.InvariantCulture, $"- Geometric mean: {pair.GeometricMean:F6}");
        if (rerun is not null)
        {
            builder.AppendLine(CultureInfo.InvariantCulture, $"- Rerun geometric mean: {rerun.GeometricMean:F6}");
        }

        builder.AppendLine();
        List<(string Header, string Align, Func<GateCompareRow, string> Cell)> columns =
        [
            ("Case", "---", row => $"`{row.Id}`"),
            ("Reference median (ns)", "---:", row => row.ReferenceMedianNs.ToString("F4", CultureInfo.InvariantCulture)),
            ("Candidate median (ns)", "---:", row => row.CandidateMedianNs.ToString("F4", CultureInfo.InvariantCulture)),
            ("Change (%)", "---:", row => row.ChangePercent.ToString("F2", CultureInfo.InvariantCulture)),
        ];
        if (rerun is not null)
        {
            columns.Add(("Rerun change (%)", "---:", row => (row.RerunChangePercent ?? 0).ToString("F2", CultureInfo.InvariantCulture)));
        }

        columns.Add(("Reference alloc (B)", "---:", row => row.ReferenceAllocated.ToString("F0", CultureInfo.InvariantCulture)));
        columns.Add(("Candidate alloc (B)", "---:", row => row.CandidateAllocated.ToString("F0", CultureInfo.InvariantCulture)));
        if (rerun is not null)
        {
            columns.Add(("Rerun candidate alloc (B)", "---:", row => (row.RerunCandidateAllocated ?? 0).ToString("F0", CultureInfo.InvariantCulture)));
        }

        columns.Add(("Result", "---", row => row.Result));
        builder.Append("| ");
        builder.Append(string.Join(" | ", columns.Select(column => column.Header)));
        builder.AppendLine(" |");
        builder.Append("| ");
        builder.Append(string.Join(" | ", columns.Select(column => column.Align)));
        builder.AppendLine(" |");
        foreach (GateCompareRow row in pair.Rows)
        {
            builder.Append("| ");
            builder.Append(string.Join(" | ", columns.Select(column => column.Cell(row))));
            builder.AppendLine(" |");
        }

        builder.AppendLine();
        if (rerun is null && exitCode == 1)
        {
            builder.AppendLine("Timing failed. Rerun both the reference and the candidate once, then run `gate compare` with the rerun files. The rerun comparison is final.");
            builder.AppendLine();
        }

        builder.AppendLine(CultureInfo.InvariantCulture, $"Exit code: {exitCode}");
        return builder.ToString();
    }

    private sealed record PairComparison(
        List<GateCompareRow> Rows,
        double GeometricMean,
        bool AllocationFailure,
        bool CaseTimingFailure);

    private sealed record RerunReport(GateDocument Reference, GateDocument Candidate, double GeometricMean);
}