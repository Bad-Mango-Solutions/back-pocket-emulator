// <copyright file="GateCompareTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Tests;

using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

using BadMango.Emulator.Benchmarks;
using BadMango.Emulator.Benchmarks.Gate;

/// <summary>
/// Comparison tests for the Milestone 1 gate using synthetic result files.
/// </summary>
[TestFixture]
public sealed class GateCompareTests
{
    private const string ReferenceCommit = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    private const string CandidateCommit = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

    private string directory = null!;

    /// <summary>
    /// Creates a temporary directory for synthetic files.
    /// </summary>
    [SetUp]
    public void SetUp()
    {
        directory = Path.Join(Path.GetTempPath(), "gate-compare-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
    }

    /// <summary>
    /// Deletes the temporary directory.
    /// </summary>
    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// Equal results pass.
    /// </summary>
    [Test]
    public void EqualResults_Pass()
    {
        GateCompareResult result = CompareBaseline(CreateOriginal(), CreateOriginal(CandidateCommit));
        Assert.That(result.ExitCode, Is.EqualTo(0));
        Assert.That(result.Report, Does.Contain("| pass |"));
    }

    /// <summary>
    /// Exactly five percent slower still passes.
    /// </summary>
    [Test]
    public void ExactlyFivePercentSlower_Passes()
    {
        GateDocument candidate = CreateOriginal(CandidateCommit);
        candidate.Results[0].MedianNs = candidate.Results[0].MedianNs * 1.05;
        GateCompareResult result = CompareBaseline(CreateOriginal(), candidate);
        Assert.That(result.ExitCode, Is.EqualTo(0));
    }

    /// <summary>
    /// More than five percent slower is a timing failure.
    /// </summary>
    [Test]
    public void MoreThanFivePercentSlower_FailsTiming()
    {
        GateDocument candidate = CreateOriginal(CandidateCommit);
        candidate.Results[0].MedianNs = (candidate.Results[0].MedianNs * 1.05) + 0.0001;
        GateCompareResult result = CompareBaseline(CreateOriginal(), candidate);
        Assert.That(result.ExitCode, Is.EqualTo(1));
        Assert.That(result.Report, Does.Contain("| fail |"));
    }

    /// <summary>
    /// A faster candidate passes.
    /// </summary>
    [Test]
    public void Faster_Passes()
    {
        GateDocument candidate = CreateOriginal(CandidateCommit);
        candidate.Results[0].MedianNs = candidate.Results[0].MedianNs * 0.5;
        GateCompareResult result = CompareBaseline(CreateOriginal(), candidate);
        Assert.That(result.ExitCode, Is.EqualTo(0));
    }

    /// <summary>
    /// A non-zero candidate allocation is an allocation failure.
    /// </summary>
    [Test]
    public void AllocationFailure_ReturnsThree()
    {
        GateDocument candidate = CreateOriginal(CandidateCommit);
        candidate.Results[0].AllocatedBytesPerOperation = 1;
        GateCompareResult result = CompareBaseline(CreateOriginal(), candidate);
        Assert.That(result.ExitCode, Is.EqualTo(3));
    }

    /// <summary>
    /// A missing case is invalid input.
    /// </summary>
    [Test]
    public void MissingCase_ReturnsTwo()
    {
        GateDocument candidate = CreateOriginal(CandidateCommit);
        candidate.Results.RemoveAt(0);
        Assert.That(() => CompareBaseline(CreateOriginal(), candidate), Throws.InvalidOperationException);
        Assert.That(CompareFiles(CreateOriginal(), candidate, "baseline"), Is.EqualTo(2));
    }

    /// <summary>
    /// A duplicate case is invalid input.
    /// </summary>
    [Test]
    public void DuplicateCase_ReturnsTwo()
    {
        GateDocument candidate = CreateOriginal(CandidateCommit);
        candidate.Results.Add(candidate.Results[0]);
        Assert.That(CompareFiles(CreateOriginal(), candidate, "baseline"), Is.EqualTo(2));
    }

    /// <summary>
    /// An unknown case is invalid input.
    /// </summary>
    [Test]
    public void UnknownCase_ReturnsTwo()
    {
        GateDocument candidate = CreateOriginal(CandidateCommit);
        candidate.Results[0].Id = "Unknown.Case";
        Assert.That(CompareFiles(CreateOriginal(), candidate, "baseline"), Is.EqualTo(2));
    }

    /// <summary>
    /// An environment mismatch is invalid input.
    /// </summary>
    [Test]
    public void EnvironmentMismatch_ReturnsTwo()
    {
        GateDocument candidate = CreateOriginal(CandidateCommit);
        candidate.Environment.ProcessorName = "other-cpu";
        Assert.That(CompareFiles(CreateOriginal(), candidate, "baseline"), Is.EqualTo(2));
    }

    /// <summary>
    /// The cpu stage requires every CpuD64 variant listed by the issue.
    /// </summary>
    [Test]
    public void CpuStage_RequiresPrefixedCases()
    {
        GateDocument candidate = CreateStage("cpu", CandidateCommit);
        GateCompareResult result = GateComparer.Compare(
            CreateOriginal(),
            candidate,
            "cpu",
            ReferenceCommit,
            BenchmarkAssembly());
        Assert.That(result.ExitCode, Is.EqualTo(0));
        Assert.That(candidate.Results, Has.Count.EqualTo(GateCatalog.RequiredCandidateIds(BenchmarkAssembly(), "cpu").Count));

        candidate.Results.RemoveAll(item => item.Id.StartsWith("CpuD64/", StringComparison.Ordinal));
        Assert.That(
            () => GateComparer.Compare(CreateOriginal(), candidate, "cpu", ReferenceCommit, BenchmarkAssembly()),
            Throws.InvalidOperationException);
    }

    /// <summary>
    /// The partition stage requires the cpu set plus the Partition variants.
    /// </summary>
    [Test]
    public void PartitionStage_RequiresPrefixedCases()
    {
        GateDocument candidate = CreateStage("partition", CandidateCommit);
        GateCompareResult result = GateComparer.Compare(
            CreateOriginal(),
            candidate,
            "partition",
            ReferenceCommit,
            BenchmarkAssembly());
        Assert.That(result.ExitCode, Is.EqualTo(0));

        candidate.Results.RemoveAll(item => item.Id.StartsWith("Partition/", StringComparison.Ordinal));
        Assert.That(
            () => GateComparer.Compare(CreateOriginal(), candidate, "partition", ReferenceCommit, BenchmarkAssembly()),
            Throws.InvalidOperationException);
    }

    /// <summary>
    /// A missing allocation field is invalid input.
    /// </summary>
    [Test]
    public void MissingAllocatedBytes_ReturnsTwo()
    {
        Assert.That(CompareMutatedCandidate(node => node["results"]![0]!.AsObject().Remove("allocatedBytesPerOperation")), Is.EqualTo(2));
    }

    /// <summary>
    /// A missing standard-deviation field is invalid input.
    /// </summary>
    [Test]
    public void MissingStddev_ReturnsTwo()
    {
        Assert.That(CompareMutatedCandidate(node => node["results"]![0]!.AsObject().Remove("stddevNs")), Is.EqualTo(2));
    }

    /// <summary>
    /// A missing server-GC field is invalid input.
    /// </summary>
    [Test]
    public void MissingServerGc_ReturnsTwo()
    {
        Assert.That(CompareMutatedCandidate(node => node["environment"]!.AsObject().Remove("serverGc")), Is.EqualTo(2));
    }

    /// <summary>
    /// A null commit is invalid input.
    /// </summary>
    [Test]
    public void NullCommit_ReturnsTwo()
    {
        Assert.That(CompareMutatedCandidate(node => node["commit"] = null), Is.EqualTo(2));
    }

    /// <summary>
    /// A commit that is not 40 hex characters is invalid input.
    /// </summary>
    [Test]
    public void NonHexCommit_ReturnsTwo()
    {
        Assert.That(CompareMutatedCandidate(node => node["commit"] = "zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz"), Is.EqualTo(2));
    }

    /// <summary>
    /// A null result entry is invalid input.
    /// </summary>
    [Test]
    public void NullResult_ReturnsTwo()
    {
        Assert.That(CompareMutatedCandidate(node => node["results"]![0] = null), Is.EqualTo(2));
    }

    /// <summary>
    /// A launch-median list whose length is not the launch count is invalid input.
    /// </summary>
    [Test]
    public void WrongLaunchMedianCount_ReturnsTwo()
    {
        Assert.That(
            CompareMutatedCandidate(node => node["results"]![0]!["launchMediansNs"] = new JsonArray(10, 10, 10, 10)),
            Is.EqualTo(2));
    }

    /// <summary>
    /// A schema 1 file is invalid input.
    /// </summary>
    [Test]
    public void Schema1_ReturnsTwo()
    {
        Assert.That(CompareMutatedCandidate(node => node["schemaVersion"] = 1), Is.EqualTo(2));
    }

    /// <summary>
    /// Cpu and partition stages reject a reference whose commit is not the expected baseline commit.
    /// </summary>
    [Test]
    public void CpuStage_RequiresExpectedBaselineCommit()
    {
        Assert.That(
            () => GateComparer.Compare(
                CreateOriginal(),
                CreateStage("cpu", CandidateCommit),
                "cpu",
                CandidateCommit,
                BenchmarkAssembly()),
            Throws.InvalidOperationException);
    }

    private static Assembly BenchmarkAssembly() => typeof(Program).Assembly;

    private static GateCompareResult CompareBaseline(GateDocument reference, GateDocument candidate) =>
        GateComparer.Compare(reference, candidate, "baseline", expectedBaselineCommit: null, BenchmarkAssembly());

    private static void Write(string path, GateDocument document)
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true,
        };
        File.WriteAllText(path, JsonSerializer.Serialize(document, options));
    }

    private static GateDocument CreateOriginal(string commit = ReferenceCommit)
    {
        return CreateDocument(commit, GateCatalog.OriginalIds(BenchmarkAssembly()));
    }

    private static GateDocument CreateStage(string stage, string commit)
    {
        return CreateDocument(commit, GateCatalog.RequiredCandidateIds(BenchmarkAssembly(), stage));
    }

    private static GateDocument CreateDocument(string commit, IReadOnlyList<string> ids)
    {
        var document = new GateDocument
        {
            SchemaVersion = 2,
            Profile = "gate-v2",
            RecordedAtUtc = "2026-12-31T00:00:00.0000000Z",
            Commit = commit,
            Results = [],
            Environment = new GateEnvironment
            {
                ProcessorName = "test-cpu",
                PhysicalCoreCount = 4,
                LogicalCoreCount = 4,
                Os = "test-os",
                Architecture = "X64",
                RuntimeVersion = ".NET 11.0.0",
                SdkVersion = "11.0.100",
                BenchmarkDotNetVersion = "0.16.0-preview.2",
                BuildConfiguration = "Release",
                ServerGc = true,
                ConcurrentGc = true,
            },
            Settings = new GateSettings
            {
                LaunchCount = 5,
                WarmupCount = 6,
                MeasuredIterationCount = 6,
                IterationTimeMs = 100,
            },
        };

        foreach (string id in ids)
        {
            document.Results.Add(new GateCaseResult
            {
                Id = id,
                MedianNs = 10,
                MeanNs = 10,
                StddevNs = 0.1,
                AllocatedBytesPerOperation = 0,
                LaunchMediansNs = [10, 10, 10, 10, 10],
                SamplesNs = [10, 10, 10, 10, 10, 10],
            });
        }

        return document;
    }

    private int CompareFiles(GateDocument reference, GateDocument candidate, string stage)
    {
        string referencePath = Path.Join(directory, "reference.json");
        string candidatePath = Path.Join(directory, "candidate.json");
        Write(referencePath, reference);
        Write(candidatePath, candidate);
        return GateCli.Run(["gate", "compare", referencePath, candidatePath, stage]);
    }

    private int CompareMutatedCandidate(Action<JsonObject> mutate)
    {
        string referencePath = Path.Join(directory, "reference.json");
        string candidatePath = Path.Join(directory, "candidate.json");
        Write(referencePath, CreateOriginal());
        Write(candidatePath, CreateOriginal(CandidateCommit));
        JsonObject candidate = JsonNode.Parse(File.ReadAllText(candidatePath))!.AsObject();
        mutate(candidate);
        File.WriteAllText(candidatePath, candidate.ToJsonString());
        return GateCli.Run(["gate", "compare", referencePath, candidatePath, "baseline"]);
    }
}