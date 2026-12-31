// <copyright file="GateBaselineTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Tests;

using System.Text.Json;

using BadMango.Emulator.Benchmarks;
using BadMango.Emulator.Benchmarks.Gate;

/// <summary>
/// Checks the committed Milestone 1 baseline file.
/// </summary>
[TestFixture]
public sealed class GateBaselineTests
{
    /// <summary>
    /// The committed baseline parses and contains exactly the 63 original cases, all with zero allocations.
    /// </summary>
    [Test]
    public void CommittedBaseline_ContainsEveryOriginalCaseWithZeroAllocations()
    {
        string path = Path.Join(FindRepositoryRoot(), "benchmarks", "baselines", "d64-milestone1.json");
        Assert.That(File.Exists(path), Is.True, path);

        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        GateDocument document = JsonSerializer.Deserialize<GateDocument>(File.ReadAllText(path), options)
            ?? throw new InvalidOperationException("The committed baseline did not parse.");

        IReadOnlyList<string> expected = GateCatalog.OriginalIds(typeof(Program).Assembly);
        Assert.That(expected, Has.Count.EqualTo(63));
        Assert.That(document.SchemaVersion, Is.EqualTo(2));
        Assert.That(document.Profile, Is.EqualTo("gate-v2"));
        Assert.That(document.Commit, Has.Length.EqualTo(40));
        Assert.That(document.Settings.LaunchCount, Is.EqualTo(5));
        Assert.That(document.Results.Select(result => result.Id), Is.EqualTo(expected));
        foreach (GateCaseResult result in document.Results)
        {
            Assert.That(result.AllocatedBytesPerOperation, Is.Zero, result.Id);
            Assert.That(result.LaunchMediansNs, Has.Count.EqualTo(5), result.Id);
        }
    }

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? directory = new(TestContext.CurrentContext.TestDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Join(directory.FullName, "BackPocketEmulator.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("The repository root was not found.");
    }
}