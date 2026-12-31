// <copyright file="GateFile.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Benchmarks.Gate;

using System.Text.Json;

/// <summary>
/// Loads and validates a gate result file.
/// </summary>
internal static class GateFile
{
    /// <summary>
    /// Loads <paramref name="path"/> and validates schema, values, and unique identifiers.
    /// </summary>
    /// <param name="path">The JSON path.</param>
    /// <returns>The parsed document.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the file is missing or invalid.</exception>
    public static GateDocument Load(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (!File.Exists(path))
        {
            throw new InvalidOperationException($"Gate file is missing: {path}");
        }

        GateDocument document;
        try
        {
            string json = File.ReadAllText(path);
            document = JsonSerializer.Deserialize<GateDocument>(json, GateJson.Options)
                ?? throw new InvalidOperationException($"Gate file is malformed: {path}");
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"Gate file is malformed: {path}", ex);
        }

        Validate(document, path);
        return document;
    }

    private static void Validate(GateDocument document, string path)
    {
        if (document.SchemaVersion != GateConstants.SchemaVersion)
        {
            throw new InvalidOperationException($"Gate file {path} has an unsupported schema.");
        }

        if (!string.Equals(document.Profile, GateConstants.Profile, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Gate file {path} has an unsupported profile.");
        }

        if (!IsFullCommitSha(document.Commit))
        {
            throw new InvalidOperationException($"Gate file {path} is missing a full commit SHA.");
        }

        if (document.Environment is null || document.Settings is null || document.Results is null)
        {
            throw new InvalidOperationException($"Gate file {path} is missing a required section.");
        }

        RequireSettings(document.Settings, path);
        RequireEnvironment(document.Environment, path);

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (GateCaseResult result in document.Results)
        {
            if (result is null)
            {
                throw new InvalidOperationException($"Gate file {path} has a null case.");
            }

            if (string.IsNullOrEmpty(result.Id) || !ids.Add(result.Id))
            {
                throw new InvalidOperationException($"Gate file {path} has a missing or duplicate case identifier.");
            }

            RequireTime(result.MedianNs, path, result.Id, "medianNs");
            RequireTime(result.MeanNs, path, result.Id, "meanNs");
            RequireNonNegative(result.StddevNs, path, result.Id, "stddevNs");
            RequireNonNegative(result.AllocatedBytesPerOperation, path, result.Id, "allocatedBytesPerOperation");
            if (result.LaunchMediansNs is null || result.LaunchMediansNs.Count != GateConstants.LaunchCount)
            {
                throw new InvalidOperationException($"Gate file {path} case {result.Id} has an invalid launchMediansNs.");
            }

            foreach (double launchMedian in result.LaunchMediansNs)
            {
                RequireTime(launchMedian, path, result.Id, "launchMediansNs");
            }

            if (result.SamplesNs is null || result.SamplesNs.Count == 0)
            {
                throw new InvalidOperationException($"Gate file {path} case {result.Id} is missing samplesNs.");
            }

            foreach (double sample in result.SamplesNs)
            {
                RequireTime(sample, path, result.Id, "samplesNs");
            }
        }
    }

    private static void RequireSettings(GateSettings settings, string path)
    {
        if (settings.LaunchCount != GateConstants.LaunchCount
            || settings.WarmupCount != GateConstants.WarmupCount
            || settings.MeasuredIterationCount != GateConstants.MeasuredIterationCount
            || settings.IterationTimeMs != GateConstants.IterationTimeMs)
        {
            throw new InvalidOperationException($"Gate file {path} has unexpected settings.");
        }
    }

    private static void RequireEnvironment(GateEnvironment environment, string path)
    {
        if (string.IsNullOrWhiteSpace(environment.ProcessorName)
            || environment.PhysicalCoreCount <= 0
            || environment.LogicalCoreCount <= 0
            || string.IsNullOrWhiteSpace(environment.Os)
            || string.IsNullOrWhiteSpace(environment.Architecture)
            || string.IsNullOrWhiteSpace(environment.RuntimeVersion)
            || string.IsNullOrWhiteSpace(environment.BenchmarkDotNetVersion)
            || string.IsNullOrWhiteSpace(environment.BuildConfiguration))
        {
            throw new InvalidOperationException($"Gate file {path} is missing an environment value.");
        }
    }

    private static bool IsFullCommitSha(string? commit)
    {
        if (commit is null || commit.Length != 40)
        {
            return false;
        }

        return commit.Select(IsHexDigit).All(isHex => isHex);
    }

    private static bool IsHexDigit(char character) =>
        character is (>= '0' and <= '9') or (>= 'a' and <= 'f') or (>= 'A' and <= 'F');

    private static void RequireTime(double value, string path, string id, string field)
    {
        if (!double.IsFinite(value) || value <= 0)
        {
            throw new InvalidOperationException($"Gate file {path} case {id} has an invalid {field}.");
        }
    }

    private static void RequireNonNegative(double value, string path, string id, string field)
    {
        if (!double.IsFinite(value) || value < 0)
        {
            throw new InvalidOperationException($"Gate file {path} case {id} has an invalid {field}.");
        }
    }
}