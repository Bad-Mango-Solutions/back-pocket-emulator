// <copyright file="GateRecorder.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Benchmarks.Gate;

using System.Globalization;
using System.Reflection;
using System.Text.Json;

using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Engines;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Reports;
using BenchmarkDotNet.Running;

using Perfolizer.Horology;

/// <summary>
/// Runs the complete gate set and writes one result file.
/// </summary>
internal static class GateRecorder
{
    /// <summary>
    /// Records the gate to <paramref name="outputPath"/>.
    /// </summary>
    /// <param name="outputPath">The destination JSON path.</param>
    /// <exception cref="InvalidOperationException">Thrown when recording cannot complete.</exception>
    public static void Record(string outputPath)
    {
        GatePreconditions.EnsureCanRecord(outputPath);
        GateEnvironment environment = GateEnvironmentCapture.Capture();

        Assembly assembly = typeof(GateRecorder).Assembly;
        IReadOnlyList<Type> types = GateCatalog.DiscoverTypes(assembly);
        IReadOnlyList<string> expectedIds = GateCatalog.DiscoverIds(assembly);
        string artifacts = Path.Join(
            Environment.CurrentDirectory,
            "BenchmarkDotNet.Artifacts",
            "gate-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(artifacts);

        var results = new List<GateCaseResult>();
        foreach (Type type in types)
        {
            Summary summary = BenchmarkRunner.Run(type, CreateConfig(artifacts));
            Collect(summary, results);
        }

        results.Sort(static (left, right) => string.CompareOrdinal(left.Id, right.Id));
        EnsureComplete(expectedIds, results);

        var document = new GateDocument
        {
            SchemaVersion = GateConstants.SchemaVersion,
            Profile = GateConstants.Profile,
            RecordedAtUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
            Commit = GateGit.Run(Environment.CurrentDirectory, "rev-parse HEAD"),
            Environment = environment,
            Settings = new GateSettings
            {
                LaunchCount = GateConstants.LaunchCount,
                WarmupCount = GateConstants.WarmupCount,
                MeasuredIterationCount = GateConstants.MeasuredIterationCount,
                IterationTimeMs = GateConstants.IterationTimeMs,
            },
            Results = results,
        };

        WriteAtomically(outputPath, document);
    }

    private static IConfig CreateConfig(string artifactsPath)
    {
        Job job = Job.Default
            .WithLaunchCount(GateConstants.LaunchCount)
            .WithWarmupCount(GateConstants.WarmupCount)
            .WithIterationCount(GateConstants.MeasuredIterationCount)
            .WithIterationTime(TimeInterval.FromMilliseconds(GateConstants.IterationTimeMs))
            .WithStrategy(RunStrategy.Throughput)
            .WithAffinity(GateConstants.AffinityMask);
        ManualConfig config = ManualConfig.Create(DefaultConfig.Instance)
            .AddJob(job)
            .WithArtifactsPath(artifactsPath);
        if (config.GetJobs().Count() != 1)
        {
            throw new InvalidOperationException("The gate job configuration must contain exactly one job.");
        }

        return config;
    }

    private static void Collect(Summary summary, List<GateCaseResult> results)
    {
        if (summary.HasCriticalValidationErrors)
        {
            throw new InvalidOperationException("A gate benchmark run reported critical validation errors.");
        }

        foreach (BenchmarkReport report in summary.Reports)
        {
            if (!report.Success || report.ResultStatistics is null)
            {
                throw new InvalidOperationException(
                    $"Gate case {GateCaseId.FromBenchmarkCase(report.BenchmarkCase)} did not succeed.");
            }

            long? allocated = report.GcStats.GetBytesAllocatedPerOperation(report.BenchmarkCase);
            if (allocated is null)
            {
                throw new InvalidOperationException(
                    $"Gate case {GateCaseId.FromBenchmarkCase(report.BenchmarkCase)} did not report allocations.");
            }

            List<Measurement> measurements =
            [
                .. report.AllMeasurements
                    .Where(measurement =>
                        measurement.IterationMode == IterationMode.Workload
                        && measurement.IterationStage == IterationStage.Actual)
                    .OrderBy(measurement => measurement.LaunchIndex)
                    .ThenBy(measurement => measurement.IterationIndex),
            ];
            var samples = measurements
                .Select(measurement => measurement.Nanoseconds / measurement.Operations)
                .ToList();
            var launchGroups = measurements
                .GroupBy(measurement => measurement.LaunchIndex)
                .OrderBy(group => group.Key)
                .ToList();
            if (launchGroups.Count != GateConstants.LaunchCount
                || launchGroups.Any(group => group.Count() != GateConstants.MeasuredIterationCount))
            {
                throw new InvalidOperationException(
                    $"Gate case {GateCaseId.FromBenchmarkCase(report.BenchmarkCase)} did not produce {GateConstants.MeasuredIterationCount} measured samples for each of {GateConstants.LaunchCount} launches.");
            }

            var launchMedians = launchGroups
                .Select(group => GateStatistics.Median(
                    group.Select(measurement => measurement.Nanoseconds / measurement.Operations).ToList()))
                .ToList();

            results.Add(new GateCaseResult
            {
                Id = GateCaseId.FromBenchmarkCase(report.BenchmarkCase),
                MedianNs = GateStatistics.Median(launchMedians),
                MeanNs = GateStatistics.Mean(samples),
                StddevNs = GateStatistics.SampleStandardDeviation(samples),
                AllocatedBytesPerOperation = allocated.Value,
                LaunchMediansNs = launchMedians,
                SamplesNs = samples,
            });
        }
    }

    private static void EnsureComplete(IReadOnlyList<string> expectedIds, List<GateCaseResult> results)
    {
        var actual = new HashSet<string>(results.Select(result => result.Id), StringComparer.Ordinal);
        if (actual.Count != results.Count)
        {
            throw new InvalidOperationException("The gate run produced duplicate case identifiers.");
        }

        foreach (string id in expectedIds)
        {
            if (!actual.Contains(id))
            {
                throw new InvalidOperationException($"The gate run is missing case {id}.");
            }
        }

        if (actual.Count != expectedIds.Count)
        {
            throw new InvalidOperationException("The gate run produced an unexpected case.");
        }
    }

    private static void WriteAtomically(string outputPath, GateDocument document)
    {
        string fullPath = Path.GetFullPath(outputPath);
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string temporaryPath = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            string json = JsonSerializer.Serialize(document, GateJson.Options);
            File.WriteAllText(temporaryPath, json);
            File.Move(temporaryPath, fullPath, overwrite: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }

            throw;
        }
    }
}